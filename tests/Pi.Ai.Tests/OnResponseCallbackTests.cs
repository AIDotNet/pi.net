using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Pi.Ai.Api;
using Pi.Ai.Models;
using Pi.Ai.Types;
using Xunit;

namespace Pi.Ai.Tests;

public class OnResponseCallbackTests
{
    private sealed class RetryThenOkHandler(Func<HttpResponseMessage> okResponse) : HttpMessageHandler
    {
        private int _calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var idx = Interlocked.Increment(ref _calls) - 1;
            if (idx == 0)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
                {
                    Content = new StringContent("""{"error":{"message":"transient"}}""", Encoding.UTF8, "application/json"),
                });
            }
            return Task.FromResult(okResponse());
        }
    }

    private static TranscriptContext SimpleContext() => new([new UserMessage("hi", 0)]);

    private static ModelSpec MakeModel(string api, string provider = "test", string baseUrl = "https://example.test") => new()
    {
        Id = "test-model",
        Name = "Test",
        Api = api,
        Provider = provider,
        BaseUrl = baseUrl,
        Input = ["text", "image"],
        MaxTokens = 1024,
        Cost = new ModelCostRates(0, 0, 0, 0),
    };

    private static HttpResponseMessage SseResponse(string payload) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(payload, Encoding.UTF8, "text/event-stream"),
    };

    private static HttpResponseMessage JsonResponse(string payload) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(payload, Encoding.UTF8, "application/json"),
    };

    [Fact]
    public async Task AnthropicMessages_InvokesOnResponseBeforeRetry()
    {
        var statuses = new List<int>();
        using var http = new HttpClient(new RetryThenOkHandler(() => SseResponse(
            "event: message_start\ndata: {\"type\":\"message_start\",\"message\":{\"id\":\"m1\",\"usage\":{\"input_tokens\":1,\"output_tokens\":0}}}\n\n" +
            "event: message_delta\ndata: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"},\"usage\":{\"output_tokens\":1}}\n\n" +
            "event: message_stop\ndata: {\"type\":\"message_stop\"}\n\n")));
        await AnthropicMessages.Stream(MakeModel("anthropic-messages", "anthropic"), SimpleContext(), new SimpleStreamOptions
        {
            ApiKey = "k",
            MaxRetries = 1,
            MaxRetryDelayMs = 10,
            OnResponse = (r, _) => { statuses.Add(r.Status); return Task.CompletedTask; },
        }, http).WaitForDoneAsync();

        Assert.Equal([500, 200], statuses);
    }

    [Fact]
    public async Task OpenAiCompletions_InvokesOnResponseBeforeRetry()
    {
        var statuses = new List<int>();
        using var http = new HttpClient(new RetryThenOkHandler(() => SseResponse(
            "data: {\"id\":\"c1\",\"choices\":[{\"delta\":{\"content\":\"ok\"},\"finish_reason\":\"stop\"}]}\n\n" +
            "data: [DONE]\n\n")));
        await OpenAiCompletions.Stream(MakeModel("openai-completions", "openai"), SimpleContext(), new SimpleStreamOptions
        {
            ApiKey = "k",
            MaxRetries = 1,
            MaxRetryDelayMs = 10,
            OnResponse = (r, _) => { statuses.Add(r.Status); return Task.CompletedTask; },
        }, http).WaitForDoneAsync();

        Assert.Equal([500, 200], statuses);
    }

    [Fact]
    public async Task OpenAiResponses_InvokesOnResponseBeforeRetry()
    {
        var statuses = new List<int>();
        using var http = new HttpClient(new RetryThenOkHandler(() => SseResponse(
            "data: {\"type\":\"response.completed\",\"response\":{\"id\":\"r1\",\"status\":\"completed\",\"output\":[]}}\n\n")));
        await OpenAiResponses.Stream(MakeModel("openai-responses", "openai"), SimpleContext(), new OpenAiResponsesOptions
        {
            ApiKey = "k",
            MaxRetries = 1,
            MaxRetryDelayMs = 10,
            OnResponse = (r, _) => { statuses.Add(r.Status); return Task.CompletedTask; },
        }, http).WaitForDoneAsync();

        Assert.Equal([500, 200], statuses);
    }

    [Fact]
    public async Task GoogleGenerativeAi_InvokesOnResponseBeforeRetry()
    {
        var statuses = new List<int>();
        using var http = new HttpClient(new RetryThenOkHandler(() => SseResponse(
            "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"ok\"}]},\"finishReason\":\"STOP\"}]}\n\n")));
        await GoogleGenerativeAi.Stream(MakeModel("google-generative-ai", "google"), SimpleContext(), new GoogleOptions
        {
            ApiKey = "k",
            MaxRetries = 1,
            MaxRetryDelayMs = 10,
            OnResponse = (r, _) => { statuses.Add(r.Status); return Task.CompletedTask; },
        }, http).WaitForDoneAsync();

        Assert.Equal([500, 200], statuses);
    }

    [Fact]
    public async Task OpenRouterImages_InvokesOnResponseBeforeRetry()
    {
        var statuses = new List<int>();
        using var http = new HttpClient(new RetryThenOkHandler(() => JsonResponse(
            """{"id":"img1","choices":[{"message":{"content":"done"}}]}""")));
        await OpenRouterImages.GenerateImages(
            MakeModel("openrouter-images", "openrouter"),
            new ImagesContext { Input = [new TextContent("cat")] },
            new ImagesOptions
            {
                ApiKey = "k",
                MaxRetries = 1,
                MaxRetryDelayMs = 10,
                OnResponse = (r, _) => { statuses.Add(r.Status); return Task.CompletedTask; },
            },
            http);

        Assert.Equal([500, 200], statuses);
    }

    [Fact]
    public async Task TypesafeSystemOne_InvokesOnResponseBeforeRetry()
    {
        var statuses = new List<int>();
        using var http = new HttpClient(new RetryThenOkHandler(() => JsonResponse(
            """{"answers":{"ok":{"type":"noul","noul":0.9}}}""")));
        await TypesafeSystemOne.ClassifyAsync(
            MakeModel("typesafe-system-one", "typesafe"),
            new ClassifierContext
            {
                State = new JsonObject { ["text"] = "hello" },
                Questions = new Dictionary<string, ClassifierQuestion>
                {
                    ["ok"] = new ClassifierBoolQuestion("Is ok?", "yes", "no"),
                },
            },
            new ClassifierOptions
            {
                ApiKey = "k",
                MaxRetries = 1,
                MaxRetryDelayMs = 10,
                OnResponse = (r, _) => { statuses.Add(r.Status); return Task.CompletedTask; },
            },
            http);

        Assert.Equal([500, 200], statuses);
    }

    [Fact]
    public async Task PiImage_InvokesOnResponseBeforeRetry()
    {
        var statuses = new List<int>();
        using var http = new HttpClient(new RetryThenOkHandler(() => JsonResponse(
            """{"output":[{"type":"text","text":"done"}]}""")));
        await PiImage.GenerateImages(
            MakeModel("pi-image", "radius"),
            new ImagesContext { Input = [new TextContent("cat")] },
            new ImagesOptions
            {
                ApiKey = "k",
                MaxRetries = 1,
                MaxRetryDelayMs = 10,
                OnResponse = (r, _) => { statuses.Add(r.Status); return Task.CompletedTask; },
            },
            http);

        Assert.Equal([500, 200], statuses);
    }

    private sealed class LlamaClassifyHandler : HttpMessageHandler
    {
        private int _completionCalls;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/tokenize", StringComparison.Ordinal))
            {
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
                var content = body["content"]!.GetValue<string>();
                var tokens = content switch
                {
                    "\n" => new JsonArray(1),
                    "\nYes" => new JsonArray(1, 2),
                    "\nNo" => new JsonArray(1, 3),
                    _ => new JsonArray(99),
                };
                return JsonResponse(new JsonObject { ["tokens"] = tokens }.ToJsonString());
            }
            if (path.EndsWith("/apply-template", StringComparison.Ordinal))
            {
                return JsonResponse("""{"prompt":"p"}""");
            }
            var idx = Interlocked.Increment(ref _completionCalls) - 1;
            if (idx == 0)
            {
                return new HttpResponseMessage(HttpStatusCode.InternalServerError)
                {
                    Content = new StringContent("""{"error":{"message":"transient"}}""", Encoding.UTF8, "application/json"),
                };
            }
            return JsonResponse("""{"completion_probabilities":[{"top_logprobs":[{"id":2,"logprob":-0.1},{"id":3,"logprob":-2.0}]}]}""");
        }
    }

    [Fact]
    public async Task LlamaCppClassify_InvokesOnResponseBeforeRetry()
    {
        var statuses = new List<int>();
        using var http = new HttpClient(new LlamaClassifyHandler());
        await LlamaCppClassify.Classify(
            MakeModel("llama-cpp-classify", "llama"),
            new ClassifierContext
            {
                State = new JsonObject { ["text"] = "hello" },
                Questions = new Dictionary<string, ClassifierQuestion>
                {
                    ["ok"] = new ClassifierBoolQuestion("Is ok?", "yes", "no"),
                },
            },
            new ClassifierOptions
            {
                ApiKey = "k",
                MaxRetries = 1,
                MaxRetryDelayMs = 10,
                OnResponse = (r, _) => { statuses.Add(r.Status); return Task.CompletedTask; },
            },
            http);

        Assert.Equal([500, 200], statuses);
    }
}
