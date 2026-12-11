using System.Text;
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
        Pi.Ai.Providers.Images.RegisterBuiltins.RegisterAll();
        Assert.NotNull(ImagesApiRegistry.Get("pi-image"));
    }

    [Fact]
    public async Task GeneratesImagesThroughPostImageEndpoint()
    {
        var model = new ModelSpec
        {
            Id = "img", Name = "Img", Api = PiImage.ApiName, Provider = "p",
            BaseUrl = "https://example.test/v1/", Input = ["text", "image"],
        };
        var handler = new StubImageHandler("""
            {"output":[{"type":"text","text":"ok"},{"type":"image","data":"AAA","mimeType":"image/png"}],"usage":{"input_tokens":10,"output_tokens":2},"responseId":"rid"}
            """);
        using var client = new HttpClient(handler);
        var options = new ImagesOptions
        {
            ApiKey = "k", AspectRatio = "1:1", Size = "1024x1024", SessionId = "sess",
        };

        var result = await PiImage.GenerateImages(
            model, new ImagesContext { Input = [new TextContent("draw a cat")] }, options, client);

        Assert.Equal(ImagesStopReason.Stop, result.StopReason);
        Assert.Equal("rid", result.ResponseId);
        Assert.NotNull(result.Usage);
        Assert.Contains(result.Output, block => block is TextContent { Text: "ok" });
        Assert.Contains(result.Output, block => block is ImageContent { Data: "AAA", MimeType: "image/png" });
        Assert.Equal("https://example.test/v1/image", handler.LastRequestUri);
        Assert.Contains("\"model\":\"img\"", handler.LastBody);
        Assert.Contains("\"aspectRatio\":\"1:1\"", handler.LastBody);
        Assert.Contains("\"sessionId\":\"sess\"", handler.LastBody);
    }

    [Fact]
    public async Task ProviderErrorBecomesErrorResult()
    {
        var model = new ModelSpec
        {
            Id = "img", Name = "Img", Api = PiImage.ApiName, Provider = "p",
            BaseUrl = "https://example.test/v1", Input = ["text"],
        };
        using var client = new HttpClient(new StubImageHandler(
            """{"error":{"message":"not allowed"}}""", System.Net.HttpStatusCode.BadRequest));

        var result = await PiImage.GenerateImages(
            model, new ImagesContext { Input = [new TextContent("hi")] },
            new ImagesOptions { ApiKey = "k" }, client);

        Assert.Equal(ImagesStopReason.Error, result.StopReason);
        Assert.Contains("not allowed", result.ErrorMessage);
    }

    private sealed class StubImageHandler(string body,
        System.Net.HttpStatusCode status = System.Net.HttpStatusCode.OK) : HttpMessageHandler
    {
        public string? LastRequestUri { get; private set; }
        public string LastBody { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequestUri = request.RequestUri?.ToString();
            LastBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
        }
    }
}
