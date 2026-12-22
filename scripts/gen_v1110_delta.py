#!/usr/bin/env python3
"""从上游 packages/*/CHANGELOG.md 提取 v1.11.0 发布说明，生成 docs/upstream-1.11.0-delta.md。"""
import re
from pathlib import Path

UP = Path(r"D:/AI/参考项目/pi")
OUT = Path(r"D:/AI/参考项目/pi.net/docs/upstream-1.11.0-delta.md")
PKGS = ["agent", "ai", "chord", "codemode", "coding-agent", "durable", "env", "mcp", "schema", "telemetry", "tui"]

def section(text: str) -> str:
    m = re.search(r"^## \[1\.11\.0\].*?$(.*?)(?=^## \[1\.10\.0\]|\Z)", text, re.M | re.S)
    return m.group(1).strip() if m else ""

parts = [
    "# 上游 v1.10.0 → v1.11.0 发布说明（delta）",
    "",
    "范围：上游 `v1.10.0`(`23b38e60d`) .. `v1.11.0`(`7682aa7ad`..`v1.11.0`，2026-12-21)。",
    "逐条处置见 [v1.11.0-disposition.md](./v1.11.0-disposition.md)。",
    "",
    "本文按 `packages/*/CHANGELOG.md` 的 `## [1.11.0]` 段原文摘录。",
    "",
]
counts = {}
for p in PKGS:
    f = UP / "packages" / p / "CHANGELOG.md"
    body = section(f.read_text(encoding="utf-8")) if f.exists() else ""
    bullets = len(re.findall(r"^- ", body, re.M))
    counts[p] = bullets
    parts.append(f"## {p}（{bullets} 条）")
    parts.append("")
    parts.append(body if body else "（无 1.11.0 条目）")
    parts.append("")

parts.append("## 条目计数")
parts.append("")
parts.append("| 包 | 条目 |")
parts.append("|---|---|")
for p in PKGS:
    parts.append(f"| {p} | {counts[p]} |")
parts.append(f"| **合计** | **{sum(counts.values())}** |")
parts.append("")

OUT.write_text("\n".join(parts), encoding="utf-8")
print(f"wrote {OUT} ({sum(counts.values())} bullets): {counts}")
