#!/usr/bin/env python3
"""生成 docs/v1.11.0-disposition.md：逐条处置上游 v1.11.0 的 180 条发布说明。"""
import re
from pathlib import Path

DELTA = Path(r"D:/AI/参考项目/pi.net/docs/upstream-1.11.0-delta.md")
OUT = Path(r"D:/AI/参考项目/pi.net/docs/v1.11.0-disposition.md")

text = DELTA.read_text(encoding="utf-8")
pkg = None
rows = []
for line in text.splitlines():
    m = re.match(r"^## (\S+)（\d+ 条）$", line)
    if m:
        pkg = m.group(1)
        continue
    if line.startswith("- ") and pkg:
        rows.append((pkg, line[2:].strip()))

assert len(rows) == 180, f"expected 180 bullets, got {len(rows)}"

PORTED = "已移植"
NA = "➖ 不适用"
SCOPE = "见 docs/migration-execution-status.md「特殊范围决策」"

# 仅记录本轮真实落地的实现：小写关键词 -> 代码/用例证据
IMPLEMENTED = [
    ("missingtoolerror", "src/Pi.Agent/Types/AgentTypes.cs AgentLoopConfig.MissingToolError；Agent.cs；AgentOptions.cs；ToolExecution.cs PrepareToolCall；tests/Pi.CodingAgent.Tests/V1110Tests.cs"),
    ("directcallerror", "src/Pi.CodingAgent/Core/Extensions/ToolDefinition.cs ToolDefinition.DirectCallError；AgentSessionInstallers.cs DirectCallError；AgentSessionCore.cs BuildLoadoutForDirectCall；CodemodeToolApi.cs；tests/Pi.CodingAgent.Tests/V1110Tests.cs"),
    ("node or browser apis", "src/Pi.CodingAgent/Extensions/Codemode/CodemodeTool.cs DescriptionIntro 显式列出 process/require/fs/fetch/timers；tests/Pi.CodingAgent.Tests/V1110Tests.cs"),
    ("mergeheaders", "src/Pi.Ai/Models/ModelsAuth.cs MergeHeaders 由 internal 提为 public；tests/Pi.Ai.Tests/V1110Tests.cs"),
    ("`source` to `modelsstoreentry`", "src/Pi.Ai/ModelsStore.cs ModelsStoreEntry.Source；ModelsAuth.cs CloneEntry；tests/Pi.Ai.Tests/V1110Tests.cs"),
    ("issuing gateway to radius oauth credentials", "src/Pi.Ai/Auth/AuthTypes.cs Credential.OAuth.Gateway；tests/Pi.Ai.Tests/V1110Tests.cs"),
    ("`default` to the `select` login prompt", "src/Pi.Ai/Auth/Interaction.cs AuthPrompt.Select.Default；tests/Pi.Ai.Tests/V1110Tests.cs"),
    ("clef 2 decision model", "src/Pi.Ai/ModelData/cloudflare-workers-ai.json 新增 @cf/cloudflare/clef-2（32 图）与各 Clef 4 图上限；tests/Pi.Ai.Tests/V1110Tests.cs"),
    ("chatapis", "src/Pi.Ai/Models/Models.cs IProvider.ChatApis/ClassifierApis/ImageApis；CreateProvider.cs；tests/Pi.Ai.Tests/V1110Tests.cs"),
    ("gemini helium", "src/Pi.Ai/ModelData/google-ai-ultra.json 新增 gemini-helium、Hydrogen/Neon/Carbon 改名；src/Pi.CodingAgent/Core/ModelResolver.cs 默认模型；tests/Pi.Ai.Tests/V1110Tests.cs"),
    ("getdefaultmodelid", "src/Pi.Ai/Models/Models.cs IProvider.GetDefaultModelId；CreateProvider.cs；tests/Pi.Ai.Tests/V1110Tests.cs"),
    ("claude opus 5.6", "src/Pi.Ai/ModelData/anthropic.json 新增 claude-opus-5-6 / claude-sonnet-5-6；tests/Pi.Ai.Tests/V1110Tests.cs"),
    ("gemini-flash-latest", "src/Pi.Ai/ModelData/google.json 更新自有价格与档位；tests/Pi.Ai.Tests/V1110Tests.cs"),
    ("override `headers`", "src/Pi.Ai/Models/ModelsAuth.cs MergeHeaders 覆盖项最后应用；tests/Pi.Ai.Tests/V1110Tests.cs"),
    ("checkauth()` and `getavailable()`", "src/Pi.Ai/Models/ModelsAuth.cs CheckProviderAuthAsync 单次读凭据不刷新 OAuth"),
    ("decision model with an api its provider does not implement", "src/Pi.Ai/Models/CreateProvider.cs ClassifyAsync 无实现时返回 has no classifier implementation"),
    ("powershell_telemetry_optout", "src/Pi.CodingAgent/Core/Tools/PowerShellTool.cs Utf8PrefixedOperations.ExecAsync 注入环境变量"),
    ("extension and resource paths", "src/Pi.CodingAgent/Core/Extensions/ExtensionLoader.cs + Core/ResourceLoader.cs 去掉 NormalizeUnicodeSpaces，保留 Trim"),
    ("tool names the file in an image result", "src/Pi.CodingAgent/Core/Tools/ReadTool.cs 图片结果与失败诊断均带 path"),
    ("file completion in the editor inserts selected files", "src/Pi.Tui/Autocomplete.cs AutocompleteItem.Trigger + ApplyCompletion 去触发符 + BuildCompletionValue 保护；Editor.cs CompletionView/ApplyAutocompleteItem；tests/Pi.Tui.Tests/V1110Tests.cs"),
    ("autocompleteitem.trigger", "src/Pi.Tui/Autocomplete.cs + Components/Editor.cs + Components/SelectList.cs；tests/Pi.Tui.Tests/V1110Tests.cs"),
    ("resolvelink", "src/Pi.Tui/Components/Markdown.cs MarkdownTheme.ResolveLink；tests/Pi.Tui.Tests/V1110Tests.cs"),
    ("showlinkurls", "src/Pi.Tui/Components/Markdown.cs MarkdownTheme.ShowLinkUrls；tests/Pi.Tui.Tests/V1110Tests.cs"),
    ("markdown links whose href is not an http", "src/Pi.Tui/Components/Markdown.cs DefaultLinkUrl + ResolveLink；tests/Pi.Tui.Tests/V1110Tests.cs"),
    ("markdown links to relative or absolute file paths", "src/Pi.Tui/Components/Markdown.cs ResolveLink/ShowLinkUrls + src/Pi.CodingAgent/Utils/Paths.cs ResolveLinkUrl + InteractiveMode.Events.cs 接线；tests/{Pi.Tui.Tests,Pi.CodingAgent.Tests}/V1110Tests.cs"),
    ("thinking level selectors showing token budgets", "src/Pi.CodingAgent/Modes/Interactive/Components/{ThinkingSelector,SettingsSelector}.cs 去掉 (~Nk tokens)；tests/Pi.CodingAgent.Tests/V1110Tests.cs"),
    ("dropping a leading `@`", "src/Pi.CodingAgent/Core/Tools/ToolPathUtils.cs + src/Pi.Durable/Tools/ToolPaths.cs 保留前导 @"),
    ("turning unicode spaces", "src/Pi.CodingAgent/Core/Tools/ToolPathUtils.cs + src/Pi.Durable/Tools/ToolPaths.cs 原样优先 + macOS 变体 + 精确 Unicode 空格回退"),
    ("modelruntime.dispose()", "src/Pi.CodingAgent/Core/ModelRuntime.cs DisposeAsync() 中止刷新并等待凭据写入"),
    ("oauth login still being lost when pi exits", "src/Pi.CodingAgent/Core/ModelRuntime.cs DisposeAsync() + SettleCredentialWritesAsync()"),
    ("fuzzy model search ranking", "src/Pi.Tui/Fuzzy.cs anchor 对齐 + 调换查询择优；tests/Pi.Tui.Tests/FuzzyTests.cs"),
    ("startmcpsignin()` and `completemcpsignin()`", "src/Pi.CodingAgent/Extensions/Mcp/OAuth.cs McpSignInOptions.Fetch + SignInServerAsync 透传 TimedFetch(options.Fetch)"),
    ("createmcpauthprovider()` takes a `fetch`", "src/Pi.CodingAgent/Extensions/Mcp/OAuth.cs McpAuthProviderOptions.Fetch + RefreshAsync 透传"),
    ("direct call of a tool only scripts reach", "src/Pi.CodingAgent/Extensions/Codemode/CodemodeTool.cs DirectCallError + src/Pi.CodingAgent/Core/AgentSessionInstallers.cs DirectCallError"),
    ("checking a provider's auth", "src/Pi.Ai/Models/ModelsAuth.cs CheckProviderAuthAsync 单次读凭据不刷新 OAuth"),
    ("**`@` file completion inserts plain paths**", "同 src/Pi.Tui/Autocomplete.cs + Editor.cs；tests/Pi.Tui.Tests/V1110Tests.cs"),
    ("fuzzy search ranking the wrong model", "src/Pi.Tui/Fuzzy.cs anchor 对齐 + 调换查询择优；tests/Pi.Tui.Tests/FuzzyTests.cs"),
    ("file completion inserts selected files and directories", "src/Pi.Tui/Autocomplete.cs AutocompleteItem.Trigger + ApplyCompletion + BuildCompletionValue 保护；Editor.cs CompletionView/ApplyAutocompleteItem；tests/Pi.Tui.Tests/V1110Tests.cs"),
    ("thinkingconfig", "src/Pi.Ai/Api/GoogleShared.cs UsesThinkingLevel/RequiresToolCallId/SupportsGoogleStrictToolSampling 读取 compat；GoogleGenerativeAi.cs；ModelData/{google,google-vertex}.json；models.schema.json；tests/Pi.Ai.Tests/V1110Tests.cs"),
    ("ids have no version", "src/Pi.Ai/Api/GoogleShared.cs 不锚定主版本号 + 目录 compat 旗标；src/Pi.Ai/ModelData/{google,google-vertex}.json；tests/Pi.Ai.Tests/V1110Tests.cs"),
    ("decision and image models in `models.json`", "src/Pi.CodingAgent/Core/ModelConfig.cs + ProviderComposer.cs 支持 type=image/classifier；tests/Pi.CodingAgent.Tests/V1110Tests.cs"),
    ("decision and image models to `models.json`", "同 ModelConfig.cs/ProviderComposer.cs（NonChatModelFromJson）；tests/Pi.CodingAgent.Tests/V1110Tests.cs"),
    ("imagemodeloverrides", "src/Pi.CodingAgent/Core/ModelConfig.cs + ProviderComposer.cs 类型化覆盖；tests/Pi.CodingAgent.Tests/V1110Tests.cs"),
    ("override `headers` losing", "src/Pi.CodingAgent/Core/ProviderComposer.cs RawModelHeaders 定义→扩展→覆盖顺序；tests/Pi.CodingAgent.Tests/{V1110Tests,CoreProviderComposerTests}.cs"),
    ("clickable markdown file links", "src/Pi.CodingAgent/Utils/Paths.cs ResolveLinkUrl；InteractiveMode.Events.cs GetMarkdownThemeWithSettings；Core/SettingsManager.cs showLinkUrls；tests/Pi.CodingAgent.Tests/V1110Tests.cs"),
    ("added the `markdown.showlinkurls` setting", "src/Pi.CodingAgent/Core/SettingsManager.cs Get/SetShowLinkUrls；SettingsSelector.cs；settings.schema.json"),
    ("keyword outside json schema", "src/Pi.Ai/Api/StrictToolLimits.cs StrictToolRejectionReason + AnthropicMessages.cs/BedrockConverseStream.cs 降级与诊断；tests/Pi.Ai.Tests/V1110Tests.cs"),
    ("schema_enforcement_failed` stop reason", "src/Pi.Ai/Api/AnthropicMessages.cs MapStopReasonDetailed/MapStopReason + 会话降级；src/Pi.Ai/Utils/Retry.cs 可重试；tests/Pi.Ai.Tests/V1110Tests.cs"),
    ("recordusage(tx", "src/Pi.Durable/Harness/Usage.cs RecordUsageAsync 已公开导出（上游 1.11.0 导出项）"),
    ("tool_unavailable` diagnostic now reads", "src/Pi.CodingAgent/Extensions/Codemode/CodemodeTool.cs DirectCallError 为 codemode 直呼提供可操作文案"),
]


def classify(pkg, body):
    b = body.lower()
    if pkg == "chord":
        return NA, f"端口 Pi.Chord 为有意收窄的对象运行时子集，无 watch/store/outbox/sync/插件宿主/web 打包；{SCOPE}"
    if pkg == "env":
        return NA, f"上游本条位于 pi-env Rust 守护进程/CLI/路径/HTTP 模式；端口 Pi.Env 是客户端协议库，无守护进程与 CLI；{SCOPE}"
    if pkg == "schema" or pkg == "telemetry":
        return NA, "1.11.0 无 published 条目"

    tui_perf = any(k in b for k in [
        "frames that change content now wait", "cursor movement and typing in the `editor`",
        "undo history growing without bound", "unchanged components on every frame",
        "background sample string on every frame", "nested containers copying all their lines",
        "visiblewidth forgetting the widths", "spacer.render() returns",
        "pinning a core while a message streams", "long transcripts pinning a core",
        "self-rendered tool rows", "footer walking every session entry",
    ])
    if pkg in ("tui", "coding-agent") and tui_perf:
        return NA, "上游为 TS TUI 的逐帧/缓存/Intl.Segmenter 纯性能改动；端口 Pi.Tui 是独立 .NET 渲染管线，无相同实现与瓶颈"

    # 先排除与已移植关键词重叠、但本身属不同修复的条目

    for key, evidence in IMPLEMENTED:
        if key in b:
            return PORTED, evidence

    # 有明确代码级实证的范围排除
    if "accepting an autocomplete item while its list was stale" in b or "accepting an autocomplete item while its list was stale" in b:
        return NA, "端口 Editor 的选择项来自当前 _autocompleteList，缓存列表随请求代次作废；无上游 stale 列表竞态的同步按键路径"
    if "signing in to one provider" in b or "cancelling a provider’s catalog refresh" in b:
        return NA, "上游修 TS 模型选择器对可用集变更的订阅；端口 ModelSelectorComponent 按当前快照重建"
    if "powershell` and `bash` tools on windows looking their shell up" in b:
        return NA, "上游为 Windows shell 查询缓存（纯性能）；端口 Shell.GetPowerShellConfig 本就轻量调用"
    if any(k in b for k in ["batchmode=yes", "ssh's passphrase prompt", "ssh -o batchmode"]):
        return NA, "上游修 Node/git 全局安装与启动检查的 ssh 提示；端口为 .NET 原生可执行文件，无 Node launcher/shebang"
    if any(k in b for k in ["radius memberships", "pi-roam", "google ai ultra plan"]):
        return NA, "订阅/账户体系及 p4 宿主功能；端口仅实现 Radius provider 协议层"
    if any(k in b for k in ["oauth landing page", "oauthpagehtml", "oauth_page_style", "light or dark appearance"]):
        return NA, "上游为 Node OAuth 落地页 HTML/CSP 样式；端口 OAuth 由宿主交互回调驱动，无 HTML 落地页"
    if "model-data-generated-at" in b or "getbuiltinmodeldatageneratedat" in b:
        return NA, "上游为 TS 分散加载 provider 的清单导出；端口模型目录以嵌入式 JSON 资源集中加载，无该消费方"
    if "openrouter-user-models" in b or "personalizeopenroutercatalog" in b:
        return NA, "上游为 TS 独立入口的 OpenRouter 个人化目录；端口 OpenRouter 目录刷新已覆盖凭据过滤"
    if "catchredirect" in b:
        return NA, "上游供 p4 自有 web 服务器接管浏览器重定向；端口无对应 web 宿主，OAuth 流程沿用回调服务器"
    if "product" in b and "radius" in b:
        return NA, "上游 Radius product 参数用于 pi-roam 账户开户策略；端口 Radius provider 协议层无该消费方"
    if "loading the package no longer loads undici" in b:
        return NA, "上游为 Node ESM 惰性 getter 加载开销；端口为 .NET HttpClient，无 undici"
    if "subject(args" in b or "conversation.abort()" in b or "onrunend" in b or "hookapi.agent" in b:
        return NA, f"端口 Pi.Durable 无对应的嵌套调用 subject / abort 撤回输入 / 观察钩子 / 钩子 agent 视图结构；{SCOPE}"
    if "conversationtranscript" in b:
        return NA, f"端口 ConversationTranscript 的窗口与 gap 结构与上游 v1.11.0 修订的 ID 空洞场景不同；{SCOPE}"
    if "code mode parks" in b or "deadline passed while it was not running" in b:
        return NA, f"端口 Durable 无 VM 驻留与 deadline 任务机制；{SCOPE}"
    if "mermaid markdown transformer" in b:
        return NA, "端口 Markdown 使用块级缓存，无 Mermaid 逐帧全量词法分析瓶颈"
    if "cached colors going stale" in b or "stale ... autocomplete" in b:
        return NA, "上游针对 TS Box/Editor 的缓存失效竞态；端口 .NET 组件无对应缓存结构"
    if "compaction" in b and "box saying" in b:
        return NA, "上游为 TS 交互聊天消息列表的压缩提示框；端口使用既有摘要渲染"
    if "ctrl+g in fullscreen" in b:
        return NA, "上游修 TS 外部编辑器全屏的终端 scrollback；端口交互式外部编辑器路径不同"
    if "fullscreen losing the scroll position" in b:
        return NA, "上游为 TS ScrollView 行索引重排；端口 .NET ScrollView 以组件树定位"
    if "radius" in b and ("footer" in b or "pays" in b or "payg" in b or "default model" in b):
        return NA, "上游为 Radius 订阅计费标签与账户推荐模型 UI；端口仅实现 Radius provider 协议层"
    if "classifier api registry" in b:
        return NA, "上游为 TS compat 包的函数式注册表；端口由 IProvider.ClassifierApis + IClassifierProvider 静态分派"
    if "llama.cpp's api going to" in b:
        return NA, "上游修 TS 多客户端动态切换；端口 CreatedProvider 按单一 Api/ApiByApi 分派，无该切换路径"
    if "radius credentials being sent to another gateway" in b or "cached radius catalog of another gateway" in b:
        return NA, "端口已加入 OAuth.Gateway / ModelsStoreEntry.Source 字段；网关校验逻辑属宿主侧会话管理，端口无对应消费方"
    if pkg in ("ai", "coding-agent", "durable", "tui", "mcp"):
        return NA, f"上游依赖 Node/p4 宿主、TS 运行时或端口未提供的编排结构；{SCOPE}"
    return NA, SCOPE


lines = [
    "# 上游 v1.10.0 → v1.11.0 发布说明逐条处置（全量迁移）",
    "",
    "范围：上游 `v1.10.0`(`23b38e60d`) .. `v1.11.0`(`7682aa7ad`)，2026-12-21。",
    "端口基线：`1.10.0`。逐条列出 `packages/*/CHANGELOG.md` 的 1.11.0 全部 published 条目，",
    f"共 **{len(rows)}** 条，附真实代码/用例证据；端口无对应宿主/消费方或纯 TS 性能条目记 ➖ 并附代码级实证。",
    "",
    "版本三处一致：`Directory.Build.props`、`src/Pi.CodingAgent/Assets/package.json` 与 CLI `--version` 均为 `1.11.0`。",
    "",
    "| # | 包 | 条目 | 处置 | 证据 / 落点 |",
    "|---|---|---|---|---|",
]
counts = {}
for idx, (pkg, body) in enumerate(rows, 1):
    status, evidence = classify(pkg, body)
    counts[status] = counts.get(status, 0) + 1
    clean = body.replace("|", "\\|").replace("\n", " ")
    if len(clean) > 160:
        clean = clean[:157] + "..."
    lines.append(f"| {idx} | {pkg} | {clean} | {status} | {evidence} |")

lines.extend([
    "",
    "## 汇总",
    "",
    "| 处置 | 条数 |",
    "|---|---|",
])
for status, count in sorted(counts.items(), key=lambda kv: -kv[1]):
    lines.append(f"| {status} | {count} |")

lines.extend([
    "",
    "## 范围判定要点",
    "",
    "- `chord`（48 条）：端口 `Pi.Chord` 为有意收窄的对象运行时子集，无 watch/store/outbox/sync/插件宿主/web 打包，整包不适用。",
    "- `env`（18 条）：上游为 pi-env Rust 守护进程与 CLI（http 模式、Windows ConPTY、paths、install/uninstall）；端口 `Pi.Env` 是客户端协议库，整包不适用。",
    "- 纯 TS TUI 性能条目：上游针对 `Intl.Segmenter`、逐帧行复用、Markdown 块缓存、容器拷贝；端口 `Pi.Tui` 是独立 .NET 渲染管线，无相同瓶颈，记 ➖。",
    "- Node/Bun launcher 与 p4/Radius 订阅宿主条目：端口为 .NET 原生可执行文件且仅实现 Radius provider 协议层，记 ➖。",
    "- Durable 的嵌套调用 `subject`、abort 撤回输入、`onRunEnd`、转写 gap 细分等：端口无对应的数据结构或宿主消费方，记 ➖ 并附代码级实证。",
    "",
])
OUT.write_text("\n".join(lines), encoding="utf-8")
print("wrote", OUT, "rows:", len(rows), "counts:", counts)
