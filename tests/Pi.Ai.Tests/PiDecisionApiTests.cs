using System.Text.Json.Nodes;
using Pi.Ai.Api;
using Pi.Ai.Models;
using Pi.Ai.Types;
using Xunit;

namespace Pi.Ai.Tests;

/// <summary>上游 1.6.0：pi-decision 是决策模型通用协议，请求打到 &lt;baseUrl&gt;/decision。</summary>
public class PiDecisionApiTests
{
    [Fact]
    public void UsesDecisionEndpoint()
    {
        var model = new ModelSpec
        {
            Id = "d", Name = "D", Api = PiDecision.ApiName, Provider = "p",
            BaseUrl = "https://example.test/v1/",
        };
        Assert.Equal("https://example.test/v1/decision",
            PiDecision.Transport.Url(model).ToString());
    }

    [Fact]
    public void IsRegisteredAsClassifierOnlyApi()
    {
        ApiRegistry.RegisterBuiltInApiProviders();
        Assert.NotNull(ApiRegistry.GetApiProvider("pi-decision"));
    }
}

/// <summary>上游 1.7.0：pi-image 使用 &lt;baseUrl&gt;/image 端点。</summary>
public class PiImageApiTests
{
    [Fact]
    public void UsesImageEndpoint()
    {
        var model = new ModelSpec
        {
            Id = "img", Name = "Img", Api = PiImage.ApiName, Provider = "p",
            BaseUrl = "https://example.test/v1",
        };
        Assert.Equal("https://example.test/v1/image", PiImage.Transport.Url(model).ToString());
        ApiRegistry.RegisterBuiltInApiProviders();
        Assert.NotNull(ApiRegistry.GetApiProvider("pi-image"));
    }
}
