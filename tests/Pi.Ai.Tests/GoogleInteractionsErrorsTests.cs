using Pi.Ai.Api;
using Xunit;

namespace Pi.Ai.Tests;

public class GoogleInteractionsErrorsTests
{
    [Fact]
    public void ClassifiesPerMinute429AsRetryable()
    {
        var body = """{"error":{"message":"Rate limit exceeded, please retry in 5s"}}""";
        var result = GoogleInteractionsErrors.ClassifyGoogleInteractionsError(
            429, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), body, "gemini-4-hydrogen");

        Assert.False(result.Final);
        Assert.Contains("429", result.Message);
        Assert.Contains("Rate limit exceeded", result.Message);
    }

    [Fact]
    public void ClassifiesNotOnPlan429FromQuotaValueZeroAsFinal()
    {
        var body = """
            [{"error":{"message":"Quota exceeded","details":[
              {"@type":"type.googleapis.com/google.rpc.QuotaFailure","violations":[
                {"quotaId":"GenerateRequestsPerDayPerProjectPerModel","quotaValue":"0"}
              ]}
            ]}}]
            """;
        var result = GoogleInteractionsErrors.ClassifyGoogleInteractionsError(
            429, null, body, "gemini-4-carbon");

        Assert.True(result.Final);
        Assert.Contains("gemini-4-carbon is not available on the Google AI Ultra plan", result.Message);
    }

    [Fact]
    public void ClassifiesAllowance429FromRetryAfterWithDurationHint()
    {
        var body = "event: error\ndata: {\"error\":{\"message\":\"Quota exhausted\"}}\n\n";
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["retry-after"] = "90060", // 1d 1h 1m -> formats as 1d 1h
        };
        var result = GoogleInteractionsErrors.ClassifyGoogleInteractionsError(
            429, headers, body, "gemini-4-neon");

        Assert.True(result.Final);
        Assert.Contains("Monthly Google AI Ultra allowance reached", result.Message);
        Assert.Contains("resets in 1d 1h", result.Message);
        Assert.Contains("https://ai.dev/connect", result.Message);
    }

    [Fact]
    public void ClassifiesExplainedAllowanceMessageWithoutDuplicatePrefix()
    {
        var body = """{"error":{"message":"You have reached your monthly allowance."}}""";
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["retry-after"] = "3600",
        };
        var result = GoogleInteractionsErrors.ClassifyGoogleInteractionsError(
            429, headers, body, "gemini-4-hydrogen");

        Assert.True(result.Final);
        Assert.Contains("Resets in 1h 0m", result.Message);
        Assert.DoesNotContain("Monthly Google AI Ultra allowance reached", result.Message);
    }

    [Fact]
    public void ClassifiesSanitizedZeroLimitAsNotOnPlan()
    {
        var body = """{"error":{"message":"Rate limit exceeded for model gemini-4-argon (limit: 0 requests per day)"}}""";
        var result = GoogleInteractionsErrors.ClassifyGoogleInteractionsError(
            429, null, body, "gemini-4-argon");

        Assert.True(result.Final);
        Assert.Contains("not available on the Google AI Ultra plan", result.Message);
    }

    [Theory]
    [InlineData(401, """{"error":{"message":"Invalid credentials"}}""", "Run /login to sign in again.")]
    [InlineData(403, """{"error":{"message":"Insufficient scope","details":[{"@type":"type.googleapis.com/google.rpc.ErrorInfo","reason":"ACCESS_TOKEN_SCOPE_INSUFFICIENT"}]}}""", "Run /login to sign in again.")]
    [InlineData(403, """{"error":{"message":"Disabled","details":[{"@type":"type.googleapis.com/google.rpc.ErrorInfo","reason":"SERVICE_DISABLED"}]}}""", "currently unavailable in Pi")]
    [InlineData(403, """{"error":{"message":"Forbidden"}}""", "https://ai.dev/ultra")]
    [InlineData(500, """{"error":{"message":"Internal error"}}""", "Internal error")]
    public void FormatsStatusHints(int status, string body, string expectedSubstring)
    {
        var result = GoogleInteractionsErrors.ClassifyGoogleInteractionsError(status, null, body, "gemini-4-hydrogen");
        Assert.False(result.Final);
        Assert.Contains(expectedSubstring, result.Message);
    }
}
