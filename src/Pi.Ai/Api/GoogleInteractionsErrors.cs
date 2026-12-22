using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Pi.Ai.Api;

/// <summary>
/// Google AI Ultra 套餐端点（<c>:createPerUserQuota</c>）的非 2xx 响应分类结果。
/// 对应 TS <c>api/google-interactions-errors.ts</c> 的 <c>GoogleInteractionsError</c>。
/// </summary>
public sealed record GoogleInteractionsError(string Message, bool Final);

/// <summary>
/// 将 Google Interactions API 的三种错误体形态（JSON 对象、JSON 数组 <c>google.rpc.Status</c>、
/// SSE <c>event: error</c>）转换为面向用户的错误文案与重试决策。
/// 对应 TS <c>api/google-interactions-errors.ts</c>。
/// </summary>
public static class GoogleInteractionsErrors
{
    private const string UpgradeUrl = "https://ai.dev/ultra";
    private const string GuideUrl = "https://ai.dev/connect";
    private const string SignInAgain = "Run /login to sign in again.";
    // Google 在没有重置时间时会返回短默认 Retry-After（如 30s）；只有 >= 300s 才视作真实配额重置时间。
    private const double MinResetSeconds = 300;

    private static readonly Regex AllowanceMessageRegex =
        new(@"reached (?:your monthly|today's) .*?(?:allowance|limit)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex SanitizedLimitRegex =
        new(@"rate limit exceeded(?: for model \S+)? \((?:limit: ([0-9]+) )?(?:tokens|requests|usage|allowance) per (?:month|day)\)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex NotSupportedPerUserQuotaRegex =
        new(@"not supported for per-user quota|(?:isn't|aren't) supported for this request",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex InsufficientScopeRegex =
        new(@"insufficient authentication scopes", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex ClientBlockedRegex =
        new(@"oauth client is not authorized", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex AllowanceQuotaIdRegex =
        new(@"Month|Per30Days|Week|PerDay", RegexOptions.CultureInvariant);

    private sealed record ErrorBody(string Message, string? Reason, bool HasQuota, bool QuotaIsAllowance, double? QuotaLimit);

    private enum RateLimitKind { PerMinute, NotOnPlan, Allowance }

    private sealed record RateLimit(RateLimitKind Kind, bool Explained = false, double? ResetSeconds = null);

    public static GoogleInteractionsError ClassifyGoogleInteractionsError(
        int status,
        IReadOnlyDictionary<string, string>? headers,
        string body,
        string modelId)
    {
        var error = ParseErrorBody(body);
        string Format(string? hint)
            => string.IsNullOrEmpty(hint)
                ? string.IsNullOrEmpty(error.Message) ? status.ToString(System.Globalization.CultureInfo.InvariantCulture) : $"{status} {error.Message}"
                : string.IsNullOrEmpty(error.Message) ? $"{status} {hint}" : $"{status} {error.Message} {hint}";

        if (status == 429)
        {
            var limit = ClassifyRateLimit(error, headers);
            switch (limit.Kind)
            {
                case RateLimitKind.PerMinute:
                    return new GoogleInteractionsError(Format(null), Final: false);
                case RateLimitKind.NotOnPlan:
                    return new GoogleInteractionsError(Format(NotOnPlan(modelId)), Final: true);
                case RateLimitKind.Allowance:
                {
                    var resetsIn = limit.ResetSeconds is { } seconds ? FormatDuration(seconds) : null;
                    var learnMore = $"Learn more: {GuideUrl}";
                    var hint = limit.Explained
                        ? (resetsIn is not null ? $"Resets in {resetsIn}. {learnMore}" : learnMore)
                        : $"Monthly Google AI Ultra allowance reached{(resetsIn is not null ? $" (resets in {resetsIn})" : "")}. Use a Gemini API key until then. {learnMore}";
                    return new GoogleInteractionsError(Format(hint), Final: true);
                }
            }
        }

        return new GoogleInteractionsError(Format(HintFor(status, error, modelId)), Final: false);
    }

    private static RateLimit ClassifyRateLimit(ErrorBody error, IReadOnlyDictionary<string, string>? headers)
    {
        double? wait = null;
        if (headers is not null && headers.TryGetValue("retry-after", out var rawRetryAfter)
            && double.TryParse(rawRetryAfter, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed) && parsed >= 0)
        {
            wait = parsed;
        }

        var allowanceMessage = AllowanceMessageRegex.IsMatch(error.Message);
        var sanitized = SanitizedLimitRegex.Match(error.Message);
        var upgradeOnly = error.Message.Contains("Please upgrade your tier", StringComparison.Ordinal)
            && !error.Message.Contains("Please retry in", StringComparison.Ordinal)
            && wait is null;

        if ((sanitized.Success && sanitized.Groups[1].Value == "0")
            || (!allowanceMessage && ((error.HasQuota && error.QuotaLimit == 0) || upgradeOnly)))
        {
            return new RateLimit(RateLimitKind.NotOnPlan);
        }

        if (allowanceMessage || sanitized.Success || (error.HasQuota && error.QuotaIsAllowance)
            || (wait is { } waitSeconds && waitSeconds >= MinResetSeconds))
        {
            return new RateLimit(
                RateLimitKind.Allowance,
                Explained: allowanceMessage,
                ResetSeconds: wait is { } reset && reset >= MinResetSeconds ? reset : null);
        }

        return new RateLimit(RateLimitKind.PerMinute);
    }

    private static string? HintFor(int status, ErrorBody error, string modelId)
    {
        if (status == 400 && NotSupportedPerUserQuotaRegex.IsMatch(error.Message))
            return NotOnPlan(modelId);
        if (status == 401)
            return SignInAgain;
        if (status == 403 && (error.Reason == "ACCESS_TOKEN_SCOPE_INSUFFICIENT" || InsufficientScopeRegex.IsMatch(error.Message)))
            return SignInAgain;
        if (status == 403 && (error.Reason == "SERVICE_DISABLED" || ClientBlockedRegex.IsMatch(error.Message)))
            return "The Google AI Ultra plan is currently unavailable in Pi.";
        if (status is 402 or 403)
            return $"Your Google account does not have an eligible Google AI Ultra plan. Upgrade at {UpgradeUrl}, or use a Gemini API key.";
        return null;
    }

    private static string NotOnPlan(string modelId)
        => $"{modelId} is not available on the Google AI Ultra plan. Choose another model.";

    private static string FormatDuration(double seconds)
    {
        var totalMinutes = (long)Math.Ceiling(seconds / 60.0);
        var days = totalMinutes / 1440;
        var hours = (totalMinutes % 1440) / 60;
        var minutes = totalMinutes % 60;
        if (days > 0) return $"{days}d {hours}h";
        return hours > 0 ? $"{hours}h {minutes}m" : $"{minutes}m";
    }

    private static ErrorBody ParseErrorBody(string body)
    {
        var trimmed = body.Trim();
        string? json;
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            json = trimmed;
        }
        else
        {
            json = null;
            foreach (var line in trimmed.Split('\n'))
            {
                if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    json = line[5..].Trim();
                    break;
                }
            }
        }

        JsonNode? parsed;
        try
        {
            parsed = json is not null ? JsonNode.Parse(json) : null;
        }
        catch
        {
            return new ErrorBody(trimmed, null, false, false, null);
        }

        var first = parsed is JsonArray arr ? (arr.Count > 0 ? arr[0] : null) : parsed;
        var error = (first as JsonObject)?["error"] as JsonObject;
        if (error?["message"] is not JsonValue msgVal || !msgVal.TryGetValue<string>(out var message))
            return new ErrorBody(trimmed, null, false, false, null);

        var details = error["details"] as JsonArray;
        string? reason = null;
        JsonArray? violations = null;
        if (details is not null)
        {
            foreach (var item in details)
            {
                if (item is not JsonObject obj) continue;
                var type = obj["@type"] is JsonValue tv && tv.TryGetValue<string>(out var t) ? t : "";
                if (reason is null && type.EndsWith("google.rpc.ErrorInfo", StringComparison.Ordinal)
                    && obj["reason"] is JsonValue rv && rv.TryGetValue<string>(out var r))
                {
                    reason = r;
                }
                if (violations is null && type.EndsWith("google.rpc.QuotaFailure", StringComparison.Ordinal)
                    && obj["violations"] is JsonArray vArr)
                {
                    violations = vArr;
                }
            }
        }

        JsonObject? violation = null;
        var isAllowance = false;
        if (violations is not null)
        {
            foreach (var item in violations)
            {
                if (item is not JsonObject v) continue;
                var quotaId = v["quotaId"] is JsonValue qv && qv.TryGetValue<string>(out var q) ? q : null;
                if (quotaId is not null && AllowanceQuotaIdRegex.IsMatch(quotaId))
                {
                    violation = v;
                    isAllowance = true;
                    break;
                }
                violation ??= v;
            }
        }

        double? limit = null;
        if (violation?["quotaValue"] is JsonValue qvv)
        {
            if (qvv.TryGetValue<double>(out var dv) && double.IsFinite(dv))
                limit = dv;
            else if (qvv.TryGetValue<long>(out var lv))
                limit = lv;
            else if (qvv.TryGetValue<string>(out var sv) && !string.IsNullOrWhiteSpace(sv)
                && double.TryParse(sv, System.Globalization.CultureInfo.InvariantCulture, out var parsedLimit)
                && double.IsFinite(parsedLimit))
            {
                limit = parsedLimit;
            }
        }

        return new ErrorBody(message, reason, violation is not null, isAllowance, limit);
    }
}
