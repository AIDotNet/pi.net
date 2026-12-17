# 把 25 万行 TypeScript 搬进 .NET：难的不是翻译，是让两边逐字节一致

先说清楚这是一件什么事。

有一个开源的 Agent harness 叫 [Pi](https://github.com/earendil-works/pi)，TypeScript 写的，monorepo，`packages/*/src` 加起来约 25.3 万行。它不是那种"帮你调一次大模型"的薄封装，而是一整套东西：统一的多 provider LLM API、Agent 运行时、MCP 客户端、终端 UI 框架、RPC 通道、耐久会话、沙箱 JS 执行、交互式 coding agent。

然后我们做了一件事：把它整套搬到了 .NET 上，项目叫 [Pi.NET](https://github.com/AIDotNet/pi.net)，13 个库已经发到 nuget.org，`net8.0 / net9.0 / net10.0 / net11.0` 四目标。`src/` 下 837 个 `.cs` 文件、28.5 万行；`tests/` 下 479 个文件、14.7 万行。版本 1.6.0，对齐上游 `v1.6.0`（tag `faac58588`）。

听起来像是一次"翻译工程"？我一开始也是这么想的。做到一半就发现，翻译大概只占三成工作量，剩下七成是在跟"运行时语义"打架——

- TypeScript 的判别联合，翻译成 C# 的 `abstract record` 之后，模式匹配要一路 `switch` 到嵌套三层；
- 一次工具调用因为输出被 token 上限截断，"参数看起来完整其实是残缺的"，这时候到底该执行还是该报错；
- Native AOT 发布之后启动变快了，结果把一个藏了很久的并发竞态给挤出来了：JIT 下 0/10 崩溃，AOT 下 2/10。

这类问题没有一个是"语言差异"能解释的，它们是**语义差异**。而移植的最高标准是"两边线级兼容、逐字节一致"——"功能看起来一样"只能算及格线。这篇就按这个标准，把技术架构、关键设计决策、踩过的坑、以及它能用来干什么，一次讲完。

---

## 一、先看地图：13 个包，四层

很多人第一次打开这个仓库会被目录数量劝退。其实分层非常干净，一句话就能记住：**越靠上越薄**。

```
Pi.Telemetry        遥测契约（谁都不依赖）
      ↓
Pi.Ai               把「一组消息 + 一个模型」发出去，把响应收回成事件流
      ↓
Pi.Agent            在 Ai 之上加：状态机 + 双队列 + agent-loop + 工具执行
      ↓
Pi.CodingAgent      把模型目录、凭据、设置、技能、扩展、会话存档、内置工具全部装配好

旁支（各自独立，按需取用）：
Pi.Mcp      MCP 客户端（JSON-RPC + 三种传输 + OAuth）
Pi.Tui      终端 UI 框架（差分渲染 / 字素级宽度 / Kitty 协议 / 浮层栈）
Pi.Chord    应用编排运行时（服务注册、复制状态、facets 依赖图）
Pi.Protocol CBOR 线上协议（与 TS 线级兼容）
Pi.Server / Pi.Client   RPC 通道（握手 / 分发 / 取消 / 推送）
Pi.Durable  耐久会话 + 任务图 + 三种存储后端
Pi.Env      SSH 远程执行环境的客户端
Pi.Codemode 沙箱 JS 执行（默认 Jint，引擎可换）
```

这张图里最值得注意的设计是**职责边界的硬度**。

`Pi.Ai` 只做一件事：把消息发出去、把事件流收回来。它不管状态、不管工具循环、不管凭据存哪。`Pi.Agent` 往上加了状态机和工具循环，但它**不认识凭据**——它只拿到一个 `StreamFn` 委托：

```csharp
public delegate Task<IAssistantMessageEventStream> StreamFn(
    Model model,
    TranscriptContext context,
    SimpleStreamOptions? options,
    CancellationToken cancellationToken);
```

谁去读密钥、怎么重试、走不走代理，都是 `StreamFn` 自己的事。这个设计带来一个很实用的后果：**嵌入式场景里你可以把密钥锁在自己的配置系统里，完全不碰 `~/.pi`**。想给团队发一个"只能干某件事"的定制版，正确姿势是绕开 CLI，自己写个小宿主，把 `StreamFn`、`Tools`、`Cwd` 固定死。

再往上，`Pi.CodingAgent` 是唯一"装上去就能干活"的一层，对外只留一个 `AgentSession`：

```csharp
var result = await Sdk.CreateAgentSessionAsync(new CreateAgentSessionOptions
{
    Cwd = Directory.GetCurrentDirectory(),
    Tools = ["read", "grep", "find", "ls"],   // 不写就是完整默认工具集
});
var session = result.Session;
await session.PromptAsync("CLI 的入口在哪，它都装配了些什么？");
```

这不是 mock。会话会去读 `~/.pi/agent` 的凭据与设置、加载项目的 `.pi/` 与 `AGENTS.md`、注册内置工具、把 transcript 写进会话目录——跟 CLI 跑的是同一套程序集。

---

## 二、移植第一课：语义等价，不逐行对应

README 里有一句话我认为是整个项目的宪法：

> 不是把 TS 代码翻成 C# 就完事，而是在语义等价的前提下用 C# 的方式重建。

落到具体规则上，主要是三条。

**判别联合 → 抽象 record + 模式匹配。** 比如 provider 的流式事件，TS 侧是一个 13 个变体的 union：

```csharp
public abstract record AssistantMessageEvent
{
    private AssistantMessageEvent() { }   // 私有构造：外部无法派生，穷尽性由编译器之外的东西保证

    public sealed record Start(AssistantMessage Partial) : AssistantMessageEvent;
    public sealed record TextStart(int ContentIndex, AssistantMessage Partial) : AssistantMessageEvent;
    public sealed record TextDelta(int ContentIndex, string Delta, long Sequence, AssistantMessage Partial) : AssistantMessageEvent;
    public sealed record ThinkingDelta(int ContentIndex, string Delta, long Sequence, string? Signature, AssistantMessage Partial) : AssistantMessageEvent;
    public sealed record ToolCallDelta(int ContentIndex, int Index, string Delta, AssistantMessage Partial) : AssistantMessageEvent;
    public sealed record Done(StopReason Reason, AssistantMessage Message) : AssistantMessageEvent;
    public sealed record Error(StopReason Reason, string ErrorMessage, AssistantMessage Message) : AssistantMessageEvent;
    // ... 其余 6 个变体
}
```

私有构造 + 全部 `sealed` 派生，这个组合在 C# 里模拟出了"封闭联合"：外部不能加变体，消费方用 `switch` 表达式做穷尽匹配。

**每个事件都带 `Partial` 快照。** 这是一个我特别想强调的设计。record 是不可变的，所以每来一个增量事件，provider 都要生成一份"到目前为止的完整部分消息"挂在事件上。好处是渲染 UI 完全不需要自己拼状态——你只要拿最后一个事件的 `Partial` 就够了，不用维护一个"文本拼到哪了、工具调用参数攒了多少"的累加器。代价是每次事件都要构造新快照，但换来了整个上层的心智负担下降一个量级。

**JS Proxy → 显式动词 API。** TS 侧有些地方用 Proxy 做动态拦截，C# 侧一律改成显式方法。看到 TS 的写法不要照搬结构——这是仓库里明文规定的。

还有一条不成文但很关键的：**barrel export 不逐个镜像**。`packages/tui/src/index.ts` 是导出桶，C# 侧没有对应文件，因为 C# 有命名空间，不需要。

---

## 三、Agent 循环：双层循环 + 双队列

`Pi.Agent` 的主循环是整个系统的心脏。它的形状是**外层 × 内层**：

- 内层：处理工具调用与 steering 消息，直到模型不再请求工具且队列清空；
- 外层：agent 本应停止时，如果 follow-up 队列里有消息，就再跑一轮。

两个队列的分工很讲究：

| 队列 | 什么时候注入 | 典型用途 |
|---|---|---|
| `Steer()` | 当前助手回合结束后 | 用户在 agent 干活时插一句"顺便看下 README" |
| `FollowUp()` | 仅在 agent 本应停止时 | "再总结一遍"，让 agent 别停 |

每个队列还有排空模式：`QueueMode.All` 一次排空全部，`QueueMode.OneAtATime` 每次只投最旧的一条。后者是默认值——一次塞五条用户消息进上下文，模型大概率会挑一条答然后把剩下四条忘了。

循环里有几个细节，我觉得是"只有真跑过才会想到"的：

**钩子必须安全轮询。** 所有委托钩子的契约是"不得抛出异常"，轮询点统一走：

```csharp
private static async Task<IReadOnlyList<ChatMessage>> PollAsync(
    Func<Task<IReadOnlyList<ChatMessage>>>? poll)
{
    try
    {
        if (poll is null) return [];
        return await poll().ConfigureAwait(false) ?? [];
    }
    catch { return []; }   // 钩子炸了，循环照常继续
}
```

一个扩展写错了，不该让整个会话崩掉。这条契约在 `AgentLoopConfig` 的注释里被明确写下。

**错误与中止是硬退出。** 一旦模型的 `StopReason` 是 `Error` 或 `Aborted`，循环不再轮询队列，直接收尾。理由很直白：网络已经断了，此时去问"你还有什么想说的"没有意义。

**`length` 截断的工具调用一律不执行。** 这是我最喜欢的细节之一。当助手消息因为输出 token 上限被截断时，它里面所有工具调用的参数都可能是残缺的——流式参数经 JSON 抢救解析后，可能"看起来完整实则截断"。所以直接全部报错，把责任推回模型：

```csharp
var executedToolBatch = message.StopReason == StopReason.Length
    ? await ToolExecution.FailToolCallsFromTruncatedMessage(toolCalls, emit)
    : await ToolExecution.ExecuteToolCalls(currentContext, message, config, signal, emit);
```

错误文案还会明确告诉模型该怎么做："Re-issue the tool call with complete arguments."。这不是防御性编程，这是**把不可判定的情况转成可判定的**。

---

## 四、工具声明差异：一次很妙的"状态折叠"

`context.Tools` 是运行时**可执行**的工具集；而模型看到的**声明**集，藏在 transcript 的 system 消息里。两者可能不一致——比如扩展热重载后多了一个工具，或者会话中途把 `write` 摘掉了。

怎么办？每次请求前算差异，把"新增/移除"写成一条 system 消息插进 transcript：

```csharp
public static IReadOnlyList<ChatMessage> DeclareToolChanges(
    AgentContext context, IReadOnlyList<ChatMessage> pendingMessages)
{
    var executable = (context.Tools ?? []).Select(t => t.Definition).ToList();

    // 已提交（transcript）的声明集：最后一条携带工具声明的 system 消息
    IReadOnlyList<ToolDefinition>? committed = null;
    foreach (var message in context.Messages)
        if (message is SystemMessage { ToolsAdded: not null } system)
            committed = system.ToolsAdded;

    var declared = committed ?? [];
    var added = executable.Where(t => !declared.Any(d => d.Name == t.Name)).ToList();
    var removed = declared.Where(d => !executable.Any(t => t.Name == d.Name)).ToList();
    if (added.Count == 0 && removed.Count == 0)
        return pendingMessages;   // 无差异，什么都不做
    // ... 插入或替换 system 消息
}
```

设计意图是：**回放 transcript 得到的声明集，恰好等于当前可执行集**。这个不变式让"会话存档 → 恢复 → 模型看到的工具和当初一模一样"成为可能。

更妙的是它在传输层的延伸。不同 provider 对"会话中途改工具"的支持度完全不同，`Transcript` 里为此定义了三档：

```csharp
public enum TranscriptToolSupport
{
    None,       // 只有顶层工具列表，它始终是当前工具集
    Additions,  // 工具可以后续就地新增，但不能删除或重定义
    Changes,    // 全部就地声明，同名后来者替换先前声明；删除改用文本告知
}
```

`Additions` 这一档的处理特别有讲究。既然删除和重定义无法就地表达，那就**把顶层列表取"最后一次这类变化之后"的状态**，之后的纯新增仍然就地锚定——这样缓存前缀每次删除只失效一次，而不是每次后续新增都失效。注释里还记了一条针对 Kimi K3 的实测：同名在先即算重声明，即使中间被删过，因为那个模型会忽略被删除又被工具消息重新声明的工具。

这就是"和上游行为对齐"真正难的地方：签名对齐反倒是最简单的部分，难点藏在注释里，藏在某个模型的某个怪癖里。

---

## 五、工具执行的三阶段：为什么 end 事件和 result 消息顺序不一样

并行模式下执行一批工具调用，代码分三段：

1. **顺序预检**：逐个发出 `ToolExecutionStart`，做参数准备、Schema 校验、`beforeToolCall` 拦截；
2. **并行执行**：通过预检的调用并发跑，用 `Task.WhenEach` 按**完成序**消费；
3. **源序合成**：tool-result 消息按**助手消息里的源顺序**生成并发出。

为什么两种顺序？想想 UI 就明白了：`tool_execution_end` 按完成序，用户能实时看到"哪个工具先跑完"；而 tool-result 消息必须按源序，因为它们要按顺序进 transcript、拼回给模型——乱序的结果会让模型对因果关系产生误解。

预检阶段的顺序执行也是有意为之：`beforeToolCall` 里常常是权限检查、审批弹窗、参数改写，这些东西并发跑只会制造混乱。

```csharp
// 阶段一：顺序预检
var prepared = new List<PreparedCall>(toolCalls.Count);
foreach (var toolCall in toolCalls)
{
    await emit(new AgentEvent.ToolExecutionStart(toolCall.Id, toolCall.Name, toolCall.Arguments));
    prepared.Add(await PrepareToolCall(context, assistantMessage, toolCall, config, signal));
}

// 阶段二：并行执行通过预检的调用
var tasks = new List<Task<(int Index, AgentToolCallOutcome Outcome)>>();
for (var index = 0; index < prepared.Count; index++) { /* Task.Run(...) */ }

var completed = new Dictionary<int, AgentToolCallOutcome>();
#if NET8_0
await foreach (var finished in WhenEachNet8(tasks))   // Task.WhenEach 是 .NET 9 API
#else
await foreach (var finished in Task.WhenEach(tasks))
#endif
{
    var (index, outcome) = finished.Result;
    completed[index] = outcome;
    await emit(new AgentEvent.ToolExecutionEnd(...));   // 完成序
}

// 阶段三：tool-result 消息按源顺序合成
for (var index = 0; index < toolCalls.Count; index++) { /* 用 completed[index] */ }
```

顺带一提，批提前终止的规则是：**批内全部终结结果的 `Terminate` 都为 true 才生效**。一个工具说"我要终止"不算数，得全票通过。

工具失败永不抛错——未知工具、参数错误、被 `beforeToolCall` 阻断、执行抛异常，统统以 `IsError = true` 的结果返回给模型。唯一的例外是 `OperationCanceledException`，它沿取消路径向上传播。

---

## 六、事件流：一个 Channel 撑起的推送模型

TS 的 `EventStream<TEvent, TResult>` 是个"生产者和消费者分离"的模型：生产者 `push` 事件、`end` 写终值；消费者迭代事件，结束后用 `result()` 取终值。C# 侧用 `Channel<T>` 实现：

```csharp
public sealed class EventStream<TEvent, TResult> : IAssistantEventStream<TEvent, TResult>
{
    private readonly Channel<TEvent> _channel;
    private readonly TaskCompletionSource<TResult> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Push(TEvent @event)
    {
        if (_ended) return;                  // 流结束后再推送被忽略（对齐 TS 的宽松语义）
        _channel.Writer.TryWrite(@event);
    }

    public void End(TResult result)
    {
        if (_ended) return;
        _ended = true;
        _channel.Writer.TryComplete();
        _completion.TrySetResult(result);
    }

    public async IAsyncEnumerator<TEvent> GetAsyncEnumerator(CancellationToken ct = default)
    {
        var reader = _channel.Reader;
        while (await reader.WaitToReadAsync(ct))
            while (reader.TryRead(out var @event))
                yield return @event;
    }
}
```

`SingleReader = false` / `SingleWriter = false`，所以是单生产者多消费者语义：每个迭代器独立消费全部事件。

这个流的契约里有一条我认为是整套 API 最重要的约定：

> **`StreamFn` 不得抛出异常或返回失败任务——错误必须编码为终态事件。**

所以网络错误、限流、内容拦截，全都表现为 `StopReason == Error / Aborted` 的 `Done` 或 `Error` 事件。`catch` 抓不到它们。这不是偷懒，而是让"一次模型调用"这个动作在语义上永远返回一个消息——哪怕是一条错误消息。上层代码因此不需要在每个 `await` 外面包一层 try-catch，UI 也能用同一套渲染路径把错误显示出来。

`AssistantMessageEventStream` 还会顺手给响应计时：终态消息若自身没有 `durationMs`，且时间戳不早于流创建时刻，就写入单调时钟毫秒数。加这个判断是因为存在"转发别处已经开始的响应"（比如稍后取回的延后结果），那种情况不该被计时。

---

## 七、流式 JSON 解析：给"半截 JSON"一个交代

工具调用的参数是流式到达的。用户在界面上看到"模型正在写 `{"path": "src/Pi.Ai/Ut`"的时候，UI 想渲染的是"已知的部分参数"，而不是等它写完。

于是有了一个**增量、宽容**的解析器 `StreamingJsonParser`：每 `Append` 一段文本只读一次，`Snapshot` 给出"读到目前为止"的值。

宽容到什么程度？畸形文本按 `repairJson()` 的方式读：字符串里的裸控制字符保留、非法转义（如 `\d`）留作字面文本、缺少逗号与冒号被容忍、位置非法的值与未知单词被丢弃。解析器**从不抛出**。

```
{"a": 1 "b": 2}   → 读作 {"a": 1, "b": 2}     （缺逗号）
{"a" 1}           → 读作 {"a": 1}              （缺冒号）
{"a": \d}         → 反斜杠留作文本              （非法转义）
```

真正有技术含量的是它的**成本模型**。快照是普通 JSON 值，返回之后不再变化——所以解析器必须把"仍然打开的容器"复制进每个新快照。复制 open path 的代价等于它的成员数，如果每来一个字符就复制一次，一个几千元素的数组会让复杂度爆掉。

它的解法是"拷贝信用"：

```csharp
private const int CreditPerAppend = 256;
private const int CreditPerCharacter = 8;

public object? Snapshot()
{
    if (!_dirty) return _snapshot;
    var pending = PendingScalar();
    var cost = _pathCost + (pending is null ? 0 : 1);
    if (cost > _credit) return _snapshot;   // 付不起，就返回上一个快照
    _credit -= cost;
    _dirty = false;
    _snapshot = CopyOpenPath(pending);
    return _snapshot;
}
```

每次 `Append` 按"文本长度 × 8 + 256"累积信用，`Snapshot` 花掉它。open path 比信用更贵时，返回上一个快照。结果是：长期打开一个超大容器的文档，预览会略微落后于文本；而**任何输入的总体工作量都不会快于文本增长**——一个可以写进文档的复杂度保证。

配套的 `ToolCallArgumentsStream` 把原始文本和解析器放在 provider 自己的流状态里，**不放在内容块上**，所以原始文本不会进 partial 消息或 transcript。这个细节很要紧：transcript 是要落盘的，不能夹带中间态。

---

## 八、工具参数校验：先强制转换，再校验

模型很爱把数字写成字符串、把单值当成单元素数组、把省略的可选属性写成 `null`。如果严格按 JSON Schema 校验，一大批本该成功的调用会被拒。

所以校验器分两步：**先按 schema 强制转换（coerce），再校验**。转换过的参数才是工具真正拿到的东西。

```csharp
public static JsonNode? ValidateToolArguments(ToolDefinition tool, ToolCallContent toolCall)
{
    // 参数文本本身不是合法 JSON 时，直接把原因与模型原文回给模型
    if (!string.IsNullOrEmpty(toolCall.ArgumentsError))
        throw new InvalidOperationException(
            $"Invalid arguments for tool \"{toolCall.Name}\": {toolCall.ArgumentsError}");

    // 深拷贝：工具改自己的参数时不会改到 transcript 里的那次调用
    var arguments = Clone(ToNode(toolCall.Arguments));
    var result = ValidatorFor(tool.Parameters).Parse(arguments);
    if (result.Ok) return result.Value;
    // ... 逐条列出 "路径: 文案" 并附上收到的参数
}
```

编译好的校验器挂在 `ToolSchema` 实例上，用 `ConditionalWeakTable` 缓存——对应 TS 的 `WeakMap`。工具被回收时条目随之消失，不存在静态字典那种"注册了就不释放"的泄漏。

错误路径的格式化也有讲究：JSON Pointer `/edits/0/oldText` 转成模型看得懂的点号路径 `edits.0.oldText`。这是纯粹为模型的可读性做的——错误文案是给模型读的，不是给人看的。

再强调一次校验的**位置**：它在 `beforeToolCall` 之前，并且参数文本不是合法 JSON 时由 `ArgumentsError` 短路。绝不让工具带着残缺字段执行。

---

## 九、上手三分钟：不用密钥先跑一遍

`Pi.Ai` 自带一个 `Faux` provider，把模型回合脚本化。于是 agent 循环、工具执行、事件流都能在没有网络、没有密钥的情况下真跑一遍：

```csharp
// 1) 脚本化的 StreamFn：第一轮要求调用 add，第二轮给出答案
var streamFn = Faux.CreateStreamFn(
[
    Faux.Response.ToolUse(new ToolCallContent("call-1", "add", new { a = 19, b = 23 })),
    Faux.Response.Text("19 + 23 = 42。"),
]);

// 2) 声明一个真的会被执行的工具
var addTool = new AgentTool(
    Name: "add",
    Description: "把两个整数相加并返回它们的和。",
    Parameters: new ToolSchema(new Dictionary<string, object?>
    {
        ["type"] = "object",
        ["properties"] = new Dictionary<string, object?>
        {
            ["a"] = new Dictionary<string, object?> { ["type"] = "integer" },
            ["b"] = new Dictionary<string, object?> { ["type"] = "integer" },
        },
        ["required"] = new[] { "a", "b" },
    }),
    Label: "Add",
    Execute: (_, args, _, _) =>
    {
        var arguments = JsonSerializer.SerializeToElement(args);
        var sum = arguments.GetProperty("a").GetInt32() + arguments.GetProperty("b").GetInt32();
        return Task.FromResult(new AgentToolResult([new TextContent(sum.ToString())]));
    });

// 3) 装配 + 订阅 + 跑
var agent = new Agent(new AgentOptions { StreamFn = streamFn, Model = Faux.DefaultModel, Tools = [addTool] });
using var subscription = agent.Subscribe((evt, _) => { /* 打印事件 */ return Task.CompletedTask; });
await agent.Prompt("19 加 23 等于多少？");
```

跑出来是这样：

```
[tool] -> add { a = 19, b = 23 }
[tool] <- ok (5 ms)
19 + 23 = 42。
--- transcript: 5 条消息 ---
  SystemMessage / UserMessage / AssistantMessage / ToolResultMessage / AssistantMessage
```

脚本耗尽后会以 `StopReason.Error`（`No more faux responses queued`）收尾——忘了补脚本会立刻暴露，而不是悄悄返回空结果。

这套东西的价值不只是示例。所有 agent 循环的测试都建在它上面：脚本化模型 + 真执行工具 + 真实事件流，不需要网络，不受模型厂商限流影响，CI 上稳定复现。

（第一部分完，后两部分见同目录 `pi-net-blog-part2.md` / `pi-net-blog-part3.md`）
