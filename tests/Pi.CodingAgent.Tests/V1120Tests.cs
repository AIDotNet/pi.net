using Pi.CodingAgent.Core;
using Pi.CodingAgent.Extensions.Mcp;
using Pi.CodingAgent.Modes.Interactive.Components;
using Xunit;

namespace Pi.CodingAgent.Tests;

public sealed class V1120Tests
{
    [Fact]
    public void PreferredProviders_SortLoginOptions()
    {
        var options = new List<AuthSelectorProvider>
        {
            new() { Id = "zai", Name = "Z.ai", AuthType = Pi.Ai.Auth.CredentialKind.OAuth },
            new() { Id = "radius", Name = "Radius", AuthType = Pi.Ai.Auth.CredentialKind.OAuth },
            new() { Id = "openrouter", Name = "OpenRouter", AuthType = Pi.Ai.Auth.CredentialKind.OAuth },
            new() { Id = "anthropic", Name = "Anthropic", AuthType = Pi.Ai.Auth.CredentialKind.OAuth },
        };

        var sorted = options
            .OrderBy(o => o, Comparer<AuthSelectorProvider>.Create((a, b) =>
                Pi.Ai.Providers.PreferredProviders.CompareByIdName(a.Id, a.Name, b.Id, b.Name)))
            .Select(o => o.Id)
            .ToList();

        Assert.Equal(["radius", "openrouter", "anthropic", "zai"], sorted);
    }

    [Fact]
    public void McpConfig_Add_ReportsWhetherServerWasReplaced()
    {
        var path = Path.Combine(Path.GetTempPath(), $"pi-mcp-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """{"mcpServers":{}}""");
            Assert.False(McpConfig.Add(path, "radius", new McpServerConfig(new System.Text.Json.Nodes.JsonObject { ["url"] = "https://example.test" })));
            Assert.True(McpConfig.Add(path, "radius", new McpServerConfig(new System.Text.Json.Nodes.JsonObject { ["url"] = "https://example.test/v2" })));
        }
        finally
        {
            File.Delete(path);
        }
    }
}