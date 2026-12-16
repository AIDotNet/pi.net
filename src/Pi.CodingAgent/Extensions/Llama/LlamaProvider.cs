using System.Text.Json.Nodes;
using Pi.Ai;
using Pi.Ai.Api;
using Pi.Ai.Auth;
using Pi.Ai.Models;
using Pi.Ai.Types;
using Pi.CodingAgent.Utils;

namespace Pi.CodingAgent.Extensions.Llama;

/// <summary>
/// The <c>llama.cpp</c> provider. Port of <c>extensions/llama/provider.ts</c>:
/// <c>createLlamaProvider()</c> returns a controller whose <c>provider</c> registers a dynamic
/// (catalog-driven) pi-ai provider, and whose <c>setCatalog()</c> swaps the model list after the
/// extension syncs the server.
/// </summary>
/// <remarks>
/// <para>
/// Difference C169: TS returns the pair <c>{ provider, setCatalog }</c> where <c>provider</c> is a
/// <c>Provider&lt;"openai-completions"&gt;</c> object. C# folds the controller into the provider
/// itself — <see cref="LlamaProvider"/> implements <see cref="IProvider"/> and exposes
/// <see cref="SetCatalog"/>, which is what the extension actually needs (the TS pair is only used
/// together, in <c>index.ts</c>).
/// </para>
/// <para>
/// Difference C170: TS declares a separate <c>check</c> callback on the api-key auth. The C# port has
/// no such member — <c>Models.CheckAuthAsync</c> derives the check from <c>resolve</c>, so the llama
/// auth only implements <see cref="LlamaApiKeyAuth.ResolveAsync"/> and the reported
/// <c>source</c> comes from that result.
/// </para>
/// </remarks>
public sealed class LlamaProvider : IProvider, IClassifierProvider
{
    /// <summary>The TS <c>LLAMA_PROVIDER_ID</c>.</summary>
    public const string ProviderId = "llama.cpp";

    /// <summary>The TS <c>DEFAULT_LLAMA_SERVER_URL</c>.</summary>
    public const string DefaultServerUrl = "http://127.0.0.1:9931";

    /// <summary>The TS <c>process.env.LLAMA_BASE_URL</c> key.</summary>
    public const string BaseUrlEnv = "LLAMA_BASE_URL";

    /// <summary>The TS <c>process.env.LLAMA_API_KEY</c> key.</summary>
    public const string ApiKeyEnv = "LLAMA_API_KEY";

    private readonly ProviderClassifier _fallbackClassifier;
    private readonly ProviderClassifier _decisionClassifier;

    private IReadOnlyList<ModelSpec> _models = [];
    private IReadOnlyList<ModelSpec> _classifiers = [];

    public LlamaProvider(LlamaFetch? fetch = null)
    {
        Auth = new ProviderAuth { ApiKey = new LlamaApiKeyAuth(fetch) };
        _fallbackClassifier = new ProviderClassifier
        {
            Classify = (model, context, options, cancellationToken) =>
                LlamaCppClassify.Classify(model, context, options, httpClient: null, cancellationToken),
        };
        _decisionClassifier = LazyApis.TypesafeSystemOneApi();
    }

    public string Id => ProviderId;

    public string Name => ProviderId;

    public string? BaseUrl => LlamaModels.LlamaInferenceUrl(DefaultServerUrl);

    public ProviderAuth? Auth { get; }

    public IReadOnlyList<ModelSpec> GetModels() => _models;

    public IReadOnlyList<ModelSpec> GetAllModels() => [.. _models, .. _classifiers];

    public Func<RefreshModelsContext, Task>? RefreshModels => RefreshModelsAsync;

    public IAssistantMessageEventStream Stream(ModelSpec model, IReadOnlyList<ChatMessage> context,
        IReadOnlyDictionary<string, object?>? options = null)
        => CompatApi.Stream(model, context, options);

    public IAssistantMessageEventStream StreamSimple(ModelSpec model, IReadOnlyList<ChatMessage> context,
        IReadOnlyDictionary<string, object?>? options = null)
        => CompatApi.StreamSimple(model, context, options);

    public Task<ClassifierResult> ClassifyAsync(ModelSpec model, ClassifierContext context,
        ClassifierOptions? options, CancellationToken cancellationToken)
        => (model.Api == TypesafeSystemOne.ApiName ? _decisionClassifier : _fallbackClassifier)
            .Classify(model, context, options, cancellationToken);

    /// <summary>The TS <c>setCatalog(catalog, serverUrl, options)</c>.</summary>
    public void SetCatalog(IReadOnlyList<LlamaModelInfo> catalog, string serverUrl, bool routerAutoload = false)
    {
        var selectable = SelectableEntries(catalog, routerAutoload);
        _models = selectable.Where(entry => IsChatModel(entry.Model)).Select(entry => ToPiModel(entry, serverUrl)).ToList();
        _classifiers = selectable.Select(entry => ToPiClassifierModel(entry, serverUrl)).ToList();
    }

    // ------------------------------------------------------------------ auth

    /// <summary>
    /// The TS <c>credentialServerUrl(credential)</c>: the normalized <c>LLAMA_BASE_URL</c> carried on a
    /// stored credential, or <see langword="null"/>.
    /// </summary>
    internal static string? CredentialServerUrl(Credential.ApiKey? credential)
    {
        if (credential?.Env is null || !credential.Env.TryGetValue(BaseUrlEnv, out var value))
        {
            return null;
        }

        return value.Trim().Length > 0 ? LlamaModels.NormalizeLlamaServerUrl(value) : null;
    }

    /// <summary>The TS <c>configuredServerUrl(credential, envServerUrl)</c>.</summary>
    internal static string? ConfiguredServerUrl(Credential.ApiKey? credential, string? envServerUrl)
    {
        var configured = CredentialServerUrl(credential) ?? envServerUrl?.Trim();
        return string.IsNullOrEmpty(configured) ? null : LlamaModels.NormalizeLlamaServerUrl(configured);
    }

    /// <summary>The TS <c>resolveServerUrl(ctx, credential)</c>.</summary>
    internal static async Task<string?> ResolveServerUrlAsync(
        IAuthContext ctx, Credential.ApiKey? credential, CancellationToken cancellationToken)
    {
        var envServerUrl = await ctx.EnvAsync(BaseUrlEnv, cancellationToken).ConfigureAwait(false);
        return ConfiguredServerUrl(credential, envServerUrl);
    }

    /// <summary>The llama.cpp api-key auth (TS <c>auth.apiKey</c>).</summary>
    private sealed class LlamaApiKeyAuth(LlamaFetch? fetch) : IApiKeyAuth
    {
        public string Name => "llama.cpp server";

        public bool HasLogin => true;

        public async Task<Credential.ApiKey> LoginAsync(
            ProviderAuthInteraction interaction, CancellationToken cancellationToken = default)
        {
            var environmentUrl = Environment.GetEnvironmentVariable(BaseUrlEnv);
            var placeholder = string.IsNullOrEmpty(environmentUrl) ? DefaultServerUrl : environmentUrl;
            var enteredUrl = await interaction
                .PromptAsync(new AuthPrompt.Text("llama.cpp server URL", placeholder), cancellationToken)
                .ConfigureAwait(false);
            var trimmedEntered = enteredUrl.Trim();
            var candidate = trimmedEntered.Length > 0
                ? trimmedEntered
                : (string.IsNullOrEmpty(environmentUrl) ? DefaultServerUrl : environmentUrl);
            var serverUrl = LlamaModels.NormalizeLlamaServerUrl(candidate);
            var apiKey = (await interaction
                .PromptAsync(new AuthPrompt.Secret("API key (optional)"), cancellationToken)
                .ConfigureAwait(false)).Trim();
            await new LlamaClient(serverUrl, apiKey.Length > 0 ? apiKey : null, fetch)
                .ListAsync(interaction.Signal)
                .ConfigureAwait(false);
            return new Credential.ApiKey(
                apiKey.Length > 0 ? apiKey : null,
                new Dictionary<string, string>(StringComparer.Ordinal) { [BaseUrlEnv] = serverUrl });
        }

        public async Task<AuthResult?> ResolveAsync(Credential.ApiKey? credential, IAuthContext ctx,
            CancellationToken cancellationToken = default)
        {
            var serverUrl = await ResolveServerUrlAsync(ctx, credential, cancellationToken).ConfigureAwait(false);
            if (serverUrl is null)
            {
                return null;
            }

            var apiKey = credential?.Key
                ?? await ctx.EnvAsync(ApiKeyEnv, cancellationToken).ConfigureAwait(false)
                ?? "local";
            var environment = new Dictionary<string, string>(StringComparer.Ordinal);
            if (credential?.Env is not null)
            {
                foreach (var (key, value) in credential.Env)
                {
                    environment[key] = value;
                }
            }

            environment[BaseUrlEnv] = serverUrl;
            return new AuthResult
            {
                Auth = new ModelAuth { ApiKey = apiKey, BaseUrl = LlamaModels.LlamaInferenceUrl(serverUrl) },
                Env = environment,
                Source = credential is not null ? "stored credential" : BaseUrlEnv,
            };
        }
    }

    // ------------------------------------------------------------------ catalog refresh

    private async Task RefreshModelsAsync(RefreshModelsContext context)
    {
        var cachedContextWindows = new Dictionary<string, long>(StringComparer.Ordinal);
        var cachedThinkingMaps = new Dictionary<string, ThinkingLevelMap>(StringComparer.Ordinal);
        if (context.Stored is not null)
        {
            var stored = context.Stored.Models.Where(model => model.Provider == ProviderId).ToList();
            var restored = stored.Where(model => model.Type == ModelType.Chat && model.Api == "openai-completions").ToList();
            var restoredClassifiers = stored.Where(IsLlamaClassifierModel).ToList();
            foreach (var model in restored.Concat(restoredClassifiers))
            {
                cachedContextWindows[model.Id] = model.ContextWindow;
                if (model.ThinkingLevelMap is { } cachedMap) cachedThinkingMaps[model.Id] = cachedMap;
            }

            var applied = await context.Publish(new ModelsPublication
            {
                Update = () =>
                {
                    _models = restored;
                    _classifiers = restoredClassifiers;
                },
            }).ConfigureAwait(false);
            if (!applied)
            {
                return;
            }
        }

        if (context.AllowNetwork is false || context.Signal.IsCancellationRequested)
        {
            return;
        }

        // Refreshes get no AuthContext; Pi's default env is process.env. A server configured only
        // through LLAMA_BASE_URL (with no stored credential) must still produce a model list.
        var credential = context.Credential as Credential.ApiKey;
        var serverUrl = ConfiguredServerUrl(credential, Environment.GetEnvironmentVariable(BaseUrlEnv));
        if (serverUrl is null)
        {
            return;
        }

        var apiKey = credential?.Key ?? Environment.GetEnvironmentVariable(ApiKeyEnv);
        var client = new LlamaClient(serverUrl, apiKey);
        var catalog = await client.ListAsync(context.Signal).ConfigureAwait(false);
        if (context.Signal.IsCancellationRequested)
        {
            return;
        }

        var routerAutoload = await RouterAutoloadEnabledAsync(client, catalog, context.Signal).ConfigureAwait(false);
        if (context.Signal.IsCancellationRequested)
        {
            return;
        }

        var selectable = SelectableEntries(catalog, routerAutoload);
        // Only loaded models expose their chat template without side effects. Unloaded autoload models
        // would need to be loaded, while querying sleeping models may wake them. Those models remain
        // without thinking support until they are loaded and a later catalog refresh discovers it.
        // Decision models need no template, and llama.cpp reports them in the catalog regardless of status.
        var refreshed = new List<ModelSpec>();
        foreach (var entry in selectable.Where(entry => IsChatModel(entry.Model)))
        {
            var model = entry.Model;
            var cached = cachedContextWindows.TryGetValue(model.Id, out var window) ? window : (long?)null;
            if (model.StatusValue != LlamaModelStatusValue.Loaded)
            {
                // 上游 #12992：sleeping/unloaded 模型保留上次刷新发现的思考档位。
                cachedThinkingMaps.TryGetValue(model.Id, out var cachedLevels);
                refreshed.Add(ToPiModel(entry, serverUrl, props: null, cached, cachedLevels));
                continue;
            }

            var props = await client.PropsAsync(context.Signal, model.Id).ConfigureAwait(false);
            refreshed.Add(ToPiModel(entry, serverUrl, props, cached));
        }

        var refreshedClassifiers = selectable
            .Select(entry => ToPiClassifierModel(
                entry,
                serverUrl,
                cachedContextWindows.TryGetValue(entry.Model.Id, out var window) ? window : (long?)null))
            .ToList();
        if (context.Signal.IsCancellationRequested)
        {
            return;
        }

        await context.Publish(new ModelsPublication
        {
            Persist = new ModelsStoreEntry
            {
                Models = [.. refreshed, .. refreshedClassifiers],
                CheckedAt = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
            },
            Update = () =>
            {
                _models = refreshed;
                _classifiers = refreshedClassifiers;
            },
        }).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ model shaping

    /// <summary>The TS <c>modelIsSelectable(model, routerAutoload)</c>.</summary>
    internal static bool ModelIsSelectable(LlamaModelInfo model, bool routerAutoload)
    {
        if (model.StatusValue is LlamaModelStatusValue.Loaded or LlamaModelStatusValue.Sleeping)
        {
            return true;
        }

        // Any unloaded model (preset, models-dir or HF cache) is routable when the router autoloads
        // it on first use. The router loads the selected model on the first request.
        return routerAutoload
            && model.StatusValue == LlamaModelStatusValue.Unloaded
            && !model.StatusFailed;
    }

    /// <summary>
    /// The TS <c>selectableEntries(catalog, routerAutoload)</c>: selectable entries in list order.
    /// Kinds come from the whole catalog, so an unselectable preset still claims its repos.
    /// </summary>
    private static IReadOnlyList<LlamaCatalogEntry> SelectableEntries(
        IReadOnlyList<LlamaModelInfo> catalog, bool routerAutoload)
        => LlamaModelKinds.Classify(catalog)
            .Where(entry => ModelIsSelectable(entry.Model, routerAutoload))
            .OrderBy(entry => entry, Comparer<LlamaCatalogEntry>.Create(LlamaModelKinds.Compare))
            .ToList();

    /// <summary>
    /// The TS <c>isDecisionModel</c>: llama.cpp ≥ 0.6.0 lists <c>decisions</c> in
    /// <c>architecture.output_modalities</c> for native decision models.
    /// </summary>
    internal static bool IsDecisionModel(LlamaModelInfo model)
        => model.OutputModalities?.Contains("decisions") == true;

    /// <summary>The TS <c>isChatModel</c>: decision-only models are not listed for chat.</summary>
    internal static bool IsChatModel(LlamaModelInfo model)
        => !IsDecisionModel(model) || model.OutputModalities?.Contains("text") == true;

    /// <summary>The TS <c>isLlamaClassifierModel(model)</c> predicate over a pi-ai model.</summary>
    internal static bool IsLlamaClassifierModel(ModelSpec model)
        => model.Type == ModelType.Classifier
            && model.Api is "llama-cpp-classify" or TypesafeSystemOne.ApiName;

    /// <summary>The TS <c>configuredContextWindow(model)</c>: the <c>--ctx-size</c> launch argument.</summary>
    internal static long? ConfiguredContextWindow(LlamaModelInfo model)
    {
        var args = model.StatusArgs ?? [];
        for (var index = 0; index < args.Count - 1; index++)
        {
            var flag = args[index];
            if (flag is not ("--ctx-size" or "-c" or "-ctx"))
            {
                continue;
            }

            var contextWindow = JsNumber.Parse(args[index + 1]);
            if (JsNumber.IsSafeInteger(contextWindow) && contextWindow > 0)
            {
                return (long)contextWindow;
            }
        }

        return null;
    }

    /// <summary>The TS <c>contextWindowOf(model, cachedContextWindow)</c>.</summary>
    internal static long ContextWindowOf(LlamaModelInfo model, long? cachedContextWindow)
    {
        var runtimeContextWindow = model.MetaNCtx;
        if (runtimeContextWindow is > 0)
        {
            return (long)runtimeContextWindow.Value;
        }

        if (ConfiguredContextWindow(model) is { } configured)
        {
            return configured;
        }

        if (cachedContextWindow is > 0)
        {
            return cachedContextWindow.Value;
        }

        // Unloaded models have no `meta`; the router reports their trained context as `context_length`.
        var trainingContextWindow = model.MetaNCtxTrain ?? model.ContextLength;
        return trainingContextWindow is > 0 ? (long)trainingContextWindow.Value : 128000;
    }

    /// <summary>The TS <c>toPiModel({ model, kind }, serverUrl, props, cachedContextWindow)</c>.</summary>
    internal static ModelSpec ToPiModel(
        LlamaCatalogEntry entry, string serverUrl, LlamaServerProps? props = null, long? cachedContextWindow = null,
        ThinkingLevelMap? cachedThinkingLevels = null)
    {
        var model = entry.Model;
        var contextWindow = ContextWindowOf(model, cachedContextWindow);
        var reasoning = props?.ChatTemplate?.Contains("enable_thinking", StringComparison.Ordinal) == true;

        ThinkingLevelMap? thinkingLevelMap = null;
        var levels = props?.ReasoningEffortLevels;
        if (levels is { Count: > 0 })
        {
            // 模板报告了档位：恰好提供这些档位（外加 off），档位字符串原样发送。
            var map = new JsonObject { ["off"] = "off" };
            foreach (var level in levels) map[level] = level;
            thinkingLevelMap = ThinkingLevelMap.FromJsonObject(map);
            reasoning = true;
        }
        else if (reasoning)
        {
            thinkingLevelMap = ThinkingLevelMap.FromJsonObject(new JsonObject
            {
                ["off"] = "off",
                ["minimal"] = null,
                ["low"] = null,
                ["medium"] = "medium",
                ["high"] = null,
                ["xhigh"] = null,
            });
        }
        else if (cachedThinkingLevels is not null)
        {
            thinkingLevelMap = cachedThinkingLevels;
            reasoning = true;
        }

        var compat = new JsonObject
        {
            ["supportsStore"] = false,
            ["supportsReasoningEffort"] = false,
            ["supportsUsageInStreaming"] = true,
            ["supportsStrictMode"] = false,
            ["maxTokensField"] = "max_tokens",
        };
        if (reasoning)
        {
            compat["thinkingFormat"] = "qwen-chat-template";
            // 上游 #12992/#12994：模板给出 effort 档位时，把它们作为 reasoning_effort 发送。
            compat["supportsReasoningEffort"] = levels is { Count: > 0 };
        }

        return new ModelSpec
        {
            Id = model.Id,
            Name = model.Id,
            Api = "openai-completions",
            Provider = ProviderId,
            BaseUrl = LlamaModels.LlamaInferenceUrl(serverUrl),
            Reasoning = reasoning,
            ThinkingLevelMap = thinkingLevelMap,
            Input = model.InputModalities?.Contains("image") == true
                ? [ModelInput.Text, ModelInput.Image]
                : [ModelInput.Text],
            Cost = new ModelCostRates(0, 0, 0, 0),
            ContextWindow = contextWindow,
            MaxTokens = contextWindow,
            Rank = LlamaModelKinds.Rank(entry.Kind),
            Label = LlamaModelKinds.Label(entry.Kind),
            Compat = compat,
        };
    }

    /// <summary>The TS <c>toPiClassifierModel({ model, kind }, serverUrl, cachedContextWindow)</c>.</summary>
    internal static ModelSpec ToPiClassifierModel(
        LlamaCatalogEntry entry, string serverUrl, long? cachedContextWindow = null)
    {
        var model = entry.Model;
        var decision = IsDecisionModel(model);
        // decision 模型若声明 image 输入，就按 llama.cpp 的 System One 样式发图：图片放在
        // images 数据 URL 里，而不是 TypeSafe 的 assets + 危险区图片头（#12282）。
        // 走下一 token 概率的 llama-cpp-classify 回退模型不接受图片。
        var image = decision && model.InputModalities?.Contains("image") == true;
        return new ModelSpec
        {
            Id = model.Id,
            Name = model.Id,
            Api = decision ? TypesafeSystemOne.ApiName : "llama-cpp-classify",
            Provider = ProviderId,
            BaseUrl = decision ? LlamaModels.LlamaInferenceUrl(serverUrl) : serverUrl,
            Type = ModelType.Classifier,
            Input = image ? [ModelInput.Text, ModelInput.Image] : [ModelInput.Text],
            Cost = new ModelCostRates(0, 0, 0, 0),
            ContextWindow = ContextWindowOf(model, cachedContextWindow),
            Rank = LlamaModelKinds.Rank(entry.Kind),
            Label = LlamaModelKinds.Label(entry.Kind),
            Compat = image
                ? new JsonObject { ["imageInput"] = "images", ["sendImageOptInHeader"] = false }
                : null,
        };
    }

    /// <summary>The TS <c>routerAutoloadEnabled(client, catalog, signal)</c>.</summary>
    private static async Task<bool> RouterAutoloadEnabledAsync(
        LlamaClient client, IReadOnlyList<LlamaModelInfo> catalog, CancellationToken cancellationToken)
    {
        if (!catalog.Any(model => model.StatusValue == LlamaModelStatusValue.Unloaded))
        {
            return false;
        }

        try
        {
            return (await client.PropsAsync(cancellationToken).ConfigureAwait(false)).ModelsAutoload == true;
        }
        catch
        {
            return false;
        }
    }
}
