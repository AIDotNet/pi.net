using Pi.Agent.Types;
using Pi.Ai.Types;
using Pi.CodingAgent.Core;
using Xunit;

namespace Pi.CodingAgent.Tests;

/// <summary>
/// 上游 v1.10.0 的 coding-agent 叶子修复：
/// - #13024 cache miss 按实际服务模型（responseModel）比较；
/// - radius 默认模型改为 deepseek-v4.1-flash。
/// </summary>
public class V110CodingAgentFixTests
{
    private static SessionMessageEntry Entry(AssistantMessage message) => new()
    {
        Id = "x",
        ParentId = null,
        Timestamp = "",
        Message = message,
    };

    private static AssistantMessage Assistant(
        string model, string? responseModel, long cacheRead, long input, long cacheWrite, long timestamp)
        => new(
            Content: [],
            StopReason: StopReason.Stop,
            UsageStats: new Usage(input, 10, cacheRead, cacheWrite)
            {
                TotalTokens = 0,
                Cost = UsageCost.Zero,
            },
            Model: model,
            Api: "anthropic-messages",
            Provider: "test",
            Timestamp: timestamp)
        {
            ResponseModel = responseModel,
        };

    [Fact]
    public void CacheMiss_ComparesServedModelIdNotConfiguredId()
    {
        // 上一回合缓存预热记录的是服务返回的模型 ID（claude-opus-5-5），
        // 本回合配置的 ID 写法不同（claude-opus-5.5），不应误报「切模型」。
        var warm = Assistant("configured-a", "served-a", cacheRead: 0, input: 0, cacheWrite: 100_000, timestamp: 0);
        var miss = Assistant("configured-b", "served-a", cacheRead: 0, input: 110_000, cacheWrite: 0, timestamp: 60_000);
        var misses = CacheStats.CollectCacheMisses([Entry(warm), Entry(miss)], new PriceSource());
        var found = Assert.Single(misses);
        Assert.False(found.Value.ModelChanged);
    }

    [Fact]
    public void CacheMiss_StillDetectsRealModelSwitch()
    {
        var warm = Assistant("configured-a", "served-a", cacheRead: 0, input: 0, cacheWrite: 100_000, timestamp: 0);
        var miss = Assistant("configured-b", "served-b", cacheRead: 0, input: 110_000, cacheWrite: 0, timestamp: 60_000);
        var misses = CacheStats.CollectCacheMisses([Entry(warm), Entry(miss)], new PriceSource());
        Assert.True(Assert.Single(misses).Value.ModelChanged);
    }

    [Fact]
    public void RadiusDefaultModel_IsDeepSeekV41Flash()
    {
        Assert.Equal("deepseek-v4.1-flash",
            Assert.Single(ModelResolver.DefaultModelPerProvider, pair => pair.Key == "radius").Value);
    }

    private sealed class PriceSource : CacheStats.IModelPriceSource
    {
        public CacheStats.ModelPriceQuote? GetModel(string provider, string modelId)
            => new() { Cost = new CacheStats.ModelPriceQuoteCost { CacheRead = 0 } };
    }
}
