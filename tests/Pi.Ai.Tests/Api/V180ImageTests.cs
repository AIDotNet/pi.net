using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Pi.Ai.Api;
using Pi.Ai.Models;
using Pi.Ai.Tests.Auth;
using Pi.Ai.Types;
using Pi.Ai.Utils;
using Xunit;

namespace Pi.Ai.Tests.Api;

/// <summary>v1.8.0 图片协议：openrouter-images 改为 POST /images，chat 端点为 openrouter-chat-images。</summary>
public class V180ImageTests
{
    private static ModelSpec PostImagesModel() => new()
    {
        Id = "openrouter/gpt-image-2", Name = "GPT Image 2", Api = "openrouter-images",
        Provider = "openrouter", BaseUrl = "https://openrouter.ai/api/v1",
        Input = ["text", "image"], Output = ["image"], Type = ModelType.Image,
        Cost = new ModelCostRates(0.3, 2.5, ImageOutput: 8),
    };

    [Fact]
    public void PostImagesBuildsPromptAndReferences()
    {
        var payload = OpenRouterImages.BuildParams(PostImagesModel(),
            new ImagesContext
            {
                Input =
                [
                    new TextContent("a cat"),
                    new ImageContent("QUJD", "image/png"),
                ],
            },
            new ImagesOptions { AspectRatio = "4:3", Size = "2K" });

        Assert.Equal("a cat", payload.Str("prompt"));
        Assert.Equal("b64_json", payload.Str("response_format"));
        Assert.Equal("4:3", payload.Str("aspect_ratio"));
        Assert.Equal("2K", payload.Str("resolution"));
        var reference = payload["input_references"]!.AsArray().Single()!.AsObject();
        Assert.Equal("image_url", reference.Str("type"));
        Assert.Equal("data:image/png;base64,QUJD", reference.Obj("image_url")!.Str("url"));
    }

    [Fact]
    public async Task PostImagesParsesInlineDataAndDirectCost()
    {
        var handler = new FakeHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(new JsonObject
            {
                ["data"] = new JsonArray(
                    new JsonObject { ["b64_json"] = "data:image/webp;base64,QUJD" },
                    new JsonObject { ["b64_json"] = "QUJD", ["media_type"] = "image/png" }),
                ["usage"] = new JsonObject { ["cost"] = 0.02 },
            }.ToJsonString(), Encoding.UTF8, "application/json"),
        });
        var result = await OpenRouterImages.GenerateImages(
            PostImagesModel(), new ImagesContext { Input = [new TextContent("a cat")] },
            new ImagesOptions { ApiKey = "key" }, new HttpClient(handler));

        Assert.Equal(ImagesStopReason.Stop, result.StopReason);
        var images = result.Output.OfType<ImageContent>().ToList();
        Assert.Equal(2, images.Count);
        Assert.Equal("image/webp", images[0].MimeType);
        Assert.Equal("image/png", images[1].MimeType);
        Assert.Equal(0.02, result.Usage!.Cost.Total, 12);
        Assert.True(result.Usage.Cost.TotalFromProvider);

        var request = handler.Requests.Single();
        Assert.Equal("https://openrouter.ai/api/v1/images", request.Url);
        var body = JsonNode.Parse(request.Body!)!.AsObject();
        Assert.Equal("a cat", body.Str("prompt"));
    }

    [Fact]
    public async Task PostImagesRejectsEmptyDataAndMissingMediaType()
    {
        var empty = new FakeHttpHandler(_ => Ok(new JsonObject { ["data"] = new JsonArray() }));
        var result = await OpenRouterImages.GenerateImages(PostImagesModel(),
            new ImagesContext { Input = [new TextContent("x")] }, new ImagesOptions { ApiKey = "key" },
            new HttpClient(empty));
        Assert.Equal(ImagesStopReason.Error, result.StopReason);
        Assert.Equal("Provider returned no images", result.ErrorMessage);

        var untyped = new FakeHttpHandler(_ => Ok(new JsonObject
        {
            ["data"] = new JsonArray(new JsonObject { ["b64_json"] = "QUJD" }),
        }));
        var result2 = await OpenRouterImages.GenerateImages(PostImagesModel(),
            new ImagesContext { Input = [new TextContent("x")] }, new ImagesOptions { ApiKey = "key" },
            new HttpClient(untyped));
        Assert.Equal(ImagesStopReason.Error, result2.StopReason);
        Assert.Contains("without a media type", result2.ErrorMessage);
    }

    [Fact]
    public async Task PostImagesRequiresTextPrompt()
    {
        var result = await OpenRouterImages.GenerateImages(PostImagesModel(),
            new ImagesContext { Input = [new ImageContent("QUJD", "image/png")] },
            new ImagesOptions { ApiKey = "key" });
        Assert.Equal(ImagesStopReason.Error, result.StopReason);
        Assert.Contains("requires a text prompt", result.ErrorMessage);
    }

    private static HttpResponseMessage Ok(JsonObject body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
    };
}
