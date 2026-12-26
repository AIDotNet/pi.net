#!/usr/bin/env python3
"""生成 docs/v1.12.0-disposition.md：逐条处置上游 v1.12.0 的 28 条发布说明。"""
import re
from pathlib import Path

DELTA = Path(r"D:/AI/参考项目/pi.net/docs/upstream-1.12.0-delta.md")
OUT = Path(r"D:/AI/参考项目/pi.net/docs/v1.12.0-disposition.md")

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

assert len(rows) == 28, f"expected 28 bullets, got {len(rows)}"

PORTED = "已移植"
NA = "➖ 不适用"

# (substring in bullet lower, status, evidence)
RULES = [
    ("providers/preferred", PORTED, "src/Pi.Ai/Providers/PreferredProviders.cs；InteractiveMode.Autocomplete.cs；OAuthSelector.cs；tests"),
    ("verificationuricomplete", PORTED, "src/Pi.Ai/Auth/Interaction.cs；RadiusOAuth.cs；tests/Pi.Ai.Tests/V1120Tests.cs"),
    ("google ai ultra plan's sign-in errors", PORTED, "GoogleAiUltraOAuth.cs；GoogleInteractionsErrors.cs；tests/Pi.Ai.Tests/V1120Tests.cs"),
    ("radius mcp install description", PORTED, "InteractiveMode.Login.cs；AuthLogin.cs；tests/Pi.CodingAgent.Tests/V1120Tests.cs"),
    ("google ai ultra plan's expired sign-in", PORTED, "同上"),
    ("semver` to 7.8.6", PORTED, "Assets/package.json semver 7.8.6"),
    ("bash` tool's timeout message", PORTED, "BashTool.cs spawn 起算；BashTimeoutExitCodeTests.cs"),
    ("executionerror.exited", PORTED, "EnvTypes.ProcessExitedInfo；LocalExecutionEnv；RemoteEnv"),
    ("toolexecutionapi.caller", PORTED, "HarnessTypes；ToolTask.Api/ToolTask"),
    ("structuredoutput` of `bash`", NA, "durable 无 structuredOutput 面；coding-agent bash 已为 1 MiB"),
    ("bash` and `powershell` tools reporting only", PORTED, "Pi.Durable/Tools/BashTool.cs"),
    ("compaction summary requests set no", PORTED, "Pi.Durable/Harness/Compaction.cs"),
    ("exec`'s `timeout` and `aborted`", PORTED, "RemoteEnv + LocalExecutionEnv Exited"),
    ("pi-env install` starts the agent through", NA, "pi-env/Roam 安装宿主未移植"),
    ("windows the daemon", NA, "Rust 守护进程不在端口"),
    ("macos, kept terminals open under", NA, "kept terminal 路径策略未移植"),
    ("remoteexecutionenv.writefile` no longer", NA, "stagedWrite 待后续（ERNDL-2001）"),
    ("workers/child` is now", NA, "chord 有意收窄"),
    ("flushdir` is in", NA, "无 chord/app/files"),
    ("workerbase` is gone", NA, "无 BuildMemo workerBase"),
    ("plugins.acceptinstall", NA, "plugins 全量未移植"),
    ("packagehashof", NA, "plugins 全量未移植"),
    ("buildfailure", NA, "plugins 全量未移植"),
    ("watchstore", NA, "chord/react 全量未移植"),
    ("discovery no longer refuses", NA, "plugins 全量未移植"),
    ("a plugin no longer shows as changed", NA, "plugins 全量未移植"),
    ("the app kit", NA, "chord app kit 未移植"),
    ("the workers component", NA, "chord workers 未移植"),
]


def classify(bullet: str) -> tuple[str, str]:
    lower = bullet.lower()
    for needle, status, evidence in RULES:
        if needle in lower:
            return status, evidence
    if "changed the google ai ultra" in lower:
        return PORTED, "GoogleAiUltraOAuth.cs；GoogleInteractionsErrors.cs"
    return NA, "待人工复核"


lines = [
    "# 上游 v1.11.0 → v1.12.0 发布说明逐条处置",
    "",
    "范围：上游 `v1.11.0`(`968e93846`) .. `v1.12.0`(`145f6b3a1`，2026-12-25)。",
    "端口版本：`1.12.0`（`Directory.Build.props` / `Assets/package.json` / CLI `--version`）。",
    "发布说明原文见 [upstream-1.12.0-delta.md](./upstream-1.12.0-delta.md)。",
    "",
    "| # | 包 | 发布说明（摘录） | 处置 | 证据 |",
    "|---:|---|---|---|---|",
]
counts = {PORTED: 0, NA: 0}
for i, (p, b) in enumerate(rows, 1):
    status, evidence = classify(b)
    counts[status] = counts.get(status, 0) + 1
    short = b.replace("|", "\\|")
    if len(short) > 100:
        short = short[:97] + "..."
    lines.append(f"| {i} | {p} | {short} | {status} | {evidence} |")

lines.extend([
    "",
    f"合计 **{len(rows)}** 条：{PORTED} **{counts.get(PORTED, 0)}** / {NA} **{counts.get(NA, 0)}**。",
    "",
])

OUT.write_text("\n".join(lines), encoding="utf-8")
print(f"wrote {OUT}: {counts}")