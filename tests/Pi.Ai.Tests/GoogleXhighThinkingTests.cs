using System.Text.Json.Nodes;
using Pi.Ai.Api;
using Pi.Ai.Models;
using Xunit;

namespace Pi.Ai.Tests;

/// <summary>上游 1.6.1：Gemini 4 Hydrogen/Neon 支持 xhigh 思考档位。</summary>
public class GoogleXhighThinkingTests
{
    private static ModelSpec Gemini4() => new()
    {
        Id = "gemini-4-hydrogen", Name = "Gemini 4 Hydrogen", Api = "google-generative-ai",
        Provider = "google", BaseUrl = "",
        ThinkingLevelMap = ThinkingLevelMap.FromJsonObject(new JsonObject
        {
            ["low"] = "low", ["medium"] = "medium", ["high"] = "high", ["xhigh"] = "xhigh",
        }),
    };

    [Fact]
    public void XhighIsARecognizedGoogleLevel()
    {
        Assert.Contains("XHIGH", GoogleShared.GoogleApiThinkingLevels);
        Assert.Equal("XHIGH", GoogleShared.ToGoogleThinkingLevel("xhigh"));
        Assert.Equal("xhigh", GoogleShared.ResolveGoogleThinkingLevel(Gemini4(), "xhigh"));
    }
}
