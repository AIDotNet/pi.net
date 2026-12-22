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
