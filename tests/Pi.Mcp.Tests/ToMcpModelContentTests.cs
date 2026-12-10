// ============================================================================
// Port of packages/mcp model-content.ts: toMcpModelContent(server, result, options).
// ============================================================================

using System.Text.Json.Nodes;
using Pi.Mcp.Protocol;
using Xunit;

namespace Pi.Mcp.Tests;

public sealed class ToMcpModelContentTests
{
    private static McpContentBlock Block(string json) => new((JsonObject)JsonNode.Parse(json)!);

    [Fact]
    public async Task ResourceLinkNamesTheServerAndReadTool()
    {
        var blocks = new[]
        {
            Block("""
            {"type":"resource_link","uri":"file:///tmp/a.txt","name":"a.txt","title":"A","mimeType":"text/plain","size":2048,"description":"notes"}
            """),
        };

        var content = await McpContent.ToMcpModelContentAsync(
            "docs", blocks, null, new McpModelContentOptions { ReadResourceTool = "mcp__docs__read" });

        var text = Assert.IsType<LlmTextContent>(Assert.Single(content));
        Assert.Equal(
            "[Resource file:///tmp/a.txt \"A\" (text/plain, 2.0KB): notes. Read it with mcp__docs__read (server \"docs\")]",
            text.Text);
    }

    [Fact]
    public async Task ResourceLinkWithoutReadToolHasNoReadHint()
    {
        var blocks = new[] { Block("""{"type":"resource_link","uri":"u","name":"n"}""") };

        var content = await McpContent.ToMcpModelContentAsync("s", blocks, null);

        var text = Assert.IsType<LlmTextContent>(Assert.Single(content));
        Assert.Equal("[Resource u \"n\"]", text.Text);
    }

    [Fact]
    public async Task TextBlobBecomesText()
    {
        var encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("hello"));
        var blocks = new[]
        {
            Block($$$"""{"type":"resource","resource":{"uri":"u","mimeType":"text/plain","text":"ignored","blob":"{{{encoded}}}"}}"""),
        };

        var content = await McpContent.ToMcpModelContentAsync("s", blocks, null);

        Assert.Equal("hello", Assert.IsType<LlmTextContent>(Assert.Single(content)).Text);
    }

    [Fact]
    public async Task BinaryResourceIsSavedThroughTheCaller()
    {
        var encoded = Convert.ToBase64String(new byte[] { 1, 2, 3, 4 });
        var blocks = new[]
        {
            Block($$$"""{"type":"resource","resource":{"uri":"https://x/y/report.bin","mimeType":"application/octet-stream","blob":"{{{encoded}}}"}}"""),
        };
        string? savedExtension = null;
        var options = new McpModelContentOptions
        {
            SaveOutput = (_, extension) =>
            {
                savedExtension = extension;
                return Task.FromResult("/tmp/saved.bin");
            },
        };

        var content = await McpContent.ToMcpModelContentAsync("s", blocks, null, options);

        Assert.Equal(".bin", savedExtension);
        var text = Assert.IsType<LlmTextContent>(Assert.Single(content));
        Assert.Equal(
            "[Binary resource https://x/y/report.bin (application/octet-stream, 4B) saved to /tmp/saved.bin]",
            text.Text);
    }

    [Fact]
    public async Task BinaryResourceWithoutSaverIsLeftOut()
    {
        var encoded = Convert.ToBase64String(new byte[] { 1, 2, 3 });
        var blocks = new[]
        {
            Block($$$"""{"type":"resource","resource":{"uri":"u","mimeType":"application/octet-stream","blob":"{{{encoded}}}"}}"""),
        };

        var content = await McpContent.ToMcpModelContentAsync("s", blocks, null);

        var text = Assert.IsType<LlmTextContent>(Assert.Single(content));
        Assert.Equal("[binary resource u (application/octet-stream) omitted]", text.Text);
    }

    [Fact]
    public async Task SaveFailureIsReportedToTheModel()
    {
        var encoded = Convert.ToBase64String(new byte[] { 1 });
        var blocks = new[]
        {
            Block($$$"""{"type":"resource","resource":{"uri":"u.txt","mimeType":"application/octet-stream","blob":"{{{encoded}}}"}}"""),
        };
        var options = new McpModelContentOptions
        {
            SaveOutput = (_, _) => throw new InvalidOperationException("disk full"),
        };

        var content = await McpContent.ToMcpModelContentAsync("s", blocks, null, options);

        var text = Assert.IsType<LlmTextContent>(Assert.Single(content));
        Assert.Contains("could not be saved: disk full", text.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ImageResourceStaysAnImage()
    {
        var blocks = new[]
        {
            Block("""{"type":"resource","resource":{"uri":"u","mimeType":"image/png","blob":"AAA="}}"""),
        };

        var content = await McpContent.ToMcpModelContentAsync("s", blocks, null);

        var image = Assert.IsType<LlmImageContent>(Assert.Single(content));
        Assert.Equal("image/png", image.MimeType);
        Assert.Equal("AAA=", image.Data);
    }

    [Fact]
    public async Task EmptyContentFallsBackToStructuredContent()
    {
        var content = await McpContent.ToMcpModelContentAsync(
            "s", [], JsonNode.Parse("{\"a\":1}"));

        Assert.Equal("{\n  \"a\": 1\n}", Assert.IsType<LlmTextContent>(Assert.Single(content)).Text);
    }
}
