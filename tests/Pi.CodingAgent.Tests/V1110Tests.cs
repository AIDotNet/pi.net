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
}
