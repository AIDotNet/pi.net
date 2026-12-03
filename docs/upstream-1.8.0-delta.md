# 上游 v1.8.0 差异与落地记录

范围：`v1.7.0`（`fb0fe82353`，2026-11-27）..`v1.8.0`（2026-12-03），共 **1368** 个上游提交，
其中触及端口 12 个已迁移 package 的 **441** 个。逐条处置见 [v1.8.0-disposition.md](./v1.8.0-disposition.md)。

## 1. 范围与口径

- 上游 tag：`v1.8.0` 发布说明（`packages/coding-agent/CHANGELOG.md`）是本轮的主线；
  `git log v1.7.0..v1.8.0 -- packages/<p>` 用于逐包核对。
- 各包提交数：chord 348、coding-agent 44、durable 31、ai 30、tui 13、mcp 10、env 5、
  codemode 4、agent 2、schema 2、telemetry 2、evals 1。
  - chord 仍是 `apps/p2` 的 web/同步子系统，端口 `Pi.Chord` 不承载（与 1.5.2 起的判定一致）。
  - agent/schema/telemetry/evals 本区间无端口相关 src 改动（evals 1 个提交为文档）。
- 模型目录用 **上游发布包快照**，不是联网源：`npm pack @earendil-works/pi-ai@1.8.0` 的
  `dist/providers/data/*.json` 与端口 `ModelData` 形状一致，直接复制并沿用其
  `.manifest.json`（schemaVersion 6、generatedAt 2026-12-03T12:16:54Z）。
- TUI 的输入差分语料用 **上游发布包** `@earendil-works/pi-tui@1.8.0`（`dist/components/input.js`）
  重放现有 `input-corpus.json` 的操作序列，重算 keys 476 条与 mouse 1,642 条期望。
  `setValue` 光标语义与 `decodePrintableKey` 的 C1 拒收是主要差异来源。

## 2. ai

| 上游 | 内容 | 端口落点 |
|---|---|---|
| `c80b089fb2` / `9a81563766` / `7c6aa9112e` / `47396cfb21` | `openrouter-images` 改为 `POST /images`；chat 端点改名 `openrouter-chat-images`；抽公共 helper | `Api/OpenRouterImages.cs`（重写）、`Api/OpenRouterChatImages.cs`（新）、`Api/OpenRouterImageShared.cs`（新）、`Providers/Images/RegisterBuiltins.cs`、`Api/LazyApis.cs` |
| `f6b8d974f4` / `1a6fcaeb09` | Baseten / OpenCode Go 的 System One 决策模型 | `Providers/Baseten.cs`、`Providers/OpenCodeGo.cs`（并补 google-generative-ai 分派） |
| `a9ee7a3580` / `7bfc177169` | `reasoning_details` 按 index 合并、signature-only 增量 | `Api/OpenAiCompletions.cs`（`ParseReasoningDetail`） |
| `b9aae35961` | Codex WS 续写不带 `max_output_tokens` | `Api/OpenAiCodexResponses.WebSocket.cs` |
| `5531da4d6b` | Google URL-safe thought signature | `Api/GoogleShared.cs` |
| `db5ee1b18e` / `e67240c1fb` / `84975815b4` / `e2e8a4fb23` | Google MALFORMED_RESPONSE、SSE 网关错误、Bedrock 限流、OpenCode 字节上限 | `Utils/Retry.cs`、`Utils/Overflow.cs`、`Api/GoogleShared.cs` |
| `4bd98dd630` / `0e2fa0b813` | OpenRouter 空 stop 只认 MALFORMED_RESPONSE；codemode 传 sessionId | `Api/OpenAiCompletions.cs`、`Extensions/Codemode/*` |
| `867444aa64` | 版本 1.8.0 | `Directory.Build.props`、`Assets/package.json` |

## 3. mcp / coding-agent

| 上游 | 内容 | 端口落点 |
|---|---|---|
| `12479` 系列（MCP 2026-07-28） | `server/discover`、`_meta`、`Mcp-*` 头、`subscriptions/listen`、多轮输入、无会话 HTTP | `Protocol/Stateless.cs`（新）、`Protocol/HttpHeaders.cs`（新）、`Client/McpClient.cs`、`Transports/StreamableHttpTransport.cs`、`Transports/Transport.cs` |
| `#12563` | `mcp.json` 的 `$schema` 发布 | `Assets/schemas/mcp.schema.json`（新）；`Core/McpServers.cs` 的 `protocol` 校验 |
| `12654` | `pi.appendUsage()` | `Core/Extensions/ExtensionApi.cs`、`ExtensionRuntime.cs`、`ExtensionLoaderImpl.cs`、`ExtensionActions.cs`、`Core/AgentSessionBuild.cs`、`Modes/Interactive/InteractiveMode.Events.cs` |
| `#11562` | `SessionManager.open` 默认目录 / `getCustomSessionDir` / 恢复命令路径 | `Core/SessionManager.cs`、`Core/AgentSessionRuntime.cs`、`Modes/Interactive/*` |
| `#12186` | 同一 tick 的第二个 prompt 排队 | `Core/AgentSessionPrompt.cs` |
| `#12576` / `#12649` | 树导航选中叶上的用户/自定义消息；skills 字符串复制 | `Core/AgentSessionBuild.cs`、`Core/BranchSummarization.cs`、`Core/AgentSessionTree.cs`（既有）、`Core/Skills.cs`（.NET 复制语义，无改动） |
| `#12340` | Windows bash 命令走环境变量 | `Utils/Shell.cs`、`Core/Tools/BashTool.cs`、`Core/ResolveConfigValue.cs`、`Pi.Durable/Env/LocalExecutionEnv.cs` |
| `#12317` | 终端丢失有界收尾与 `terminal_lost` | `Core/CrashLog.cs`、`Modes/Interactive/InteractiveMode.Lifecycle.cs` |
| `#12719` | fd 补全 `--` | `Pi.Tui/Autocomplete.cs` |
| `#10618` | screen 真彩色 | `Pi.Tui/TerminalImage.cs` |
| `#12663` | 引用内块样式与列表前缀 | `Pi.Tui/Components/Markdown.cs` |
| `#12676` | 预填输入光标在末尾 | `Pi.Tui/Components/Input.cs` |
| `#12727` | xterm modifyOtherKeys / Kitty 可打印键 | `Pi.Tui/Keys.cs`、`Components/Input.cs`、`Modes/Interactive/Components/TreeSelector.cs` |
| `#12730` 系列 | llama.cpp 未加载模型与 `context_length` | `Extensions/Llama/LlamaModels.cs`、`LlamaProvider.cs` |
| `#12667` | 凭据打印认环境变量/models.json | `Cli/CredentialPrint.cs` |
| `#12608` | HTML 导出的 `$&` 展开 | 不适用：C# `string.Replace` 不解释替换模式 |

## 4. durable / env / codemode

| 上游 | 内容 | 端口落点 |
|---|---|---|
| durable 1.8.0 | `flushDir`（POSIX/Windows） | `Env/EnvTypes.cs`、`Env/LocalExecutionEnv.cs`、`Pi.Env/RemoteEnv.cs`、`Storage/JsonlStorage.cs` |
| durable 1.8.0 | 索引字符串改纯文本 + 迁移 v3 | `Storage/SqliteStorage.cs`、`Storage/SqliteStorageMigrations.cs`、`Storage/SqliteStorageJson.cs` |
| durable 1.8.0 | identity 校验（task kind / request id / document kind/key） | `DurableIds.cs`、`DurableDocuments.cs`、`Tasks.cs`、`Session/Transaction.cs` |
| `ERNDL-1289` | 观察者闭包不持有修订 | `Harness/TaskGraphView.cs`、`Harness/ConversationView.cs` |
| durable images | 共享 encode 策略、声明类型与字节不符时重编码 | `Pi.CodingAgent/Utils/Image/SkiaImageProcessor.cs`（策略等价；Photon/pi-images 为 TS 专属 WASM 实现） |
| env 1.8.0 | `Transport` 抽象、`runDaemon`、远程 `fsyncdir` | `Pi.Env/Connection.cs`（端口既有 command 传输；新增的是远程 flushDir 与 SSH 一次性运行） |
| codemode 1.8.0 | `(async () => ...)` 包裹 | `Runtime/JintCodemodeEngine.cs`、`Runtime/PreludeSource.cs` |

## 5. 不适用或既有覆盖

- **chord（348）**：`apps/p2` 的同步/outbox/web 构建；端口 `Pi.Chord` 不承载（沿用 v1.5.2 判定）。
- **durable codemode host（`durable/src/codemode/codemode.ts`）**：只被未迁移的 `apps/p2` 使用，
  包内无消费方；端口 codemode host 在 `Pi.CodingAgent/Extensions/Codemode`，其嵌套调用没有
  durable `ToolDiagnostic` 通道——新增的截断诊断不适用。
- **`durable/src/storage/store/*`**：Chord store 后端端口未移植（端口只有 JSONL/SQLite/Memory）。
- **`pi-images`（WASM 图片处理器）**：TS 专属处理器；端口用 SkiaSharp，保留同一编码策略。
- **Node 专属**：`cross-spawn`/`minimatch` 安全更新、`pi update` 的 WSL/安装校验、`wl-copy` MIME 探测、
  遥测删除、V8 字符串切片保活（.NET 子串天然复制）。
- **HTML 导出 `$&`**：C# 的 `string.Replace` 没有替换模式展开。
- **OAuth 回调连接**：上游在 `close()` 后 `closeAllConnections()`；端口 `HttpListener` 没有同名 API，
  用 `Stop() + Close()` 断掉预连接/keep-alive（`CallbackServer` 与 MCP `OAuthCallbackServer`）。
- **图片预处理**：上游 `mayReturnAsIs` 还要求 EXIF 方向为 1；端口在 `SkiaImageProcessor` 里以
  `ForceReencode` 实现，并保留声明类型与字节类型一致的检查。
- **`mcp.json` 的 `$schema` 编辑校验**：端口已在加载时忽略未知顶层键；schema 作为资源随包发布。
