using System.Text;
using System.Text.Json.Nodes;
using Pi.Ai.Auth.OAuth;
using Pi.Ai.Models;
using Pi.Ai.Types;
using Pi.Ai.Utils;

namespace Pi.Ai.Api;

/// <summary>
/// OpenRouter 图片 API 的公共部分：错误信封、data URL、用量解析与请求发送。
/// 对应 TS <c>api/openrouter-images-shared.ts</c>（v1.8.0 抽出，chat 与 POST /images 共用）。
/// </summary>
public static class OpenRouterImageShared
{
    /// <summary>把输出改成错误结果。对应 TS <c>failImageResult</c>。</summary>
    public static AssistantImages Fail(AssistantImages output, string message)
        => output with { StopReason = ImagesStopReason.Error, ErrorMessage = message };

    /// <summary>合法计数：有限且非负，否则 0。对应 TS <c>finiteNonNegative</c>。</summary>
    public static double FiniteNonNegative(JsonNode? value)
        => TryNumber(value) is { } number && double.IsFinite(number) && number >= 0 ? number : 0;

    /// <summary>读数值节点：程序内构造的 JsonValue 可能是装箱 int/long。</summary>
    private static double? TryNumber(JsonNode? value)
    {
        if (value is not JsonValue node) return null;
        if (node.TryGetValue<double>(out var d)) return d;
        if (node.TryGetValue<long>(out var l)) return l;
        if (node.TryGetValue<int>(out var i)) return i;
        return null;
    }

    /// <summary>OpenRouter 错误信封里的消息：优先 message，其次 code。对应 TS <c>parseOpenRouterError</c>。</summary>
    public static string? ParseOpenRouterError(JsonNode? value)
    {
        if (value is not JsonObject error) return null;
        if (error.Str("message") is { Length: > 0 } message) return message.Trim();
        var code = error.Str("code");
        return code is { Length: > 0 } ? $"Provider error ({code.Trim()})" : null;
    }

    /// <summary>解析 data URL 为图片内容。对应 TS <c>parseDataUrl</c>。</summary>
    public static ImageContent? ParseDataUrl(string value)
    {
        var match = System.Text.RegularExpressions.Regex.Match(value, "^data:([^;]+);base64,(.+)$");
        return match.Success ? new ImageContent(match.Groups[2].Value, match.Groups[1].Value) : null;
    }

    /// <summary>
    /// OpenRouter 图片用量：缓存读/写拆分、reasoning/imageOutput 子集、目录价与上报计费。
    /// 对应 TS <c>parseOpenRouterImageUsage</c>；<paramref name="allowDirectCostWithoutByok"/>
    /// 供 POST /images（可只报 <c>usage.cost</c>，无 <c>is_byok</c>）使用。
    /// </summary>
    public static Usage? ParseUsage(
        JsonNode? value, ModelSpec model, bool allowDirectCostWithoutByok = false)
    {
        if (value is not JsonObject rawUsage) return null;
        long Get(string key) => (long)FiniteNonNegative(rawUsage[key]);
        var promptTokens = Get("prompt_tokens");
        var promptDetails = rawUsage.Obj("prompt_tokens_details");
        var completionDetails = rawUsage.Obj("completion_tokens_details");
        var reportedCachedTokens = (long)FiniteNonNegative(promptDetails?["cached_tokens"]);
        var cacheWriteTokens = (long)FiniteNonNegative(promptDetails?["cache_write_tokens"]);
        var cacheReadTokens = cacheWriteTokens > 0
            ? Math.Max(0, reportedCachedTokens - cacheWriteTokens)
            : reportedCachedTokens;
        var input = Math.Max(0, promptTokens - cacheReadTokens - cacheWriteTokens);
        var output = Get("completion_tokens");
        var reportedImageTokens = completionDetails?["image_tokens"];
        var imageOutput = TryNumber(reportedImageTokens) is { } imageTokens
            && double.IsFinite(imageTokens) && imageTokens >= 0
            ? (long?)imageTokens
            : null;
        var usage = new Usage(
            Input: input,
            Output: output,
            CacheRead: cacheReadTokens,
            CacheWrite: cacheWriteTokens)
        {
            // completion_tokens 已包含 reasoning_tokens。
            Reasoning = (long)FiniteNonNegative(completionDetails?["reasoning_tokens"]),
            // provider 未上报拆分时保持 null（0 会错误地声称没有图片 token）。
            ImageOutput = imageOutput,
            TotalTokens = (long)Math.Max(
                input + output + cacheReadTokens + cacheWriteTokens,
                FiniteNonNegative(rawUsage["total_tokens"])),
        };
        usage = ModelOperations.CalculateCost(model, usage);
        if (rawUsage["is_byok"] is JsonValue byok && byok.TryGetValue<bool>(out _))
        {
            usage = OpenRouterCost.ApplyReportedCost(usage, rawUsage);
        }
        else if (allowDirectCostWithoutByok
                 && TryNumber(rawUsage["cost"]) is { } cost
                 && double.IsFinite(cost) && cost >= 0)
        {
            // POST /api/v1/images 可能只报 usage.cost，没有 is_byok。
            usage = usage with { Cost = usage.Cost with { Total = cost, TotalFromProvider = true } };
        }
        return usage;
    }

    /// <summary>
    /// 向 OpenRouter 发一个图片请求（chat/completions 或 images）并返回 JSON 响应体。
    /// 处理 API key、identity/模型/自定义头、onPayload、onResponse 与重试。
    /// </summary>
    public static async Task<JsonObject> PostAsync(
        HttpClient client,
        ModelSpec model,
        string path,
        JsonObject payload,
        ImagesOptions? options,
        CancellationToken cancellationToken)
    {
        var apiKey = options?.ApiKey;
        if (string.IsNullOrEmpty(apiKey))
        {
            throw new InvalidOperationException($"No API key for provider: {model.Provider}");
        }

        if (options?.OnPayload is { } onPayload)
        {
            var transformed = await onPayload(payload, model).ConfigureAwait(false);
            if (transformed is not null) payload = transformed;
        }

        // 身份头在最底层（UA + provider 归属），auth / model / 请求头依次覆盖。
        var headers = Headers.Merge(
            Identity.GetIdentityHeaders(Identity.TargetOf(model), options?.Identity)
                .ToDictionary(pair => pair.Key, pair => (string?)pair.Value),
            new Dictionary<string, string?> { ["authorization"] = $"Bearer {apiKey}" },
            ModelHeaders(model),
            options?.Headers);

        var response = await SendWithRetryAsync(client, model.BaseUrl, path, payload, headers,
            options, cancellationToken).ConfigureAwait(false);

        if (options?.OnResponse is { } onResponse)
        {
            var responseHeaders = response.Headers.ToDictionary(
                kv => kv.Key, kv => string.Join(",", kv.Value), StringComparer.OrdinalIgnoreCase);
            await onResponse(new ProviderResponse
            {
                Status = (int)response.StatusCode,
                Headers = responseHeaders,
            }, model).ConfigureAwait(false);
        }

        return JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false))
            as JsonObject ?? throw new InvalidOperationException("OpenRouter images returned invalid JSON");
    }

    /// <summary>model.headers 存于目录条目的扩展字段（TS BaseModel.headers）。</summary>
    private static IReadOnlyDictionary<string, string?>? ModelHeaders(ModelSpec model)
    {
        if (model.Extra?["headers"] is not JsonObject headers) return null;
        var result = new Dictionary<string, string?>();
        foreach (var (key, value) in headers)
        {
            result[key] = value is JsonValue { } primitive && primitive.TryGetValue<string>(out var text)
                ? text
                : null; // null 值 = 抑制同名默认头
        }
        return result;
    }

    private static async Task<HttpResponseMessage> SendWithRetryAsync(
        HttpClient client, string baseUrl, string path, JsonObject payload,
        IReadOnlyDictionary<string, string>? headers, ImagesOptions? options,
        CancellationToken cancellationToken)
    {
        var signal = options?.Signal ?? default;
        using var linked = signal.CanBeCanceled && cancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(signal, cancellationToken)
            : null;
        var effectiveSignal = linked?.Token
            ?? (signal.CanBeCanceled ? signal : cancellationToken);

        return await ProviderRetry.RetryAsync(async () =>
        {
            using var perCallCts = CancellationTokenSource.CreateLinkedTokenSource(effectiveSignal);
            if (options?.TimeoutMs is { } timeout) perCallCts.CancelAfter(timeout);
            var request = new HttpRequestMessage(
                HttpMethod.Post, $"{baseUrl.TrimEnd('/')}/{path}")
            {
                Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            if (headers is not null)
            {
                foreach (var (key, value) in headers) request.Headers.TryAddWithoutValidation(key, value);
            }
            try
            {
                var response = await client.SendAsync(request, perCallCts.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    var body = await response.Content.ReadAsStringAsync(perCallCts.Token).ConfigureAwait(false);
                    throw new ProviderHttpException(
                        (int)response.StatusCode, body,
                        headers: response.Headers.ToDictionary(
                            kv => kv.Key, kv => string.Join(",", kv.Value), StringComparer.OrdinalIgnoreCase));
                }
                return response;
            }
            catch (OperationCanceledException) when (effectiveSignal.IsCancellationRequested)
            {
                throw new OperationCanceledException("Request aborted", effectiveSignal);
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException($"Request timed out after {options?.TimeoutMs}ms");
            }
        }, new ProviderRetryOptions
        {
            MaxRetries = options?.MaxRetries,
            MaxRetryDelayMs = options?.MaxRetryDelayMs,
            Signal = effectiveSignal,
        }).ConfigureAwait(false);
    }
}
