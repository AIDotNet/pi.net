using System.Text.Json;
using System.Text.Json.Nodes;
using Pi.Ai.Auth;
using Pi.Ai.Types;
using Pi.Ai.Utils;
using Xunit;

namespace Pi.Ai.Tests.Utils;

/// <summary>utils/retry.ts 测试（助手回合重试策略与可重试性判定）。</summary>
public class RetryTests
{
    private static AssistantMessage Message(StopReason reason, string? errorMessage = null)
        => new([], reason, ErrorMessage: errorMessage, UsageStats: new Usage(1, 1));

    [Fact]
    public void RetryDelayGrowsExponentiallyAndCaps()
    {
        var policy = new RetryPolicy { Enabled = true, MaxRetries = 5, BaseDelayMs = 1000 };
        Assert.Equal(1000, Retry.RetryDelayMs(policy, 1));
        Assert.Equal(2000, Retry.RetryDelayMs(policy, 2));
        Assert.Equal(4000, Retry.RetryDelayMs(policy, 3));
        // 默认上限 60s。
        Assert.Equal(60_000, Retry.RetryDelayMs(policy, 10));
        // 显式上限。
        Assert.Equal(500, Retry.RetryDelayMs(policy with { MaxAgentDelayMs = 500 }, 4));
    }

    [Fact]
    public void RetryableClassification()
    {
        Assert.True(Retry.IsRetryableAssistantError(Message(StopReason.Error, "429 Too Many Requests")));
        Assert.True(Retry.IsRetryableAssistantError(Message(StopReason.Error, "Connection refused")));
        Assert.True(Retry.IsRetryableAssistantError(Message(StopReason.Error, "Anthropic stream ended before message_stop")));
        // 基线内既有、端口此前漏掉的一条：Node ERR_HTTP2_STREAM_CANCEL（Bedrock SDK 5 分钟会话超时，#10379）。
        Assert.True(Retry.IsRetryableAssistantError(Message(StopReason.Error, "pending stream has been canceled")));
        // 上游 8b5708dbb（R2 漂移）：OpenRouter 等网关的 server_busy 瞬时故障文案。
        Assert.True(Retry.IsRetryableAssistantError(Message(StopReason.Error, "server_busy")));
        Assert.True(Retry.IsRetryableAssistantError(Message(StopReason.Error, "All servers are currently busy")));
        Assert.True(Retry.IsRetryableAssistantError(Message(StopReason.Error, "The model is overloaded")));
        Assert.True(Retry.IsRetryableAssistantError(
            Message(StopReason.Error, "We are currently experiencing high demand")));
        // 订阅/计费限额不可重试。
        Assert.False(Retry.IsRetryableAssistantError(Message(StopReason.Error, "insufficient_quota")));
        Assert.False(Retry.IsRetryableAssistantError(Message(StopReason.Error, "GoUsageLimitError")));
        // 非错误回合不可重试。
        Assert.False(Retry.IsRetryableAssistantError(Message(StopReason.Stop)));
        Assert.False(Retry.IsRetryableAssistantError(Message(StopReason.Error)));
    }

    [Fact]
    public void RetryableClassificationMatchesUpstream1_4_0()
    {
        // #11057：状态码只在独立出现时才算重试信号，请求 id / 字节数里的数字不行。
        Assert.False(Retry.IsRetryableAssistantError(Message(StopReason.Error, "req_011CU503xyz failed")));
        Assert.False(Retry.IsRetryableAssistantError(Message(StopReason.Error, "5242880 bytes written")));
        Assert.True(Retry.IsRetryableAssistantError(Message(StopReason.Error, "HTTP 503 from upstream")));

        // #10965：服务「暂时」不可用（压缩首次失败也走这条）。
        Assert.True(Retry.IsRetryableAssistantError(Message(StopReason.Error, "The service is temporarily unavailable")));

        // #10920 / #11057：网关上游故障与 Codex 代理断流。
        Assert.True(Retry.IsRetryableAssistantError(Message(StopReason.Error, "Unable to forward upstream stream")));
        Assert.True(Retry.IsRetryableAssistantError(Message(StopReason.Error, "upstream_stream_read_error")));
        Assert.True(Retry.IsRetryableAssistantError(Message(StopReason.Error, "Upstream HTTP/2 stream failed")));
        Assert.True(Retry.IsRetryableAssistantError(
            Message(StopReason.Error, "stream disconnected before completion: stream closed")));
        // 上游 1.5.1 #11879：被丢弃的上游流此前不触发自动重试。
        Assert.True(Retry.IsRetryableAssistantError(Message(StopReason.Error,
            "Claude Code's stream from Anthropic was cut short after the reply had begun")));

        // #10996：Google Vertex OAuth token 刷新的瞬时网络错误。
        Assert.True(Retry.IsRetryableAssistantError(Message(StopReason.Error,
            "request to https://oauth2.googleapis.com/token failed, reason:")));

        // #10842：包装过的上游错误文案。
        Assert.True(Retry.IsRetryableAssistantError(
            Message(StopReason.Error, "The upstream provider returned an error")));

        // 1.4.0：ChatGPT Business 工作区用量限额不可重试。
        Assert.False(Retry.IsRetryableAssistantError(Message(StopReason.Error,
            "subscription_sharing_workplace_individual_usage_limit_exceeded")));
    }

    [Fact]
    public void RetryableClassificationMatchesUpstream1_5_0()
    {
        // #11537：Zhipu/Z.ai 用量上限错误码 1308 以 429 返回，重试无意义（数小时后才重置）。
        Assert.False(Retry.IsRetryableAssistantError(Message(StopReason.Error,
            "429 {\"code\":\"1308\",\"message\":\"已达到 5 小时的使用上限。\"}")));
        // 只匹配 JSON 的 code 字段：请求 id / 字节数里的 1308 不算限额信号。
        Assert.True(Retry.IsRetryableAssistantError(Message(StopReason.Error, "request req_1308 failed with 503")));
    }

    [Fact]
    public async Task RetriesUntilSuccessAndReportsCallbacks()
    {
        var attempts = 0;
        var scheduled = new List<int>();
        var finished = new List<(bool Success, int Attempt)>();
        var message = await Retry.AssistantCallAsync(
            () =>
            {
                attempts++;
                return Task.FromResult(attempts < 3
                    ? Message(StopReason.Error, "503 service unavailable")
                    : Message(StopReason.Stop));
            },
            new RetryPolicy { Enabled = true, MaxRetries = 3, BaseDelayMs = 1 },
            callbacks: new RetryCallbacks
            {
                OnRetryScheduled = (attempt, _, _, _) =>
                {
                    scheduled.Add(attempt);
                    return Task.CompletedTask;
                },
                OnRetryFinished = (success, attempt, _) =>
                {
                    finished.Add((success, attempt));
                    return Task.CompletedTask;
                },
            });

        Assert.Equal(StopReason.Stop, message.StopReason);
        Assert.Equal(3, attempts);
        Assert.Equal([1, 2], scheduled);
        Assert.Equal([(true, 2)], finished);
    }

    [Fact]
    public async Task NonRetryableErrorReturnsImmediately()
    {
        var attempts = 0;
        var message = await Retry.AssistantCallAsync(
            () =>
            {
                attempts++;
                return Task.FromResult(Message(StopReason.Error, "quota exceeded"));
            },
            new RetryPolicy { Enabled = true, MaxRetries = 5, BaseDelayMs = 1 });

        Assert.Equal(1, attempts);
        Assert.Equal("quota exceeded", message.ErrorMessage);
    }

    [Fact]
    public async Task DisabledPolicyNeverRetries()
    {
        var attempts = 0;
        await Retry.AssistantCallAsync(
            () =>
            {
                attempts++;
                return Task.FromResult(Message(StopReason.Error, "429 too many requests"));
            },
            new RetryPolicy { Enabled = false, MaxRetries = 5, BaseDelayMs = 1 });
        Assert.Equal(1, attempts);
    }
}

/// <summary>utils/overflow.ts 测试（上下文溢出识别）。</summary>
public class OverflowTests
{
    private static AssistantMessage Message(StopReason reason, string? errorMessage = null,
        long input = 0, long cacheRead = 0, long output = 0, string? provider = null)
        => new([], reason, ErrorMessage: errorMessage,
            UsageStats: new Usage(input, output, cacheRead, 0), Provider: provider);

    [Fact]
    public void DetectsProviderOverflowMessages()
    {
        Assert.True(Overflow.IsContextOverflow(Message(StopReason.Error, "prompt is too long: 213462 tokens > 200000 maximum")));
        Assert.True(Overflow.IsContextOverflow(Message(StopReason.Error, "Your input exceeds the context window of this model")));
        Assert.True(Overflow.IsContextOverflow(Message(StopReason.Error, "maximum context length is 131072 tokens")));
        Assert.True(Overflow.IsContextOverflow(Message(StopReason.Error, "Range of input length should be [1, 4096]")));
        Assert.False(Overflow.IsContextOverflow(Message(StopReason.Error, "some unrelated failure")));
    }

    /// <summary>
    /// Copilot 用 HTTP 413 + 通用正文（"failed to parse request"）拒绝过大的请求体，token 启发式都匹配不到；
    /// 413 一律按请求体超限处理（上游 73f8de80b）。
    /// </summary>
    [Fact]
    public void Http413CountsAsRequestSizeOverflow()
    {
        Assert.True(Overflow.IsContextOverflow(Message(StopReason.Error,
            "github-copilot API error (413): {\"message\":\"failed to parse request\",\"code\":\"\"}")));
        Assert.True(Overflow.IsContextOverflow(Message(StopReason.Error, "413")));
        Assert.True(Overflow.IsContextOverflow(Message(StopReason.Error, "413: request too large")));
        // 正文里提到的状态码不算：只有开头的 413 或 provider 前缀算。
        Assert.False(Overflow.IsContextOverflow(Message(StopReason.Error,
            "some unrelated failure: upstream returned 413 after retry")));
    }

    [Fact]
    public void DetectsLiteLlmPreCallContextOverflow()
    {
        // #11492：LiteLLM 预检直接抛 ContextWindowExceededError，文案里没有 "maximum context length"。
        Assert.True(Overflow.IsContextOverflow(Message(StopReason.Error,
            "litellm.ContextWindowExceededError: litellm.BadRequestError: litellm._pre_call_checks: " +
            "Context Window exceeded for given call. Max Input Tokens=262144, Got=265262")));
    }

    [Fact]
    public void NonOverflowPatternsWinOverOverflowPatterns()
    {
        // Bedrock 把限流格式化成 "ThrottlingException: Too many tokens..."，不应判为溢出。
        Assert.False(Overflow.IsContextOverflow(
            Message(StopReason.Error, "Throttling error: Too many tokens, please wait before trying again.")));
        Assert.False(Overflow.IsContextOverflow(Message(StopReason.Error, "rate limit exceeded")));
    }

    [Fact]
    public void CerebrasBodylessOverflowRequiresProvider()
    {
        Assert.True(Overflow.IsContextOverflow(Message(StopReason.Error, "400 (no body)", provider: "cerebras")));
        Assert.False(Overflow.IsContextOverflow(Message(StopReason.Error, "400 (no body)", provider: "other")));
    }

    [Fact]
    public void DetectsSilentAndLengthOverflow()
    {
        // 静默溢出：成功但输入超窗。
        Assert.True(Overflow.IsContextOverflow(Message(StopReason.Stop, input: 200_000), 128_000));
        Assert.False(Overflow.IsContextOverflow(Message(StopReason.Stop, input: 1_000), 128_000));

        // length 截断溢出：输入填满窗口且无输出。
        Assert.True(Overflow.IsContextOverflow(Message(StopReason.Length, input: 127_000, output: 0), 128_000));
        Assert.False(Overflow.IsContextOverflow(Message(StopReason.Length, input: 127_000, output: 10), 128_000));
    }

    [Fact]
    public void RecoverableLengthNeedsShortOutput()
    {
        Assert.True(Overflow.IsRecoverableLength(Message(StopReason.Length, output: 10), 4096));
        Assert.False(Overflow.IsRecoverableLength(Message(StopReason.Length, output: 4096), 4096));
        Assert.False(Overflow.IsRecoverableLength(Message(StopReason.Stop, output: 0), 4096));
    }
}

/// <summary>utils/validation.ts 测试（工具参数校验与强制转换）。</summary>
public class ValidationTests
{
    private static ToolDefinition ReadTool() => new(
        "read",
        "Read a file",
        new ToolSchema(new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>
            {
                ["path"] = new Dictionary<string, object?> { ["type"] = "string" },
                ["count"] = new Dictionary<string, object?> { ["type"] = "number" },
                ["note"] = new Dictionary<string, object?> { ["type"] = "string" },
            },
            ["required"] = new List<object?> { "path" },
            ["additionalProperties"] = false,
        }));

    [Fact]
    public void ValidatesAndCoercesArguments()
    {
        var result = Validation.ValidateToolArguments(ReadTool(),
            new ToolCallContent("call-1", "read", new JsonObject { ["path"] = "/tmp/a.txt", ["count"] = "3" }));

        Assert.NotNull(result);
        Assert.Equal("/tmp/a.txt", result!["path"]!.GetValue<string>());
        // "3" 被强制为数字。
        Assert.Equal(JsonValueKind.Number, result["count"]!.GetValueKind());
    }

    [Fact]
    public void DropsOptionalNulls()
    {
        var result = Validation.ValidateToolArguments(ReadTool(),
            new ToolCallContent("call-1", "read", new JsonObject { ["path"] = "/x", ["note"] = null }));
        Assert.NotNull(result);
        Assert.False(result!.AsObject().ContainsKey("note"));
    }

    [Fact]
    public void ReportsMissingRequiredPropertyWithPath()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Validation.ValidateToolArguments(
            ReadTool(), new ToolCallContent("call-1", "read", new JsonObject { ["count"] = 1 })));
        Assert.Contains("Validation failed for tool \"read\"", error.Message);
        // 1.5.0 起错误文案来自 pi-schema 的 explain.ts：路径指向缺失的键，文案是 "missing"。
        Assert.Contains("  - path: missing", error.Message);
        Assert.Contains("Received arguments:", error.Message);
    }

    [Fact]
    public void RejectsAdditionalProperties()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Validation.ValidateToolArguments(
            ReadTool(), new ToolCallContent("call-1", "read", new JsonObject { ["path"] = "/x", ["extra"] = 1 })));
        Assert.Contains("  - extra: unknown field", error.Message);
    }

    [Fact]
    public void UnknownToolThrows()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Validation.ValidateToolCall(
            [ReadTool()], new ToolCallContent("call-1", "write", new JsonObject())));
        Assert.Contains("Tool \"write\" not found", error.Message);
    }

    [Fact]
    public void ArgumentsErrorIsReportedToTheModel()
    {
        // 上游 #10897：参数文本畸形时校验必须先报 argumentsError，而不是带着 {} 去执行。
        var error = Assert.Throws<InvalidOperationException>(() => Validation.ValidateToolArguments(
            ReadTool(),
            new ToolCallContent("call-1", "read", new JsonObject())
            {
                ArgumentsError = "Unexpected end of JSON input\n\nReceived arguments:\n{\"path\":",
            }));

        Assert.Contains("Invalid arguments for tool \"read\"", error.Message);
        Assert.Contains("Received arguments:", error.Message);
    }

    [Fact]
    public void ArgumentsErrorTakesPrecedenceOverSchemaErrors()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Validation.ValidateToolArguments(
            ReadTool(),
            new ToolCallContent("call-1", "read", new JsonObject { ["path"] = 1 })
            {
                ArgumentsError = "Tool arguments must be a JSON object",
            }));

        Assert.Contains("Tool arguments must be a JSON object", error.Message);
        Assert.DoesNotContain("Validation failed for tool", error.Message);
    }

    [Fact]
    public void RetryableClassificationCoversSocketCodesAndGatewayDrops()
    {
        // #12128：只带 Node socket 错误码的传输失败（Bedrock 的 smithy handler 原样透传）。
        foreach (var message in new[]
        {
            "read ECONNRESET",
            "write EPIPE",
            "connect ETIMEDOUT 140.82.113.3:443",
            "connect ECONNREFUSED 1.2.3.4:443",
            "read ECONNABORTED",
            "connection reset by peer",
        })
        {
            Assert.True(Retry.IsRetryableAssistantError(ErrorMessage(message)), message);
        }

        // 错误码必须是独立 token，长标识符里的片段不算。
        foreach (var message in new[] { "EXECONNRESET", "ETIMEDOUTX", "ERR_EPIPE_ID" })
        {
            Assert.False(Retry.IsRetryableAssistantError(ErrorMessage(message)), message);
        }

        // #12064：网关中途断流，以 Anthropic 风格 api_error 转发 "Connection closed."。
        Assert.True(Retry.IsRetryableAssistantError(ErrorMessage("Connection closed.")));

        // #12124：Codex 60 分钟 WebSocket 寿命上限（错误码与文案两种形态）。
        Assert.True(Retry.IsRetryableAssistantError(
            ErrorMessage("Responses websocket connection limit reached (60 minutes).")));
        Assert.True(Retry.IsRetryableAssistantError(
            ErrorMessage("websocket_connection_limit_reached")));
        Assert.False(Retry.IsRetryableAssistantError(ErrorMessage("connection limit reached")));
        // #12574：限流前缀必须出现在开头，正文中引用不算。
        Assert.False(Retry.IsRetryableAssistantError(
            ErrorMessage("Validation error: unexpected Throttling error: prefix")));
    }
    /// <summary>上游 1.6.1 / 1.8.0 新增的瞬时错误重试文案。</summary>
    [Fact]
    public void NewlyRetryableProviderErrors()
    {
        foreach (var message in new[]
        {
            "Cloudflare API error (525): SSL handshake failed",
            "provider is temporarily unavailable",
            "stream ended with api_error event",
            "partial response received",
            "request rate increased too quickly",
            "upstream_error: upstream SSE stream failed",
            "Throttling error: Too many tokens, please wait before trying again.",
        })
        {
            Assert.True(Retry.IsRetryableAssistantError(ErrorMessage(message)), message);
        }
    }

    /// <summary>上游 1.6.1 #12343：request_too_large 必须独立出现，长标识符里的片段不算超窗。</summary>
    [Fact]
    public void RequestTooLargeInsideLongerIdentifierIsNotOverflow()
    {
        Assert.False(Overflow.IsContextOverflow(ErrorMessage("plugin_request_too_large")));
        Assert.True(Overflow.IsContextOverflow(ErrorMessage("request_too_large")));
    }

    private static AssistantMessage ErrorMessage(string text)
        => new([], StopReason.Error, ErrorMessage: text, UsageStats: new Usage(1, 1));
}
