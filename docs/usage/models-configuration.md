# Models Configuration

<!-- Generated from src/Pi.CodingAgent/Assets/schemas/models.schema.json. Do not edit by hand; run `node scripts/gen-models-configuration.mjs`. -->

This reference lists the fields of `models.json`, generated from the JSON Schema the port publishes.

Add `"$schema": "https://pi.dev/schemas/models.schema.json"` to `models.json` for editor validation and completion.

## Providers

Each key under `providers` is a provider ID. A built-in provider ID changes that provider. Any other ID adds a provider, which needs `baseUrl` and an `api` at provider or model level.

| Field | Type | Default | Description |
|---|---|---|---|
| `name` | string |  | Display name. |
| `baseUrl` | string |  | API base URL. Also applies to the provider's built-in models. |
| `apiKey` | string |  | Literal key, "$NAME" environment interpolation, or "!command" output. |
| `api` | string |  | API for the provider's chat models, such as "openai-completions", "openai-responses", "anthropic-messages", or "google-generative-ai". |
| `oauth` | `"radius"` |  | OAuth login flow. Requires baseUrl. |
| `headers` | object |  | Request headers. Values resolve like apiKey. |
| `compat` | [object](#compatibility) |  | Provider and model compatibility overrides. |
| `authHeader` | boolean | `false` | Whether to send the resolved API key as Authorization: Bearer. |
| `models` | [`object[]`](#models) |  |  |
| `modelOverrides` | [object](#model-overrides) |  |  |
| `imageModelOverrides` | [object](#image-model-overrides) |  |  |
| `classifierModelOverrides` | [object](#classifier-model-overrides) |  |  |

## Models

Each `models` entry adds a model to the provider. `type` says what the model is for: `"chat"` (the default) for conversations, `"image"` for image generation, `"classifier"` for decision models. An entry whose `type` and `id` match an existing model replaces it; a chat model and a decision model may share an `id`.

The provider `api` applies to chat models. Image and decision models set `api` themselves, unless they replace the provider's model of the same type and `id`, whose `api` they keep. A built-in API of another model type is rejected.

### Chat models

| Field | Type | Default | Description |
|---|---|---|---|
| `type` | `"chat"` | `"chat"` | A chat model. |
| `id` | string |  | Required. Model ID sent to the API. |
| `name` | string |  | Display name, also matched by --model patterns. |
| `api` | string |  | Overrides the provider api. |
| `baseUrl` | string |  | Overrides the provider baseUrl. |
| `input` | `("text" \| "image")[]` | `["text"]` |  |
| `inputLimits` | [object](#input-limits) |  |  |
| `cost` | object |  |  |
| `cost.input` | number |  | Required. Input cost in USD per million tokens. |
| `cost.output` | number |  | Required. Output cost in USD per million tokens. |
| `cost.cacheRead` | number |  | Required. Cache-read cost in USD per million tokens. |
| `cost.cacheWrite` | number |  | Required. Cache-write cost in USD per million tokens. |
| `cost.imageOutput` | number |  | Image output cost in USD per million tokens, for models that generate images. Image output tokens use this rate and the rest of output (text and reasoning) uses `output`. Unset means image tokens cost `output`. |
| `cost.tiers` | `object[]` |  | Request-wide pricing tiers. The highest matching input threshold applies to the full request. |
| `cost.tiers[].inputTokensAbove` | number |  | Required. Use this tier when total request input exceeds this token count. |
| `cost.tiers[].input` | number |  | Required. Input cost in USD per million tokens. |
| `cost.tiers[].output` | number |  | Required. Output cost in USD per million tokens. |
| `cost.tiers[].cacheRead` | number |  | Required. Cache-read cost in USD per million tokens. |
| `cost.tiers[].cacheWrite` | number |  | Required. Cache-write cost in USD per million tokens. |
| `headers` | object |  | Request headers. Values resolve like apiKey. |
| `reasoning` | boolean | `false` | Whether the model supports thinking. |
| `thinkingLevelMap` | object |  | Provider value sent for each thinking level. A string is sent to the provider; null hides the level. Levels left out use the provider's default value for off through high; xhigh and max are opt-in and only offered when mapped to a string. |
| `promptCache` | object |  | Best-effort prompt cache lifetime in seconds for the short and long retention tiers. Pi warms only tiers with a known lifetime. |
| `contextWindow` | number | `128000` | Context window in tokens. |
| `maxTokens` | number | `16384` | Maximum output tokens. |
| `samplingParams` | object |  | Fields merged into every request body. Applies only to OpenAI-compatible APIs. |
| `samplingParamsByThinkingLevel` | object |  | samplingParams per thinking level, merged over samplingParams. |
| `compat` | [object](#compatibility) |  | Provider and model compatibility overrides. |

### Image models

| Field | Type | Default | Description |
|---|---|---|---|
| `type` | `"image"` |  | Required. An image generation model. |
| `id` | string |  | Required. Model ID sent to the API. |
| `name` | string |  | Display name, also matched by --model patterns. |
| `api` | string |  | API for this model. Required unless the entry replaces the provider's model of the same type and ID, whose api it then keeps; the provider api applies to chat models only. |
| `baseUrl` | string |  | Overrides the provider baseUrl. |
| `input` | `("text" \| "image")[]` | `["text"]` |  |
| `inputLimits` | [object](#input-limits) |  |  |
| `cost` | object |  |  |
| `cost.input` | number |  | Required. Input cost in USD per million tokens. |
| `cost.output` | number |  | Required. Output cost in USD per million tokens. |
| `cost.cacheRead` | number |  | Required. Cache-read cost in USD per million tokens. |
| `cost.cacheWrite` | number |  | Required. Cache-write cost in USD per million tokens. |
| `cost.imageOutput` | number |  | Image output cost in USD per million tokens, for models that generate images. Image output tokens use this rate and the rest of output (text and reasoning) uses `output`. Unset means image tokens cost `output`. |
| `cost.tiers` | `object[]` |  | Request-wide pricing tiers. The highest matching input threshold applies to the full request. |
| `cost.tiers[].inputTokensAbove` | number |  | Required. Use this tier when total request input exceeds this token count. |
| `cost.tiers[].input` | number |  | Required. Input cost in USD per million tokens. |
| `cost.tiers[].output` | number |  | Required. Output cost in USD per million tokens. |
| `cost.tiers[].cacheRead` | number |  | Required. Cache-read cost in USD per million tokens. |
| `cost.tiers[].cacheWrite` | number |  | Required. Cache-write cost in USD per million tokens. |
| `headers` | object |  | Request headers. Values resolve like apiKey. |
| `output` | `"text" \| "image"[]` | `["image"]` | Output modalities. Must include "image"; "text" means the model can also return text. |

### Classifier models

| Field | Type | Default | Description |
|---|---|---|---|
| `type` | `"classifier"` |  | Required. A decision model. |
| `id` | string |  | Required. Model ID sent to the API. |
| `name` | string |  | Display name, also matched by --model patterns. |
| `api` | string |  | API for this model. Required unless the entry replaces the provider's model of the same type and ID, whose api it then keeps; the provider api applies to chat models only. |
| `baseUrl` | string |  | Overrides the provider baseUrl. |
| `input` | `("text" \| "image")[]` | `["text"]` |  |
| `inputLimits` | [object](#input-limits) |  |  |
| `cost` | object |  |  |
| `cost.input` | number |  | Required. Input cost in USD per million tokens. |
| `cost.output` | number |  | Required. Output cost in USD per million tokens. |
| `cost.cacheRead` | number |  | Required. Cache-read cost in USD per million tokens. |
| `cost.cacheWrite` | number |  | Required. Cache-write cost in USD per million tokens. |
| `cost.imageOutput` | number |  | Image output cost in USD per million tokens, for models that generate images. Image output tokens use this rate and the rest of output (text and reasoning) uses `output`. Unset means image tokens cost `output`. |
| `cost.tiers` | `object[]` |  | Request-wide pricing tiers. The highest matching input threshold applies to the full request. |
| `cost.tiers[].inputTokensAbove` | number |  | Required. Use this tier when total request input exceeds this token count. |
| `cost.tiers[].input` | number |  | Required. Input cost in USD per million tokens. |
| `cost.tiers[].output` | number |  | Required. Output cost in USD per million tokens. |
| `cost.tiers[].cacheRead` | number |  | Required. Cache-read cost in USD per million tokens. |
| `cost.tiers[].cacheWrite` | number |  | Required. Cache-write cost in USD per million tokens. |
| `headers` | object |  | Request headers. Values resolve like apiKey. |
| `contextWindow` | number |  | Required. Context window in tokens. |
| `compat` | object |  | Compatibility settings for System One classifier APIs. |
| `compat.imageInput` | `"assets" \| "images" \| "state-image-urls"` |  | How the service takes classifier images. "assets" sends TypeSafe's assets map (PNG and JPEG) and references the images from the state, as TypeSafe and Jev on Workers AI expect. "images" sends Clef's images list of data URLs (PNG, JPEG, and WebP; the model's inputLimits.images.maxPerRequest caps the count), as Clef on Workers AI expects. "state-image-urls" places image_url parts before the state, as OpenRouter expects; OpenRouter drops assets without an error. Auto-detected from the provider, baseUrl, and model ID. Classifier models read it from the provider-level compat, their models entry, and their classifierModelOverrides entry. |
| `compat.sendImageOptInHeader` | boolean |  | Whether requests with images send the TypeSafe-Danger-Zone-Images: true header, which TypeSafe's own API requires for its experimental image input. Defaults to true for the typesafe-system-one API unless the model is detected as OpenRouter. |

## Model overrides

Each `modelOverrides` key is the ID of a built-in or extension chat model. Unknown IDs are ignored. Object fields, such as `cost`, merge with the model's value field by field; other fields replace it. `imageModelOverrides` and `classifierModelOverrides` do the same for image and decision models, so a chat model and an image model with the same ID can each be changed.

| Field | Type | Default | Description |
|---|---|---|---|
| `name` | string |  | Display name, also matched by --model patterns. |
| `reasoning` | boolean |  | Whether the model supports thinking. |
| `thinkingLevelMap` | object |  | Provider value sent for each thinking level. A string is sent to the provider; null hides the level. Levels left out use the provider's default value for off through high; xhigh and max are opt-in and only offered when mapped to a string. |
| `input` | `("text" \| "image")[]` |  |  |
| `inputLimits` | [object](#input-limits) |  |  |
| `cost` | object |  |  |
| `cost.input` | number |  | Input cost in USD per million tokens. |
| `cost.output` | number |  | Output cost in USD per million tokens. |
| `cost.cacheRead` | number |  | Cache-read cost in USD per million tokens. |
| `cost.cacheWrite` | number |  | Cache-write cost in USD per million tokens. |
| `cost.imageOutput` | number |  | Image output cost in USD per million tokens, for models that generate images. Image output tokens use this rate and the rest of output (text and reasoning) uses `output`. Unset means image tokens cost `output`. |
| `cost.tiers` | `object[]` |  | Request-wide pricing tiers. The highest matching input threshold applies to the full request. |
| `cost.tiers[].inputTokensAbove` | number |  | Required. Use this tier when total request input exceeds this token count. |
| `cost.tiers[].input` | number |  | Required. Input cost in USD per million tokens. |
| `cost.tiers[].output` | number |  | Required. Output cost in USD per million tokens. |
| `cost.tiers[].cacheRead` | number |  | Required. Cache-read cost in USD per million tokens. |
| `cost.tiers[].cacheWrite` | number |  | Required. Cache-write cost in USD per million tokens. |
| `promptCache` | object |  | Best-effort prompt cache lifetime in seconds for the short and long retention tiers. Pi warms only tiers with a known lifetime. |
| `contextWindow` | number |  | Context window in tokens. |
| `maxTokens` | number |  | Maximum output tokens. |
| `samplingParams` | object |  | Fields merged into every request body. Applies only to OpenAI-compatible APIs. |
| `samplingParamsByThinkingLevel` | object |  | samplingParams per thinking level, merged over samplingParams. |
| `headers` | object |  | Request headers. Values resolve like apiKey. |
| `compat` | [object](#compatibility) |  | Provider and model compatibility overrides. |

### Image model overrides

Each `imageModelOverrides` key is the ID of an image model.

| Field | Type | Default | Description |
|---|---|---|---|
| `name` | string |  | Display name, also matched by --model patterns. |
| `input` | `("text" \| "image")[]` |  |  |
| `inputLimits` | [object](#input-limits) |  |  |
| `cost` | object |  |  |
| `cost.input` | number |  | Input cost in USD per million tokens. |
| `cost.output` | number |  | Output cost in USD per million tokens. |
| `cost.cacheRead` | number |  | Cache-read cost in USD per million tokens. |
| `cost.cacheWrite` | number |  | Cache-write cost in USD per million tokens. |
| `cost.imageOutput` | number |  | Image output cost in USD per million tokens, for models that generate images. Image output tokens use this rate and the rest of output (text and reasoning) uses `output`. Unset means image tokens cost `output`. |
| `cost.tiers` | `object[]` |  | Request-wide pricing tiers. The highest matching input threshold applies to the full request. |
| `cost.tiers[].inputTokensAbove` | number |  | Required. Use this tier when total request input exceeds this token count. |
| `cost.tiers[].input` | number |  | Required. Input cost in USD per million tokens. |
| `cost.tiers[].output` | number |  | Required. Output cost in USD per million tokens. |
| `cost.tiers[].cacheRead` | number |  | Required. Cache-read cost in USD per million tokens. |
| `cost.tiers[].cacheWrite` | number |  | Required. Cache-write cost in USD per million tokens. |
| `headers` | object |  | Request headers. Values resolve like apiKey. |
| `output` | `"text" \| "image"[]` |  | Output modalities. Must include "image"; "text" means the model can also return text. |

### Classifier model overrides

Each `classifierModelOverrides` key is the ID of a decision model.

| Field | Type | Default | Description |
|---|---|---|---|
| `name` | string |  | Display name, also matched by --model patterns. |
| `input` | `("text" \| "image")[]` |  |  |
| `inputLimits` | [object](#input-limits) |  |  |
| `cost` | object |  |  |
| `cost.input` | number |  | Input cost in USD per million tokens. |
| `cost.output` | number |  | Output cost in USD per million tokens. |
| `cost.cacheRead` | number |  | Cache-read cost in USD per million tokens. |
| `cost.cacheWrite` | number |  | Cache-write cost in USD per million tokens. |
| `cost.imageOutput` | number |  | Image output cost in USD per million tokens, for models that generate images. Image output tokens use this rate and the rest of output (text and reasoning) uses `output`. Unset means image tokens cost `output`. |
| `cost.tiers` | `object[]` |  | Request-wide pricing tiers. The highest matching input threshold applies to the full request. |
| `cost.tiers[].inputTokensAbove` | number |  | Required. Use this tier when total request input exceeds this token count. |
| `cost.tiers[].input` | number |  | Required. Input cost in USD per million tokens. |
| `cost.tiers[].output` | number |  | Required. Output cost in USD per million tokens. |
| `cost.tiers[].cacheRead` | number |  | Required. Cache-read cost in USD per million tokens. |
| `cost.tiers[].cacheWrite` | number |  | Required. Cache-write cost in USD per million tokens. |
| `headers` | object |  | Request headers. Values resolve like apiKey. |
| `contextWindow` | number |  | Context window in tokens. |
| `compat` | object |  | Compatibility settings for System One classifier APIs. |
| `compat.imageInput` | `"assets" \| "images" \| "state-image-urls"` |  | How the service takes classifier images. "assets" sends TypeSafe's assets map (PNG and JPEG) and references the images from the state, as TypeSafe and Jev on Workers AI expect. "images" sends Clef's images list of data URLs (PNG, JPEG, and WebP; the model's inputLimits.images.maxPerRequest caps the count), as Clef on Workers AI expects. "state-image-urls" places image_url parts before the state, as OpenRouter expects; OpenRouter drops assets without an error. Auto-detected from the provider, baseUrl, and model ID. Classifier models read it from the provider-level compat, their models entry, and their classifierModelOverrides entry. |
| `compat.sendImageOptInHeader` | boolean |  | Whether requests with images send the TypeSafe-Danger-Zone-Images: true header, which TypeSafe's own API requires for its experimental image input. Defaults to true for the typesafe-system-one API unless the model is detected as OpenRouter. |

## Input limits

Describes the input a model accepts: the largest provider request and the images it takes, including the resize profile applied before a new image enters conversation history.

| Field | Type | Default | Description |
|---|---|---|---|
| `maxRequestBytes` | integer |  | Maximum serialized provider request size in bytes. |
| `images` | object |  |  |
| `images.resize` | object |  | Cache-safe resize profile applied before a new image enters conversation history. |
| `images.resize.maxWidth` | integer |  |  |
| `images.resize.maxHeight` | integer |  |  |
| `images.resize.maxBytes` | integer |  | Maximum base64-encoded payload size in bytes. |
| `images.resize.jpegQuality` | integer |  |  |
| `images.maxPerMessage` | integer |  | Maximum images accepted in one provider message. |
| `images.maxPerRequest` | integer |  | Maximum images accepted across one provider request. |

## Compatibility

Provider and model compatibility overrides. The port publishes one schema for every API, so this table lists the union: a field only affects the APIs that read it, and an unsupported field is ignored rather than rejected.

| Field | Type | Default | Description |
|---|---|---|---|
| `supportsStore` | boolean |  | Whether the provider supports the store field. Default: auto-detected from URL. |
| `supportsDeveloperRole` | boolean |  | Whether the provider supports the developer role instead of system. Defaults are API-specific. |
| `supportsReasoningEffort` | boolean |  | Whether the provider supports reasoning_effort. Default: auto-detected from URL. |
| `supportsUsageInStreaming` | boolean | `true` | Whether the provider supports stream_options.include_usage for token usage in streaming responses. |
| `supportsFinishReason` | boolean | `true` | Whether streamed responses include finish_reason. When false, pi infers stop or toolUse when the stream ends. |
| `maxTokensField` | `"max_completion_tokens" \| "max_tokens"` |  | Which field to use for max tokens. Default: auto-detected from URL. |
| `requiresToolResultName` | boolean |  | Whether tool results require the name field. Default: auto-detected from URL. |
| `requiresAssistantAfterToolResult` | boolean |  | Whether a user message after tool results requires an assistant message in between. Default: auto-detected from URL. |
| `requiresNonNullAssistantContent` | boolean |  | Whether replayed assistant messages with no text (e.g. tool-call-only messages) must send "" instead of null content. Default: false. |
| `requiresToolsWithToolHistory` | boolean |  | Whether requests without tools must send "tools": [] when the conversation contains tool calls or tool results. Needed by some proxies in front of Anthropic, such as older LiteLLM versions. Default: false, the field is omitted. |
| `requiresThinkingAsText` | boolean |  | Whether thinking blocks must be converted to text blocks with &lt;thinking&gt; delimiters. Default: auto-detected from URL. |
| `requiresReasoningContentOnAssistantMessages` | boolean |  | Whether all replayed assistant messages must include an empty reasoning_content field when reasoning is enabled. Default: auto-detected from URL. |
| `thinkingFormat` | `"openai" \| "openrouter" \| "deepseek" \| "ant-ling" \| "together" \| "baseten" \| "zai" \| "qwen" \| "chat-template" \| "qwen-chat-template" \| "string-thinking"` |  | Format for reasoning or thinking parameters. When omitted, Pi auto-detects the format from the provider URL. "openai" uses reasoning_effort, "openrouter" uses reasoning.effort, "deepseek" (deprecated alias: "ant-ling") uses thinking.type plus reasoning_effort when supported, "together" uses reasoning.enabled plus reasoning_effort when supported, "baseten" uses configurable chat_template_args plus reasoning_effort when supported, "zai" uses thinking.type, "qwen" uses top-level enable_thinking, "qwen-chat-template" uses chat_template_kwargs.enable_thinking and preserve_thinking, "chat-template" uses configurable chat_template_kwargs, and "string-thinking" uses top-level thinking. |
| `chatTemplateKwargs` | object |  | Kwargs sent as chat_template_kwargs when thinkingFormat is "chat-template". Use $var with "thinking.enabled", "thinking.effort", or "thinking.budget" for pi-controlled values. |
| `chatTemplateArgs` | object |  | Arguments sent as chat_template_args when thinkingFormat is "baseten". Use $var with "thinking.enabled", "thinking.effort", or "thinking.budget" for pi-controlled values. |
| `openRouterRouting` | object |  | OpenRouter provider routing preferences. Controls which upstream providers OpenRouter routes requests to. Sent as the provider field in the OpenRouter API request body. See https://openrouter.ai/docs/guides/routing/provider-selection. |
| `vercelGatewayRouting` | object |  | Vercel AI Gateway routing preferences. Controls which upstream providers the gateway routes requests to. See https://vercel.com/docs/ai-gateway/models-and-providers/provider-options. |
| `zaiToolStream` | boolean | `false` | Whether z.ai supports top-level tool_stream for streaming tool call deltas. |
| `thinkingTokenBudgetField` | `"thinking_token_budget" \| "thinking_budget" \| "thinking_budget_tokens"` |  | Top-level request field used to cap reasoning tokens from thinkingBudgets. Reasoning and the answer share max_tokens on these endpoints. "thinking_token_budget" is vLLM, "thinking_budget" is Qwen, DashScope, or SGLang, and "thinking_budget_tokens" is llama.cpp. Off by default and not set on the generated catalog. |
| `supportsThinkingTokenBudget` | boolean | `false` | Alias for thinkingTokenBudgetField: "thinking_token_budget" (vLLM). Prefer thinkingTokenBudgetField. |
| `supportsOpenAIGrammarTools` | boolean | `false` | Whether the provider supports OpenAI custom tools with Lark or regex grammar formats. When false, grammar-constrained tools fall back to normal function tools. |
| `supportsMidConvoSystemMessages` | boolean | `false` | Whether the exact model accepts system or developer messages after the conversation has started. When false, later system messages are folded into the leading system message. |
| `supportsMidConvoToolAdditions` | boolean | `false` | Whether system messages can introduce additional tools mid-conversation. Requires supportsMidConvoSystemMessages. The generated catalog enables this for capable models. |
| `supportsStrictMode` | boolean |  | Whether the provider supports strict tool schemas. Defaults are API-specific. |
| `cacheControlFormat` | `"anthropic"` |  | Cache control convention for prompt caching. Anthropic applies cache_control markers to the system prompt, last tool definition, and last user, assistant, or tool-result text content. |
| `sendSessionAffinityHeaders` | boolean |  | Whether to send session-affinity data from options.sessionId. Defaults are API-specific. |
| `sessionAffinityFormat` | `"openai" \| "openai-nosession" \| "openrouter"` |  | Session-affinity header format. Defaults are API-specific or auto-detected. |
| `promptCacheKeyMode` | `"auto" \| "enabled" \| "disabled"` |  | Controls the prompt_cache_key request field for openai-completions and openai-responses: auto keeps each API's default, enabled sends it whenever caching is active, disabled never sends it. Default: auto. |
| `supportsLongCacheRetention` | boolean |  | Whether the provider supports long prompt cache retention. Defaults are API-specific or auto-detected. |
| `vllmPriority` | number |  | vLLM scheduler priority sent as the top-level priority request field. Lower values are handled earlier and the server default is 0. Only meaningful with --scheduling-policy priority. Off by default and not set on the generated catalog. |
| `supportsAdditionalTools` | boolean | `false` | Whether the model supports message-anchored additional_tools input items. |
| `supportsToolSearch` | boolean | `false` | Whether the model supports client-executed tool search for transcript-anchored additions. |
| `supportsExplicitPromptCacheMode` | boolean | `false` | Whether the model accepts prompt_cache_options. Older OpenAI models reject the parameter. |
| `supportsMidConvoEffort` | boolean | `false` | Whether thinking level changes are sent inside the conversation instead of changing the request's effort, so a change keeps the prompt cache. Used by the anthropic-messages, openai-responses, and openai-codex-responses APIs. |
| `supportsMaxOutputTokens` | boolean | `true` | Whether the provider accepts max_output_tokens. Some Codex-protocol gateways reject it. |
| `supportsEagerToolInputStreaming` | boolean | `true` | Whether the provider accepts per-tool eager_input_streaming. When false, the Anthropic provider omits tools[].eager_input_streaming and sends the legacy fine-grained-tool-streaming-2025-05-14 beta header for tool-enabled requests. |
| `supportsCacheControlOnTools` | boolean | `true` | Whether the provider supports Anthropic-style cache_control markers on tool definitions. When false, cache_control is omitted from tool parameters. Some Anthropic-compatible providers, such as Fireworks, do not support this field on tools and may reject or ignore it. |
| `supportsTemperature` | boolean | `true` | Whether the model accepts the Anthropic temperature request field. Claude Opus 4.7+ rejects non-default values. |
| `forceAdaptiveThinking` | boolean | `false` | Whether to force adaptive thinking (thinking.type: adaptive plus output_config.effort) regardless of model ID. Built-in models that require adaptive thinking set this in generated metadata. Custom Anthropic-compatible providers can set this to true for any model whose upstream requires the adaptive format. Set false to opt out on overridden built-in models. |
| `allowEmptySignature` | boolean | `false` | Whether to replay empty thinking signatures instead of converting thinking to text. |
| `supportsStrictTools` | boolean | `false` | Whether the provider supports Anthropic strict tool schemas. Generated Anthropic models enable it explicitly. |
| `supportsMidConvoToolChanges` | boolean | `false` | Whether the exact model accepts mid-conversation tool_addition and tool_removal blocks. Requires supportsMidConvoSystemMessages. |
| `supportsMessageThreads` | boolean |  | Whether the endpoint supports Anthropic message threads, which let a request with a session id send only the new messages and continue from the previous reply. Default: true for a baseUrl on api.anthropic.com, false otherwise. Set true for gateways that forward the thread request field. |
| `allowedFallbackModels` | `object[]` |  | Models Anthropic accepts for server-side refusal fallback, with local pricing metadata for returned fallback responses. When absent or empty, callers must omit fallbacks; Anthropic rejects the field for models with no permitted fallback targets. |
| `supportsReasoningReplay` | boolean | `true` | Whether the model accepts reasoning blocks from earlier assistant messages. When false, earlier reasoning is not sent back. The generated catalog disables this for Kimi K3 models, which fail on Converse when it is sent. |
| `thinkingConfig` | `"level" \| "budget"` |  | How the model takes its thinking setting. "level" sends thinkingConfig.thinkingLevel (Gemini 3 and later, Gemma 4), "budget" sends thinkingConfig.thinkingBudget in tokens (Gemini 2.5). The built-in catalog sets it. When omitted: "level" for model IDs of Gemini 3 Pro or Flash, Gemini 4 or later, gemini-flash-latest, gemini-flash-lite-latest and Gemma 4, "budget" otherwise. Set "level" for Gemini 3+ models served under IDs without the version, such as gemini-helium. |
| `requiresToolCallId` | boolean |  | Whether function calls and responses must carry the tool call ID. The built-in catalog sets it for Gemini 3 and later. When omitted: true for model IDs containing gemini-3 or a later version and for claude-* and gpt-oss-* models, false otherwise. Set true for Gemini 3+ models served under IDs without the version, such as gemini-helium. |
| `imageInput` | `"assets" \| "images" \| "state-image-urls"` |  | How the service takes classifier images. "assets" sends TypeSafe's assets map (PNG and JPEG) and references the images from the state, as TypeSafe and Jev on Workers AI expect. "images" sends Clef's images list of data URLs (PNG, JPEG, and WebP; the model's inputLimits.images.maxPerRequest caps the count), as Clef on Workers AI expects. "state-image-urls" places image_url parts before the state, as OpenRouter expects; OpenRouter drops assets without an error. Auto-detected from the provider, baseUrl, and model ID. Classifier models read it from the provider-level compat, their models entry, and their classifierModelOverrides entry. |
| `sendImageOptInHeader` | boolean |  | Whether requests with images send the TypeSafe-Danger-Zone-Images: true header, which TypeSafe's own API requires for its experimental image input. Defaults to true for the typesafe-system-one API unless the model is detected as OpenRouter. |
