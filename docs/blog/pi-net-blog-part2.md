（接 `pi-net-blog-part1.md`）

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

（第二部分完，第三部分见 `pi-net-blog-part3.md`）
