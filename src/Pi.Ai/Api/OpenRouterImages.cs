using System.Text.Json.Nodes;
using Pi.Ai.Auth.OAuth;
using Pi.Ai.Models;
using Pi.Ai.Types;
using Pi.Ai.Utils;

namespace Pi.Ai.Api;

/// <summary>
/// OpenRouter 的 <c>POST /api/v1/images</c> 图片生成。对应 TS
/// <c>api/openrouter-images.ts</c>（v1.8.0 起 <c>openrouter-images</c> 指该端点；
/// chat completions 图片改名 <c>openrouter-chat-images</c>）。
/// </summary>
public static class OpenRouterImages
{
    /// <summary>请求载荷。对应 TS <c>buildParams</c>：文本拼成 prompt，图片作为 input_references。</summary>
    public static JsonObject BuildParams(ModelSpec model, ImagesContext context, ImagesOptions? options = null)
    {
        var promptParts = new List<string>();
        var inputReferences = new JsonArray();
        foreach (var item in context.Input)
        {
            switch (item)
            {
                case TextContent text:
                    promptParts.Add(SanitizeUnicode.SanitizeSurrogates(text.Text));
                    break;
                case ImageContent image:
                    inputReferences.Add(new JsonObject
                    {
                        ["type"] = "image_url",
                        ["image_url"] = new JsonObject
                        {
                            ["url"] = $"data:{image.MimeType};base64,{image.Data}",
                        },
                    });
                    break;
            }
        }
        var prompt = string.Join("\n\n", promptParts).Trim();
        if (prompt.Length == 0)
        {
            throw new InvalidOperationException("Image generation request requires a text prompt");
        }

        var payload = new JsonObject
        {
            ["model"] = model.Id,
            ["prompt"] = prompt,
            ["response_format"] = "b64_json",
        };
        if (options?.AspectRatio is { Length: > 0 } aspectRatio) payload["aspect_ratio"] = aspectRatio;
        if (options?.Size is { Length: > 0 } size) payload["resolution"] = size;
        if (inputReferences.Count > 0) payload["input_references"] = inputReferences;
        return payload;
    }

    /// <summary>图片生成（POST /images）。对应 TS <c>generateImages</c>。</summary>
    public static async Task<AssistantImages> GenerateImages(
        ModelSpec model, ImagesContext context, ImagesOptions? options,
        HttpClient? httpClient = null, CancellationToken cancellationToken = default)
    {
        var output = new AssistantImages
        {
            Api = model.Api,
            Provider = model.Provider,
            Model = model.Id,
            Output = [],
            StopReason = ImagesStopReason.Stop,
        };

        try
        {
            var payload = BuildParams(model, context, options);
            // 图片按完成张数计费：默认不自动重试。
            options = (options ?? new ImagesOptions()) with { MaxRetries = options?.MaxRetries ?? 0 };
            var client = httpClient ?? OAuthHttp.Shared;
            var body = await OpenRouterImageShared.PostAsync(
                client, model, "images", payload, options, cancellationToken).ConfigureAwait(false);
            return ParseResponse(body, model, output);
        }
        catch (Exception error)
        {
            return output with
            {
                StopReason = options is { Signal.IsCancellationRequested: true }
                    ? ImagesStopReason.Aborted
                    : ImagesStopReason.Error,
                ErrorMessage = ProviderError.Format(ProviderError.Normalize(error)),
            };
        }
    }

    /// <summary>解析 <c>POST /images</c> 响应。对应 TS <c>parseResponse</c>。</summary>
    public static AssistantImages ParseResponse(JsonObject body, ModelSpec model, AssistantImages output)
    {
        var usage = OpenRouterImageShared.ParseUsage(body["usage"], model, allowDirectCostWithoutByok: true);
        if (usage is not null) output = output with { Usage = usage };

        var responseError = OpenRouterImageShared.ParseOpenRouterError(body["error"]);
        if (responseError is not null) return OpenRouterImageShared.Fail(output, responseError);

        if (body["data"] is not JsonArray { Count: > 0 } data)
        {
            return OpenRouterImageShared.Fail(output, "Provider returned no images");
        }

        var images = new List<ContentBlock>();
        foreach (var item in data)
        {
            if (item is not JsonObject image || image.Str("b64_json") is not { Length: > 0 } b64) continue;
            var dataUrl = OpenRouterImageShared.ParseDataUrl(b64);
            if (dataUrl is not null)
            {
                images.Add(dataUrl);
                continue;
            }
            // OpenRouter 无法判断格式时不带 media_type；猜一个会给图片打错标签。
            var mimeType = image.Str("media_type")?.Trim() ?? "";
            if (mimeType.Length == 0)
            {
                return OpenRouterImageShared.Fail(output, "Provider returned an image without a media type");
            }
            images.Add(new ImageContent(b64, mimeType));
        }

        if (images.Count == 0)
        {
            return OpenRouterImageShared.Fail(output, "Provider returned no inline image data");
        }
        return output with { Output = images };
    }
}
