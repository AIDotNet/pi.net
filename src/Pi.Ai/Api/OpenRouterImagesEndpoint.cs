using System.Text.Json.Nodes;
using Pi.Ai.Models;
using Pi.Ai.Types;
using Pi.Ai.Utils;

namespace Pi.Ai.Api;

/// <summary>
/// 上游 1.8.0：OpenRouter 图片模型的 <c>POST &lt;baseUrl&gt;/images</c> 端点（区别于
/// <c>openrouter-chat-images</c> 的 chat/completions 路径）。对应 TS <c>api/openrouter-images.ts</c>。
/// </summary>
public static class OpenRouterImagesEndpoint
{
    /// <summary>该端点的 API 名。</summary>
    public const string ApiName = "openrouter-images";

    /// <summary>请求 URL。</summary>
    public static Uri Url(ModelSpec model) => new($"{model.BaseUrl.TrimEnd('/')}/images");

    /// <summary>请求体：prompt + response_format=b64_json，可选 aspect_ratio / resolution / input_references。</summary>
    public static JsonObject BuildParams(ModelSpec model, ImagesContext context, ImagesOptions? options)
    {
        var promptParts = context.Input.OfType<TextContent>()
            .Select(text => Utils.SanitizeUnicode.SanitizeSurrogates(text.Text));
        var prompt = string.Join("\n\n", promptParts).Trim();
        if (prompt.Length == 0)
            throw new InvalidOperationException("Image generation request requires a text prompt");

        var payload = new JsonObject
        {
            ["model"] = model.Id,
            ["prompt"] = prompt,
            ["response_format"] = "b64_json",
        };
        if (!string.IsNullOrEmpty(options?.AspectRatio)) payload["aspect_ratio"] = options.AspectRatio;
        if (!string.IsNullOrEmpty(options?.Size)) payload["resolution"] = options.Size;

        var references = new JsonArray();
        foreach (var image in context.Input.OfType<ImageContent>())
        {
            references.Add(new JsonObject
            {
                ["type"] = "image_url",
                ["image_url"] = new JsonObject { ["url"] = $"data:{image.MimeType};base64,{image.Data}" },
            });
        }
        if (references.Count > 0) payload["input_references"] = references;
        return payload;
    }

    /// <summary>
    /// 解析 data[] 中的 b64_json；data URL 直接保留，否则需带 media_type。无图片/无类型时返回失败原因。
    /// </summary>
    public static (IReadOnlyList<object> Images, string? Error) ParseImages(JsonObject body)
    {
        if (body["error"] is JsonObject error && error.Str("message") is { } errorMessage)
            return (Array.Empty<object>(), errorMessage);
        if (body["data"] is not JsonArray data || data.Count == 0)
            return (Array.Empty<object>(), "Provider returned no images");

        var images = new List<object>();
        foreach (var item in data)
        {
            if (item is not JsonObject obj || obj.Str("b64_json") is not { Length: > 0 } encoded) continue;
            if (encoded.StartsWith("data:", StringComparison.Ordinal))
            {
                images.Add(encoded);
                continue;
            }
            var mimeType = obj.Str("media_type")?.Trim();
            if (string.IsNullOrEmpty(mimeType))
                return (Array.Empty<object>(), "Provider returned an image without a media type");
            images.Add(new ImageData(mimeType!, encoded));
        }
        return images.Count > 0
            ? (images, null)
            : (Array.Empty<object>(), "Provider returned no inline image data");
    }

    /// <summary>非 data URL 的图片负载。</summary>
    public sealed record ImageData(string MimeType, string Data);
}
