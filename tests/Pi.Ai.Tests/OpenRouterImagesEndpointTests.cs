using System.Text.Json.Nodes;
using Pi.Ai.Api;
using Pi.Ai.Models;
using Pi.Ai.Types;
using Xunit;

namespace Pi.Ai.Tests;

/// <summary>上游 1.8.0：openrouter-images 走 POST &lt;baseUrl&gt;/images 并解析 b64_json。</summary>
public class OpenRouterImagesEndpointTests
{
    private static ModelSpec Model() => new()
    {
        Id = "image-model", Name = "Image", Api = OpenRouterImagesEndpoint.ApiName,
        Provider = "openrouter", BaseUrl = "https://openrouter.ai/api/v1",
    };

    [Fact]
    public void PostsToImagesEndpoint()
        => Assert.Equal("https://openrouter.ai/api/v1/images",
            OpenRouterImagesEndpoint.Url(Model()).ToString());

    [Fact]
    public void BuildsParamsWithAspectRatioAndSize()
    {
        var context = new ImagesContext { Input = [new TextContent("a cat")] };
        var payload = OpenRouterImagesEndpoint.BuildParams(Model(), context,
            new ImagesOptions { AspectRatio = "1:1", Size = "1024x1024" });

        Assert.Equal("image-model", payload["model"]!.GetValue<string>());
        Assert.Equal("a cat", payload["prompt"]!.GetValue<string>());
        Assert.Equal("b64_json", payload["response_format"]!.GetValue<string>());
        Assert.Equal("1:1", payload["aspect_ratio"]!.GetValue<string>());
        Assert.Equal("1024x1024", payload["resolution"]!.GetValue<string>());
    }

    [Fact]
    public void ParsesInlineAndTypedImages()
    {
        var body = JsonNode.Parse("""
            {"data":[{"b64_json":"data:image/png;base64,AAAA"},{"b64_json":"BBBB","media_type":"image/webp"}]}
            """)!.AsObject();
        var (images, error) = OpenRouterImagesEndpoint.ParseImages(body);
        Assert.Null(error);
        Assert.Equal(2, images.Count);
        Assert.IsType<string>(images[0]);
        var typed = Assert.IsType<OpenRouterImagesEndpoint.ImageData>(images[1]);
        Assert.Equal("image/webp", typed.MimeType);
    }

    [Fact]
    public void RejectsImagesWithoutMediaType()
    {
        var body = JsonNode.Parse("""{"data":[{"b64_json":"BBBB"}]}""")!.AsObject();
        var (_, error) = OpenRouterImagesEndpoint.ParseImages(body);
        Assert.Equal("Provider returned an image without a media type", error);
    }
}
