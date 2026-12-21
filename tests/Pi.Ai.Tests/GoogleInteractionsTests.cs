using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Pi.Ai.Api;
using Pi.Ai.Models;
using Pi.Ai.Types;
using Pi.Ai.Utils;
using Xunit;

namespace Pi.Ai.Tests;

public class GoogleInteractionsTests
{
    private static ModelSpec UltraModel(string id = "gemini-4-hydrogen") => new()
    {
        Id = id,
        Name = id,
        Api = "google-interactions",
        Provider = "google-ai-ultra",
        BaseUrl = "https://example.test/v1beta",
        Input = ["text", "image"],
        MaxTokens = 4096,
        Cost = new ModelCostRates(2, 10, 0.2, 0),
    };

    private sealed class SequenceHandler(Func<HttpRequestMessage, int, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        private int _calls;
        public List<string> Urls { get; } = [];
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var idx = Interlocked.Increment(ref _calls) - 1;
            Urls.Add(request.RequestUri!.ToString());
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            return await respond(request, idx);
        }
    }

    private static HttpResponseMessage Sse(params string[] events)
    {
        var payload = string.Join("", events.Select(e => $"data: {e}\n\n"));
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(payload, Encoding.UTF8, "text/event-stream"),
        };
    }

    [Fact]
    public void BuildRequestSetsStatelessFlagsThinkingAndSkipSignature()
    {
        var model = UltraModel();
        var context = new TranscriptContext(
        [
            Transcript.CreateInitialSystemMessage("Be concise", null)!,
            new UserMessage("Check status", 0),
            new AssistantMessage(
                [new ToolCallContent("call_1", "ping", new JsonObject { ["host"] = "localhost" })],
                StopReason.ToolUse,
                Api: "other-api",
                Provider: "other",
                Model: "other-model"),
            new ToolResultMessage("call_1", "ping", [new TextContent("pong")], false, Timestamp: 0),
        ]);

        var request = GoogleInteractions.BuildRequest(model, context, new GoogleInteractionsOptions
        {
            ThinkingLevel = "medium",
            MaxTokens = 256,
        });

        Assert.Equal("gemini-4-hydrogen", request["model"]?.GetValue<string>());
        Assert.False(request["store"]?.GetValue<bool>());
        Assert.True(request["stream"]?.GetValue<bool>());
        Assert.Equal("Be concise", request["system_instruction"]?.GetValue<string>());
        var gen = request["generation_config"]!.AsObject();
        Assert.Equal("medium", gen["thinking_level"]?.GetValue<string>());
        Assert.Equal("auto", gen["thinking_summaries"]?.GetValue<string>());
        Assert.Equal(256, gen["max_output_tokens"]?.GetValue<int>());

        var input = request["input"]!.AsArray();
        Assert.Equal("user_input", input[0]?["type"]?.GetValue<string>());
        Assert.Equal("thought", input[1]?["type"]?.GetValue<string>());
        Assert.Equal("skip_thought_signature_validator", input[1]?["signature"]?.GetValue<string>());
        Assert.Equal("function_call", input[2]?["type"]?.GetValue<string>());
        Assert.Equal("function_result", input[3]?["type"]?.GetValue<string>());
    }

    [Fact]
    public async Task StreamParsesThinkingTextToolCallsAndUsage()
    {
        var handler = new SequenceHandler((_, _) => Task.FromResult(Sse(
            """{"event_type":"step.start","index":0,"step":{"type":"thought"}}""",
            """{"event_type":"step.delta","index":0,"delta":{"type":"thought_summary","content":{"type":"text","text":"Plan "}}}""",
            """{"event_type":"step.delta","index":0,"delta":{"type":"thought_signature","signature":"sig-1"}}""",
            """{"event_type":"step.stop","index":0}""",
            """{"event_type":"step.start","index":1,"step":{"type":"model_output"}}""",
            """{"event_type":"step.delta","index":1,"delta":{"type":"text","text":"Hello"}}""",
            """{"event_type":"step.stop","index":1}""",
            """{"event_type":"step.start","index":2,"step":{"type":"function_call","id":"fc_1","name":"lookup"}}""",
            """{"event_type":"step.delta","index":2,"delta":{"type":"arguments_delta","arguments":"{\"q\":\"pi\"}"}}""",
            """{"event_type":"step.stop","index":2}""",
            """{"event_type":"interaction.completed","interaction":{"id":"int_1","status":"requires_action","usage":{"total_input_tokens":1000,"total_cached_tokens":200,"total_output_tokens":50,"total_thought_tokens":30,"total_tokens":1080}}}""",
            "[DONE]")));
        using var http = new HttpClient(handler);

        var stream = GoogleInteractions.Stream(
            UltraModel(),
            new TranscriptContext([new UserMessage("Hi", 0)]),
            new GoogleInteractionsOptions
            {
                Headers = new Dictionary<string, string?> { ["Authorization"] = "Bearer token" },
            },
            httpClient: http);

        var result = await stream.WaitForDoneAsync();

        Assert.Equal("https://example.test/v1beta/interactions:createPerUserQuota", handler.Urls[0]);
        Assert.Equal(StopReason.ToolUse, result.StopReason);
        Assert.Equal("int_1", result.ResponseId);
        Assert.NotNull(result.UsageStats);
        Assert.Equal(800, result.UsageStats!.Input);
        Assert.Equal(80, result.UsageStats.Output);
        Assert.Equal(200, result.UsageStats.CacheRead);
        Assert.Equal(30, result.UsageStats.Reasoning);
        Assert.Equal(1080, result.UsageStats.TotalTokens);
        var thinking = Assert.IsType<ThinkingContent>(result.Content[0]);
        Assert.Equal("Plan ", thinking.Thinking);
        Assert.Equal("sig-1", thinking.Signature);
        Assert.Equal("Hello", Assert.IsType<TextContent>(result.Content[1]).Text);
        var tool = Assert.IsType<ToolCallContent>(result.Content[2]);
        Assert.Equal("fc_1", tool.Id);
        Assert.Equal("lookup", tool.Name);
        Assert.Equal("pi", Assert.IsType<JsonObject>(tool.Arguments)["q"]?.GetValue<string>());
    }

    [Fact]
    public async Task OnResponseFiresBeforeRetryAndFinalErrorPreservesMessage()
    {
        var statuses = new List<int>();
        var handler = new SequenceHandler((_, idx) =>
        {
            if (idx == 0)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                {
                    Content = new StringContent("""{"error":{"message":"Slow down, please retry in 1s"}}""", Encoding.UTF8, "application/json"),
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent("""{"error":{"message":"You have reached your monthly allowance."}}""", Encoding.UTF8, "application/json"),
            });
        });
        using var http = new HttpClient(handler);

        var stream = GoogleInteractions.Stream(
            UltraModel(),
            new TranscriptContext([new UserMessage("Hi", 0)]),
            new GoogleInteractionsOptions
            {
                Headers = new Dictionary<string, string?> { ["Authorization"] = "Bearer token" },
                MaxRetries = 2,
                MaxRetryDelayMs = 10,
                OnResponse = (res, _) =>
                {
                    statuses.Add(res.Status);
                    return Task.CompletedTask;
                },
            },
            httpClient: http);

        var result = await stream.WaitForDoneAsync();

        Assert.Equal([429, 429], statuses);
        Assert.Equal(StopReason.Error, result.StopReason);
        Assert.Contains("You have reached your monthly allowance.", result.ErrorMessage);
        Assert.Contains("https://ai.dev/connect", result.ErrorMessage);
    }
}
