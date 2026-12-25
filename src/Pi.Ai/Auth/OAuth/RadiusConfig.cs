using System.Text.Json.Nodes;
using Pi.Ai.Utils;

using Pi.Ai.Models;
namespace Pi.Ai.Auth.OAuth;

/// <summary>Radius 网关模型条目。对应 TS <c>RadiusGatewayModel</c>（providers/radius-config.ts）。</summary>
public sealed record RadiusGatewayModel
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public required bool Reasoning { get; init; }

    /// <summary>思考档位映射（level → thinking budget）。</summary>
    public IReadOnlyDictionary<string, long>? ThinkingLevelMap { get; init; }

    public required IReadOnlyList<string> Input { get; init; }

    public required ModelCostRates Cost { get; init; }

    public required long ContextWindow { get; init; }

    public required long MaxTokens { get; init; }
}

/// <summary>Radius 网关决策模型条目。对应 TS <c>RadiusGatewayClassifierModel</c>。</summary>
public sealed record RadiusGatewayClassifierModel
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public required IReadOnlyList<string> Input { get; init; }

    public required ModelCostRates Cost { get; init; }

    public required long ContextWindow { get; init; }
}

/// <summary>Radius 网关图片模型条目。对应 TS <c>RadiusGatewayImageModel</c>。</summary>
public sealed record RadiusGatewayImageModel
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public required IReadOnlyList<string> Input { get; init; }

    public required IReadOnlyList<string> Output { get; init; }

    public required ModelCostRates Cost { get; init; }
}

/// <summary>Radius 网关配置。对应 TS <c>RadiusGatewayConfig</c>。</summary>
public sealed record RadiusGatewayConfig
{
    public required string BaseUrl { get; init; }

    public required IReadOnlyList<RadiusGatewayModel> Models { get; init; }

    /// <summary>网关为当前账户推荐的默认 chat 模型 id（上游 1.11.0 <c>defaultModel</c>）。</summary>
    public string? DefaultModel { get; init; }

    /// <summary>上游 1.7.0：网关用 <c>decision</c>（不是 <c>classifiers</c>）承载决策模型。</summary>
    public IReadOnlyList<RadiusGatewayClassifierModel> Decision { get; init; } = [];

    public IReadOnlyList<RadiusGatewayImageModel> Images { get; init; } = [];
}

/// <summary>
/// Radius 网关配置辅助。对应 TS providers/radius-config.ts 的
/// normalize/getRadiusCredentialConfig 部分（loadRadiusGatewayConfig 与模型目录
/// → provider 阶段接线）。
/// </summary>
public static class RadiusConfig
{
    public const string DefaultRadiusGateway = "https://radius.pi.dev";

    /// <summary>补协议、去尾部斜杠。对应 TS <c>normalizeRadiusGatewayUrl</c>。</summary>
    public static string NormalizeGatewayUrl(string value)
    {
        var withScheme = System.Text.RegularExpressions.Regex.IsMatch(value, @"^https?://",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1))
            ? value
            : $"https://{value}";
        return withScheme.TrimEnd('/');
    }

    /// <summary>模型条目形状校验。对应 TS <c>isRadiusGatewayModel</c>。</summary>
    private static bool IsGatewayModel(JsonObject value)
        => value.Str("id") is not null
            && value.Str("name") is not null
            && value.Bool("reasoning") is not null
            && value["input"] is JsonArray
            && value.Obj("cost") is not null;

    /// <summary>配置消毒：形状不符时丢弃。对应 TS <c>sanitizeRadiusGatewayConfig</c>（供 JSON 加载路径使用）。</summary>
    public static RadiusGatewayConfig? SanitizeGatewayConfig(JsonObject? config)
    {
        if (config is null) return null;
        var baseUrl = config.Str("baseUrl");
        if (baseUrl is null || config["models"] is not JsonArray models) return null;

        var parsed = new List<RadiusGatewayModel>();
        foreach (var node in models)
        {
            if (node is not JsonObject item || !IsGatewayModel(item)) continue;
            var cost = item.Obj("cost")!;
            parsed.Add(new RadiusGatewayModel
            {
                Id = item.Str("id")!,
                Name = item.Str("name")!,
                Reasoning = item.Bool("reasoning") ?? false,
                ThinkingLevelMap = item.Obj("thinkingLevelMap") is { } map
                    ? map.ToDictionary(
                        entry => entry.Key,
                        entry => entry.Value is JsonValue { } v && v.TryGetValue<long>(out var n) ? n : 0)
                    : null,
                Input = item["input"]!.AsArray()
                    .OfType<JsonValue>()
                    .Select(v => v.TryGetValue<string>(out var s) ? s : "")
                    .Where(s => s.Length > 0)
                    .ToList(),
                Cost = new ModelCostRates(
                    cost.Num("input") ?? 0,
                    cost.Num("output") ?? 0,
                    cost.Num("cache_read"),
                    cost.Num("cache_write")),
                ContextWindow = (long)(item.Num("contextWindow") ?? 0),
                MaxTokens = (long)(item.Num("maxTokens") ?? 0),
            });
        }
        var decision = new List<RadiusGatewayClassifierModel>();
        if (config["decision"] is JsonArray decisionArray)
        {
            foreach (var node in decisionArray)
            {
                if (node is not JsonObject item || !IsGatewayClassifier(item)) continue;
                decision.Add(new RadiusGatewayClassifierModel
                {
                    Id = item.Str("id")!,
                    Name = item.Str("name")!,
                    Input = ParseModalities((JsonArray)item["input"]!),
                    Cost = ParseCost(item.Obj("cost")!),
                    ContextWindow = (long)(item.Num("contextWindow") ?? 0),
                });
            }
        }

        var images = new List<RadiusGatewayImageModel>();
        if (config["images"] is JsonArray imageArray)
        {
            foreach (var node in imageArray)
            {
                if (node is not JsonObject item || !IsGatewayImage(item)) continue;
                images.Add(new RadiusGatewayImageModel
                {
                    Id = item.Str("id")!,
                    Name = item.Str("name")!,
                    Input = ParseModalities((JsonArray)item["input"]!),
                    Output = ParseModalities((JsonArray)item["output"]!),
                    Cost = ParseCost(item.Obj("cost")!),
                });
            }
        }

        return new RadiusGatewayConfig
        {
            BaseUrl = baseUrl,
            Models = parsed,
            DefaultModel = config.Str("defaultModel"),
            Decision = decision,
            Images = images,
        };
    }

    /// <summary>网关的 origin（<c>scheme://host[:port]</c>），用于绑定凭据与目录来源。</summary>
    public static string GatewayOrigin(string gateway)
        => new Uri(NormalizeGatewayUrl(gateway)).GetLeftPart(UriPartial.Authority);

    /// <summary>
    /// 校验凭据由当前网关签发，防止把一个网关的 token 发往另一个配置的网关。
    /// 未记录 <see cref="Credential.OAuth.Gateway"/> 的历史凭据放行。对应 TS <c>assertRadiusCredentialGateway</c>。
    /// </summary>
    public static void AssertCredentialGateway(Credential.OAuth credential, string gateway)
    {
        var issuer = credential.Gateway;
        var origin = GatewayOrigin(gateway);
        if (issuer is not null && !string.Equals(issuer, origin, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"This Radius sign-in is from {issuer}, not {origin}. Sign in to Radius again.");
        }
    }

    private static bool IsGatewayClassifier(JsonObject value)
        => value.Str("id") is not null && value.Str("name") is not null
            && value["input"] is JsonArray && value.Obj("cost") is not null
            && value.Num("contextWindow") is not null;

    private static bool IsGatewayImage(JsonObject value)
        => value.Str("id") is not null && value.Str("name") is not null
            && value["input"] is JsonArray && value["output"] is JsonArray output
            && output.OfType<JsonValue>().Any(v => v.TryGetValue<string>(out var s) && s == "image")
            && value.Obj("cost") is not null;

    private static IReadOnlyList<string> ParseModalities(JsonArray values)
        => values.OfType<JsonValue>()
            .Select(v => v.TryGetValue<string>(out var s) ? s : "")
            .Where(s => s is "text" or "image")
            .ToList();

    private static ModelCostRates ParseCost(JsonObject cost)
        => new(cost.Num("input") ?? 0, cost.Num("output") ?? 0,
            cost.Num("cache_read"), cost.Num("cache_write"));

    /// <summary>从凭据扩展字段取网关配置。对应 TS <c>getRadiusCredentialConfig</c>。</summary>
    public static RadiusGatewayConfig? GetCredentialConfig(Credential.OAuth? credential)
        => credential?.GatewayConfig;
}
