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

## 十、多 provider：一层兼容矩阵，43 家目录，1740 条模型

`Pi.Ai` 的 API 层有 10 个原生协议实现：`anthropic-messages`、`openai-completions`、`openai-responses`、`azure-openai-responses`、`openai-codex-responses`、`google-generative-ai`、`google-vertex`、`mistral-conversations`、`bedrock-converse-stream`、`pi-messages`，外加两个只做分类的 `*-system-one`。

分派靠一个注册表，键是 `model.Api`：

```csharp
ApiRegistry.RegisterApiProvider(new ApiProvider
{
    Api = "my-internal-api",
    Stream = (spec, context, optionsJson, httpClient, ct) => ...,
    StreamSimple = (spec, context, options, httpClient, ct) => ...,
}, sourceId: "my-app");

ApiRegistry.UnregisterApiProviders("my-app");   // 扩展卸载时按 sourceId 成组清理
```

内建注册**不覆盖已有条目**——因为扩展可能先于内建注册覆盖了某个 api id。这个"后到者赢/先到者赢"的细节，是踩过坑才会写成这样的。

真正的复杂度在 compat 矩阵。以 Anthropic 为例，一个模型条目上挂的兼容开关有十几个：

```csharp
public sealed record AnthropicMessagesCompat
{
    public bool SupportsEagerToolInputStreaming { get; init; } = true;
    public bool SupportsLongCacheRetention { get; init; } = true;
    public bool SendSessionAffinityHeaders { get; init; }
    public string? SessionAffinityFormat { get; init; }
    public bool SupportsCacheControlOnTools { get; init; } = true;
    public bool SupportsTemperature { get; init; } = true;
    public bool AllowEmptySignature { get; init; }
    public bool SupportsStrictTools { get; init; }
    public bool SupportsMidConvoSystemMessages { get; init; }
    public bool SupportsMidConvoToolChanges { get; init; }
    public bool SupportsMidConvoEffort { get; init; }
    public bool ForceAdaptiveThinking { get; init; }
    public bool SupportsMessageThreads { get; init; }
    public IReadOnlyList<AnthropicFallbackModel>? AllowedFallbackModels { get; init; }
}
```

解析时还带**基于 provider 的推断**：`SendSessionAffinityHeaders` 缺省时看是不是 OpenRouter，`SupportsMessageThreads` 缺省时看是不是直连 Anthropic 端点。所以 compat 是一套推理规则：显式声明优先，缺省时按端点特征猜。

顺带一个有意思的发现：`AnthropicMessages.cs` 里有一组 `ClaudeCodeTools` 常量，注释写着 `Stealth mode: mimic Claude Code's tool naming exactly`——OAuth 登录走的是 Claude Code 那套凭据，工具名如果和它不一致，请求会被上游按"非官方客户端"处理。移植时照抄这个行为，需要对生态有足够的了解。

### 43 份目录，1740 条模型

`src/Pi.Ai/ModelData/` 下 43 个 provider 的 JSON，全部作为嵌入资源打进程序集。按类型分：**1620 条 chat、63 条 image、57 条 classifier**。每条带 `baseUrl`、`contextWindow`、`maxTokens`、四桶计价（input / output / cacheRead / cacheWrite）、分档价格（`tiers`，比如超 10 万 token 后单价变化）、`thinkingLevelMap`（每个思考档位在这个模型上是否支持）、以及上面那套 `compat`。

**模型目录不许手写。** 回归守卫是两个测试：`EveryEmbeddedCatalogParses`（43 份全部可解析）和 `LoadsFromEmbeddedResources`（抽样字段断言）。编造一个 id 会在解析或抽样里被抓住。这条规则写在仓库的"会咬人的地方"清单里。

### 提示缓存：一次缓存前缀失效的代价

模型目录之外，缓存策略是性能上最敏感的部分。Anthropic 侧要处理 `cache_control` 打在哪：system 消息、工具定义、最后一条 user 消息。保留期 `short / long / none` 可配，`long` 只在 `SupportsLongCacheRetention` 时才发。

`openai-responses` 侧更绕：1.6.0 刚做的改动是，思考档位如果走 `configuration_update` 作为会话内输入项发送，请求里的 `reasoning.effort` 就固定成 `medium`——**切档位不再让提示缓存失效**。这个改动看起来只是换个字段，实际上是"缓存命中率和功能灵活性"之间的一次权衡：原先每次切档位都意味着整个前缀重新计费。

还有个细节：OpenAI 扣掉 reasoning 项时会在 `input_transformations` 里报告，端口把它写进诊断，交互模式在打开开关时显示"OpenAI dropped N reasoning items"。这类通报不记进 `turn_boundary`，否则会话文件会随轮数平方增长。

---

## 十一、重试：两套策略，一堆正则

重试分两层，判据完全不同。

**请求级（HTTP 状态驱动）** —— 复刻 OpenAI/Anthropic SDK 的策略，但退避等待可被取消令牌打断：

```csharp
private static bool IsRetryable(ProviderHttpException error)
{
    if (error.Headers?.TryGetValue("x-should-retry", out var shouldRetry) == true)
        return shouldRetry == "true";      // 显式控制优先
    return error.Status is 408 or 409 or 429 || error.Status >= 500;
}
```

延迟取 `retry-after-ms` / `retry-after`（秒或 HTTP 日期）优先，指数退避兜底（0.5·2ⁿ 秒，封顶 8 秒，±25% 抖动）。服务器要求的延迟超过 `MaxRetryDelayMs`（默认 60 秒）**立即失败**——让你等 10 分钟的请求，不该偷偷等。

**回合级（错误文案驱动）** —— 这一层才是真正的"经验积累"。`Retry.cs` 里有两个大正则，一个判定"瞬时错误，可重试"，一个判定"配额耗尽，重试无意义"：

```csharp
private static readonly Regex NonRetryableProviderLimitErrorPattern = BuildPattern(
[
    "GoUsageLimitError", "FreeUsageLimitError",
    "Monthly usage limit reached", "available balance",
    "insufficient_quota", "out of budget", "quota exceeded", "billing",
    "subscription_sharing_usage_limit_exceeded",
    "subscription_sharing_workplace_individual_usage_limit_exceeded",
    "\"code\"\\s*:\\s*\"?1308(?![0-9])",   // 智谱套餐上限：只匹配 JSON code 字段
]);

private static readonly Regex RetryableProviderErrorPattern = BuildPattern(
[
    "overloaded", "server_busy", "rate.?limit", "too many requests",
    "(?<![a-z0-9])(?:429|500|502|503|504|520|524)(?![a-z0-9])",  // 状态码必须独立出现
    "connection.?refused", "socket hang up", "timed? out",
    "(?<![a-z0-9_])(?:ECONNRESET|ECONNABORTED|ECONNREFUSED|ETIMEDOUT|EPIPE)(?![a-z0-9_])",
    "stream ended before message_stop", "http2 request did not get a response",
    "websocket.?connection.?limit.?reached",   // Codex 的 60 分钟连接寿命上限
    "cut short after the reply had begun",
    // ... 还有几十条
]);
```

这两组正则里每一条都对应一个上游 issue。注意那个负向断言 `(?<![a-z0-9])...(?![a-z0-9])`——HTTP 状态码必须独立出现，否则请求 id 里的 `req_011CU503xyz` 或者字节数里的 `5242880` 会被误判成重试信号。这是从一次真实的误判里改出来的。

智谱那条 `"code"\s*:\s*"?1308(?![0-9])` 同理：只匹配 JSON 的 code 字段，避免请求 id 或字节数里的 1308 误命中。

**这就是"移植"和"抄代码"的分界线。** 这些正则你没法从 TS 源码里"翻译"出来，只能一条条跟着上游的 issue 走。

---

## 十二、跨模型重放：transcript 变换的四件事

会话里换模型是常事：从便宜模型起步，失败或工具报错后换大模型（`PrepareNextTurn` 就是这个挂点）。但换模型意味着要重放历史，而历史里的东西未必被新模型接受。`TransformMessages` 做四件事：

1. **不支持图片的模型**，把图片降级成占位文本（`(image omitted: model does not support images)`）；
2. **思维块与签名规范化**：不同 provider 的 thinking 签名互不兼容，跨模型重放必须处理；
3. **工具调用 ID 归一化**：有些 provider 对 id 格式有硬性要求；
4. **为孤儿工具调用插入合成结果**：模型发了工具调用但没等到结果（比如进程崩了），补一条假结果，否则多数 API 会直接拒绝请求。

还有个细节：Anthropic 和 Bedrock 上的 Claude 拒绝"错误结果里带图片"。所以错误工具结果里的图片要拆出来，放到该回合所有工具结果之后、同一个 user 消息里：

```csharp
public static SplitErrorToolResult? SplitErrorToolResultImages(ToolResultMessage msg)
{
    if (!msg.IsError) return null;
    var images = msg.Content.OfType<ImageContent>().ToList();
    if (images.Count == 0) return null;
    return new SplitErrorToolResult(
        ReplaceImagesWithPlaceholder(msg.Content, "(image attached after the tool results)"),
        $"Images from the error result of tool call {msg.ToolCallId} ({msg.ToolName}):",
        images);
}
```

这种规则写进代码不增加任何"功能"，只是让一段真实的历史能在另一个模型上跑通。

---

## 十三、Pi.Tui：终端里的差分渲染

`Pi.Tui` 是 61 个文件、2.9 万行。它的定位远超"把 Console.WriteLine 包装一下"，这是一套完整的 TUI 框架：

- **差分渲染 + 同步输出**（`\x1b[?2026h` / `l` 包裹整帧，避免撕裂）
- **字素级宽度测量与换行**（CJK / emoji / 组合字符）
- **ANSI/OSC/APC 解析与 SGR 跟踪**
- **Kitty 键盘协议**（能区分 Press / Repeat / Release）
- **浮层栈 + 焦点管理 + 鼠标事件派发**
- **Kitty / iTerm2 内联图像**
- **OKLCH / OKHSL 配色**
- **stdin 转义序列缓冲**
- **Emacs 风格 kill/yank、撤销、括号粘贴**
- **LaTeX 数学渲染、Markdown 渲染**
- **备用屏渲染器**（全屏模式的搜索 / 选择复制 / 滚动条）

### 差分渲染：算出最小改动区间

主屏渲染器的核心逻辑是：把新旧两帧逐行比较，找出 `firstChanged` 和 `lastChanged`，然后只重绘这一段。

```csharp
var firstChanged = -1;
var lastChanged = -1;
var maxLines = Math.Max(newLines.Length, _previousLines.Length);
for (var i = 0; i < maxLines; i++)
{
    var oldLine = i < _previousLines.Length ? _previousLines[i] : "";
    var newLine = i < newLines.Length ? newLines[i] : "";
    if (oldLine != newLine)
    {
        if (firstChanged == -1) firstChanged = i;
        lastChanged = i;
    }
}
```

之后是一大堆光标移动、滚屏、清行的转义序列拼接。这个文件的难度不在算法，在于**终端是个有状态的、行为不一致的黑盒**：宽度变了要全屏重绘；高度变了在 Termux 上要特殊处理；变动区间跑出视口要滚屏；超宽行直接 `Stop()` 并抛异常，因为那是自定义组件没截断的 bug：

```csharp
if (!isImage && UnicodeWidth.VisibleWidth(line) > width)
{
    Stop();
    throw new InvalidOperationException(
        $"Rendered line {i} exceeds terminal width ({UnicodeWidth.VisibleWidth(line)} > {width}).\n\n" +
        "This is likely caused by a custom TUI component not truncating its output.\n" +
        "Use VisibleWidth() to measure and TruncateToWidth() to truncate lines.");
}
```

**宁可崩掉，也不让终端花屏。** 这是个很对的选择：花屏之后用户看到的是一堆乱码，根本无从下手；而这条异常信息直接告诉了组件作者该用哪两个函数。

### 字素宽度：一个必须加锁的缓存

终端里算宽度比想象中难。`UnicodeWidth` 用 .NET 的 `StringInfo` 实现 UAX #29 扩展字素簇分割，再加一张东亚宽度表。

TS 侧依赖 `get-east-asian-width` npm 包和 `\p{RGI_Emoji}` / `\p{Default_Ignorable_Code_Point}` 正则。.NET 没有内建等价物，所以端口用了显式的宽字符区间表 + emoji 呈现启发式。文档里明确写了偏差：冷门码点可能退回宽度 1，而 TS 会报 2。

然后是这个缓存：

```csharp
private static readonly object WidthCacheLock = new();

/// <remarks>
/// The cache is a port-side optimisation (TS visibleWidth recomputes every time) and it is
/// process-wide, but rendering happens from several threads: xUnit v3 runs test classes in
/// parallel, and the TUI can render while a background task measures a line. An unsynchronised
/// eviction (Count >= 512 → dequeue + remove) corrupts the dictionary's internal state,
/// which surfaces as a bogus IndexOutOfRangeException from the indexer rather than a wrong width.
/// Measured once on 2026-10-16 in a full Pi.Tui.Tests run: 39 AltScreenCorpus
/// scenarios failed at once, then passed on the immediate re-run.
/// </remarks>
```

39 个测试同时失败，重跑全绿——典型的并发损坏特征。注意这个锁是**端口侧自己加的优化**，TS 原版每次重算，根本没有这个问题。加优化就得承担优化的代价。

### view-only 帧：滚动时别重渲染

1.6.0 里的一个优化。全屏模式下滚动只改视口位置，组件输出没变，所以引入跨帧渲染缓存：

```csharp
public sealed class LayoutRenderCache
{
    internal Dictionary<IComponent, Dictionary<int, string[]>> Entries { get; } =
        new(ReferenceEqualityComparer.Instance);
    public void Clear() => Entries.Clear();
}
```

`RequestRender()`（内容变了）会清缓存，`RequestViewRender()`（只改视口）不清。实测 20k 行内容帧 **1.45 ms → 0.41 ms**。还有一条细节：渲染过程中被失效的帧用空缓存重跑，避免复用旧输出——这类"缓存失效时机"的问题，不实测根本想不到。

### Kitty 图像与 overlay 的遮挡关系

终端把图像画在文字**之上**。所以叠加 overlay 时必须先把被遮住区域的图像 placement 移除，否则 overlay 盖不住图：

```csharp
// 由下往上叠加时，逐个 overlay 移除被它遮住的图像 placement：终端总把图像画在
// 文字之上，不先移除就会盖住 overlay（#11584）。叠加的 overlay 也顺带遮住下层
// overlay 里的图像，而 overlay 自己的图像保留。
Tui.HideImagesUnderOverlay(result, new OverlayBounds { ... }, viewportStart);
```

而且因为 Kitty 图像向下延伸，视口上方的图像行也可能伸进当前区域，所以扫描范围要往上多看 `MaxKittyImageRows` 行。

---

## 十四、CBOR：和 JS 数字范围握手

`Pi.Protocol` 是 RPC 的线上协议，CBOR 的**定长严格子集**，与 TS 实现线级兼容——.NET 客户端可以驱动 TS 服务端，反之亦然。

线级兼容最麻烦的一点是数字。JS 的 number 是 double，安全整数范围是 2⁵³-1。所以编码器：

```csharp
case byte or sbyte or short or ushort or int or uint or long:
{
    var integer = Convert.ToInt64(value);
    if (Math.Abs(integer) > MaxSafeInteger)
        throw new CborError("CBOR integers must be safe JavaScript integers");
    if (integer >= 0) WriteArgument(writer, 0, (ulong)integer);
    else WriteArgument(writer, 1, (ulong)(-1 - integer));   // 负数用 -1 - n 编码
    return;
}
```

超出安全范围直接报错，而不是悄悄写成 float64 丢精度——因为对端会把它读成一个不精确的数，而这种错在业务层几乎无法发现。

还有一条规则是"**null 值的 map entry 在写 count 之前就过滤掉**"（对应 TS 的 `undefined`）：

```csharp
List<System.Collections.DictionaryEntry> entries = new(map.Count);
foreach (System.Collections.DictionaryEntry entry in map)
{
    if (entry.Key is not string key) throw new CborError("CBOR map keys must be strings");
    if (entry.Value is null) continue;      // TS undefined：先过滤，再计数
    entries.Add(entry);
}
if (entries.Count > options.MaxContainerLength) throw new CborError(...);
WriteArgument(writer, 5, (ulong)entries.Count);
```

顺序错了，帧长度就和长度字段对不上，对端解析直接失败。另外还有深度上限、字节长度上限、环检测（用 `HashSet<object>` 记祖先链）。

---

## 十五、MCP：三种传输 + 一个 O(n²) 的修复

`Pi.Mcp` 4300 行，不依赖 `Pi.Ai` / `Pi.Agent`，可以单独拿来连服务端。

三种传输：`stdio`（子进程）、`streamable-http`（带 SSE）、`in-memory`（测试用）。再加一个 1.5.1 新增的 `PipeTransport`——让 MCP 帧可以跑在"由别处启动的程序"之上，比如 SSH 远程进程。

OAuth 层是完整的：元数据发现、PKCE 授权码、动态客户端注册、凭据失效重试。

### 那个 O(n²)

上游 #11761 报告了一个性能问题：stdio 传输读到超大消息时，每个 chunk 到达都触发一次"合并 + 扫描"，分多次到达的大消息会反复复制。修法是**按 chunk 累积，到换行才合并一次**：

```csharp
public void ReadStdout(byte[] data)
{
    var start = 0;
    while (true)
    {
        var newline = Array.IndexOf(data, (byte)'\n', start);
        if (newline < 0)
        {
            if (start < data.Length)
            {
                // 复制，调用方可能复用该 chunk 的内存
                var tail = new byte[data.Length - start];
                Array.Copy(data, start, tail, 0, tail.Length);
                _stdoutChunks.Add(tail);
                _stdoutPendingBytes += tail.Length;
            }
            if (_stdoutPendingBytes > _maxMessageBytes) { /* 超限清空 */ }
            return;
        }
        // ... 找到换行：把 chunks + 本段拼成一条完整消息
    }
}
```

同一个 PR 里还有两个安全上限：Streamable HTTP 的应答体受 `maxMessageBytes` 约束（超限取消并拒绝），错误体只读前 8 KiB、其余取消——不整体缓冲。这既是性能也是 DoS 防护。

---

## 十六、Pi.Durable：会话要活过进程重启

`Pi.Durable` 3.7 万行，做的是"耐久会话 + 任务图 + 崩溃恢复"。存储后端三种：内存、SQLite、JSONL 文件。

### 打开与恢复：分工很明确

```csharp
var harness = await Harness.OpenAsync(storage, options, context);
harness.Resume();   // 崩溃恢复后必须；只读 Harness 不要调
```

`OpenAsync` **只做一件事**：把上次进程留下的 `running` 任务核回 `pending`，`restarts` 递增。接手调度是宿主的责任——不调 `Resume()` 的话，崩溃前被打断的调用会永远停在 `pending`。

这个分工和 TS 的 `openTasks` 一致，但也是最容易忘的一步。文档里专门写了一条"会咬人的地方"。

### 工具里再调工具：嵌套调用

`IToolExecutionApi.ExecuteToolAsync` 把"一个工具调另一个工具"变成**独立的 durable 任务**：

```csharp
public async Task<ToolExecutionResult> ExecuteAsync(object args, IToolExecutionApi api, Context context)
{
    var inner = await api.ExecuteToolAsync(
        "grep", new JsonObject { ["q"] = "TODO" }, context,
        new ExecuteToolOptions { Key = "c1" });
    return inner;
}
```

规则有几条，设计得相当细：

- 结果写在**调用方**的 `tool.nested-call` 文档里，不进 transcript——嵌套调用不会给模型多出一条结果；
- 同一个 `Key` 在一次运行里只真正执行一次，重复发起复用已存结果并发 `pi.durable.replay`；
- 不给 `Key` 时按调用内递增序号取键（`1`、`2`…），所以崩溃重跑会命中同样的键；
- 要让被打断的工具重跑，得在注册上声明 `Replay => "safe"`；不声明则恢复时按"不安全重放"结算为中断错误。

最后一条是幂等性判断：**读文件可以重放，写文件不一定。** 库不知道你的工具干了什么，所以让你自己声明。

### 补齐三次"丢失的唤醒"

`TaskScheduler` 的唤醒通知在三个状态切换点缺失，负载下会永久停在 `Active=true` 的那一版，宿主永远等不到睡眠定时器：

- `End(invocation)`：run 调用提交 `Sleeping` 后返回，调用结束本身会改变"现在能否跑"，补一次 `Kick()`；
- 唤醒计算之后状态又变了（`_wakeScheduled` 吞掉期间的 Kick）：计算完再比一次，变了就重排；
- `ReconcileAsync` 结尾：`_reconcileScheduled` 被清掉后同样改变答案，补一次 `ScheduleWake()`。

这类 bug 的特征是"低负载不复现、高负载偶发"。测试侧的断言也跟着改了：唤醒断言从"必须是最后一帧"改成"任一次 2000 到点且非 Active"，因为 reconcile 期间会短暂再报 `Active=true`。

---

## 十七、Pi.Codemode：让模型写脚本，而不是一轮轮调工具

这是我觉得最有意思的一个包。

常规 agent 循环是"模型调一次工具 → 结果回灌 → 模型再调一次"。每轮都要吃一次上下文，循环和条件分支全靠模型在脑子里展开。

codemode 换了个玩法：**让模型写一小段 JavaScript 脚本**，脚本在沙箱里跑，`tools.*` 是类型化声明，模型可以组合、循环、分支、聚合。脚本在进程内执行，唯一的能力就是调用注入的工具。

引擎默认是 [Jint](https://github.com/sebastienros/jint)（纯 C# 的 JS 解释器），通过 `ICodemodeJsEngine` 可替换成 Wasm 引擎。**每次执行新建一个 `Engine`**，失控或已结束的执行不会污染下一次。

消息流和 TS 的 worker 一致：`bridge()` 把工具调用/输出/完成消息排队，由独立泵按序送达 host；host 的 `result` 经 `Post` 送回 `settle`，随后排空 promise 任务。脚本在后台任务里启动，使 `Run` 能在 host 绑定 VM 句柄之前立即返回。

脚本首行如果是 `// @options: {...}` 会被解析成运行参数，**必须位于首行**，否则抛 `CodemodeSourceError`。这是故意为之：

> 藏在别处的 timeout 会被无声忽略。

工具声明会渲染成 TypeScript 供脚本自动补全，JSON Schema 的约束以 `@minimum` / `@pattern` / `@default` 这类标签写进注释。

MCP 工具的缺省 `exposure` 就是 `codemode`——理由就在这里：外部 MCP 服务可能有几十个工具，一轮轮调太贵。

---

## 十八、Pi.Chord：一个比 DI 容器更强的依赖图

`Pi.Chord` 8400 行，是 `Pi.Protocol`、`Pi.Server`/`Client`、`Pi.Durable`、`Pi.Env` 的地基。日常用 agent 不必直接碰，但它解决的问题值得说。

它提供三样东西：**服务注册**、**复制状态**、**facets 依赖图与拓扑激活**。

facet 的启动是原子的：装配 → 依赖校验 → 拓扑排序（带环检测）→ 按序激活；**失败则反向清理**。已启动的 facet 按逆序拆掉，不留半截状态。热重载时还要做"形状保持校验"——新图必须和旧图兼容。

复制状态靠一个 delta 引擎。`DeltaDiff` 对比两个 JSON 值生成最小 op 批：

```csharp
private static void DiffValue(object? from, object? to, Path path, List<DeltaOp> ops)
{
    if (JsonEquals(from, to)) return;                          // 相等：无操作

    if (from is Dictionary<string, object?> fm && to is Dictionary<string, object?> tm)
    { DiffMaps(fm, tm, path, ops); return; }                   // 对象 → 键级差分

    if (from is List<object?> fl && to is List<object?> tl)
    { DiffLists(fl, tl, path, ops); return; }                  // 列表 → 最小 splice

    if (from is string fromText && to is string toText && !path.IsEmpty
        && toText.StartsWith(fromText, StringComparison.Ordinal))
    { ops.Add(new DeltaOp.Append(path, toText[fromText.Length..])); return; }   // 字符串 → 优先追加

    AddSetOrReplace(path, to, ops);                            // 其余 → set / replace
}
```

三条策略对应三种常见变更：对象改字段走键级差分；列表增删走 `Splice`（先求公共前缀，再求公共后缀，中间段一次 splice 收敛）；字符串变长走 `Append`——流式输出最常见的形态。

这个包的存在说明了一件事：**当你的应用要跨进程、跨宿主编排时，`IServiceCollection` 那种"启动时一次性解析"的模型不够用。** 你需要能描述"谁依赖谁、谁供给谁、能热插拔、状态要复制到别处"的依赖图。

## 十九、四目标框架：把 `#if` 收进一个文件

`TargetFrameworks` 是 `net8.0;net9.0;net10.0;net11.0`。net9/10/11 零改动就能多目标（这三个 TFM 具备彼此用到的全部 API）。net8.0 麻烦一点——移植代码用到了约 66 处 .NET 9 才有的 BCL API。

最初的评估是"要改 66 处，成本不划算"。最后的方案是**集中式兼容层**，不把 `#if` 散进业务源码：

1. `Directory.Build.props` 的 net8.0 条件组里引用 `System.Text.Json` **9.0.10**。关键在于这个包的 net8.0 资产真的在运行时被加载，所以 `JsonStringEnumMemberName`、`JsonSerializerOptions.NewLine/IndentCharacter/IndentSize` 都能用，**缩进 JSON 与枚举线名和 net9+ 逐字节一致**。
2. `build/Net8Polyfills.cs` 编进每个 net8.0 工程，补 `System.Threading.Lock`（`EnterScope`/`Scope`）和 `System.Buffers.Text.Base64Url`。
3. `build/Net8OrderedDictionary.cs` 是 public 的 `OrderedDictionary<K,V>`，**只编进 `Pi.CodingAgent`**——因为它出现在公开属性 `BuildSystemPromptOptions.Sections` 上，必须 public；只放进一个程序集可避免友元程序集间的类型二义性。
4. 剩下 3 处 .NET 9 API 在调用点就地等价替换：
   - `Convert.ToHexStringLower(x)` → `Convert.ToHexString(x).ToLowerInvariant()`（20 处）
   - `messages.Index()` → `Select((msg, index) => (index, msg))`
   - `Task.WhenEach` → `#if NET8_0` 切到 `WhenAny` 循环（就是第五节那段代码）

第 4 条里那处 `#if` 是唯一留在业务代码里的分支，而且是"用等价实现替换一个缺失 API"，不是"按框架裁剪行为"——四个 TFM 的行为因此保持一致。

### 一个无害的警告

因为仓库给所有 Pi 工程互相开了 `InternalsVisibleTo`，`Net8Polyfills.cs` 里的 internal 类型对兄弟程序集可见，编译器在每处使用点报 `CS0436`（"与导入类型冲突"）。这是无害的：编译器取源定义副本，而那正是我们想要的"每程序集私有类型"。所以只在 net8.0 抑制这个警告，另外三个 TFM 保持 `TreatWarningsAsErrors` 不放松。

### 那个必须 `[JsonIgnore]` 的属性

还有一条历史运行时差异，四个 TFM 都成立：

> 事件记录上的 `Type` 属性必须逐个标 `[JsonIgnore]`，否则一行 JSON 出现两个 `type` 键，net9.0 的 `JsonObject` 会直接抛错。

这种坑的特点是：在 TS 里根本不存在（JS 对象天然没有重复键问题），在 C# 里是运行时才炸。

### 构建纪律

```xml
<TreatWarningsAsErrors>true</TreatWarningsAsErrors>
<AnalysisLevel>latest</AnalysisLevel>
```

**警告就是失败。** 仓库的"工作协议"里明确写了不允许的做法：为了让构建过而降低分析级别或压制警告。

结果：`dotnet build Pi.slnx -c Release` 四个 TFM 共 36 个工程，**0 警告 0 错误**。

---

## 二十、Native AOT：一次"无损"改造，和一个被启动速度挤出来的竞态

`pi` 可以发布成单个、无需 .NET 运行时、无 JIT 的原生可执行文件。这是附加能力：库与公开接口不变，JIT 行为逐字节一致。

```bash
bash scripts/publish-aot.sh                       # -> artifacts/aot/win-x64/pi.exe
bash scripts/verify-aot.sh artifacts/aot/win-x64  # 52 项逐条对比 AOT 与 JIT
```

产物 68 MB 左右的单个 PE32+ x64 映像，输出目录没有托管 `Pi.*.dll`、没有 `runtimeconfig.json`、不依赖 `coreclr.dll`。

### 为什么需要改造

端口里有约 250 处 `JsonSerializer.Serialize(value, options)` / `Deserialize<T>(...)` 反射式重载。Native AOT 下，`DefaultJsonTypeInfoResolver` 会在运行时用反射拼出 `JsonPropertyInfo<bool?>`、`SmallObjectWithParameterizedConstructorConverter<DoctorReport, int, string, …>` 这类泛型实例，而 AOT 编译器从未见过它们，无法生成本机代码——运行即抛 `NotSupportedException: ... is missing native code or metadata`。

实测的四步演进：

| 方案 | 结果 |
|---|---|
| 仅 `PublishAot=true` | 启动即崩 |
| + `JsonSerializerIsReflectionEnabledByDefault=true` + 完整元数据 | 仍崩 |
| + 把每个 Pi 程序集整体 root | 仍崩 |
| **+ source-generated `JsonSerializerContext`** | **全部通过** |

落地方式：每个含 `JsonSerializerOptions` 的包新增 `Aot/AotJson.cs`，用 `[JsonSerializable(typeof(T))]` 列出本包会触达的具体根类型；`AotJson.Configure(options)` **仅当 `!RuntimeFeature.IsDynamicCodeSupported`**（即 AOT 二进制）时把 source-gen 上下文装到 options 上，反射解析器留在链尾兜底。JIT 构建里这个函数直接原样返回 options——所以 JIT 输出不变。

类型清单由 `scripts/gen-aot-contexts.py` 从源码自动提取判别联合的变体，避免手工漏项。漏登记一个根类型，AOT 侧运行时抛 `missing native code`。

### 两个只在 AOT 下暴露的坑

**判别联合的 `type` 字段。** `AgentSessionEvent` 是 `[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]` 的 23 变体联合。若按**派生类型**序列化，source-gen 生成的变体 `JsonTypeInfo` 不含判别串，事件会退化成 `{"level":"low"}`——丢了 `"type":"thinking_level_changed"`。而 JIT 的反射解析器恰好会向上继承基类的多态设置，于是两边输出不一致。修法是统一用基类 `typeof(AgentSessionEvent)` 作为声明类型。

**匿名类型。** net8.0 AOT 下，STJ 9 的反射解析器处理编译器生成的匿名类型时会调用 `MemberInfo.GetMetadataToken()`，抛 `There is no metadata token available for the given member`（net10 的 STJ 10 不走这条路径，所以匿名负载在 net10 能过）。RPC 的 6 个响应负载因此全部改成具名 record 并登记 source-gen。

### 启动变快，把竞态挤出来了

这一段是我整个项目里最意外的发现。

AOT 二进制没有 JIT 预热，启动明显更快，于是把原本在 JIT 下几乎不会重叠的操作挤到了一起：`ModelRuntime` 后台刷新目录时 `RebuildProviders()` 会 `ClearProviders` + 逐个 `SetProvider`，同一时刻 CLI 的 `--list-models` 正在遍历 provider 表。`Dictionary<,>` 不是线程安全的。

实测：

```
pi.exe --list-models gpt    修复前：JIT 0/10 崩溃，AOT 2/10 崩溃
                            修复后：连跑 20 次 0 失败
```

注意 `--list-models`（不带搜索词）**恰好不触发**——所以这个 bug 在日常使用里几乎看不见。

之前用"遍历前先 `ToList()` 快照"缓解过几处，但快照本身仍是在**活动字典**上枚举，写入落在枚举窗口里照样抛。最终在 `Models` 里引入一个 `_stateGate`，把 provider 表与刷新代次/控制器/发布链字典的**所有**读写收口到同一把锁：写入串行化，枚举在锁内取快照、在锁外调用 provider 代码，锁内不 `await`、不调用外部实现。

**一个性能优化暴露了一个正确性 bug。** 这句话值得所有做性能优化的人贴在墙上：竞态不会因为代码跑得快而消失，它只是需要跑得够快才会被看见。

### 为什么 IL2xxx/IL3xxx 警告被抑制

因为这些诊断描述的"裁剪 / 运行时代码生成可能破坏功能"在本方案下是**已被验证的假阳性**：POCO 走 source-gen；反射解析器在完整元数据 + 整体 root 下对基元 / `JsonNode` / 未登记类型仍可用。抑制范围仅限 `PublishAot=true` 的条件组，默认构建完全不受影响。每一类都被 `verify-aot.py` 的真实二进制端到端对拍覆盖，而不是靠静态断言。

### 平台固有限制

Native AOT 没有 JIT，无法在运行时加载外部 .NET 插件 DLL（`AssemblyLoadContext.LoadFromAssemblyPath`）。这是 .NET 平台的固有约束，不是本次改造引入的退化。内置扩展与 JS（Jint）扩展不受影响；默认 JIT 构建仍完整支持外部插件。

---

## 二十一、验证体系：怎么证明"两边一样"

一个 28.5 万行的移植项目，"我觉得它对"是不算数的。仓库里的验证手段分几层。

### 门禁测试

```bash
bash scripts/gate-tests.sh Release
```

跑 11 个不依赖宿主环境的测试工程。**7,519 条通过、8 条按设计跳过**。`Pi.Tui.Tests`（要交互终端）和 `Pi.Env.Tests`（要本地 sshd）不在门禁内——GitHub runner 上同一份代码实测 ubuntu 失败 959 项、windows 369 项，绝大多数来自这两个。

每个工程首次失败后**重跑一次**，吸收已知的负载敏感 flake；重跑仍失败才算真失败。

已知 flake 名单是明确登记的，包括 `ModelSelectorTests.InitialSearchThatMatchesNothingShowsTheNoResultsPath`、`ThemeRuntimeTests.StartWatcher_IgnoresChangesToOtherFiles`、`AnthropicStrictToolFallbackTests`（本地 `HttpListener` 满载下偶发收不到请求体）、`HarnessSleepTests`（10s 计时）。**登记过的 flake 不当回归追**，但前提是单跑必绿。

有一条测试配置是"删了会咬人"的：

> `tests/Directory.Build.props` 里的 `TestingPlatformDotnetTestSupport=true` 不能删——删了 `dotnet test` 会走 VSTest 路径、找不到适配器、**一行不跑却退出 0**。

一个"永远绿"的测试套件比没有测试更危险。

还有一条：`dotnet test` **不要加 `-m:1`**。串行会让测试项目互相干扰（实测 `Pi.Ai.Tests` 多出 2 个失败、`Pi.CodingAgent.Tests` 18 分钟不结束）。`dotnet build -m:1` 没问题。

### AOT 对拍

52 项（29 CLI + 23 RPC），逐条比对退出码 / stdout / stderr。随机 session id、条目 id、时间戳与 JIT/AOT 堆栈格式差异做规范化。带搜索词的 `--list-models gpt --offline` 是 provider 表竞态的回归用例；`cycle_model` / `get_available_thinking_levels` / 事件行是 source-gen 类型清单的回归用例。

### 行为语料

`tools/gen-coding-agent-minimatch-corpus.mjs`、`tools/gen-coding-agent-model-resolver-corpus.mjs` 生成行为语料。改了 minimatch 或 model-resolver 语义，要重算语料，否则测试在比对过期期望。

### 示例不许烂

`samples/` 下五个工程**在 solution 里**，这是故意的：改公共 API 时它们一起编译失败，逼迫文档里的示例不烂掉。

### 迁移台账

`docs/migration-execution-status.md` 是唯一权威入口。里面有一条判定口径我觉得很值得学：

> published 功能变更一律真实移植，只有端口无对应宿主/消费方的形态项记 ➖，且逐条附代码级实证。

以及一条历史教训：1.5.0 阶段曾把一批 published 变更登记为"有记录的不做项"，复核时认定"那等于没完成该 release 的迁移"，于是 1.5.2 严格区分两类，逐项补做。

对齐上游 v1.6.0 时，`v1.5.2..v1.6.0` 共 368 个提交，其中触及端口 12 个已迁移 package 的 125 个，逐条评估、逐条处置。要反驳"这功能没做"，先查 delta 文档。

---

## 二十二、怎么用：三条路，按"你知道多少"选

### 路线一：只想调 LLM → `Pi.Ai`

```bash
dotnet add package Pi.Ai
```

三种入口按"你知道多少"排列：

| 你知道 | 用什么 |
|---|---|
| 只有模型 id 和一把 key | `AnthropicMessages.StreamSimple(model, context, options, ct)` 之类，用瘦 `Model` |
| 内建目录里有这个模型 | `new Models()` + `SetProvider(...)` + `All.GetBuiltinModel(...)`，用 `ModelSpec` |
| 只知道 api 协议名 | `ApiRegistry.GetApiProvider(api)`，按 `model.Api` 分派 |

```csharp
var model = new Model("claude-sonnet-4-5", "claude-sonnet-4-5", "anthropic-messages", "anthropic");
var options = new SimpleStreamOptions(ApiKey: key, MaxTokens: 1024);

var stream = await AnthropicMessages.StreamSimple(
    model,
    new TranscriptContext([Messages.UserText("用一句话解释流式调用。")]),
    options,
    CancellationToken.None);

await foreach (var evt in stream)
{
    switch (evt)
    {
        case AssistantMessageEvent.TextDelta delta: Console.Write(delta.Delta); break;
        case AssistantMessageEvent.Done done: final = done.Message; break;
        case AssistantMessageEvent.Error error: Console.Error.WriteLine(error.ErrorMessage); break;
    }
}
```

不想流式就 `await stream.WaitForDoneAsync()`。

**两个模型类型别混用**：`Pi.Ai.Types.Model` 是瘦记录（`Id`/`Name`/`Api`/`Provider`），出现在 `StreamFn` 边界上；`Pi.Ai.Models.ModelSpec` 是目录条目（含 `BaseUrl`、`ContextWindow`、计价）。跨层时经 `CompatShims.ToModel()` 转换。

**旧版入口不要重复给 `/v1`**：`AnthropicMessages.StreamSimple` 内部会拼 `/v1/messages`，传进来的 `BaseUrl` 会被归一化。`OpenAiCompletions` 同理。

### 路线二：自己写 agent 循环 → `Pi.Agent`

```bash
dotnet add package Pi.Agent
```

先跑 `dotnet run --project samples/Pi.Samples.FauxAgent`（不需要密钥），然后从它改起。

**`StreamFn` 是必填项**，没有默认值。不想每次传就 `DefaultStreamFn.Set(fn)` 装一个全局默认；忘了会抛 `No default stream function configured`。

六个钩子覆盖循环的关键切面：

| 钩子 | 用途 |
|---|---|
| `BeforeToolCall` | 拦下某次工具调用（`Block=true` 返回拒绝原因）、改参数、强制终止 |
| `AfterToolCall` | 覆写工具结果（脱敏、加壳、改文本） |
| `ConvertToLlm` | transcript → 模型消息 |
| `TransformContext` | 转换前的上下文变换（裁剪、注入环境信息） |
| `FinishTurn` | 回合结束后决定继续还是收尾 |
| `PrepareRequest` / `PrepareNextTurn` | 每次请求前 / 下一回合前替换状态（换模型、换思考档位、改工具集） |

`PrepareNextTurn` 是"渐进式升级"的挂点：第一轮用小模型、失败或工具报错后换大模型，不需要在外面重开会话。

`agent.Messages` 是活列表——它就是模型看到的 transcript，可以随时读、可以整体赋值。system prompt 不是单独字段，它被折成首条 `SystemMessage`，`agent.SystemPrompt` 从 transcript 里反查当前值。

### 路线三：开箱即用的 coding agent → `Pi.CodingAgent`

```bash
dotnet add package Pi.CodingAgent
```

```csharp
var result = await Sdk.CreateAgentSessionAsync(new CreateAgentSessionOptions
{
    Cwd = Directory.GetCurrentDirectory(),
    Tools = ["read", "grep", "find", "ls"],   // 只读工具集
});

using var subscription = session.Subscribe(evt =>
{
    switch (evt)
    {
        case AgentSessionEvent.MessageUpdateEvent { AssistantMessageEvent: AssistantMessageEvent.TextDelta d }:
            Console.Write(d.Delta);
            break;
        case AgentSessionEvent.ToolExecutionStartEvent t:
            Console.Error.WriteLine($"\n[tool] {t.ToolName}");
            break;
    }
});

await session.PromptAsync("审一遍 src/Pi.Agent，按风险排前三。");
var stats = session.GetSessionStats();
Console.Error.WriteLine($"{stats.TotalMessages} 条消息 · {stats.ToolCalls} 次工具调用 · ${stats.Cost:0.0000}");
```

`Tools` 的语义有一处容易混：`["read", "bash"]` 是**替换**默认集；`["+bash"]` / `["-write"]` 是在默认集上**增删**。两者不能混写，混写会抛 `Invalid tools option: …`。

监听器是**同步**委托，别在里面 `await`。

### CLI 怎么用

```bash
pi                                    # 交互会话
pi -p "列出 src/ 下所有 net10.0 的工程"    # 干完活把结果打到 stdout
git diff | pi "看这个 diff 有没有正确性问题。别客气。"   # 管道自动进非交互模式
pi --mode json "找出最慢的三个测试工程" | jq -c '...'  # 一行一条 JSON
pi -t read,grep,find,ls -p "..."      # 替换工具集，四个都改不了文件
pi -xt write,edit -p "..."            # 在默认集上摘掉两个
pi -c                                 # 继续这个目录最近一次会话
pi @src/Pi.Cli/Pi.Cli.csproj "..."    # @路径 把文件内容展开进首条消息
pi doctor --json                      # 离线诊断，不联网不加载扩展不写配置
```

只要 stdin 或 stdout 任一端不是终端，就会走 print 模式——所以 `pi` 在 CI 里天然可用。

三条不用写代码的规矩通道：

| 想要 | 写在哪 |
|---|---|
| 某个仓库的长期约定 | 根目录 `AGENTS.md`（也认 `CLAUDE.md`、`AGENTS.override.md`） |
| 让别的进程提供工具 | `mcp.json`，或 `pi mcp add` |
| 可复用的多步流程 | `skills/<name>/SKILL.md` |

扩展有两条通道：编译成 .NET 程序集，或者**直接放上游的 TypeScript/JS 扩展**——从 1.4.5 起由进程内 JavaScript 宿主（Jint + Babel）直接跑，不必先编译。回归口径是 79 个真实入口里 71 个端到端通过。

---

## 二十三、应用场景：什么时候该用它

### 场景一：企业内部 Agent 平台

你要做一个平台，让业务部门各自接自己的模型（可能走内网网关、可能走 Azure OpenAI、可能自建 vLLM），还要统一接 MCP 工具、统一做权限和审计。

用 `Pi.Ai` 屏蔽 provider 差异（43 家目录 + 10 个原生协议），用 `Pi.Agent` 的钩子做权限（`BeforeToolCall` 拦）和审计（`AfterToolCall` 改结果），用 `Pi.Telemetry` 接自己的 OpenTelemetry。

关键点是 `StreamFn` 边界：**你的密钥、你的重试、你的代理、你的审计，全都可以封在自己的 `StreamFn` 里**，完全不碰 `~/.pi`。这是它为企业场景留的口子。

### 场景二：给团队发一个"只能干某件事"的定制版

比如一个"只能读代码、不能改文件"的代码审查助手：

```csharp
var result = await Sdk.CreateAgentSessionAsync(new CreateAgentSessionOptions
{
    Cwd = repoRoot,
    Tools = ["read", "grep", "find", "ls"],   // 只读
    AgentDir = customAgentDir,                 // 自己的配置目录，不污染开发者本机
});
```

把它打成一个小 exe 发给团队，`Cwd` 和 `Tools` 写死。安全提示要说明白：只读工具集缩小了**模型能造成的破坏**，但没有建立真正的安全边界——进程仍然以启动它的用户权限运行。真正的隔离靠容器、VM 或专用系统账户。

### 场景三：IDE 插件 / Web 前端驱动 agent

把 coding agent 放进独立进程或容器，通过 `Pi.Server` / `Pi.Client` / `Pi.Protocol` 驱动。CBOR 线上协议和 TS 实现线级兼容，所以**你现有的 TS 服务端不用改**，.NET 客户端直接能连。Unix domain socket + 本地服务发现现成。

### 场景四：长时任务要活过进程重启

用 `Pi.Durable`。SQLite 或 JSONL 存储后端，任务图 + 崩溃恢复，工具里可以再调工具（嵌套调用按 `Key` 幂等）。记得 `OpenAsync` 之后调 `Resume()`。

### 场景五：让模型写脚本编排工具

用 `Pi.Codemode`。当你要接的 MCP 服务有几十个工具、且任务需要循环/聚合时，让模型写一段脚本比让它一轮轮调工具便宜得多。

### 场景六：工具要跑在远程机器

用 `Pi.Env`。连 `pi-env` 守护进程，走它自己的分帧协议，`RemoteWatcher` 做远端文件变更观察。适合"编译/测试在远端，agent 在本地"的场景。

---

## 二十四、几点我的看法

写到这里，说几个不那么"技术"但我觉得更重要的判断。

### 一、"移植"这个词被严重低估了

大部分人听到"把 TS 项目移植到 C#"的第一反应是翻译代码。实际做过就知道，真正的工作量在：

- **语义差异的识别**：判别联合、Proxy、事件循环、`undefined` vs `null`、number 的精度范围、JSON 的重复键。每个都要判断"这里 TS 依赖了什么运行时行为，C# 里怎么等价"。
- **上游 issue 的持续跟踪**：那两组重试正则里每一条都对应一个上游 issue。移植是一个持续的过程，不是一次性的。
- **验证体系的建设**：门禁、flake 名单、行为语料、AOT 对拍。没有这些，"移植完成"只是一句自我声明。

这个项目的 `docs/` 里塞了超过 2 MB 的 Markdown 台账。这些文档本身就是**移植这项工作的产物**，删掉它们，等于删掉这个项目一半的价值。

### 二、AI 驱动的项目，最有价值的东西是失败报告

README 里有一句话写得很直接：

> **本项目完全由 AI 驱动。** `src/`、`tests/`、`samples/`、`docs/` 下的代码、测试与文档都由 AI 以 TS 实现为行为参考生成并维护。这换来了推进速度和一致性，也意味着必然存在粗糙的地方。**遇到 bug 欢迎直接提 issue——报告本身就是它被修好的方式。**

我认同这个态度。一个由 AI 生成的项目，掩盖"可能有粗糙的地方"是自欺欺人；把它写进 README 第一屏，反而建立了信任。

报告模板也给得很具体：包名与版本（`dotnet list package`，CLI 用 `pi --version`）+ `dotnet --info` 摘要 + 最小复现（最好基于 `Pi.Samples.FauxAgent` 改几行，它不需要 API key）+ 期望 vs 实际 + 对应的 TS 行为。

### 三、"逐字节一致"是个值得坚持的标准

`AotJson.Configure` 那句 `if (!RuntimeFeature.IsDynamicCodeSupported)` 是整套 AOT 方案里我最喜欢的一行代码。它意味着：**这个优化在 JIT 构建里是一个 no-op。**

很多项目的做法是"AOT 模式下走另一条路径，JIT 下走原路径，两边各自测试"。这个项目选择"只在 AOT 下接管，其他情况原样返回"，然后用 52 项对拍证明两边一致。这是把风险控制在最小的做法——改造一个 28 万行的项目，最怕的就是"顺手改了点什么"。

### 四、测试不该追求"永远绿"

`gate-tests.sh` 的策略是"首次失败重跑一次"。这在很多团队会被视为掩盖问题。但这里的做法是：**flake 名单明确登记、每条有观测记录、单跑必绿**。

区别在于"知道自己在做什么"和"把红色改成绿色"。前者是工程，后者是自欺。

---

## 二十五、未来趋势：往哪看

最后说几个我认为接下来一两年会发生的方向，以及这个项目在这个图景里的位置。

### 1. Agent harness 会从"框架"变成"运行时"

现在的 agent 框架大多是"给你一个循环，你自己拼工具"。接下来会往"运行时"走：会话要能持久化、任务要能跨进程重启、工具调用要能幂等重放、状态要能复制到别处。

`Pi.Durable` + `Pi.Chord` 这套东西（任务图、事务、分支、提交后读、facets 拓扑激活）就是往这个方向做的准备。它现在的消费方还不多，但基础设施已经在那儿了。

### 2. "一轮一次工具调用"会越来越多地被"脚本编排"取代

每轮工具调用都要吃一次上下文、都要等一次网络往返。当任务需要循环、聚合、条件分支时，让模型写一段脚本在沙箱里跑，成本要低一个数量级。

`Pi.Codemode` 现在的形态是进程内 Jint VM。上游的 QuickJS worker 方案可以换成 Wasm 引擎，`ICodemodeJsEngine` 已经是可替换接口。我预计会有更多框架把这作为一等能力，而不是一个 trick。

### 3. 提示缓存会成为一等设计约束

1.6.0 里"思考档位改走 `configuration_update`、请求里的 effort 固定 medium"这个改动，本质是**为了让缓存前缀不失效而重新设计协议交互**。

随着上下文窗口越来越大、缓存价格差越来越大（看目录里 cacheRead 的价格，通常是 input 的十分之一），"怎么组织请求让缓存命中"会从"优化项"变成"架构约束"。工具声明的增删、中段 system 消息、思考档位切换——每一个都会影响缓存。这已经体现在 `Transcript.ResolveTranscriptTools` 的折叠策略里了。

### 4. 多 provider 会继续碎片化，兼容矩阵会继续变厚

43 家 provider、1740 条模型、十几个 compat 开关、每家对 strict schema 的支持度都不一样（Anthropic 拒 `minimum`/`maximum`/`multipleOf`，OpenAI 拒 `$ref`/`allOf`/`oneOf`…）。这个矩阵只会越来越厚。

`ConstrainedSampling` 做的事就是把工具 schema 转成 provider strict 模式要求的子集（required 补全、可空包装 `anyOf`、`additionalProperties=false`）。这类"schema 翻译层"会成为多 provider 框架的标准配置。

### 5. 终端 UI 不会死

TUI 在 AI 工具里复兴是个有意思的现象。原因可能很简单：agent 的输出是流式文本，终端是最自然的载体；而且 agent 需要长时间运行，终端的 scrollback 天然适合回看。

`Pi.Tui` 里那些东西——差分渲染、字素级宽度、Kitty 图像协议、浮层栈、OKLCH 配色——都是"把终端当成正经 UI 平台"的投入。这个投入在 web 时代看起来过时，在 agent 时代反而很值。

### 6. Native AOT 让 CLI 形态的 agent 更有竞争力

一个 68 MB 的单文件、不需要装 .NET 运行时、启动明显更快——这对"随手 `curl | sh` 装一个 agent"的体验是质的差别。

AOT 的代价是失去运行时加载外部 .NET 插件的能力。但内置扩展 + Jint 跑的 TS/JS 扩展不受影响，所以大部分场景够用。**我预计会有更多 agent 工具走这条路**：用 JIT 保留完整扩展能力，用 AOT 提供零依赖分发。

---

## 结语

回到开头那个问题：把 25 万行 TypeScript 搬进 .NET，最难的是什么？

不是语法翻译。语法翻译是体力活，AI 干得比我快。

最难的是**认出那些"看起来一样其实不一样"的地方**：

- 一个 `undefined` 和一个 `null` 在 JSON 序列化时的差别；
- 一个 `Task.WhenEach` 和一个 `WhenAny` 循环在完成序上的等价性；
- 一个模型把输出截断时，那个"看起来完整的工具参数"其实不该执行；
- 一个性能优化把一个并发竞态从 0/10 变成 2/10。

这些东西只能靠三样东西发现：**读代码、跑测试、对拍**。少一样都会漏。

所以这个项目里最值钱的是 `docs/` 里那 2 MB 的台账、11 个测试工程的 7519 条用例、52 项 AOT 对拍、以及一份明确登记的 flake 名单——那 28.5 万行代码反倒是可以被重新生成的部分。它们回答的是同一个问题：**你怎么知道它是对的？**

项目地址：[github.com/AIDotNet/pi.net](https://github.com/AIDotNet/pi.net)
NuGet：`dotnet add package Pi.Ai` / `Pi.Agent` / `Pi.Mcp` / `Pi.CodingAgent`（13 个库，v1.6.0）

上手第一步：

```bash
git clone https://github.com/AIDotNet/pi.net
cd pi.net
dotnet run --project samples/Pi.Samples.FauxAgent   # 不需要任何密钥
```

MIT 许可。Pi.NET 是 Mario Zechner 的 [Pi](https://github.com/earendil-works/pi) 的移植版，上游版权与本项目的版权一并保留。
