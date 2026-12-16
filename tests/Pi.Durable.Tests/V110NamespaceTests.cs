using Pi.Ai.Types;
using Pi.Chord.Context;
using Pi.Durable.Harness;
using Xunit;

namespace Pi.Durable.Tests;

/// <summary>上游 d3a56cf94：executeTool(namespace) 的按名解析与 v5 checkpoint 的 tool 字段。</summary>
public class V110NamespaceTests
{
    private sealed class NamedTool(string name) : IToolRegistration
    {
        public string Name { get; } = name;
        public string Description => "";
        public ToolSchema Parameters => new(new Dictionary<string, object?> { ["type"] = "object" });
        public string? Replay => null;
        public ToolExecutionMode? ExecutionMode => null;
        public ToolOutputLimits? OutputLimits => null;
        public object PrepareArguments(object args) => args;
        public Task<ToolExecutionResult> ExecuteAsync(object args, IToolExecutionApi api, Context context)
            => Task.FromResult(new ToolExecutionResult());
    }

    private static IReadOnlyList<IToolRegistration> Tools =>
    [
        new NamedTool("mcp__docs__search"),
        new NamedTool("mcp__docs__read_file"),
        new NamedTool("other__search"),
    ];

    [Fact]
    public void NamespaceResolve_ExactAndCaseInsensitive()
    {
        Assert.Equal("mcp__docs__search", ToolTask.ResolveNamespaceTool(
            "mcp__docs__search", "mcp__docs", Tools));
        Assert.Equal("mcp__docs__search", ToolTask.ResolveNamespaceTool(
            "mcp__docs__Search", "mcp__docs", Tools));
        Assert.Equal("mcp__docs__read_file", ToolTask.ResolveNamespaceTool(
            "mcp__docs__READ-FILE", "mcp__docs", Tools));
    }

    [Fact]
    public void NamespaceResolve_MissingToolReportsUnavailable()
    {
        var error = Assert.Throws<InvalidOperationException>(() => ToolTask.ResolveNamespaceTool(
            "mcp__docs__missing", "mcp__docs", Tools));
        Assert.Contains("tool_unavailable", error.Message);
        Assert.Contains("mcp__docs", error.Message);
    }

    [Fact]
    public void ExecuteCheckpoint_RoundTripsResolvedTool()
    {
        var checkpoint = new ToolTaskCheckpoint.Execute(
            new Dictionary<string, object?>(), "safe", "mcp__docs__search");
        var json = checkpoint.ToJson();
        Assert.Equal("mcp__docs__search", json["tool"]);

        var restored = Assert.IsType<ToolTaskCheckpoint.Execute>(ToolTaskCheckpoint.FromJson(json));
        Assert.Equal("mcp__docs__search", restored.Tool);

        var legacy = Assert.IsType<ToolTaskCheckpoint.Execute>(ToolTaskCheckpoint.FromJson(
            new Dictionary<string, object?>
            {
                ["phase"] = "execute", ["arguments"] = new Dictionary<string, object?>(), ["replay"] = "safe",
            }));
        Assert.Null(legacy.Tool);
    }
}
