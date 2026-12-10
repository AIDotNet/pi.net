using System.Text.Json.Nodes;
using Pi.CodingAgent.Core;
using Xunit;

namespace Pi.CodingAgent.Tests;

/// <summary>上游 1.8.0：mcpServers 配置新增 protocol 字段（auto / 2026-07-28）。</summary>
public class McpProtocolConfigTests
{
    [Theory]
    [InlineData("auto")]
    [InlineData("2026-07-28")]
    public void ProtocolIsReadFromConfig(string protocol)
    {
        var raw = new JsonObject
        {
            ["command"] = "server",
            ["protocol"] = protocol,
        };
        var result = McpServers.ValidateMcpServerConfig("s", raw);
        Assert.True(result.Ok);
        Assert.Equal(protocol, result.Config!.Protocol);
    }

    [Fact]
    public void ProtocolAbsentIsAllowed()
    {
        var result = McpServers.ValidateMcpServerConfig("s",
            new JsonObject { ["command"] = "server" });
        Assert.True(result.Ok);
        Assert.Null(result.Config!.Protocol);
    }
}
