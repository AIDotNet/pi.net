// ============================================================================
// Extension loader internals — port of core/extensions/loader.ts (4d-2b)
// ============================================================================
//
// The runtime with throwing stubs (TS `createExtensionRuntime`) and the per-extension API object
// (TS `createExtensionAPI`). Both are internal: consumers see `IExtensionRuntime` / `IExtensionApi`
// and create them through `ExtensionLoader`.

using System.Text.Json.Nodes;
using Pi.Agent.Types;
using Pi.Ai.Models;
using Pi.Ai.Types;
using Pi.CodingAgent.Core;
using Pi.CodingAgent.Core.Extensions.Types;

namespace Pi.CodingAgent.Core.Extensions;

/// <summary>
/// The loader's runtime: shared state plus throwing action stubs. The runner replaces the stubs
/// when it binds (sub-phase 4e-3e-9g). Port of the object <c>createExtensionRuntime</c> returns.
/// </summary>
/// <remarks>
/// TS <c>createExtensionRuntime</c> returns a plain object whose action properties the runner
/// overwrites in place. The port cannot reassign interface methods, so the actions live in the
/// <see cref="ExtensionActions"/> bag that <see cref="BindActions"/> installs and every method
/// forwards to; before the bind the forwarding target is missing and the method throws exactly like
/// the TS stub. <c>refreshTools</c> is the one exception: TS stubs it as a no-op, not a throw.
/// </remarks>
internal sealed class ExtensionRuntimeImpl : IExtensionRuntime
{
    private static InvalidOperationException NotInitialized() => new(
        "Extension runtime not initialized. Action methods cannot be called during extension loading.");

    private string? staleMessage;
    private readonly HashSet<Action> eventBusUnsubscribers = [];
    private ExtensionActions? actions;
    private Func<IExtensionContext>? contextFactory;
    private ProviderRegistration? providerRegistration;

    /// <summary>The five post-bind provider registration delegates, all non-null.</summary>
    private sealed record ProviderRegistration(
        Action<string, ProviderConfigInput> RegisterProvider,
        Action<IProvider> RegisterNativeProvider,
        Action<string> UnregisterProvider,
        Action<VirtualModelDefinition> RegisterVirtualModel,
        Action<string, string> UnregisterVirtualModel);

    public IDictionary<string, object> FlagValues { get; } = new Dictionary<string, object>(StringComparer.Ordinal);

    public IList<PendingProviderRegistration> PendingProviderRegistrations { get; } = [];

    public IList<PendingNativeProviderRegistration> PendingNativeProviderRegistrations { get; } = [];

    public IList<PendingVirtualModelRegistration> PendingVirtualModelRegistrations { get; } = [];

    public McpServerRegistry McpServers { get; } = new();
    public IDictionary<string, PendingNamespace> PendingNamespaces { get; } =
        new Dictionary<string, PendingNamespace>(StringComparer.Ordinal);

    /// <summary>The bound actions, or a throw when the runner has not bound yet.</summary>
    private ExtensionActions Actions => actions ?? throw NotInitialized();

    // ---- binding ----

    public void BindActions(ExtensionActions actions) => this.actions = actions;

    public void BindContextFactory(Func<IExtensionContext> factory) => contextFactory = factory;

    public void BindProviderRegistration(
        Action<string, ProviderConfigInput> registerProvider,
        Action<IProvider> registerNativeProvider,
        Action<string> unregisterProvider,
        Action<VirtualModelDefinition> registerVirtualModel,
        Action<string, string> unregisterVirtualModel) =>
        providerRegistration = new ProviderRegistration(
            registerProvider,
            registerNativeProvider,
            unregisterProvider,
            registerVirtualModel,
            unregisterVirtualModel);

    // ---- ExtensionActions: forward to the bound bag ----

    public void SendMessage(CustomMessageDraft message, SendMessageOptions? options) =>
        Actions.SendMessage(message, options);

    public void SendUserMessage(MessageContent content, SendUserMessageOptions? options) =>
        Actions.SendUserMessage(content, options);

    public void AppendEntry(string customType, object? data) => Actions.AppendEntry(customType, data);
    public string AppendUsage(string kind, string provider, string model, Pi.Ai.Types.Usage usage, string? note)
        => Actions.AppendUsage(kind, provider, model, usage, note);

    public void SetSessionName(string name) => Actions.SetSessionName(name);

    public string? GetSessionName() => Actions.GetSessionName();

    public void SetLabel(string entryId, string? label) => Actions.SetLabel(entryId, label);

    public IReadOnlyList<string> GetActiveTools() => Actions.GetActiveTools();

    public IReadOnlyList<ToolInfo> GetAllTools() => Actions.GetAllTools();

    public Settings GetSettings() => Actions.GetSettings();

    public void SetActiveTools(IReadOnlyList<string> toolNames) => Actions.SetActiveTools(toolNames);

    /// <summary>No-op until bound: refreshing is only needed post-bind (TS <c>refreshTools: () =&gt; {}</c>).</summary>
    public void RefreshTools() => actions?.RefreshTools();

    public IReadOnlyList<SlashCommandInfo> GetCommands() => Actions.GetCommands();

    /// <summary>TS returns a rejected promise; the port returns a faulted task.</summary>
    public Task<bool> SetModel(Model model) =>
        actions is null
            ? Task.FromException<bool>(new InvalidOperationException("Extension runtime not initialized"))
            : actions.SetModel(model);

    public ThinkingLevel GetThinkingLevel() => Actions.GetThinkingLevel();

    public void SetThinkingLevel(ThinkingLevel level) => Actions.SetThinkingLevel(level);

    // ---- lifecycle ----

    public IExtensionContext CreateContext() => contextFactory is null ? throw NotInitialized() : contextFactory();

    public void AssertActive()
    {
        if (staleMessage is not null)
        {
            throw new InvalidOperationException(staleMessage);
        }
    }

    public void Invalidate(string? message = null)
    {
        if (staleMessage is not null) return;
        staleMessage = message ?? ExtensionLoader.StaleMessage;
        foreach (var unsubscribe in eventBusUnsubscribers)
        {
            unsubscribe();
        }

        eventBusUnsubscribers.Clear();
        // runner 失效后，事件处理器抛出的错误不再送到旧会话的错误监听器。
        ReportError = null;
    }

    public Action<ExtensionError>? ReportError { get; set; }

    public Action TrackEventBusSubscription(Action unsubscribe)
    {
        var active = true;
        Action? tracked = null;
        tracked = () =>
        {
            if (!active) return;
            active = false;
            eventBusUnsubscribers.Remove(tracked!);
            unsubscribe();
        };
        eventBusUnsubscribers.Add(tracked!);
        return tracked!;
    }

    // ---- provider / virtual-model registration: queue until the runner binds ----

    public void RegisterProvider(string name, ProviderConfigInput config, string? extensionPath = null)
    {
        if (providerRegistration is { } bound)
        {
            bound.RegisterProvider(name, config);
            return;
        }

        PendingProviderRegistrations.Add(
            new PendingProviderRegistration(name, config, extensionPath ?? ExtensionLoader.UnknownExtensionPath));
    }

    public void RegisterNativeProvider(IProvider provider, string? extensionPath = null)
    {
        if (providerRegistration is { } bound)
        {
            bound.RegisterNativeProvider(provider);
            return;
        }

        PendingNativeProviderRegistrations.Add(
            new PendingNativeProviderRegistration(provider, extensionPath ?? ExtensionLoader.UnknownExtensionPath));
    }

    public void UnregisterProvider(string name, string? extensionPath = null)
    {
        if (providerRegistration is { } bound)
        {
            bound.UnregisterProvider(name);
            return;
        }

        // TS filters by name only; the extensionPath parameter exists for signature parity.
        RemoveWhere(PendingProviderRegistrations, registration => registration.Name == name);
        RemoveWhere(PendingNativeProviderRegistrations, registration => registration.Provider.Id == name);
    }

    public void RegisterVirtualModel(VirtualModelDefinition definition, string? extensionPath = null)
    {
        if (providerRegistration is { } bound)
        {
            bound.RegisterVirtualModel(definition);
            return;
        }

        PendingVirtualModelRegistrations.Add(
            new PendingVirtualModelRegistration(definition, extensionPath ?? ExtensionLoader.UnknownExtensionPath));
    }

    public void UnregisterVirtualModel(string provider, string id)
    {
        if (providerRegistration is { } bound)
        {
            bound.UnregisterVirtualModel(provider, id);
            return;
        }

        RemoveWhere(
            PendingVirtualModelRegistrations,
            registration => registration.Definition.Provider == provider && registration.Definition.Id == id);
    }

    private static void RemoveWhere<T>(IList<T> list, Func<T, bool> predicate)
    {
        for (var index = list.Count - 1; index >= 0; index--)
        {
            if (predicate(list[index]))
            {
                list.RemoveAt(index);
            }
        }
    }
}

/// <summary>
/// The per-extension API object. Port of the object <c>createExtensionAPI</c> returns: registration
/// methods write to the extension, action methods delegate to the runtime, and registrations made
/// while loading are queued until <see cref="Commit"/>.
/// </summary>
internal sealed class ExtensionApiImpl : IExtensionApi
{
    private readonly Extension extension;
    private readonly IExtensionRuntime runtime;
    private readonly string cwd;
    private readonly EventBus eventBus;
    private readonly Dictionary<string, object> pendingFlagValues = new(StringComparer.Ordinal);
    private readonly List<Action> pendingRuntimeChanges = [];
    private readonly List<Action> loadingUnsubscribers = [];
    private ApiState state = ApiState.Loading;

    public ExtensionApiImpl(Extension extension, IExtensionRuntime runtime, string cwd, EventBus eventBus)
    {
        this.extension = extension;
        this.runtime = runtime;
        this.cwd = cwd;
        this.eventBus = eventBus;
        Events = new EventsBus(
            eventBus, AssertActive, runtime.TrackEventBusSubscription, TrackLoadingSubscription,
            runtime, extension.Path);
    }

    private enum ApiState
    {
        Loading,
        Active,
        Failed,
    }

    public EventBus Events { get; }

    // ---- event subscription ----

    Action IExtensionApi.On<E>(string eventName, ExtensionHandler<E> handler)
    {
        AssertActive();
        ExtensionEventHandler registered = async args =>
        {
            var task = handler((E)args[0]!, (IExtensionContext)args[1]!);
            if (task is not null)
            {
                await task;
            }

            return (object?)null;
        };
        return RegisterHandler(eventName, registered);
    }

    Action IExtensionApi.On<E, R>(string eventName, ExtensionHandler<E, R> handler)
    {
        AssertActive();
        ExtensionEventHandler registered = async args =>
        {
            var task = handler((E)args[0]!, (IExtensionContext)args[1]!);
            return task is null ? null : (object?)await task;
        };
        return RegisterHandler(eventName, registered);
    }

    private Action RegisterHandler(string eventName, ExtensionEventHandler registered)
    {
        if (!extension.Handlers.TryGetValue(eventName, out var handlers))
        {
            handlers = [];
            extension.Handlers[eventName] = handlers;
        }

        handlers.Add(registered);

        return () =>
        {
            if (!extension.Handlers.TryGetValue(eventName, out var current)) return;
            var index = current.IndexOf(registered);
            if (index < 0) return;
            current.RemoveAt(index);
            if (current.Count == 0)
            {
                extension.Handlers.Remove(eventName);
            }
        };
    }

    // ---- registration ----

    public void RegisterTool(ToolDefinition tool)
    {
        AssertActive();
        if (tool.Parameters is null || tool.Parameters.JsonSchema is null)
        {
            throw new InvalidOperationException(
                $"Tool \"{tool.Name}\" registered by extension \"{extension.Path}\" must define an object parameter schema.");
        }

        extension.Tools[tool.Name] = new RegisteredTool { Definition = tool, SourceInfo = extension.SourceInfo };
        runtime.RefreshTools();
    }

    public void RegisterPendingNamespace(ToolNamespace ns, Task ready)
    {
        AssertActive();
        runtime.PendingNamespaces[ns.Name] = new PendingNamespace
        {
            Namespace = ns with { Pending = true },
            Ready = ready,
        };
        runtime.RefreshTools();
    }

    public IReadOnlyList<PendingNamespace> GetPendingNamespaces()
        // 上游 getPendingNamespaces()：只返回仍 pending 的（ready 已完成的算就绪）。
        => [.. runtime.PendingNamespaces.Values.Where(entry => !entry.Ready.IsCompleted)];

    public void RegisterCommand(string name, CommandRegistration options)
    {
        AssertActive();
        if (string.IsNullOrEmpty(name))
        {
            throw new InvalidOperationException(
                $"Command registered by extension \"{extension.Path}\" must have a non-empty string name. Use pi.registerCommand(\"name\", {{ description, handler }}).");
        }

        if (options.Handler is null)
        {
            throw new InvalidOperationException(
                $"Command \"/{name}\" registered by extension \"{extension.Path}\" must define handler().");
        }

        extension.Commands[name] = new RegisteredCommand
        {
            Name = name,
            SourceInfo = extension.SourceInfo,
            Description = options.Description,
            GetArgumentCompletions = options.GetArgumentCompletions,
            Handler = options.Handler,
        };
    }

    public void RegisterShortcut(string shortcut, ShortcutRegistration options)
    {
        AssertActive();
        extension.Shortcuts[shortcut] = new ExtensionShortcut
        {
            Shortcut = shortcut,
            Description = options.Description,
            Handler = options.Handler,
            ExtensionPath = extension.Path,
        };
    }

    public void RegisterFlag(string name, FlagRegistration options)
    {
        AssertActive();
        if (options.Default is not null && !DefaultMatchesType(options.Default, options.Type))
        {
            throw new InvalidOperationException(
                $"Invalid default for flag \"{name}\": expected {options.Type}, got {JsTypeOf(options.Default)}");
        }

        extension.Flags[name] = new ExtensionFlag
        {
            Name = name,
            Description = options.Description,
            Type = options.Type,
            Default = options.Default,
            ExtensionPath = extension.Path,
        };

        if (options.Default is not null && !runtime.FlagValues.ContainsKey(name))
        {
            if (state == ApiState.Loading)
            {
                if (!pendingFlagValues.ContainsKey(name))
                {
                    pendingFlagValues[name] = options.Default;
                }
            }
            else
            {
                runtime.FlagValues[name] = options.Default;
            }
        }
    }

    public object? GetFlag(string name)
    {
        AssertActive();
        if (!extension.Flags.ContainsKey(name)) return null;
        return runtime.FlagValues.TryGetValue(name, out var value) ? value : pendingFlagValues.GetValueOrDefault(name);
    }

    public void RegisterMessageRenderer(string customType, MessageRenderer renderer)
    {
        AssertActive();
        extension.MessageRenderers[customType] = renderer;
    }

    public void RegisterMarkdownTransformer(MarkdownTransformer transformer, MarkdownTransformerOptions? options = null)
    {
        AssertActive();
        extension.MarkdownTransformer = transformer;
        // 上游 1.5.1 #11756：登记运行的消息表面；null 保留默认（runner 按默认三种解释）。
        extension.MarkdownTransformerMessageTypes = options?.MessageTypes is { } types
            ? new HashSet<string>(types, StringComparer.Ordinal)
            : null;
    }

    public void RegisterEntryRenderer(string customType, EntryRenderer renderer)
    {
        AssertActive();
        extension.EntryRenderers[customType] = renderer;
    }

    public void RegisterToolRenderer(ToolRendererResolver resolver)
    {
        AssertActive();
        extension.ToolRenderers.Add(resolver);
    }

    // ---- actions ----

    public void SendMessage(CustomMessageDraft message, SendMessageOptions? options = null)
    {
        AssertActive();
        runtime.SendMessage(message, options);
    }

    public void SendUserMessage(string content, SendUserMessageOptions? options = null)
    {
        AssertActive();
        runtime.SendUserMessage(new MessageContent.Text(content), options);
    }

    public void SendUserMessage(IReadOnlyList<ContentBlock> content, SendUserMessageOptions? options = null)
    {
        AssertActive();
        runtime.SendUserMessage(new MessageContent.Blocks(content), options);
    }

    public string AppendUsage(string kind, string provider, string model, Pi.Ai.Types.Usage usage, string? note = null)
        => runtime.AppendUsage(kind, provider, model, usage, note);

    public void AppendEntry(string customType, object? data = null)
    {
        AssertActive();
        runtime.AppendEntry(customType, data);
    }

    public void SetSessionName(string name)
    {
        AssertActive();
        runtime.SetSessionName(name);
    }

    public string? GetSessionName()
    {
        AssertActive();
        return runtime.GetSessionName();
    }

    public void SetLabel(string entryId, string? label)
    {
        AssertActive();
        runtime.SetLabel(entryId, label);
    }

    public Task<ExecResult> Exec(string command, IReadOnlyList<string> args, ExecOptions? options = null)
    {
        AssertActive();
        return Core.Exec.ExecCommand(command, args, options?.Cwd ?? cwd, options);
    }

    public IReadOnlyList<string> GetActiveTools()
    {
        AssertActive();
        return runtime.GetActiveTools();
    }

    public IReadOnlyList<ToolInfo> GetAllTools()
    {
        AssertActive();
        return runtime.GetAllTools();
    }

    public Settings GetSettings()
    {
        AssertActive();
        return runtime.GetSettings();
    }

    public void SetActiveTools(IReadOnlyList<string> toolNames)
    {
        AssertActive();
        runtime.SetActiveTools(toolNames);
    }

    public IReadOnlyList<SlashCommandInfo> GetCommands()
    {
        AssertActive();
        return runtime.GetCommands();
    }

    public Task<bool> SetModel(Model model)
    {
        AssertActive();
        return runtime.SetModel(model);
    }

    public ThinkingLevel GetThinkingLevel()
    {
        AssertActive();
        return runtime.GetThinkingLevel();
    }

    public void SetThinkingLevel(ThinkingLevel level)
    {
        AssertActive();
        runtime.SetThinkingLevel(level);
    }

    // ---- providers ----

    public void RegisterProvider(IProvider provider)
    {
        AssertActive();
        ApplyRuntimeChange(() => runtime.RegisterNativeProvider(provider, extension.Path));
    }

    public void RegisterProvider(string name, ProviderConfigInput config)
    {
        AssertActive();
        if (config is null)
        {
            throw new InvalidOperationException("Provider config is required when registering by name");
        }

        ApplyRuntimeChange(() => runtime.RegisterProvider(name, config, extension.Path));
    }

    public void UnregisterProvider(string name)
    {
        AssertActive();
        ApplyRuntimeChange(() => runtime.UnregisterProvider(name, extension.Path));
    }

    // ---- MCP servers ----

    public void RegisterMcpServer(string name, McpServerConfig config)
    {
        AssertActive();
        var validated = McpServers.ValidateMcpServerConfig(name, config.Value);
        if (!validated.Ok)
        {
            throw new InvalidOperationException(
                $"Invalid MCP server registered by extension \"{extension.Path}\": {validated.Error}");
        }

        var owner = runtime.McpServers.Get(name)?.ExtensionPath;
        if (owner is not null && owner != extension.Path)
        {
            throw new InvalidOperationException($"MCP server \"{name}\" is already registered by extension \"{owner}\"");
        }

        // Names that differ only in `-` and `_` would share a namespace.
        var clash = runtime.McpServers.List()
            .FirstOrDefault(server => server.Name != name && McpServers.Namespace(server.Name) == McpServers.Namespace(name));
        if (clash is not null)
        {
            throw new InvalidOperationException($"MCP server \"{name}\" conflicts with registered server \"{clash.Name}\"");
        }

        var server = new RegisteredMcpServer(
            name,
            new McpServerConfig((JsonObject)validated.Config!.Value.DeepClone()),
            extension.Path);
        ApplyRuntimeChange(() => runtime.McpServers.Register(server));
    }

    public void UnregisterMcpServer(string name)
    {
        AssertActive();
        ApplyRuntimeChange(() => runtime.McpServers.Unregister(name, extension.Path));
    }

    public IReadOnlyList<RegisteredMcpServer> GetMcpServers()
    {
        AssertActive();
        return runtime.McpServers.List();
    }

    // ---- virtual models ----

    public void RegisterVirtualModel(ExtensionVirtualModel model)
    {
        AssertActive();
        // Routing runs after the runner binds, so the context is created per request. The state
        // comes from the session branch that this router wrote.
        var definition = new VirtualModelDefinition
        {
            Provider = model.Provider,
            Id = model.Id,
            Name = model.Name,
            ThinkingLevels = model.ThinkingLevels,
            ContextWindow = model.ContextWindow,
            MaxTokens = model.MaxTokens,
            Input = model.Input,
            Route = request => model.Route(request, runtime.CreateContext()),
        };
        ApplyRuntimeChange(() => runtime.RegisterVirtualModel(definition, extension.Path));
    }

    public void UnregisterVirtualModel(string provider, string id)
    {
        AssertActive();
        ApplyRuntimeChange(() => runtime.UnregisterVirtualModel(provider, id));
    }

    // ---- commit / discard (TS commit/discard pair) ----

    public void Commit()
    {
        if (state != ApiState.Loading) return;
        runtime.AssertActive();
        foreach (var (name, value) in pendingFlagValues)
        {
            if (!runtime.FlagValues.ContainsKey(name))
            {
                runtime.FlagValues[name] = value;
            }
        }

        foreach (var apply in pendingRuntimeChanges)
        {
            apply();
        }

        state = ApiState.Active;
        ClearPending();
    }

    public void Discard()
    {
        if (state != ApiState.Loading) return;
        state = ApiState.Failed;
        foreach (var unsubscribe in loadingUnsubscribers)
        {
            unsubscribe();
        }

        ClearPending();
    }

    // ---- internals ----

    private void AssertActive()
    {
        if (state == ApiState.Failed)
        {
            throw new InvalidOperationException(
                $"Extension \"{extension.Path}\" failed to load and its API is no longer active.");
        }

        runtime.AssertActive();
    }

    private void ApplyRuntimeChange(Action change)
    {
        if (state == ApiState.Loading)
        {
            pendingRuntimeChanges.Add(change);
        }
        else
        {
            change();
        }
    }

    private void TrackLoadingSubscription(Action unsubscribe)
    {
        if (state == ApiState.Loading)
        {
            loadingUnsubscribers.Add(unsubscribe);
        }
    }

    private void ClearPending()
    {
        pendingFlagValues.Clear();
        pendingRuntimeChanges.Clear();
        loadingUnsubscribers.Clear();
    }

    private static bool DefaultMatchesType(object? value, string type) => type switch
    {
        FlagType.Boolean => value is bool,
        FlagType.String => value is string,
        _ => false,
    };

    /// <summary>TS <c>typeof</c> for the flag-default error message.</summary>
    private static string JsTypeOf(object? value) => value switch
    {
        null => "undefined",
        bool => "boolean",
        string => "string",
        _ => value.GetType().Name.ToLowerInvariant(),
    };

    /// <summary>
    /// The <c>pi.events</c> facade: the shared bus plus the loader's assertActive guard and
    /// subscription tracking. Port of the TS <c>events</c> object literal.
    /// </summary>
    private sealed class EventsBus(
        EventBus inner,
        Action assertActive,
        Func<Action, Action> track,
        Action<Action> trackLoading,
        IExtensionRuntime runtime,
        string extensionPath) : EventBus
    {
        public void Emit(string channel, object? data)
        {
            assertActive();
            inner.Emit(channel, data);
        }

        public Action On(string channel, Func<object?, Task> handler)
        {
            assertActive();
            var unsubscribe = track(inner.On(channel, async data =>
            {
                try
                {
                    await handler(data).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    // pi.events 处理器抛错走扩展错误通道（#12233），不再 console.error 画到 TUI 上。
                    runtime.ReportError?.Invoke(new ExtensionError(
                        extensionPath, $"events:{channel}", error.Message, error.StackTrace));
                }
            }));
            trackLoading(unsubscribe);
            return unsubscribe;
        }
    }
}
