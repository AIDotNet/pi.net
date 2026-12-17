（接 `pi-net-blog-part2.md`）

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
