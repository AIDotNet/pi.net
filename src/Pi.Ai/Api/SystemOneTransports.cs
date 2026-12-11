using System.Text.Json.Nodes;
using Pi.Ai.Auth.OAuth;
using Pi.Ai.Models;
using Pi.Ai.Utils;
using Pi.Ai.Types;

namespace Pi.Ai.Api;

/// <summary>
/// Cloudflare Workers AI System One 分类（REST `POST /accounts/{account}/ai/run`）。
/// 对应 TS <c>api/cloudflare-workers-ai-system-one.ts</c>：第三方模型（typesafe/jev）
/// 返回 {success, result:{state,result:{answers,usage}}}，Cloudflare 自有模型（@cf/clef）
/// 直接返回 {success, result:{answers,usage}}。
/// </summary>
public static class CloudflareWorkersAiSystemOne
{
    private const string Label = "Cloudflare Workers AI";

    /// <summary>分类器 API 名。</summary>
    public const string ApiName = "cloudflare-workers-ai-system-one";

    /// <summary>该传输实例。对应 TS <c>transport</c>。</summary>
    public static readonly SystemOneTransport Transport = new()
    {
        Api = ApiName,
        Label = Label,
        // Clef 用 images 列表（data URL），TypeSafe 的模型用 assets 且不需要 opt-in 头。目录会显式设
        // compat.imageInput；这里的模型 id 判断只兜住没设 compat 的模型。
        DetectCompat = model => new SystemOneCompat
        {
            ImageInput = model.Id.StartsWith("@cf/cloudflare/clef", StringComparison.Ordinal)
                ? SystemOneImageInput.Images
                : SystemOneImageInput.Assets,
            SendImageOptInHeader = false,
        },
        Url = model => new Uri($"{model.BaseUrl.TrimEnd('/')}/run"),
        Payload = (model, request) => new JsonObject
        {
            ["model"] = model.Id,
            ["input"] = request.ToJsonObject(),
        },
        Output = body =>
        {
            if (body.Bool("success") == false)
            {
                throw CloudflareErrorMessage(body["errors"]);
            }
            if (body["result"] is not JsonObject result)
            {
                throw new InvalidOperationException($"{Label} returned an unexpected response");
            }
            if (result.Has("answers")) return result;
            if (result.Str("state") != "Completed")
            {
                throw new InvalidOperationException(
                    $"{Label} run did not complete (state: {result.Str("state") ?? "unknown"})");
            }
            if (result["result"] is not JsonObject nested)
            {
                throw new InvalidOperationException($"{Label} returned an unexpected response");
            }
            return nested;
        },
    };

    /// <summary>分类入口。对应 TS <c>classify</c>。</summary>
    public static Task<ClassifierResult> ClassifyAsync(
        ModelSpec model, ClassifierContext context, ClassifierOptions? options,
        System.Net.Http.HttpClient? httpClient = null, CancellationToken cancellationToken = default)
        => SystemOne.ClassifyAsync(Transport, model, context, options, httpClient, cancellationToken);

    private static Exception CloudflareErrorMessage(JsonNode? errors)
    {
        if (errors is System.Text.Json.Nodes.JsonArray array)
        {
            var messages = array.OfType<JsonObject>()
                .Select(error => error.Str("message"))
                .Where(message => message is not null)
                .Cast<string>()
                .ToList();
            if (messages.Count > 0)
            {
                return new InvalidOperationException($"{Label} error: {string.Join("; ", messages)}");
            }
        }
        return new InvalidOperationException($"{Label} request failed");
    }
}

/// <summary>
/// TypeSafe 原生 System One 协议（OpenRouter 转发同一协议，仅 baseUrl 不同）。
/// 对应 TS <c>api/typesafe-system-one.ts</c>。
/// </summary>
public static class TypesafeSystemOne
{
    /// <summary>分类器 API 名。</summary>
    public const string ApiName = "typesafe-system-one";

    /// <summary>该传输实例。对应 TS <c>transport</c>。</summary>
    public static readonly SystemOneTransport Transport = new()
    {
        Api = ApiName,
        Label = "System One API",
        // OpenRouter 按 provider id 识别（baseUrl 覆盖也挡不住），或按主机名识别（覆盖区域端点）。
        // OpenRouter 会静默丢弃 assets，只认状态里的 image_url 片段。
        DetectCompat = model => model.Provider == "openrouter"
            || model.BaseUrl.Contains("openrouter.ai", StringComparison.Ordinal)
                ? new SystemOneCompat
                {
                    ImageInput = SystemOneImageInput.StateImageUrls,
                    SendImageOptInHeader = false,
                }
                : new SystemOneCompat
                {
                    ImageInput = SystemOneImageInput.Assets,
                    SendImageOptInHeader = true,
                },
        Url = model => new Uri($"{model.BaseUrl.TrimEnd('/')}/systemone"),
        Payload = (model, request) =>
        {
            // TS 是 `{ model: model.id, ...request }`：model 在前，其余按 wire 顺序展开。
            var payload = new JsonObject { ["model"] = model.Id };
            foreach (var (key, value) in request.ToJsonObject()) payload[key] = value?.DeepClone();
            return payload;
        },
        Output = body => body
            ?? throw new InvalidOperationException("System One API returned an unexpected response"),
    };

    /// <summary>分类入口。对应 TS <c>classify</c>。</summary>
    public static Task<ClassifierResult> ClassifyAsync(
        ModelSpec model, ClassifierContext context, ClassifierOptions? options,
        System.Net.Http.HttpClient? httpClient = null, CancellationToken cancellationToken = default)
        => SystemOne.ClassifyAsync(Transport, model, context, options, httpClient, cancellationToken);
}

/// <summary>
/// 上游 1.6.0：pi-decision —— 决策模型的通用协议（<c>POST &lt;baseUrl&gt;/decision</c>），
/// 与 pi-messages 类似但承载分类请求。对应 TS <c>api/pi-decision.ts</c>。
/// </summary>
public static class PiDecision
{
    public const string ApiName = "pi-decision";

    public static readonly SystemOneTransport Transport = new()
    {
        Api = ApiName,
        Label = "pi-decision",
        DetectCompat = model => new SystemOneCompat
        {
            ImageInput = SystemOneImageInput.StateImageUrls,
            SendImageOptInHeader = false,
        },
        Url = model => new Uri($"{model.BaseUrl.TrimEnd('/')}/decision"),
        Payload = (model, request) =>
        {
            var payload = new JsonObject { ["model"] = model.Id };
            foreach (var (key, value) in request.ToJsonObject()) payload[key] = value?.DeepClone();
            return payload;
        },
        Output = body => body
            ?? throw new InvalidOperationException("pi-decision returned an unexpected response"),
    };

    public static Task<ClassifierResult> ClassifyAsync(
        ModelSpec model, ClassifierContext context, ClassifierOptions? options,
        System.Net.Http.HttpClient? httpClient = null, CancellationToken cancellationToken = default)
        => SystemOne.ClassifyAsync(Transport, model, context, options, httpClient, cancellationToken);
}

/// <summary>
/// 上游 1.7.0：pi-image —— 图片模型的通用协议（<c>POST &lt;baseUrl&gt;/image</c>），
/// 与 pi-messages/pi-decision 同构。对应 TS <c>api/pi-image.ts</c>。
/// </summary>
public static class PiImage
{
    public const string ApiName = "pi-image";

    public static readonly SystemOneTransport Transport = new()
    {
        Api = ApiName,
        Label = "pi-image",
        DetectCompat = model => new SystemOneCompat
        {
            ImageInput = SystemOneImageInput.StateImageUrls,
            SendImageOptInHeader = false,
        },
        Url = model => new Uri($"{model.BaseUrl.TrimEnd('/')}/image"),
        Payload = (model, request) =>
        {
            var payload = new JsonObject { ["model"] = model.Id };
            foreach (var (key, value) in request.ToJsonObject()) payload[key] = value?.DeepClone();
            return payload;
        },
        Output = body => body
            ?? throw new InvalidOperationException("pi-image returned an unexpected response"),
    };

    /// <summary>
    /// 上游 1.7.0：pi-image 的图片生成（<c>POST &lt;baseUrl&gt;/image</c>）。
    /// 线格式：<c>{ model, context: { input }, options? }</c> → <c>{ output, usage?, responseId? }</c>。
    /// </summary>
    public static async Task<AssistantImages> GenerateImages(
        ModelSpec model, ImagesContext context, ImagesOptions? options,
        System.Net.Http.HttpClient? httpClient = null, CancellationToken cancellationToken = default)
    {
        var result = new AssistantImages
        {
            Api = model.Api, Provider = model.Provider, Model = model.Id, Output = [],
        };
        try
        {
            if (model.Api != ApiName) throw new InvalidOperationException($"Unsupported image API: {model.Api}");
            if (context.Input.Any(block => block is ImageContent) && !model.Input.Contains("image"))
            {
                throw new InvalidOperationException($"{ApiName} model {model.Id} does not support image input");
            }

            var input = new JsonArray();
            foreach (var block in context.Input)
            {
                switch (block)
                {
                    case TextContent text:
                        input.Add(new JsonObject { ["type"] = "text", ["text"] = text.Text });
                        break;
                    case ImageContent image:
                        input.Add(new JsonObject
                        {
                            ["type"] = "image", ["data"] = image.Data, ["mimeType"] = image.MimeType,
                        });
                        break;
                }
            }

            var wireOptions = new JsonObject();
            if (!string.IsNullOrEmpty(options?.AspectRatio)) wireOptions["aspectRatio"] = options!.AspectRatio;
            if (!string.IsNullOrEmpty(options?.Size)) wireOptions["size"] = options!.Size;
            if (!string.IsNullOrEmpty(options?.SessionId)) wireOptions["sessionId"] = options!.SessionId;
            if (options?.Metadata is { } metadata) wireOptions["metadata"] = metadata.DeepClone();

            var payload = new JsonObject
            {
                ["model"] = model.Id,
                ["context"] = new JsonObject { ["input"] = input },
            };
            if (wireOptions.Count > 0) payload["options"] = wireOptions;
            if (options?.OnPayload is { } onPayload)
            {
                payload = await onPayload(payload, model).ConfigureAwait(false) ?? payload;
            }

            var apiKey = options?.ApiKey;
            if (string.IsNullOrEmpty(apiKey))
            {
                throw new InvalidOperationException($"No API key for provider: {model.Provider}");
            }

            var headers = new Dictionary<string, string?>
            {
                ["authorization"] = $"Bearer {apiKey}",
            };
            if (model.Extra?["headers"] is JsonObject modelHeaders)
            {
                foreach (var (key, value) in modelHeaders)
                {
                    headers[key] = value is JsonValue { } primitive && primitive.TryGetValue<string>(out var text)
                        ? text : null;
                }
            }
            if (options?.Headers is { } optionHeaders)
            {
                foreach (var (key, value) in optionHeaders) headers[key] = value;
            }

            var signal = options?.Signal ?? default;
            var client = httpClient ?? OAuthHttp.Shared;
            var response = await ProviderRetry.RetryAsync(async () =>
            {
                using var perCallCts = CancellationTokenSource.CreateLinkedTokenSource(signal, cancellationToken);
                if (options?.TimeoutMs is { } timeout) perCallCts.CancelAfter(timeout);
                using var request = new System.Net.Http.HttpRequestMessage(
                    System.Net.Http.HttpMethod.Post, $"{model.BaseUrl.TrimEnd('/')}/image")
                {
                    Content = new System.Net.Http.StringContent(payload.ToJsonString(),
                        System.Text.Encoding.UTF8, "application/json"),
                };
                foreach (var (key, value) in headers)
                {
                    if (value is not null) request.Headers.TryAddWithoutValidation(key, value);
                }
                var httpResponse = await client.SendAsync(request, perCallCts.Token).ConfigureAwait(false);
                if (!httpResponse.IsSuccessStatusCode)
                {
                    var errorBody = await httpResponse.Content.ReadAsStringAsync(perCallCts.Token)
                        .ConfigureAwait(false);
                    throw new ProviderHttpException(
                        (int)httpResponse.StatusCode, errorBody,
                        headers: httpResponse.Headers.ToDictionary(
                            kv => kv.Key, kv => string.Join(",", kv.Value), StringComparer.OrdinalIgnoreCase));
                }
                return httpResponse;
            }, new ProviderRetryOptions
            {
                MaxRetries = options?.MaxRetries,
                MaxRetryDelayMs = options?.MaxRetryDelayMs,
                Signal = signal,
            }).ConfigureAwait(false);

            if (options?.OnResponse is { } onResponse)
            {
                await onResponse(new ProviderResponse
                {
                    Status = (int)response.StatusCode,
                    Headers = response.Headers.ToDictionary(
                        kv => kv.Key, kv => string.Join(",", kv.Value), StringComparer.OrdinalIgnoreCase),
                }, model).ConfigureAwait(false);
            }

            var body = JsonNode.Parse(
                await response.Content.ReadAsStringAsync(signal).ConfigureAwait(false)) as JsonObject
                ?? throw new InvalidOperationException("pi-image returned an unexpected response");
            if (body["error"] is JsonObject error && error.Str("message") is { } message)
            {
                throw new InvalidOperationException(message);
            }
            if (body["output"] is not JsonArray blocks)
            {
                throw new InvalidOperationException("pi-image returned an unexpected response");
            }

            var content = new List<ContentBlock>();
            foreach (var item in blocks)
            {
                if (item is not JsonObject block) continue;
                switch (block.Str("type"))
                {
                    case "text":
                        if (block.Str("text") is { } text) content.Add(new TextContent(text));
                        break;
                    case "image":
                        if (block.Str("data") is { } data && block.Str("mimeType") is { } mimeType)
                        {
                            content.Add(new ImageContent(data, mimeType));
                        }
                        break;
                }
            }

            return result with
            {
                Output = content,
                ResponseId = body.Str("responseId"),
                Usage = SystemOne.ParseUsage(body["usage"], model),
            };
        }
        catch (Exception error)
        {
            return result with
            {
                Output = [],
                StopReason = options is { Signal.IsCancellationRequested: true }
                    ? ImagesStopReason.Aborted
                    : ImagesStopReason.Error,
                ErrorMessage = ProviderError.Format(ProviderError.Normalize(error)),
            };
        }
    }
}
