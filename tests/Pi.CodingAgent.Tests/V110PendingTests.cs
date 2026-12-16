using System.Text.Json.Nodes;
using Pi.CodingAgent.Core.Extensions;
using Pi.CodingAgent.Extensions.Codemode;
using Xunit;

namespace Pi.CodingAgent.Tests;

/// <summary>上游 d3a56cf94 的 pending namespace 细节：点名等待、失败原因、connecting 提示。</summary>
public class V110PendingTests
{
    private static PendingNamespace Entry(string name, Task ready, string[]? aliases = null) => new()
    {
        Namespace = new ToolNamespace { Name = name, Aliases = aliases, Pending = true },
        Ready = ready,
    };

    [Fact]
    public void NamedNamespaces_OnlyLookupsThatNameOne()
    {
        var pending = new PendingCalls([Entry("mcp__docs", new TaskCompletionSource().Task, ["docs"])]);

        Assert.Equal(["mcp__docs"], pending.NamedNamespaces("api", [JsonValue.Create("docs")]));
        Assert.Equal(["mcp__docs"], pending.NamedNamespaces("api", [JsonValue.Create("docs.render")]));
        Assert.Equal(["mcp__docs"], pending.NamedNamespaces("describeTool", [JsonValue.Create("mcp__docs__search")]));
        Assert.Equal(["mcp__docs"], pending.NamedNamespaces("searchTools",
            [JsonValue.Create("x"), new JsonObject { ["namespace"] = "docs" }]));
        // 跨命名空间搜索不点名任何命名空间。
        Assert.Empty(pending.NamedNamespaces("searchTools", [JsonValue.Create("x")]));
    }

    [Fact]
    public async Task Unavailable_DistinguishesFailureNoToolAndStillConnecting()
    {
        var failed = Entry("mcp__failed", Task.FromException(new InvalidOperationException("boom")));
        var settled = Entry("mcp__empty", Task.CompletedTask);
        var connecting = Entry("mcp__waiting", new TaskCompletionSource().Task);
        var pending = new PendingCalls([failed, settled, connecting]);
        // 让 ObserveAsync 记录完成结果。
        await Task.Delay(50);

        Assert.Contains("failed to connect: boom", pending.Unavailable("mcp__failed__x", failed, []));
        Assert.Contains("has no tools", pending.Unavailable("mcp__empty__x", settled, []));
        Assert.Contains("no such tool. Its tools: a, b",
            pending.Unavailable("mcp__empty__x", settled, ["a", "b"]));
        Assert.Contains("still connecting after a minute",
            pending.Unavailable("mcp__waiting__x", connecting, []));
    }

    [Fact]
    public void Description_MarksPendingNamespaceAsConnecting()
    {
        var pending = Entry("mcp__docs", new TaskCompletionSource().Task);
        var description = CodemodeToolApi.CreateCodemodeDescription([], new CodemodeToolApi.CodemodeDescriptionOptions
        {
            PendingNamespaces = [pending],
        });

        Assert.Contains("mcp__docs", description);
        Assert.Contains("connecting: its tools are not listed yet", description);
    }

    [Fact]
    public void ConnectingNote_ListsStillPendingNamespaces()
    {
        var pending = new PendingCalls([Entry("mcp__docs", new TaskCompletionSource().Task)]);
        var note = pending.ConnectingNote();
        Assert.Contains("not searched, still connecting: mcp__docs", note);
    }
}
