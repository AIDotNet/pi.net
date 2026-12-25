using Pi.Ai.Models;
using Pi.Ai.Types;

namespace Pi.CodingAgent.Core;

/// <summary>
/// 计费状态与提醒。对应上游 1.11.0 <c>core/billing.ts</c>：
/// 在 HTTP 2xx 响应到达时检测 Radius 套餐额度切换为 PAYG，并在页脚展示 <c>(sub)</c> / <c>(payg)</c>。
/// </summary>
public static class Billing
{
    /// <summary>在 HTTP 2xx 响应时检查并返回计费警告（无需等待流结束）。</summary>
    public static string? HandleBillingResponse(
        AgentSession session,
        ModelSpec model,
        ProviderResponse response)
    {
        if (response.Status is < 200 or >= 300) return null;
        return Radius.HandleRadiusBillingResponse(session, model, response);
    }

    /// <summary>当前选中模型的计费标签（<c>"(sub)"</c> 或 <c>"(payg)"</c>）。</summary>
    public static string? GetBillingLabel(AgentSession session)
    {
        var model = session.Model;
        if (model is null) return null;

        switch (Radius.GetRadiusCreditPool(session, model))
        {
            case RadiusCreditPool.Plan:
                return "(sub)";
            case RadiusCreditPool.Payg:
                return "(payg)";
        }

        // Kimi Coding is subscription-backed despite using API-key authentication.
        if (model.Provider == "kimi-coding") return "(sub)";
        if (session.ModelRuntime.IsUsingSubscription(model.Provider)) return "(sub)";
        return null;
    }
}
