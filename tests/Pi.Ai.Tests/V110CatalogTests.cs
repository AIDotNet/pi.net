using Pi.Ai.Models;
using Pi.Ai.Providers;
using Pi.Ai.Utils;
using Xunit;

namespace Pi.Ai.Tests;

/// <summary>
/// 上游 v1.10.0 的目录数据变更（catalog-only）：
/// - GPT-6.3 Astra 加入 openai / openai-codex / azure（03808d77c）；
/// - Qwen Token Plan 支持 thinking off、toggle-only 模型加 thinking_budget（1685f685f / #12996 / #13023）。
/// </summary>
public class V110CatalogTests
{
    private static readonly string[] ToggleOffModels =
    [
        "qwen3.8-max", "qwen3.8-flash",
        "deepseek-v4-flash-0731", "deepseek-v4-pro", "deepseek-v4-pro-0813",
        "deepseek-v4.1-flash", "deepseek-v4.1-flash-1017",
    ];

    private static readonly string[] BudgetModels =
        ["qwen3.6-flash", "qwen3.6-plus", "qwen3.7-max", "qwen3.7-plus"];

    private static readonly string[] QwenProviders =
        ["qwen-token-plan", "qwen-token-plan-cn", "qwen-token-plan-individual", "qwen-token-plan-individual-cn"];

    [Fact]
    public void Gpt63Astra_IsCataloguedOnOpenAiCodexAndAzure()
    {
        var openai = ModelCatalog.LoadFromResource("openai").ChatModels["gpt-6.3-astra"];
        Assert.Equal("GPT-6.3 Astra", openai.Name);
        Assert.Equal(8, openai.Cost!.Input);
        Assert.Equal(0.4, openai.Cost.CacheRead!.Value);
        Assert.Equal(10, openai.Cost.CacheWrite!.Value);
        Assert.Equal(40, openai.Cost.Output);
        Assert.Equal(272000, openai.ContextWindow);
        Assert.Equal(16, openai.Cost.Tiers![0].Input);
        Assert.True(openai.Compat!.Bool("supportsToolSearch"));
        Assert.True(openai.Compat!.Bool("supportsAdditionalTools"));
        Assert.True(openai.Compat!.Bool("supportsMidConvoEffort"));
        // 拒绝 none / minimal：off 与 minimal 不可用。
        Assert.Null(openai.ThinkingLevelMap!["off"]);
        Assert.Null(openai.ThinkingLevelMap["minimal"]);

        var codex = ModelCatalog.LoadFromResource("openai-codex").ChatModels["gpt-6.3-astra"];
        Assert.Equal(272000, codex.ContextWindow);
        Assert.True(codex.Compat!.Bool("supportsToolSearch"));
        Assert.True(codex.Compat!.Bool("supportsMidConvoEffort"));

        var azure = ModelCatalog.LoadFromResource("azure").ChatModels["gpt-6.3-astra"];
        // Azure 沿用 OpenAI 的 272k 窗口（上游 03808d77c）。
        Assert.Equal(272000, azure.ContextWindow);
    }

    [Fact]
    public void Gpt63Astra_RejectsOffThinkingLevel()
    {
        var model = ModelCatalog.LoadFromResource("openai").ChatModels["gpt-6.3-astra"];
        // off 显式禁用 → clamp 不能返回 off。
        Assert.DoesNotContain("off", (System.Collections.Generic.IEnumerable<string>)ThinkingLevels.GetSupported(model));
        Assert.NotEqual("off", ThinkingLevels.Clamp(model, "off"));
    }

    [Fact]
    public void QwenToggleModels_AllowOffThinkingLevel()
    {
        // #12996：有 effort 档位且有 toggle 的模型（qwen3.8 / DeepSeek V4 / Kimi K3.1）
        // 目录里不再带 off:null，clamp("off") 应保留 off，走 enable_thinking:false。
        foreach (var provider in QwenProviders)
        {
            var catalog = ModelCatalog.LoadFromResource(provider);
            foreach (var id in ToggleOffModels)
            {
                if (!catalog.ChatModels.TryGetValue(id, out var model)) continue;
                Assert.False(model.ThinkingLevelMap!.Has("off"), $"{provider}/{id} 仍禁用 off");
                Assert.True(ThinkingLevels.Clamp(model, "off") == "off", $"{provider}/{id} off 未保留");
            }
        }
    }

    [Fact]
    public void QwenGlmModels_KeepOffDisabled()
    {
        // glm-5.2/5.3 没有 toggle，off 仍禁用（保持原语义）。
        foreach (var provider in QwenProviders)
        {
            var catalog = ModelCatalog.LoadFromResource(provider);
            foreach (var id in new[] { "glm-5.2", "glm-5.3" })
            {
                if (!catalog.ChatModels.TryGetValue(id, out var model)) continue;
                Assert.True(model.ThinkingLevelMap!.Has("off"), $"{provider}/{id} off 应显式禁用");
                Assert.Null(model.ThinkingLevelMap["off"]);
            }
        }
    }

    [Fact]
    public void QwenToggleOnlyModels_GetThinkingBudgetField()
    {
        // toggle-only 模型（无 effort 档位）需 thinking_budget 上限；
        // 有 effort 的模型不能同时带该字段（gateway 400）。
        foreach (var provider in QwenProviders)
        {
            var catalog = ModelCatalog.LoadFromResource(provider);
            foreach (var id in BudgetModels)
            {
                if (!catalog.ChatModels.TryGetValue(id, out var model)) continue;
                Assert.True(model.Compat!.Str("thinkingTokenBudgetField") == "thinking_budget", $"{provider}/{id} 缺 thinking_budget");
            }
            foreach (var id in ToggleOffModels)
            {
                if (!catalog.ChatModels.TryGetValue(id, out var model)) continue;
                Assert.True(model.Compat!.Str("thinkingTokenBudgetField") is null, $"{provider}/{id} 不应带 thinking_budget");
            }
        }
    }
}
