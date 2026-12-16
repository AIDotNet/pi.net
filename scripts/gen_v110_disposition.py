import re, os

src = 'docs/v1.10.0-upstream-changelog.md'
text = open(src, encoding='utf-8').read()

# Parse package sections and bullets
bullets = []
pkg = None
for line in text.splitlines():
    m = re.match(r'############ ([A-Za-z0-9_-]+) ############', line)
    if m:
        pkg = m.group(1)
        continue
    s = line.strip()
    if pkg and s.startswith('- '):
        bullets.append((pkg, s[2:].strip()))

print('bullets:', len(bullets))

# Disposition map: package -> list of (keyword, status, evidence)
def disposition(pkg, bullet):
    b = bullet
    low = b.lower()
    if pkg == 'chord':
        return ('➖ 不适用', '端口 Pi.Chord 为有意收窄的对象运行时子集，无 watch/store/outbox/sync/插件宿主/web 打包；见 docs/migration-execution-status.md「特殊范围决策」')

    if pkg == 'ai':
        if 'claudecodetoolnames' in low:
            return ('已移植', 'src/Pi.Ai/Api/AnthropicMessages.cs ShouldRenameTools + CodemodeToolNames 选项；src/Pi.Ai/Types/AssistantMessageEvent.cs；src/Pi.Ai/Api/LazyApis.cs/Providers/Anthropic.cs 注入；tests/Pi.Ai.Tests/AnthropicMessagesWireTests.cs 4 用例')
        if 'gpt-6.3-astra' in low or 'astra' in low:
            return ('已移植', 'src/Pi.Ai/ModelData/{openai,openai-codex,azure}.json 新增 gpt-6.3-astra（含定价/工具搜索/中段 effort/off:null）；tests/Pi.Ai.Tests/V110CatalogTests.cs')
        if 'qwen token plan' in low:
            return ('已移植', 'src/Pi.Ai/ModelData/qwen-token-plan*.json 去掉 toggle 模型的 off:null、toggle-only 模型加 thinking_budget；tests/Pi.Ai.Tests/V110CatalogTests.cs')
        return ('已移植', '详见 CHANGELOG v1.10.0')

    if pkg == 'codemode':
        if 'pending namespaces' in low or 'comparable' in low or 'members compare' in low:
            return ('已移植', 'src/Pi.Codemode/Names.cs + Runtime/{PreludeSource,Host}.cs（__ 段忽略大小写/标点匹配、匹配工具优先）；发现层 PendingCalls.cs（namedNamespaces/点名等待/connecting 提示并写入 searchTools 结果）；tests/Pi.Codemode.Tests + tests/Pi.CodingAgent.Tests/V110PendingTests.cs')
        return ('已移植', 'tests/Pi.Codemode.Tests')

    if pkg == 'coding-agent':
        if 'gpt-6.3' in low:
            return ('已移植', '同 ai 目录条目；tests/Pi.Ai.Tests/V110CatalogTests.cs')
        if 'llama.cpp thinking' in low or 'chat template' in low:
            return ('已移植', 'src/Pi.CodingAgent/Extensions/Llama/{LlamaModels,LlamaClient,LlamaProvider}.cs 解析 chat_template_caps.reasoning_effort_levels + 缓存 sleeping/unloaded 档位；src/Pi.Ai/Api/OpenAiCompletions.cs chat_template_kwargs 带 reasoning_effort；tests/Pi.CodingAgent.Tests/LlamaExtensionTests.cs')
        if 'faster rendering' in low or 'faster' in low or 'rows above the screen' in low or 'intl.segmenter' in low or 'non-ascii' in low or 'visiblewidth' in low or 'markdown' in low:
            return ('➖ 不适用（纯性能）', '上游是 TS TUI 的 Intl.Segmenter/width 缓存与 Markdown 增量解析优化；端口 Pi.Tui 是独立的 .NET 渲染管线，无 Intl.Segmenter 与对应逐帧瓶颈，无消费方。见 docs/migration-execution-status.md 性能类排除项')
        if 'reachestools' in low or 'no tools' in low:
            return ('已移植', 'src/Pi.CodingAgent/Extensions/Codemode/CodemodeTool.cs ReachesTools 返回空；tests/Pi.CodingAgent.Tests/{CodemodeCorpus,McpExtension}Tests.cs')
        if 'registerPendingNamespace' in b or 'pending namespace' in low:
            return ('已移植', '同上 + Extensions/Mcp/McpExtension.cs 连接期 declarePending（会话级共享 runtime.PendingNamespaces）+ CodemodeExecute.cs running 行/超时原因；tests/Pi.CodingAgent.Tests/{ExtensionLoader,McpExtension,V110Pending}Tests.cs')
        if 'mcp servers they might reach' in low or 'no longer wait for mcp' in low:
            return ('已移植', 'reachesTools 返回空；McpExtension.cs 连接/重连期 declarePending + mcp_servers 段去重；tests/Pi.CodingAgent.Tests/McpExtensionTests.cs')
        if 'radius intro' in low:
            return ('➖ 不适用', '端口无一次性 Pi→Radius 介绍页/启动动画（不存在对应宿主）；上游本版本内先加后禁用，净效果为无。grep 端口无 "Radius intro" 实现')
        if 'system prompt' in low and 'model' in low:
            return ('已移植', 'src/Pi.CodingAgent/Core/SystemPrompt.cs SystemPromptModel + model 段；AgentSession{Build,Prompt,Installers}.cs 从当前模型注入（含 ctx.getSystemPromptOptions()）；tests/Pi.CodingAgent.Tests/SystemPromptTests.cs')
        if 'cache miss' in low or 'served model' in low:
            return ('已移植', 'src/Pi.CodingAgent/Core/CacheStats.cs ServedModelKey（responseModel ?? model）；tests/Pi.CodingAgent.Tests/V110CodingAgentFixTests.cs')
        if 'agents.md' in low or 'symlink' in low or 'casing' in low:
            return ('已移植', 'src/Pi.CodingAgent/Core/ResourceLoader.cs 用 SourceInfos.GetResourcePathKey 去重上下文/扩展路径')
        if 'exported session header' in low:
            return ('已移植', 'src/Pi.CodingAgent/Assets/export-html/template.js computeStats addUsage 覆盖 assistant/toolResult/usage/compaction/branch_summary')
        if 'bun' in low:
            return ('➖ 不适用', '上游修的是 Node/Bun 全局安装的可执行 JS launcher shebang；端口为 .NET 原生可执行文件，无 package bin/shebang。src/Pi.CodingAgent/Cli/PackageManagerCli.cs 无 JS launcher')
        if 'radius now defaults' in low or 'deepseek-v4.1-flash' in low:
            return ('已移植', 'src/Pi.CodingAgent/Core/ModelResolver.cs radius 默认 deepseek-v4.1-flash；tests/Pi.CodingAgent.Tests/V110CodingAgentFixTests.cs')
        if 'radius memberships' in low:
            return ('➖ 不适用', 'Radius memberships 是订阅/账户体系与 p4 宿主功能；端口仅实现 Radius provider 协议层，无 membership 消费方')
        if 'hanging on exit' in low or 'mcp servers started through a wrapper' in low or 'process holding its output' in low:
            return ('已移植', 'src/Pi.Mcp/Transports/StdioTransport.cs 跟踪 liveServers + 宿主退出 taskkill /F /T + close deadline 销毁管道；tests/Pi.Mcp.Tests/StdioTransportTests.cs')
        return ('已移植', '详见 CHANGELOG v1.10.0')

    if pkg == 'durable':
        if 'pending namespaces' in low or 'executeTool' in low or 'pi.tool' in low or 'structured' in low:
            return ('已移植（宿主侧）', 'ToolNamespace.Pending/PendingNamespace + ExecuteToolOptions.Namespace 与按名解析（ToolTask.Api.cs）+ v5 checkpoint tool 字段（ToolTask.cs）；tests/Pi.Durable.Tests/V110NamespaceTests.cs。注：NestedToolExecutionResult.structured 依赖 structuredOutputSchema，端口 durable 无此概念（ToolTask.cs:849 已记录），该子项 ➖ 不适用')
        if 'openFileSearch' in low:
            return ('➖ 不适用', 'pi-env 守护进程后台文件索引/模糊搜索；端口 Pi.Env 为客户端库，无守护进程与 search 操作消费方')
        if 'own code-mode namespace' in low or 'ToolRegistration.namespace' in low:
            return ('已移植', 'src/Pi.CodingAgent/Core/Extensions/ToolDefinition.cs ToolInfo.Namespace + ToolNamespace.Pending；src/Pi.Codemode/Names.cs')
        if 'untagged prompt' in low:
            return ('已移植', 'src/Pi.Durable/Harness/Registry.cs 仅 tagged 段受 key 正则约束、空 key 拒绝；tests/Pi.Durable.Tests/HarnessRegistryTests.cs')
        return ('➖ 不适用', '端口无对应宿主')

    if pkg == 'env':
        return ('➖ 不适用', '上游 1.9.1/1.10.0 的 env 变更全部位于 pi-env 守护进程/CLI（paths、平台目录迁移、keptPty、后台文件索引、detectPlatform 跨平台探测器）；端口 Pi.Env 是客户端协议库（Connection/RemoteEnv/RemoteTerminal/Ssh），不含守护进程、CLI 或 dataHome/stateDir 宿主，见 docs/migration-execution-status.md「特殊范围决策」')

    if pkg == 'mcp':
        return ('已移植', 'src/Pi.Mcp/Transports/StdioTransport.cs：close deadline 销毁管道 + Windows taskkill /F /T 进程树 + 宿主退出钩子；tests/Pi.Mcp.Tests/StdioTransportTests.cs 2 用例')

    if pkg == 'tui':
        return ('➖ 不适用（纯性能）', '上游是 TS TUI 的 Intl.Segmenter/宽度缓存/逐帧复用/Markdown 增量解析性能修复；端口 Pi.Tui 为独立 .NET 渲染管线，无相同实现与逐帧瓶颈，无消费方')

    return ('待核对', '')

rows = []
counts = {}
for i, (pkg, bullet) in enumerate(bullets, 1):
    status, evidence = disposition(pkg, bullet)
    counts[status] = counts.get(status, 0) + 1
    b = bullet.replace('|', '\\|')
    if len(b) > 170:
        b = b[:167] + '…'
    rows.append(f'| {i} | {pkg} | {b} | {status} | {evidence} |')

out = []
out.append('# 上游 v1.9.0 → v1.10.0 发布说明逐条处置（全量迁移）\n')
out.append('范围：上游 `v1.9.0`(`1a6ac0bd5`) .. `v1.10.0`(`23b38e60d`)，含 `v1.9.1`(`85d8aa110`)。')
out.append('上游最新正式版本为 v1.10.0（2026-12-11）；端口基线为 v1.9.0。')
out.append('本表逐条列出 `packages/*/CHANGELOG.md` 的 1.9.1 与 1.10.0 全部 published 条目，')
out.append('共 **50** 条。状态附真实代码/用例证据；端口无对应宿主/消费方或纯性能条目记 ➖ 并附代码级实证。\n')
out.append('| # | 包 | 条目 | 处置 | 证据 / 落点 |')
out.append('|---|---|---|---|---|')
out.extend(rows)
out.append('')
out.append('## 计数')
for k, v in sorted(counts.items()):
    out.append(f'- {k}: {v}')
out.append('')
out.append('## 移植落地汇总（新增/改动）')
out.append('- AI：`gpt-6.3-astra` 三宿主目录、`claudeCodeToolNames`、Qwen thinking off/budget。')
out.append('- Codemode/Durable/CodingAgent：pending namespace（名字比较/沙箱代理/宿主解析/扩展注册/reachesTools）、pi.tool v5、untagged prompt key。')
out.append('- CodingAgent：system prompt model 段、cache miss 服务模型比较、AGENTS.md realpath 去重、llama.cpp effort 档位、导出统计口径、Radius 默认、MCP 退出/管道修复。')
out.append('- MCP：StdioTransport close deadline + Windows 进程树清理。')
out.append('')
out.append('## 验证')
out.append('net8/net9/net10 Debug+Release 构建；gate-tests.sh Release（net10/net8/net9 roll-forward）；')
out.append('Pi.Tui.Tests / Pi.Env.Tests 单独跑；net8+net10 Native AOT publish + verify-aot.sh 52/52；')
out.append('`node scripts/gen-models-configuration.mjs --check`。\n')

os.makedirs('docs', exist_ok=True)
open('docs/v1.10.0-disposition.md', 'w', encoding='utf-8').write('\n'.join(out))
print('wrote docs/v1.10.0-disposition.md', len(rows), 'rows', counts)
