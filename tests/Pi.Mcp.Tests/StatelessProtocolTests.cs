using Pi.Mcp.Protocol;
using Xunit;

namespace Pi.Mcp.Tests;

/// <summary>上游 1.8.0：MCP 无状态修订 2026-07-28 与 initialize 拒绝错误。</summary>
public class StatelessProtocolTests
{
    [Fact]
    public void StatelessVersionIsSupported()
    {
        Assert.Equal("2026-07-28", McpProtocolVersions.Stateless);
        Assert.True(McpProtocolVersions.IsSupported(McpProtocolVersions.Stateless));
    }

    [Fact]
    public void RejectionErrorCarriesMessage()
    {
        var error = new McpInitializeRejectedError("initialize and server/discover failed");
        Assert.Equal("initialize and server/discover failed", error.Message);
    }
}
