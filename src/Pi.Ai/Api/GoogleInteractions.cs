using System.Text;
using System.Text.Json.Nodes;
using Pi.Ai.Auth.OAuth;
using Pi.Ai.Models;
using Pi.Ai.Stream;
using Pi.Ai.Types;
using Pi.Ai.Utils;

namespace Pi.Ai.Api;

/// <summary>
/// Google Interactions API 专属流选项。对应 TS <c>GoogleInteractionsOptions</c>（api/google-interactions.ts）。
/// </summary>
public sealed record GoogleInteractionsOptions
{
    public CancellationToken Signal { get; init; }

    public string? ApiKey { get; init; }

    public IReadOnlyDictionary<string, string?>? Headers { get; init; }

    public int? TimeoutMs { get; init; }

    public int? MaxRetries { get; init; }

    public int? MaxRetryDelayMs { get; init; }

    public int? MaxTokens { get; init; }

    public double? Temperature { get; init; }

    public string? SessionId { get; init; }

    public ClientIdentity? Identity { get; init; }

    public IReadOnlyDictionary<string, string>? Env { get; init; }

    public string? ToolChoice { get; init; }

    /// <summary>发送到 <c>generation_config.thinking_level</c> 的小写档位（minimal/low/medium/high/xhigh）。</summary>
    public string? ThinkingLevel { get; init; }

    public Func<JsonObject, ModelSpec, Task<JsonObject?>>? OnPayload { get; init; }

    public Func<ProviderResponse, ModelSpec, Task>? OnResponse { get; init; }

    public Func<JsonObject, ModelSpec, Task>? OnProviderStreamEvent { get; init; }
}

/// <summary>
/// Google AI Ultra 套餐的 Google Interactions API 实现：
/// <c>POST &lt;baseUrl&gt;/interactions:createPerUserQuota</c>（无状态 <c>store: false</c> + SSE 步骤流）。
/// 对应 TS <c>packages/ai/src/api/google-interactions.ts</c>。
/// </summary>
public static class GoogleInteractions
{
    private const string DefaultBaseUrl = "https://generativelanguage.googleapis.com/v1beta";
    private const string SkipThoughtSignature = "skip_thought_signature_validator";

    public static IAssistantMessageEventStream Stream(
        ModelSpec model,
        TranscriptContext context,
        GoogleInteractionsOptions? options = null,
        HttpClient? httpClient = null,
        CancellationToken cancellationToken = default)
    {
        var stream = new AssistantMessageEventStream();
        var client = httpClient ?? OAuthHttp.Shared;
        var signal = options?.Signal ?? default;

        _ = Task.Run(async () =>
        {
            var output = new OpenAiResponsesShared.MutableAssistantMessage(
                model.Id, model.Api, model.Provider);
            try
            {
                var hasAuthorization = options?.Headers?.Keys.Any(
                    name => string.Equals(name, "authorization", StringComparison.OrdinalIgnoreCase)) == true;
                if (!hasAuthorization)
                {
                    throw new InvalidOperationException($"No credentials for provider: {model.Provider}");
                }

                var baseUrl = string.IsNullOrEmpty(model.BaseUrl) ? DefaultBaseUrl : model.BaseUrl.TrimEnd('/');
                var url = $"{baseUrl}/interactions:createPerUserQuota";
                var payload = BuildRequest(model, context, options);
                if (options?.OnPayload is { } onPayload)
                {
                    var transformed = await onPayload(payload, model).ConfigureAwait(false);
                    if (transformed is not null) payload = transformed;
                }

                var response = await ProviderRetry.RetryAsync(async () =>
                {
                    using var perCallCts = CancellationTokenSource.CreateLinkedTokenSource(signal, cancellationToken);
                    if (options?.TimeoutMs is > 0 and var timeout) perCallCts.CancelAfter(timeout);

                    using var request = new HttpRequestMessage(HttpMethod.Post, url)
                    {
                        Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
                    };
                    Identity.ApplyIdentityHeaders(request, Identity.TargetOf(model), options?.Identity);
                    request.Headers.TryAddWithoutValidation("accept", "text/event-stream");
                    Identity.ApplyOverrides(request, options?.Headers);

                    HttpResponseMessage httpResponse;
                    try
                    {
                        httpResponse = await client.SendAsync(
                            request, HttpCompletionOption.ResponseHeadersRead, perCallCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (signal.IsCancellationRequested)
                    {
                        throw new OperationCanceledException("Request aborted", signal);
                    }
                    catch (OperationCanceledException)
                    {
                        throw new TimeoutException($"Google response headers timed out after {options?.TimeoutMs}ms");
                    }

                    var responseHeaders = ReadHeaders(httpResponse);
                    if (options?.OnResponse is { } onResponse)
                    {
                        await onResponse(new ProviderResponse
                        {
                            Status = (int)httpResponse.StatusCode,
                            Headers = responseHeaders,
                        }, model).ConfigureAwait(false);
                    }

                    if (!httpResponse.IsSuccessStatusCode)
                    {
                        var body = await httpResponse.Content.ReadAsStringAsync(perCallCts.Token).ConfigureAwait(false);
                        var status = (int)httpResponse.StatusCode;
                        httpResponse.Dispose();
                        var classified = GoogleInteractionsErrors.ClassifyGoogleInteractionsError(
                            status, responseHeaders, body, model.Id);
                        if (classified.Final)
                        {
                            throw new InvalidOperationException(classified.Message);
                        }
                        // Empty body preserves classified.Message in ProviderError.Normalize/Format while keeping Status/Headers for retry.
                        throw new ProviderHttpException(status, "", classified.Message, responseHeaders);
                    }

                    return httpResponse;
                }, new ProviderRetryOptions
                {
                    MaxRetries = options?.MaxRetries,
                    MaxRetryDelayMs = options?.MaxRetryDelayMs,
                    Signal = signal,
                }).ConfigureAwait(false);

                using (response)
                {
                    stream.Push(new AssistantMessageEvent.Start(output.Snapshot()));
                    var converter = new StepConverter(model, output, evt => stream.Push(evt));
                    using var streamCts = CancellationTokenSource.CreateLinkedTokenSource(signal, cancellationToken);
                    await using var content = await response.Content.ReadAsStreamAsync(streamCts.Token).ConfigureAwait(false);
                    await foreach (var sse in AiSse.EventsAsync(content, streamCts.Token).ConfigureAwait(false))
                    {
                        if (string.IsNullOrEmpty(sse.Data) || sse.Data == "[DONE]") continue;
                        if (JsonNode.Parse(sse.Data) is not JsonObject ev) continue;
                        if (options?.OnProviderStreamEvent is { } onEvent)
                        {
                            await onEvent(ev, model).ConfigureAwait(false);
                        }
                        converter.Handle(ev);
                        if (converter.Status is not null) break;
                    }

                    if (signal.IsCancellationRequested)
                    {
                        throw new OperationCanceledException("Request was aborted", signal);
                    }
                    if (converter.Status is null)
                    {
                        throw new InvalidOperationException("Google stream ended before interaction.completed");
                    }

                    output.RawStopReason = converter.Status;
                    var reason = MapStatus(converter.Status);
                    if (reason == StopReason.Error)
                    {
                        throw new InvalidOperationException($"Interaction ended with status {converter.Status}");
                    }
                    output.StopReason = reason;
                    var done = output.Snapshot();
                    stream.Push(new AssistantMessageEvent.Done(reason, done));
                    stream.End(done);
                }
            }
            catch (Exception error)
            {
                output.StopReason = signal.IsCancellationRequested ? StopReason.Aborted : StopReason.Error;
                output.ErrorMessage = ProviderError.Format(ProviderError.Normalize(error));
                var failed = output.Snapshot();
                stream.Push(new AssistantMessageEvent.Error(output.StopReason, output.ErrorMessage ?? "", failed));
                stream.End(failed);
            }
        }, CancellationToken.None);

        return stream;
    }

    public static IAssistantMessageEventStream StreamSimple(
        ModelSpec model,
        TranscriptContext context,
        SimpleStreamOptions? options = null,
        HttpClient? httpClient = null,
        CancellationToken cancellationToken = default)
    {
        int? maxTokens = options?.MaxTokens is { } requested
            ? SimpleOptions.ClampMaxTokensToContext(model, context, requested)
            : (model.MaxTokens > 0 ? SimpleOptions.ClampMaxTokensToContext(model, context, (int)model.MaxTokens) : null);

        var toolChoice = options?.ToolChoice switch
        {
            JsonValue v when v.TryGetValue<string>(out var s) => s,
            _ => null,
        };

        var level = ThinkingLevels.Clamp(model, options?.Reasoning ?? "off");
        var thinkingLevel = level == "off"
            ? null
            : GoogleShared.ResolveGoogleThinkingLevel(model, level);

        return Stream(model, context, new GoogleInteractionsOptions
        {
            Signal = options?.Signal ?? default,
            ApiKey = options?.ApiKey,
            Headers = options?.Headers,
            TimeoutMs = options?.TimeoutMs,
            MaxRetries = options?.MaxRetries,
            MaxRetryDelayMs = options?.MaxRetryDelayMs,
            MaxTokens = maxTokens,
            Temperature = options?.Temperature,
            SessionId = options?.SessionId,
            Identity = options?.Identity,
            Env = options?.Env,
            ToolChoice = toolChoice,
            ThinkingLevel = thinkingLevel,
            OnPayload = options?.OnPayload,
            OnResponse = options?.OnResponse,
            OnProviderStreamEvent = options?.OnProviderStreamEvent,
        }, httpClient, cancellationToken);
    }

    internal static JsonObject BuildRequest(
        ModelSpec model,
        TranscriptContext context,
        GoogleInteractionsOptions? options)
    {
        var normalized = Transcript.CollapseSystemMessages(context);
        var systemMessage = Transcript.GetInitialSystemMessage(normalized.Messages);
        var systemInstruction = systemMessage is not null ? Text.GetSystemMessageText(systemMessage) : "";
        var tools = Transcript.GetCurrentTools(normalized.Messages);

        var generationConfig = new JsonObject();
        if (!string.IsNullOrEmpty(options?.ThinkingLevel))
        {
            generationConfig["thinking_level"] = options.ThinkingLevel;
            generationConfig["thinking_summaries"] = "auto";
        }
        if (options?.MaxTokens is { } maxTokens)
            generationConfig["max_output_tokens"] = maxTokens;
        if (tools.Count > 0 && !string.IsNullOrEmpty(options?.ToolChoice))
            generationConfig["tool_choice"] = options.ToolChoice;

        var request = new JsonObject
        {
            ["model"] = model.Id,
            ["store"] = false,
            ["stream"] = true,
        };
        if (systemInstruction.Length > 0)
            request["system_instruction"] = SanitizeUnicode.SanitizeSurrogates(systemInstruction);
        if (tools.Count > 0)
        {
            var toolArray = new JsonArray();
            foreach (var tool in tools)
            {
                var entry = new JsonObject
                {
                    ["type"] = "function",
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                };
                if (ConstrainedSampling.GetJsonSchemaToolParameters(tool, false) is { } parameters)
                    entry["parameters"] = parameters;
                toolArray.Add(entry);
            }
            request["tools"] = toolArray;
        }
        if (generationConfig.Count > 0)
            request["generation_config"] = generationConfig;
        request["input"] = ConvertMessages(model, normalized);
        return request;
    }

    private static JsonArray ConvertMessages(ModelSpec model, TranscriptContext context)
    {
        var messages = TransformMessages.Transform(Transcript.WithoutInitialSystemMessage(context.Messages), model);
        var steps = new JsonArray();

        foreach (var message in messages)
        {
            switch (message)
            {
                case UserMessage user:
                {
                    var content = new JsonArray();
                    if (user.Content is MessageContent.Text textContent)
                    {
                        content.Add(new JsonObject
                        {
                            ["type"] = "text",
                            ["text"] = SanitizeUnicode.SanitizeSurrogates(textContent.Value),
                        });
                    }
                    else if (user.Content is MessageContent.Blocks blocks)
                    {
                        foreach (var block in blocks.Value)
                        {
                            if (ConvertContent(block) is { } converted) content.Add(converted);
                        }
                    }
                    if (content.Count > 0)
                    {
                        steps.Add(new JsonObject
                        {
                            ["type"] = "user_input",
                            ["content"] = content,
                        });
                    }
                    break;
                }
                case AssistantMessage assistant:
                {
                    var signed = false;
                    foreach (var block in assistant.Content)
                    {
                        switch (block)
                        {
                            case ThinkingContent thinking:
                            {
                                signed |= !string.IsNullOrEmpty(thinking.Signature);
                                var step = new JsonObject { ["type"] = "thought" };
                                if (!string.IsNullOrEmpty(thinking.Signature))
                                    step["signature"] = thinking.Signature;
                                if (!string.IsNullOrWhiteSpace(thinking.Thinking))
                                {
                                    step["summary"] = new JsonArray
                                    {
                                        new JsonObject
                                        {
                                            ["type"] = "text",
                                            ["text"] = SanitizeUnicode.SanitizeSurrogates(thinking.Thinking),
                                        },
                                    };
                                }
                                steps.Add(step);
                                break;
                            }
                            case TextContent text when text.Text.Length > 0:
                            {
                                var textNode = new JsonObject
                                {
                                    ["type"] = "text",
                                    ["text"] = SanitizeUnicode.SanitizeSurrogates(text.Text),
                                };
                                if (steps.Count > 0
                                    && steps[^1] is JsonObject prev
                                    && prev["type"]?.GetValue<string>() == "model_output"
                                    && prev["content"] is JsonArray prevContent)
                                {
                                    prevContent.Add(textNode);
                                }
                                else
                                {
                                    steps.Add(new JsonObject
                                    {
                                        ["type"] = "model_output",
                                        ["content"] = new JsonArray { textNode },
                                    });
                                }
                                break;
                            }
                            case ToolCallContent call:
                            {
                                if (!signed)
                                {
                                    steps.Add(new JsonObject
                                    {
                                        ["type"] = "thought",
                                        ["signature"] = SkipThoughtSignature,
                                    });
                                    signed = true;
                                }
                                var argsNode = call.Arguments switch
                                {
                                    JsonObject jo => jo.DeepClone(),
                                    null => new JsonObject(),
                                    _ => JsonNode.Parse(ProviderError.SafeJsonStringify(call.Arguments)) ?? new JsonObject(),
                                };
                                steps.Add(new JsonObject
                                {
                                    ["type"] = "function_call",
                                    ["id"] = call.Id,
                                    ["name"] = call.Name,
                                    ["arguments"] = argsNode,
                                });
                                break;
                            }
                        }
                    }
                    break;
                }
                case ToolResultMessage toolResult:
                {
                    var images = toolResult.Content.OfType<ImageContent>().ToList();
                    var text = string.Join("\n", toolResult.Content.OfType<TextContent>().Select(c => c.Text));
                    JsonNode resultNode;
                    if (images.Count > 0)
                    {
                        var resultArray = new JsonArray();
                        if (text.Length > 0)
                        {
                            resultArray.Add(new JsonObject
                            {
                                ["type"] = "text",
                                ["text"] = SanitizeUnicode.SanitizeSurrogates(text),
                            });
                        }
                        foreach (var img in images)
                        {
                            if (ConvertContent(img) is { } converted) resultArray.Add(converted);
                        }
                        resultNode = resultArray;
                    }
                    else
                    {
                        resultNode = JsonValue.Create(SanitizeUnicode.SanitizeSurrogates(text));
                    }

                    var step = new JsonObject
                    {
                        ["type"] = "function_result",
                        ["call_id"] = toolResult.ToolCallId,
                        ["name"] = toolResult.ToolName,
                        ["result"] = resultNode,
                    };
                    if (toolResult.IsError)
                        step["is_error"] = true;
                    steps.Add(step);
                    break;
                }
            }
        }

        return steps;
    }

    private static JsonObject? ConvertContent(ContentBlock block) => block switch
    {
        TextContent text => new JsonObject
        {
            ["type"] = "text",
            ["text"] = SanitizeUnicode.SanitizeSurrogates(text.Text),
        },
        ImageContent image => new JsonObject
        {
            ["type"] = "image",
            ["mime_type"] = image.MimeType ?? "image/png",
            ["data"] = image.Data,
        },
        _ => null,
    };

    private static StopReason MapStatus(string status) => status switch
    {
        "completed" => StopReason.Stop,
        "requires_action" => StopReason.ToolUse,
        "incomplete" => StopReason.Length,
        _ => StopReason.Error,
    };

    private static Dictionary<string, string> ReadHeaders(HttpResponseMessage response)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in response.Headers)
            headers[kv.Key] = string.Join(",", kv.Value);
        return headers;
    }

    private sealed class StepConverter(
        ModelSpec model,
        OpenAiResponsesShared.MutableAssistantMessage output,
        Action<AssistantMessageEvent> emit)
    {
        private readonly Dictionary<int, int> _blocks = [];
        private readonly Dictionary<int, ToolCallArgumentsStream> _toolArguments = [];
        private readonly Dictionary<int, StringBuilder> _textBuffers = [];
        private readonly Dictionary<int, StringBuilder> _thinkingBuffers = [];
        private readonly Dictionary<int, StringBuilder> _signatureBuffers = [];
        private long _sequence;

        public string? Status { get; private set; }

        public void Handle(JsonObject ev)
        {
            switch (ev.Str("event_type"))
            {
                case "step.start":
                    if (ev["index"] is JsonValue sv && sv.TryGetValue<int>(out var si) && ev["step"] is JsonObject step)
                        Start(si, step);
                    break;
                case "step.delta":
                    if (ev["index"] is JsonValue dv && dv.TryGetValue<int>(out var di) && ev["delta"] is JsonObject delta)
                        Delta(di, delta);
                    break;
                case "step.stop":
                    if (ev["index"] is JsonValue evi && evi.TryGetValue<int>(out var stopIndex))
                        Stop(stopIndex);
                    break;
                case "interaction.completed":
                    if (ev["interaction"] is JsonObject interaction)
                    {
                        if (string.IsNullOrEmpty(output.ResponseId))
                            output.ResponseId = interaction.Str("id");
                        if (interaction["usage"] is JsonObject usage)
                            SetUsage(usage);
                        Status = interaction.Str("status");
                    }
                    break;
                case "error":
                    var message = (ev["error"] as JsonObject)?.Str("message") ?? "Google stream error";
                    throw new InvalidOperationException(message);
            }
        }

        private void Start(int index, JsonObject step)
        {
            var type = step.Str("type");
            if (type == "thought")
            {
                var signature = step.Str("signature");
                output.Content.Add(new ThinkingContent("", signature));
                var contentIndex = output.Content.Count - 1;
                _blocks[index] = contentIndex;
                _thinkingBuffers[index] = new StringBuilder();
                _signatureBuffers[index] = new StringBuilder(signature ?? "");
                emit(new AssistantMessageEvent.ThinkingStart(contentIndex, output.Snapshot()));
            }
            else if (type == "model_output")
            {
                output.Content.Add(new TextContent(""));
                var contentIndex = output.Content.Count - 1;
                _blocks[index] = contentIndex;
                _textBuffers[index] = new StringBuilder();
                emit(new AssistantMessageEvent.TextStart(contentIndex, output.Snapshot()));
            }
            else if (type == "function_call")
            {
                var id = step.Str("id") ?? "";
                var name = step.Str("name") ?? "";
                output.Content.Add(new ToolCallContent(id, name, new JsonObject()));
                var contentIndex = output.Content.Count - 1;
                _blocks[index] = contentIndex;
                _toolArguments[index] = new ToolCallArgumentsStream();
                emit(new AssistantMessageEvent.ToolCallStart(contentIndex, output.Snapshot()));
            }
        }

        private void Delta(int index, JsonObject delta)
        {
            if (!_blocks.TryGetValue(index, out var contentIndex)) return;
            var block = output.Content[contentIndex];
            var type = delta.Str("type");

            if (type == "text" && block is TextContent)
            {
                var text = delta.Str("text") ?? "";
                if (text.Length == 0) return;
                var buffer = _textBuffers[index];
                buffer.Append(text);
                output.Content[contentIndex] = new TextContent(buffer.ToString());
                emit(new AssistantMessageEvent.TextDelta(contentIndex, text, _sequence++, output.Snapshot()));
            }
            else if (type == "thought_summary" && block is ThinkingContent)
            {
                var content = delta["content"] as JsonObject;
                var text = content?.Str("type") == "text" ? content.Str("text") ?? "" : "";
                if (text.Length == 0) return;
                var buffer = _thinkingBuffers[index];
                buffer.Append(text);
                var sig = _signatureBuffers[index].Length > 0 ? _signatureBuffers[index].ToString() : null;
                output.Content[contentIndex] = new ThinkingContent(buffer.ToString(), sig);
                emit(new AssistantMessageEvent.ThinkingDelta(contentIndex, text, _sequence++, sig, output.Snapshot()));
            }
            else if (type == "thought_signature" && block is ThinkingContent)
            {
                var chunk = delta.Str("signature") ?? "";
                if (chunk.Length == 0) return;
                var sigBuf = _signatureBuffers[index];
                sigBuf.Append(chunk);
                output.Content[contentIndex] = new ThinkingContent(_thinkingBuffers[index].ToString(), sigBuf.ToString());
            }
            else if (type == "arguments_delta" && block is ToolCallContent call)
            {
                var argDelta = delta.Str("arguments");
                if (string.IsNullOrEmpty(argDelta) || !_toolArguments.TryGetValue(index, out var argStream)) return;
                var partial = argStream.Append(argDelta);
                output.Content[contentIndex] = call with { Arguments = partial };
                emit(new AssistantMessageEvent.ToolCallDelta(contentIndex, index, argDelta, output.Snapshot()));
            }
        }

        private void Stop(int index)
        {
            if (!_blocks.Remove(index, out var contentIndex)) return;
            var block = output.Content[contentIndex];
            if (block is TextContent text)
            {
                _textBuffers.Remove(index);
                emit(new AssistantMessageEvent.TextEnd(contentIndex, text.Text, output.Snapshot()));
            }
            else if (block is ThinkingContent thinking)
            {
                _thinkingBuffers.Remove(index);
                _signatureBuffers.Remove(index);
                emit(new AssistantMessageEvent.ThinkingEnd(contentIndex, thinking.Thinking, output.Snapshot()));
            }
            else if (block is ToolCallContent call)
            {
                var (arguments, argumentsError) = _toolArguments.Remove(index, out var argStream)
                    ? argStream.Finish()
                    : (new JsonObject(), null);
                var updated = call with { Arguments = arguments, ArgumentsError = argumentsError };
                output.Content[contentIndex] = updated;
                emit(new AssistantMessageEvent.ToolCallEnd(contentIndex, updated, output.Snapshot()));
            }
        }

        private void SetUsage(JsonObject usage)
        {
            var cached = (long)(usage.Num("total_cached_tokens") ?? 0);
            var thought = (long)(usage.Num("total_thought_tokens") ?? 0);
            var input = (long)(usage.Num("total_input_tokens") ?? 0) - cached;
            var outputTokens = (long)(usage.Num("total_output_tokens") ?? 0) + thought;
            var totalTokens = (long)(usage.Num("total_tokens") ?? 0);
            var recorded = new Usage(input, outputTokens, cached, 0)
            {
                Reasoning = thought,
                TotalTokens = totalTokens,
                Cost = UsageCost.Zero,
            };
            output.Usage = ModelOperations.CalculateCost(model, recorded);
        }
    }
}
