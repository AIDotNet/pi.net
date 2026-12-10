using System.Text.Json.Nodes;
using Pi.Mcp.Protocol;
using Xunit;

namespace Pi.Mcp.Tests;

/// <summary>
/// 上游 1.9.0：isMcpInputSchemaDeclarable()——属性名包含 Anthropic 等提供商拒绝的字符时，
/// 工具不能声明给模型，只能从 codemode 调用。
/// </summary>
public class McpInputSchemaTests
{
    [Theory]
    [InlineData("name")]
    [InlineData("user_name")]
    [InlineData("a.b-c")]
    [InlineData("A")]
    public void AcceptsProviderSafePropertyNames(string name)
    {
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject { [name] = new JsonObject { ["type"] = "string" } },
        };
        Assert.True(McpInputSchema.IsDeclarable(schema));
    }

    [Theory]
    [InlineData("$vectorSearch")]
    [InlineData("StartTime<")]
    [InlineData("with space")]
    [InlineData("")]
    public void RejectsPropertyNamesProvidersRefuse(string name)
    {
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject { [name] = new JsonObject { ["type"] = "string" } },
        };
        Assert.False(McpInputSchema.IsDeclarable(schema));
    }

    [Fact]
    public void AcceptsSchemaWithoutProperties()
    {
        Assert.True(McpInputSchema.IsDeclarable(new JsonObject { ["type"] = "object" }));
    }
}
