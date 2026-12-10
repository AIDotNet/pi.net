using System.Text.Json.Nodes;
using Pi.Ai.Api;
using Pi.Ai.Models;
using Xunit;

namespace Pi.Ai.Tests;

/// <summary>上游 1.6.1 #12429：thinking off 不被支持时改用最低受支持档位，避免 HTTP 400。</summary>
public class ThinkingOffFallbackTests
{
    private static ModelSpec Model(bool declareLow) => new()
    {
        Id = "m", Name = "M", Api = "anthropic-messages", Provider = "p", BaseUrl = "",
        ThinkingLevelMap = declareLow
            ? ThinkingLevelMap.FromJsonObject(new JsonObject { ["low"] = "low", ["high"] = "high" })
            : ThinkingLevelMap.FromJsonObject(new JsonObject { ["high"] = "high" }),
    };

    [Fact]
    public void FallsBackToLowestSupportedLevel()
    {
        Assert.Equal("low", AnthropicMessages.MapThinkingLevelToEffort(Model(true), "off"));
    }

    [Fact]
    public void FallsBackToHighWhenOnlyHighIsMapped()
    {
        Assert.Equal("high", AnthropicMessages.MapThinkingLevelToEffort(Model(false), "off"));
    }

    [Fact]
    public void ExplicitMappingStillWins()
    {
        var model = Model(true) with
        {
            ThinkingLevelMap = ThinkingLevelMap.FromJsonObject(new JsonObject { ["off"] = "none", ["low"] = "low" }),
        };
        Assert.Equal("none", AnthropicMessages.MapThinkingLevelToEffort(model, "off"));
    }
}
