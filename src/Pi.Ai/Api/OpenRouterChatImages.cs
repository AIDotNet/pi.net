using System.Text.Json.Nodes;
using Pi.Ai.Auth.OAuth;
using Pi.Ai.Models;
using Pi.Ai.Types;
using Pi.Ai.Utils;

namespace Pi.Ai.Api;

/// <summary>
/// OpenRouter 的 chat completions 图片生成（v1.7.0 及更早的 <c>openrouter-images</c>）。
/// 对应 TS <c>api/openrouter-chat-images.ts</c>：v1.8.0 改名，<c>openrouter-images</c>
/// 改为 <c>POST /images</c>。
/// </summary>
public static class OpenRouterChatImages
{
    /// <summary>请求载荷。对应 TS <c>buildChatParams</c>。</summary>
    public static JsonObject BuildParams(ModelSpec model, ImagesContext context, ImagesOptions? options = null)
    {
        var content = new JsonArray();
        foreach (var item in context.Input)
        {
            switch (item)
            {
                case TextContent text:
                    content.Add(new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = SanitizeUnicode.SanitizeSurrogates(text.Text),
                    });
                    break;
                case ImageContent image:
                    content.Add(new JsonObject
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

        // 模型能输出文本时同时请求两种模态（TS：output.includes("text")）。
        var modalities = new JsonArray("image");
        if (model.Output?.Contains(ModelInput.Text) == true) modalities.Add("text");

        var payload = new JsonObject
        {
            ["model"] = model.Id,
            ["messages"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["content"] = content,
            }),
            ["stream"] = false,
            ["modalities"] = modalities,
        };
        var imageConfig = new JsonObject();
        if (options?.AspectRatio is { Length: > 0 } aspectRatio) imageConfig["aspect_ratio"] = aspectRatio;
        if (options?.Size is { Length: > 0 } size) imageConfig["image_size"] = size;
        if (imageConfig.Count > 0) payload["image_config"] = imageConfig;
        return payload;
    }

    /// <summary>图片生成（chat completions）。对应 TS <c>generateImages</c>。</summary>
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
                client, model, "chat/completions", payload, options, cancellationToken).ConfigureAwait(false);
            return ParseChatResponse(body, model, output);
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

    /// <summary>解析 chat completions 图片响应。对应 TS <c>parseChatResponse</c>。</summary>
    public static AssistantImages ParseChatResponse(JsonObject body, ModelSpec model, AssistantImages output)
    {
        if (body.Str("id") is { Length: > 0 } responseId) output = output with { ResponseId = responseId };

        var usage = OpenRouterImageShared.ParseUsage(body["usage"], model);
        if (usage is not null) output = output with { Usage = usage };

        var choice = (body["choices"] as JsonArray)?[0] as JsonObject;
        if (choice is null)
        {
            return OpenRouterImageShared.Fail(
                output, OpenRouterImageShared.ParseOpenRouterError(body["error"]) ?? "Provider returned no choices");
        }

        var choiceError = OpenRouterImageShared.ParseOpenRouterError(choice["error"])
            ?? OpenRouterImageShared.ParseOpenRouterError(body["error"]);
        if (choiceError is not null) return OpenRouterImageShared.Fail(output, choiceError);

        var finishReason = choice.Str("finish_reason");
        if (finishReason is { Length: > 0 } && finishReason is not ("stop" or "end"))
        {
            var nativeReason = choice.Str("native_finish_reason");
            return OpenRouterImageShared.Fail(
                output,
                nativeReason is { Length: > 0 } && nativeReason != finishReason
                    ? $"Provider finish_reason: {finishReason} (native_finish_reason: {nativeReason})"
                    : $"Provider finish_reason: {finishReason}");
        }

        var outputContent = new List<ContentBlock>();
        var message = choice.Obj("message");
        if (message?.Str("content") is { Length: > 0 } contentText)
        {
            outputContent.Add(new TextContent(contentText));
        }

        foreach (var imageNode in (message?["images"] as JsonArray) ?? [])
        {
            if (imageNode is not JsonObject image) continue;
            var imageUrl = image.Str("image_url") ?? image.Obj("image_url")?.Str("url");
            if (imageUrl is null) continue;
            if (OpenRouterImageShared.ParseDataUrl(imageUrl) is { } parsed) outputContent.Add(parsed);
        }

        return output with { Output = outputContent };
    }
}
