using System.Runtime.CompilerServices;
using Pi.Ai.Auth.OAuth;
using Pi.Ai.Models;
using Pi.Ai.Types;

namespace Pi.CodingAgent.Core;

/// <summary>Radius 响应头 <c>x-radius-credit-pool</c> 报告的扣费池。对应 TS <c>CreditPool</c>。</summary>
public enum RadiusCreditPool
{
    Plan,
    Payg,
}

/// <summary>Port of <c>core/radius.ts</c>: the built-in Radius provider's gateway coordinates and billing state.</summary>
public static class Radius
{
    /// <summary>Provider id of the built-in Radius provider.</summary>
    public const string ProviderId = "radius";

    /// <summary>Environment variable overriding the gateway origin.</summary>
    public const string EnvRadiusGateway = "PI_RADIUS_GATEWAY";

    /// <summary>MCP endpoint of the gateway the built-in Radius provider signs in to.</summary>
    public static string McpUrl { get; } = $"{RadiusConfig.NormalizeGatewayUrl(RadiusConfig.DefaultRadiusGateway)}/mcp";

    private sealed record CreditPoolEntry(string Provider, string ModelId, RadiusCreditPool Pool);

    // 仅以最近一次观测到的 HTTP 2xx 响应为准；不经 onResponse 的请求（如 WebSocket）不清除或打断序列。
    private static readonly ConditionalWeakTable<AgentSession, CreditPoolEntry> LastPool = new();

    /// <summary>
    /// Injectable <c>process.env</c> lookup; the TS module reads <c>process.env</c> on every call.
    /// </summary>
    public static Func<string, string?> Env { get; set; } = Environment.GetEnvironmentVariable;

    /// <summary>Radius gateway origin, honoring the <see cref="EnvRadiusGateway"/> override.</summary>
    public static string GetGatewayUrl()
        => RadiusConfig.NormalizeGatewayUrl(Env(EnvRadiusGateway) ?? RadiusConfig.DefaultRadiusGateway);

    /// <summary>
    /// 记录 Radius 响应的 <c>x-radius-credit-pool</c>；同一会话同模型由 <c>plan</c> 切换为 <c>payg</c>
    /// 时返回一次性提醒文案。对应上游 1.11.0 <c>handleRadiusBillingResponse</c>。
    /// </summary>
    public static string? HandleRadiusBillingResponse(
        AgentSession session,
        ModelSpec model,
        ProviderResponse response)
    {
        var rawPool = model.Api == "pi-messages" ? ReadHeaderIgnoreCase(response.Headers, "x-radius-credit-pool") : null;
        var parsedPool = rawPool switch
        {
            "plan" => RadiusCreditPool.Plan,
            "payg" => RadiusCreditPool.Payg,
            _ => (RadiusCreditPool?)null,
        };

        // Other providers and BYOK routes don't report a Radius credit pool.
        if (parsedPool is not { } pool)
        {
            LastPool.Remove(session);
            return null;
        }

        var previous = GetRadiusCreditPool(session, model);
        LastPool.AddOrUpdate(session, new CreditPoolEntry(model.Provider, model.Id, pool));
        if (previous == RadiusCreditPool.Plan && pool == RadiusCreditPool.Payg)
        {
            return "Your Radius membership credits have been used up. This model is now using pay-as-you-go credits.";
        }

        return null;
    }

    /// <summary>读取该会话当前模型最近观测到的 Radius 扣费池。</summary>
    public static RadiusCreditPool? GetRadiusCreditPool(AgentSession session, ModelSpec model)
    {
        if (model.Api != "pi-messages") return null;
        return LastPool.TryGetValue(session, out var last)
            && last.Provider == model.Provider
            && last.ModelId == model.Id
            ? last.Pool
            : null;
    }

    private static string? ReadHeaderIgnoreCase(IReadOnlyDictionary<string, string> headers, string name)
    {
        if (headers.TryGetValue(name, out var exact)) return exact;
        foreach (var (key, value) in headers)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase)) return value;
        }
        return null;
    }
}
