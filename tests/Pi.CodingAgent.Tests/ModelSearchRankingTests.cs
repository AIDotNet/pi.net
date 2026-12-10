using Pi.CodingAgent.Modes.Interactive;
using Pi.Tui;
using Xunit;

namespace Pi.CodingAgent.Tests;

/// <summary>
/// Port of <c>packages/coding-agent/test/model-search.test.ts</c>（上游 <c>8c03fef4d</c>）：
/// 选择器把「查询作为一个连续片段出现」的模型排在「散落在 provider 前缀里」的模型之前。
/// </summary>
public class ModelSearchRankingTests
{
    private static ModelSearchItem Model(string provider, string id, string? name = null) =>
        new() { Provider = provider, Id = id, Name = name };

    private static List<string> Rank(IEnumerable<ModelSearchItem> models, string query) =>
        [.. Fuzzy.Filter(models, query, ModelSearch.GetModelSelectorSearchText).Select(model => model.Id)];

    [Fact]
    public void RanksModelsContainingTheQueryAboveScatteredMatches()
    {
        // #11220
        ModelSearchItem[] models =
        [
            Model("openrouter", "openai/gpt-oss-120b", "OpenAI: gpt-oss-120b"),
            Model("openrouter", "anthropic/claude-sonnet-4.5", "Anthropic: Claude Sonnet 4.5"),
            Model("openrouter", "anthropic/claude-opus-4.1", "Anthropic: Claude Opus 4.1"),
            Model("anthropic", "claude-sonnet-4-5", "Claude Sonnet 4.5"),
            Model("anthropic", "claude-opus-4-1", "Claude Opus 4.1"),
        ];

        var top = Rank(models, "opus").Take(2).OrderBy(id => id, StringComparer.Ordinal);

        Assert.Equal(["anthropic/claude-opus-4.1", "claude-opus-4-1"], top);
    }

    [Fact]
    public void RanksTheTypedModelAboveModelsSharingALongProviderPrefix()
    {
        // #10065
        ModelSearchItem[] models =
        [
            Model("fireworks", "accounts/fireworks/models/deepseek-v4-flash-0731"),
            Model("fireworks", "accounts/fireworks/models/kimi-k3"),
            Model("fireworks", "accounts/fireworks/routers/firerouter", "FireRouter"),
        ];

        Assert.Equal("accounts/fireworks/routers/firerouter", Rank(models, "firerouter")[0]);
    }

    [Fact]
    public void LabelContributesToTheSearchHaystack()
    {
        // v1.9.0: a model's label is searchable, e.g. "hf cache" on a llama.cpp cache copy.
        ModelSearchItem[] models =
        [
            new() { Id = "owner/repo:Q4", Provider = "llama.cpp", Label = "hf cache" },
            new() { Id = "unrelated", Provider = "llama.cpp" },
        ];

        Assert.Equal("owner/repo:Q4", Rank(models, "hf")[0]);
        Assert.Contains("hf cache", ModelSearch.GetModelSelectorSearchText(models[0]));
    }

    [Fact]
    public void RankPenaltyBreaksNearTies()
    {
        // Half a word-boundary match per rank step: among near-equal matches the lower rank wins.
        ModelSearchItem[] models =
        [
            new() { Id = "model-a-3b", Provider = "llama.cpp", Rank = 1 },
            new() { Id = "model-b-3b", Provider = "llama.cpp", Rank = 0 },
        ];

        var ranked = Fuzzy.Filter(models, "3b", ModelSearch.GetModelSelectorSearchText,
            item => ModelSearch.GetModelSearchPenalty(item.Rank)).Select(model => model.Id).ToList();
        Assert.Equal("model-b-3b", ranked[0]);
        Assert.Equal(0d, ModelSearch.GetModelSearchPenalty(null));
        Assert.Equal(10d, ModelSearch.GetModelSearchPenalty(2));
    }

    [Fact]
    public void RankPenaltyDoesNotHideABetterMatch()
    {
        ModelSearchItem[] models =
        [
            new() { Id = "gemma-3-12b", Provider = "llama.cpp", Rank = 0 },
            new() { Id = "llama-3.2-3B", Provider = "llama.cpp", Rank = 1 },
        ];

        var ranked = Fuzzy.Filter(models, "3b", ModelSearch.GetModelSelectorSearchText,
            item => ModelSearch.GetModelSearchPenalty(item.Rank)).Select(model => model.Id).ToList();
        Assert.Equal("llama-3.2-3B", ranked[0]);
    }
}
