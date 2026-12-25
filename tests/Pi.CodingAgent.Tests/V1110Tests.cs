using System.Text.Json.Nodes;
using Pi.Agent;
using Pi.Agent.Types;
using Pi.Ai.Types;
using Pi.Ai.Utils;
using Pi.CodingAgent.Core.Extensions;
using Pi.CodingAgent.Extensions.Codemode;
using Pi.CodingAgent.Modes.Interactive.Components;
using Xunit;
using AgentTool = Pi.Agent.Types.AgentTool;
using ToolDefinition = Pi.CodingAgent.Core.Extensions.ToolDefinition;

namespace Pi.CodingAgent.Tests;

/// <summary>上游 v1.11.0 的 coding-agent / codemode 行为变更。</summary>
public class V1110Tests
{
    private static AgentTool Tool(string name) => new(
        Name: name,
        Description: "x",
        Parameters: new ToolSchema(new Dictionary<string, object?>()),
        Label: name,
        Execute: (_, _, _, _) => Task.FromResult(new AgentToolResult([])));

    [Fact]
    public async Task MissingToolError_OverridesDefaultToolNotFoundText()
    {
        var model = new Model("faux", "faux", "faux", "test");
        var config = new AgentLoopConfig
        {
            Model = model,
            ConvertToLlm = messages => Task.FromResult<IReadOnlyList<ChatMessage>>(messages),
            StreamOptions = new SimpleStreamOptions(),
            MissingToolError = toolCall => $"Tool {toolCall.Name} lives in codemode scripts",
        };
        var context = new AgentContext { Messages = [], Tools = [] };
        var assistant = new AssistantMessage([], UsageStats: new Usage(0, 0, 0, 0));
        var call = new ToolCallContent("id1", "hidden_tool", new JsonObject());

        var outcome = await ToolExecution.RunToolCallAsync(context, assistant, call, config, default);
        Assert.True(outcome.IsError);
        var text = Assert.IsType<TextContent>(outcome.Result.Content[0]);
        Assert.Contains("lives in codemode scripts", text.Text);
    }

    [Fact]
    public void CodemodeTool_DirectCallErrorGuidesModelToScriptCall()
    {
        var definition = CodemodeToolApi.CreateCodemodeToolDefinition();
        Assert.NotNull(definition.DirectCallError);

        var loadout = new FakeLoadout([Tool("codemode")], [Tool("secret_tool")]);
        var message = definition.DirectCallError!("secret_tool", loadout);
        Assert.Contains("not available as a direct tool call", message);
        Assert.Contains("await tools.secret_tool(args)", message);
        Assert.Null(definition.DirectCallError!("codemode", loadout));
        Assert.Null(definition.DirectCallError!("unknown_tool", loadout));
    }

    [Fact]
    public void CodemodeDescription_MentionsNoNodeOrBrowserApis()
    {
        var definition = CodemodeToolApi.CreateCodemodeToolDefinition();
        Assert.Contains("no `process`, `require`, `fs`, `fetch` or timers", definition.Description);
    }

    [Fact]
    public void ThinkingDescriptions_OmitTokenBudgets()
    {
        Assert.DoesNotContain("tokens", SettingsSelectorStatics.ThinkingDescriptions["high"]);
        Assert.DoesNotContain("tokens", SettingsSelectorStatics.ThinkingDescriptions["xhigh"]);
        Assert.Equal("Deep reasoning", SettingsSelectorStatics.ThinkingDescriptions["high"]);
        Assert.Equal("Extra-high reasoning", SettingsSelectorStatics.ThinkingDescriptions["xhigh"]);
    }

    private static async Task<Pi.CodingAgent.Core.ModelConfig> LoadConfigAsync(string json)
    {
        var path = Path.Combine(Path.GetTempPath(), $"pi-v1110-models-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, json);
        try
        {
            var config = await Pi.CodingAgent.Core.ModelConfig.LoadAsync(path);
            Assert.Null(config.Error);
            return config;
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ModelsJson_DeclaresImageAndClassifierModels()
    {
        var config = await LoadConfigAsync("""
        {"providers":{"p":{"apiKey":"k","compat":{"imageInput":"assets","supportsStore":false},"models":[
          {"type":"image","id":"img-1","api":"pi-image","baseUrl":"https://img.invalid","input":["text"],"output":["text","image"]},
          {"type":"classifier","id":"cls-1","api":"typesafe-system-one","baseUrl":"https://cls.invalid","contextWindow":32000,"compat":{"sendImageOptInHeader":true}}
        ]}}}
        """);
        var provider = Pi.CodingAgent.Core.ProviderComposer.ComposeModelProvider("p", baseProvider: null, config, null);
        var all = provider.GetAllModels();

        var image = Assert.Single(all, model => model.Id == "img-1");
        Assert.Equal(Pi.Ai.Models.ModelType.Image, image.Type);
        Assert.Equal("pi-image", image.Api);
        var output = Assert.IsType<JsonArray>(image.Extra?["output"]);
        Assert.Equal(["text", "image"], output.Select(node => node!.GetValue<string>()));

        var classifier = Assert.Single(all, model => model.Id == "cls-1");
        Assert.Equal(Pi.Ai.Models.ModelType.Classifier, classifier.Type);
        Assert.Equal("typesafe-system-one", classifier.Api);
        Assert.Equal(32000, classifier.ContextWindow);
        // 分类器只继承 provider 的 System One compat 字段，不透传其它 compat。
        Assert.Equal("assets", classifier.Compat?["imageInput"]?.GetValue<string>());
        Assert.True(classifier.Compat?["sendImageOptInHeader"]?.GetValue<bool>());
        Assert.False(classifier.Compat?.ContainsKey("supportsStore"));
        Assert.Empty(provider.GetModels());
    }

    [Fact]
    public async Task ModelsJson_OverridesApplyByModelType()
    {
        var config = await LoadConfigAsync("""
        {"providers":{"p":{"apiKey":"k","models":[
          {"id":"chat-1","api":"openai-completions","baseUrl":"https://chat.invalid"},
          {"type":"image","id":"img-1","api":"pi-image","baseUrl":"https://img.invalid"},
          {"type":"classifier","id":"cls-1","api":"typesafe-system-one","baseUrl":"https://cls.invalid","contextWindow":1000}
        ],
        "modelOverrides":{"img-1":{"name":"WRONG chat override"}},
        "imageModelOverrides":{"img-1":{"name":"Renamed Image","output":["image"]}},
        "classifierModelOverrides":{"cls-1":{"name":"Renamed Classifier","contextWindow":32000,"compat":{"imageInput":"images"}}}
        }}}
        """);
        var provider = Pi.CodingAgent.Core.ProviderComposer.ComposeModelProvider("p", baseProvider: null, config, null);
        var all = provider.GetAllModels();

        // chat 的 modelOverrides 不作用于 image/classifier。
        var image = Assert.Single(all, model => model.Id == "img-1");
        Assert.Equal("Renamed Image", image.Name);
        Assert.Equal(["image"], Assert.IsType<JsonArray>(image.Extra?["output"]).Select(node => node!.GetValue<string>()));

        var classifier = Assert.Single(all, model => model.Id == "cls-1");
        Assert.Equal("Renamed Classifier", classifier.Name);
        Assert.Equal(32000, classifier.ContextWindow);
        Assert.Equal("images", classifier.Compat?["imageInput"]?.GetValue<string>());
    }

    [Fact]
    public async Task ModelsJson_OverrideHeadersWinOverExtensionModelHeaders()
    {
        var config = await LoadConfigAsync("""
        {"providers":{"p":{"apiKey":"k","modelOverrides":{"m":{"headers":{"X-Test":"override"}}}}}}
        """);
        var model = new Pi.Ai.Models.ModelSpec
        {
            Id = "m", Name = "m", Api = "ext-api", Provider = "p",
            BaseUrl = "https://ext.invalid", Type = Pi.Ai.Models.ModelType.Chat,
        };
        var extension = new Pi.CodingAgent.Core.ProviderConfigInput
        {
            Models =
            [
                new Pi.CodingAgent.Core.ProviderChatModelConfig
                {
                    Id = "m", Name = "m", Api = "ext-api", BaseUrl = "https://ext.invalid",
                    Input = [Pi.Ai.Models.ModelInput.Text],
                    Cost = new Pi.Ai.Models.ModelCostRates(0, 0, 0, 0),
                    Reasoning = false, ContextWindow = 1000, MaxTokens = 100,
                    Headers = new Dictionary<string, string> { ["X-Test"] = "extension" },
                },
            ],
        };
        var resolved = Pi.CodingAgent.Core.ProviderComposer.ResolveCompatibilityRequestConfig(
            model, config.GetProvider("p"), extension);
        Assert.Equal("override", resolved.Headers?["X-Test"]);
    }

    [Fact]
    public void ResolveLinkUrl_ResolvesExistingFilesAndStripsLineSuffix()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pi-v1110-link-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "notes.md");
            File.WriteAllText(file, "x");
            var expected = new Uri(Path.GetFullPath(file)).AbsoluteUri;

            Assert.Equal("https://example.com", Pi.CodingAgent.Utils.Paths.ResolveLinkUrl("https://example.com", dir));
            Assert.Equal(expected, Pi.CodingAgent.Utils.Paths.ResolveLinkUrl("notes.md", dir));
            Assert.Equal(expected, Pi.CodingAgent.Utils.Paths.ResolveLinkUrl("notes.md:12", dir));
            Assert.Equal(expected, Pi.CodingAgent.Utils.Paths.ResolveLinkUrl("notes.md:12:3", dir));
            Assert.Equal(expected, Pi.CodingAgent.Utils.Paths.ResolveLinkUrl("notes.md#L12-L20", dir));
            Assert.Null(Pi.CodingAgent.Utils.Paths.ResolveLinkUrl("missing.md", dir));
            Assert.Null(Pi.CodingAgent.Utils.Paths.ResolveLinkUrl(":12", dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private sealed class FakeLoadout(IReadOnlyList<AgentTool> declared, IReadOnlyList<AgentTool> callable) : IToolLoadout
    {
        public IReadOnlyList<AgentTool> Declared { get; } = declared;
        public IReadOnlyList<AgentTool> Callable { get; } = callable;
        public IReadOnlyList<AgentTool> Registered { get; } = declared.Concat(callable).DistinctBy(t => t.Name).ToList();
        public string GetExposure(string name) => ToolExposure.Direct;
        public ToolNamespace? GetNamespace(string name) => null;
        public IReadOnlyList<string> GetPromptGuidelines(string name) => [];
    }

    [Fact]
    public async Task ModelsJson_CustomImageAndClassifierModelsDispatchToBuiltInApiRegistries()
    {
        var config = await LoadConfigAsync("""
        {"providers":{"custom-p":{"apiKey":"k","models":[
          {"type":"image","id":"img-1","api":"pi-image","baseUrl":"http://127.0.0.1:1"},
          {"type":"classifier","id":"cls-1","api":"pi-decision","baseUrl":"http://127.0.0.1:1","contextWindow":8192}
        ]}}}
        """);
        var provider = Pi.CodingAgent.Core.ProviderComposer.ComposeModelProvider("custom-p", baseProvider: null, config, null);
        Assert.True(provider.SupportsImages);
        Assert.True(provider.SupportsClassification);

        // 内置注册表已被接线：调用方不会再得到 "does not support ..." / "has no ... implementation" 错误。
        var imgModel = Assert.Single(provider.GetAllModels(), m => m.Type == Pi.Ai.Models.ModelType.Image);
        var clsModel = Assert.Single(provider.GetAllModels(), m => m.Type == Pi.Ai.Models.ModelType.Classifier);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var imgResult = await ((Pi.Ai.Models.IImagesProvider)provider).GenerateImagesAsync(
            imgModel, new ImagesContext { Input = [new TextContent("test")] }, new ImagesOptions { ApiKey = "k", Signal = cts.Token }, cts.Token);
        Assert.DoesNotContain("does not support image generation", imgResult.ErrorMessage ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("has no image implementation", imgResult.ErrorMessage ?? "", StringComparison.OrdinalIgnoreCase);

        var clsResult = await ((Pi.Ai.Models.IClassifierProvider)provider).ClassifyAsync(
            clsModel,
            new ClassifierContext { State = new JsonObject(), Questions = new Dictionary<string, ClassifierQuestion>() },
            new ClassifierOptions { ApiKey = "k", Signal = cts.Token },
            cts.Token);
        Assert.DoesNotContain("does not support classification", clsResult.ErrorMessage ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("has no classifier implementation", clsResult.ErrorMessage ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ModelRuntime_ScopedRefreshPreservesFilterModelsAndDropsRemovedIds()
    {
        var store = new Pi.Ai.Auth.InMemoryCredentialStore();
        await store.ModifyAsync("filtered-p", _ => Task.FromResult<Pi.Ai.Auth.Credential?>(new Pi.Ai.Auth.Credential.ApiKey("secret")));
        await store.ModifyAsync("other-p", _ => Task.FromResult<Pi.Ai.Auth.Credential?>(new Pi.Ai.Auth.Credential.ApiKey("secret2")));

        var runtime = await Pi.CodingAgent.Core.ModelRuntime.CreateAsync(new Pi.CodingAgent.Core.CreateModelRuntimeOptions
        {
            Credentials = store,
            ModelsPathDisabled = true,
            AllowModelNetwork = false,
            RefreshOnCreate = false,
        });

        var filteredModels = new List<Pi.Ai.Models.ModelSpec>
        {
            new() { Id = "allowed-1", Name = "Allowed", Api = "openai-completions", Provider = "filtered-p", BaseUrl = "https://x.invalid" },
            new() { Id = "restricted-1", Name = "Restricted", Api = "openai-completions", Provider = "filtered-p", BaseUrl = "https://x.invalid" },
        };
        var filteredProvider = new FilteringStubProvider("filtered-p", () => filteredModels, allowedIds: ["allowed-1"]);
        var otherProvider = new FilteringStubProvider("other-p", () =>
            [new() { Id = "other-1", Name = "Other", Api = "openai-completions", Provider = "other-p", BaseUrl = "https://y.invalid" }],
            allowedIds: ["other-1"]);

        runtime.RegisterNativeProvider(filteredProvider);
        runtime.RegisterNativeProvider(otherProvider);
        await runtime.RefreshAsync(new Pi.Ai.Models.ModelsRefreshOptions { AllowNetwork = false });

        // 全量刷新后，只有 allowed-1 与 other-1 可用；restricted-1 被 FilterModels 过滤。
        Assert.Contains(runtime.GetAvailableSnapshot(), m => m.Provider == "filtered-p" && m.Id == "allowed-1");
        Assert.DoesNotContain(runtime.GetAvailableSnapshot(), m => m.Provider == "filtered-p" && m.Id == "restricted-1");

        // 仅刷新 other-p 时，不得重新泄漏 filtered-p 的 restricted-1。
        await runtime.RefreshAsync(new Pi.Ai.Models.ModelsRefreshOptions
        {
            AllowNetwork = false,
            Providers = ["other-p"],
        });
        Assert.DoesNotContain(runtime.GetAvailableSnapshot(), m => m.Provider == "filtered-p" && m.Id == "restricted-1");

        // filtered-p 移除 allowed-1 后定向刷新 filtered-p：旧 id 应立即从可用快照消失。
        filteredModels.RemoveAll(m => m.Id == "allowed-1");
        await runtime.RefreshAsync(new Pi.Ai.Models.ModelsRefreshOptions
        {
            AllowNetwork = false,
            Providers = ["filtered-p"],
        });
        Assert.DoesNotContain(runtime.GetAvailableSnapshot(), m => m.Provider == "filtered-p" && m.Id == "allowed-1");
    }

    [Fact]
    public async Task ModelResolver_FindProviderDefaultHonorsDynamicDefaultModel()
    {
        var store = new Pi.Ai.Auth.InMemoryCredentialStore();
        await store.ModifyAsync("dyn-p", _ => Task.FromResult<Pi.Ai.Auth.Credential?>(new Pi.Ai.Auth.Credential.ApiKey("k")));
        var runtime = await Pi.CodingAgent.Core.ModelRuntime.CreateAsync(new Pi.CodingAgent.Core.CreateModelRuntimeOptions
        {
            Credentials = store,
            ModelsPathDisabled = true,
            AllowModelNetwork = false,
            RefreshOnCreate = false,
        });

        var m1 = new Pi.Ai.Models.ModelSpec { Id = "first", Name = "First", Api = "openai-completions", Provider = "dyn-p", BaseUrl = "https://d.invalid" };
        var m2 = new Pi.Ai.Models.ModelSpec { Id = "recommended", Name = "Recommended", Api = "openai-completions", Provider = "dyn-p", BaseUrl = "https://d.invalid" };
        runtime.RegisterNativeProvider(new FilteringStubProvider("dyn-p", () => [m1, m2], allowedIds: ["first", "recommended"], defaultModelId: "recommended"));
        await runtime.RefreshAsync(new Pi.Ai.Models.ModelsRefreshOptions { AllowNetwork = false });

        var picked = Pi.CodingAgent.Core.ModelResolver.FindProviderDefault(runtime, "dyn-p", [m1, m2]);
        Assert.Equal("recommended", picked?.Id);
    }

    [Fact]
    public void SessionManager_CachesSessionNameAcrossAppendsAndClears()
    {
        var manager = Pi.CodingAgent.Core.SessionManager.InMemory("/tmp");
        Assert.Null(manager.GetSessionName());

        manager.AppendSessionInfo("  Alpha Session  ");
        Assert.Equal("Alpha Session", manager.GetSessionName());

        manager.AppendSessionInfo("   ");
        Assert.Null(manager.GetSessionName());

        manager.AppendSessionInfo("Beta");
        Assert.Equal("Beta", manager.GetSessionName());
    }

    [Fact]
    public void Shell_CacheShellConfigCore_ReusesUntilPathDisappears()
    {
        var resolveCount = 0;
        var pathPresent = true;
        var cached = Pi.CodingAgent.Utils.Shell.CacheShellConfigCore(
            () =>
            {
                resolveCount++;
                return new Pi.CodingAgent.Utils.ShellConfig($"/fake/shell-{resolveCount}", ["-c"]);
            },
            _ => pathPresent);

        var first = cached();
        var second = cached();
        Assert.Same(first, second);
        Assert.Equal(1, resolveCount);

        pathPresent = false;
        var third = cached();
        Assert.Equal(2, resolveCount);
        Assert.Equal("/fake/shell-2", third.Shell);
    }

    [Fact]
    public async Task Billing_TracksRadiusPlanToPaygTransitionAndLabel()
    {
        var model = new Pi.Ai.Models.ModelSpec
        {
            Id = "claude-sonnet",
            Name = "Claude",
            Api = "pi-messages",
            Provider = Pi.CodingAgent.Core.Radius.ProviderId,
            BaseUrl = "https://radius.invalid",
        };
        var runtime = await Pi.CodingAgent.Core.ModelRuntime.CreateAsync(new Pi.CodingAgent.Core.CreateModelRuntimeOptions
        {
            Credentials = new Pi.Ai.Auth.InMemoryCredentialStore(),
            ModelsPathDisabled = true,
            AllowModelNetwork = false,
            RefreshOnCreate = false,
        });
        var created = await Pi.CodingAgent.Core.Sdk.CreateAgentSessionAsync(new Pi.CodingAgent.Core.CreateAgentSessionOptions
        {
            Cwd = Path.GetTempPath(),
            ModelRuntime = runtime,
            SessionManager = Pi.CodingAgent.Core.SessionManager.InMemory(Path.GetTempPath()),
            SettingsManager = Pi.CodingAgent.Core.SettingsManager.InMemory(),
            Model = model,
        });
        var session = created.Session;

        // 首次 plan 响应：标签为 (sub)，无警告。
        var w1 = Pi.CodingAgent.Core.Billing.HandleBillingResponse(session, model, new ProviderResponse
        {
            Status = 200,
            Headers = new Dictionary<string, string> { ["x-radius-credit-pool"] = "plan" },
        });
        Assert.Null(w1);
        Assert.Equal("(sub)", Pi.CodingAgent.Core.Billing.GetBillingLabel(session));

        // 切为 payg：标签变为 (payg) 并返回一次性超额提醒。
        var w2 = Pi.CodingAgent.Core.Billing.HandleBillingResponse(session, model, new ProviderResponse
        {
            Status = 200,
            Headers = new Dictionary<string, string> { ["x-radius-credit-pool"] = "payg" },
        });
        Assert.NotNull(w2);
        Assert.Contains("pay-as-you-go", w2);
        Assert.Equal("(payg)", Pi.CodingAgent.Core.Billing.GetBillingLabel(session));

        // 再次 payg 不重复告警；非 2xx 响应忽略。
        Assert.Null(Pi.CodingAgent.Core.Billing.HandleBillingResponse(session, model, new ProviderResponse
        {
            Status = 200,
            Headers = new Dictionary<string, string> { ["x-radius-credit-pool"] = "payg" },
        }));
        Assert.Null(Pi.CodingAgent.Core.Billing.HandleBillingResponse(session, model, new ProviderResponse
        {
            Status = 500,
            Headers = new Dictionary<string, string> { ["x-radius-credit-pool"] = "plan" },
        }));
        Assert.Equal("(payg)", Pi.CodingAgent.Core.Billing.GetBillingLabel(session));
    }

    [Fact]
    public void CompactedHistoryNoticeComponent_RendersNoticeAndUpdatesOutputPad()
    {
        Pi.CodingAgent.Modes.Interactive.ThemeRuntime.InitTheme("dark");
        var notice = new CompactedHistoryNoticeComponent(12345, outputPad: 2);
        var rendered = string.Join("\n", notice.Render(140));
        Assert.Contains("[earlier messages compacted]", rendered);
        Assert.Contains("12,345", rendered);
        Assert.Contains("/tree shows the full history.", rendered);

        notice.SetOutputPad(4);
        var padded = notice.Render(140);
        Assert.NotEmpty(padded);
    }

    [Fact]
    public void ExternalEditor_StopForExternalEditor_DumpsFullscreenTranscript()
    {
        var writes = new List<string>();
        var terminal = new RecordingTerminal(writes);
        var alt = new Pi.Tui.TuiAltScreen(terminal);
        alt.AddChild(new Pi.Tui.Components.Text("TRANSCRIPT_MARKER_LINE", 0, 0));
        alt.Start();
        writes.Clear();

        Pi.CodingAgent.Modes.Interactive.ExternalEditor.StopForExternalEditor(alt);

        Assert.Contains(writes, chunk => chunk.Contains("TRANSCRIPT_MARKER_LINE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ToolPathUtils_FindsMacOsScreenshotInReadEditFindGrepLs()
    {
        var root = Path.Combine(Path.GetTempPath(), $"pi-erndl1783-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var actualFile = Path.Combine(root, "Shot 9.00.00\u202FAM.txt");
            await File.WriteAllTextAsync(actualFile, "hello world\n");

            // ReadCandidates 只变动给定拼写，不修改 cwd。
            var candidates = Pi.CodingAgent.Core.Tools.ToolPathUtils.ReadCandidates("Shot 9.00.00 AM.txt", root);
            Assert.Equal(Path.Combine(root, "Shot 9.00.00 AM.txt"), candidates[0].AbsolutePath);
            Assert.Contains(candidates, c => c.AbsolutePath == actualFile);

            // EditTool 经统一查找命中磁盘上的 U+202F 文件并成功替换。
            var editTool = Pi.CodingAgent.Core.Tools.EditTool.CreateEditTool(root);
            var editArgs = new Dictionary<string, object?>
            {
                ["path"] = "Shot 9.00.00 AM.txt",
                ["edits"] = new JsonArray(new JsonObject { ["oldText"] = "hello", ["newText"] = "HELLO" }),
            };
            await editTool.Execute("call-1", editArgs, CancellationToken.None, null);
            Assert.Equal("HELLO world\n", await File.ReadAllTextAsync(actualFile));

            // LsTool 也能找到含 U+202F 的目录。
            var subDir = Path.Combine(root, "Dir 10.00\u202FPM.d");
            Directory.CreateDirectory(subDir);
            await File.WriteAllTextAsync(Path.Combine(subDir, "inside.txt"), "ok");
            var lsTool = Pi.CodingAgent.Core.Tools.LsTool.CreateLsTool(root);
            var lsResult = await lsTool.Execute("call-2", new Dictionary<string, object?> { ["path"] = "Dir 10.00 PM.d" }, CancellationToken.None, null);
            Assert.Contains("inside.txt", ((TextContent)lsResult.Content[0]).Text);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class FilteringStubProvider(
        string id,
        Func<IReadOnlyList<Pi.Ai.Models.ModelSpec>> getModels,
        HashSet<string> allowedIds,
        string? defaultModelId = null) : Pi.Ai.Models.IProvider
    {
        public string Id => id;
        public string Name => id;
        public string? BaseUrl => "https://stub.invalid";
        public Pi.Ai.Auth.ProviderAuth Auth => new() { ApiKey = new StubKeyAuth() };
        public IReadOnlyList<Pi.Ai.Models.ModelSpec> GetModels() => getModels();
        public bool HasDynamicDefaultModel => defaultModelId is not null;
        public string? GetDefaultModelId() => defaultModelId;
        public IReadOnlyList<Pi.Ai.Models.ModelSpec> FilterModels(IReadOnlyList<Pi.Ai.Models.ModelSpec> models, Pi.Ai.Auth.Credential? credential)
            => models.Where(m => allowedIds.Contains(m.Id)).ToList();
        public Pi.Ai.Types.IAssistantMessageEventStream Stream(Pi.Ai.Models.ModelSpec model, IReadOnlyList<ChatMessage> context,
            IReadOnlyDictionary<string, object?>? options = null) => throw new NotSupportedException();
        public Pi.Ai.Types.IAssistantMessageEventStream StreamSimple(Pi.Ai.Models.ModelSpec model, IReadOnlyList<ChatMessage> context,
            IReadOnlyDictionary<string, object?>? options = null) => throw new NotSupportedException();

        private sealed class StubKeyAuth : Pi.Ai.Auth.IApiKeyAuth
        {
            public string Name => "Stub Key";
            public Task<Pi.Ai.Auth.AuthResult?> ResolveAsync(Pi.Ai.Auth.Credential.ApiKey? credential, Pi.Ai.Auth.IAuthContext ctx,
                CancellationToken cancellationToken = default)
                => Task.FromResult(credential is null
                    ? null
                    : new Pi.Ai.Auth.AuthResult { Auth = new Pi.Ai.Auth.ModelAuth { ApiKey = credential.Key }, Source = "stored" });
        }
    }

    private sealed class RecordingTerminal(List<string> writes) : Pi.Tui.ITerminal
    {
        public int Columns => 80;
        public int Rows => 24;
        public bool KittyProtocolActive => false;
        public void Start(Action<string> onInput, Action onResize) { }
        public void Stop() { }
        public Task DrainInputAsync(int maxMs = 1000, int idleMs = 50) => Task.CompletedTask;
        public void Write(string data) => writes.Add(data);
        public void MoveBy(int lines) { }
        public void HideCursor() { }
        public void ShowCursor() { }
        public void ClearLine() { }
        public void ClearFromCursor() { }
        public void ClearScreen() { }
        public void SetTitle(string title) { }
        public void SetProgress(bool active) { }
    }
}
