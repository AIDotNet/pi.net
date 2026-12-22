#!/usr/bin/env python3
"""移植上游 v1.11.0 的模型目录数据变更到端口 JSON 快照。"""
import json
from pathlib import Path

ROOT = Path(r"D:/AI/参考项目/pi.net/src/Pi.Ai/ModelData")

def load(name):
    p = ROOT / f"{name}.json"
    return p, json.loads(p.read_text(encoding="utf-8"))

def save(p, data):
    p.write_text(json.dumps(data, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")

# 1. anthropic：Claude Opus 5.6 + Sonnet 5.6
p, data = load("anthropic")
api = data["anthropic-messages"]
base = api["chat:claude-opus-5-5"]
opus56 = dict(base)
opus56.update(id="claude-opus-5-6", name="Claude Opus 5.6")
api["chat:claude-opus-5-6"] = opus56
sonnet_base = api["chat:claude-sonnet-5-5"]
sonnet56 = dict(sonnet_base)
sonnet56.update(
    id="claude-sonnet-5-6",
    name="Claude Sonnet 5.6",
    cost={"input": 2, "output": 10, "cacheRead": 0.1, "cacheWrite": 2.5},
    thinkingLevelMap={"off": None, "minimal": None, "low": "low", "medium": "medium",
                      "high": "high", "xhigh": "xhigh", "max": "max"},
)
api["chat:claude-sonnet-5-6"] = sonnet56
save(p, data)
print("anthropic:", [k for k in api if "5-6" in k])

# 2. google-ai-ultra：Gemini Helium（默认）+ 显示名去掉 4
p, data = load("google-ai-ultra")
api = data["google-interactions"]
hydrogen = api["chat:gemini-4-hydrogen"]
helium = dict(hydrogen)
helium.update(id="gemini-helium", name="Gemini Helium",
              thinkingLevelMap={"off": None, "minimal": "minimal", "low": "low", "medium": "medium",
                                "high": "high", "xhigh": "xhigh", "max": None})
api["chat:gemini-helium"] = helium
for old, new in [("gemini-4-hydrogen", "Gemini Hydrogen"), ("gemini-4-neon", "Gemini Neon"),
                 ("gemini-4-carbon", "Gemini Carbon")]:
    api[f"chat:{old}"]["name"] = new
save(p, data)
print("google-ai-ultra:", [k for k in api])

# 3. cloudflare-workers-ai：Clef 2 + 各 Clef 的图片数上限
p, data = load("cloudflare-workers-ai")
api = data["cloudflare-workers-ai-system-one"]
clef = api["classifier:@cf/cloudflare/clef"]
for key, max_images in [("@cf/cloudflare/clef", 4), ("@cf/cloudflare/clef-flash", 4),
                        ("@cf/cloudflare/clef-omni", 4)]:
    entry = api[f"classifier:{key}"]
    limits = entry.get("inputLimits") or {}
    images = limits.get("images") or {}
    images["maxPerRequest"] = max_images
    limits["images"] = images
    entry["inputLimits"] = limits
clef2 = dict(clef)
clef2.update(id="@cf/cloudflare/clef-2", name="Clef 2",
             cost={"input": 0.32, "output": 0, "cacheRead": 0, "cacheWrite": 0},
             inputLimits={"images": {"maxPerRequest": 32}})
api["classifier:@cf/cloudflare/clef-2"] = clef2
save(p, data)
print("cloudflare classifiers:", [k for k in api])

# 4. google / google-vertex：gemini-flash-latest 别名修复（自有 models.dev 条目）
p, data = load("google")
api = data["google-generative-ai"]
entry = api.get("chat:gemini-flash-latest")
if entry:
    entry["cost"] = {"input": 0.75, "output": 3.75, "cacheRead": 0.075, "cacheWrite": 0}
    entry["thinkingLevelMap"] = {"off": None, "minimal": None, "low": "low", "medium": "medium",
                                 "high": "high", "xhigh": "xhigh", "max": None}
    entry["compat"] = {**entry.get("compat", {}), "supportsStrictMode": True, "requiresToolCallId": True}
save(p, data)
print("google flash-latest fixed")

print("done")
