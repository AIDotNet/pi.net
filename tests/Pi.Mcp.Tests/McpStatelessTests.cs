using System.Text.Json.Nodes;
using Pi.Mcp.Protocol;
using Pi.Mcp.Transports;
using Xunit;

namespace Pi.Mcp.Tests;

/// <summary>MCP 2026-07-28 无状态协议：元数据、结果类型、HTTP 头与 discover 连接。</summary>
public class McpStatelessTests
{
    [Fact]
    public void WithMetaAddsProtocolClientInfoAndCapabilities()
    {
        var meta = new McpStatelessProtocol.RequestMeta(
            new McpImplementation("pi", "1.8.0", "Pi"),
            new JsonObject { ["roots"] = new JsonObject() },
            "info");

        var parameters = McpStatelessProtocol.WithMeta(
            new JsonObject { ["cursor"] = "c1", ["_meta"] = new JsonObject { ["progressToken"] = 3 } }, meta);

        var metaNode = parameters["_meta"]!.AsObject();
        Assert.Equal("c1", parameters["cursor"]!.GetValue<string>());
        Assert.Equal(3, metaNode["progressToken"]!.GetValue<int>());
        Assert.Equal("2026-07-28", metaNode[McpStatelessProtocol.ProtocolVersionMetaKey]!.GetValue<string>());
        Assert.Equal("pi", metaNode[McpStatelessProtocol.ClientInfoMetaKey]!["name"]!.GetValue<string>());
        Assert.Equal("Pi", metaNode[McpStatelessProtocol.ClientInfoMetaKey]!["title"]!.GetValue<string>());
        Assert.NotNull(metaNode[McpStatelessProtocol.ClientCapabilitiesMetaKey]!["roots"]);
        Assert.Equal("info", metaNode[McpStatelessProtocol.LogLevelMetaKey]!.GetValue<string>());
    }

    [Fact]
    public void ReadResultDistinguishesCompleteInputRequiredAndExtensions()
    {
        Assert.IsType<McpStatelessProtocol.Result.Complete>(
            McpStatelessProtocol.ReadResult("tools/call", new JsonObject { ["content"] = new JsonArray() }));
        Assert.IsType<McpStatelessProtocol.Result.Complete>(
            McpStatelessProtocol.ReadResult("tools/call", new JsonObject { ["resultType"] = "complete" }));

        var input = Assert.IsType<McpStatelessProtocol.Result.InputRequired>(
            McpStatelessProtocol.ReadResult("tools/call", new JsonObject
            {
                ["resultType"] = "input_required",
                ["inputRequests"] = new JsonObject
                {
                    ["roots"] = new JsonObject { ["method"] = "roots/list" },
                },
                ["requestState"] = "state-1",
            }));
        Assert.Equal("roots/list", input.InputRequests["roots"].Method);
        Assert.Equal("state-1", input.RequestState);

        var extension = Assert.IsType<McpStatelessProtocol.Result.Extension>(
            McpStatelessProtocol.ReadResult("tools/call", new JsonObject { ["resultType"] = "upload_required" }));
        Assert.Equal("upload_required", extension.ResultType);
    }

    [Fact]
    public void EncodeHeaderValueUsesBase64OnlyWhenNeeded()
    {
        Assert.Equal("plain", McpHttpHeaders.EncodeHeaderValue("plain"));
        Assert.Equal("=?base64?5Lit5paH?=", McpHttpHeaders.EncodeHeaderValue("中文"));
        // 看起来就像 base64 标记的值也要编码，避免被误认。
        Assert.Equal("=?base64?PT9iYXNlNjQ/eD89?=", McpHttpHeaders.EncodeHeaderValue("=?base64?x?="));
    }

    [Fact]
    public void ToolHeaderBindingsAcceptPrimitivePropertiesAndRejectInvalidAnnotations()
    {
        var valid = Assert.IsType<McpHttpHeaders.ToolHeaderBindings.Valid>(
            McpHttpHeaders.ReadToolHeaderBindings(new JsonObject
            {
                ["properties"] = new JsonObject
                {
                    ["region"] = new JsonObject { ["type"] = "string", ["x-mcp-header"] = "Region" },
                    ["nested"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["count"] = new JsonObject { ["type"] = "integer", ["x-mcp-header"] = "Count" },
                        },
                    },
                },
            }));
        Assert.Equal(2, valid.Bindings.Count);
        Assert.Equal(["nested", "count"], valid.Bindings[1].Path);

        var invalid = Assert.IsType<McpHttpHeaders.ToolHeaderBindings.Invalid>(
            McpHttpHeaders.ReadToolHeaderBindings(new JsonObject
            {
                ["properties"] = new JsonObject
                {
                    ["flag"] = new JsonObject { ["type"] = "string", ["x-mcp-header"] = "bad header" },
                },
            }));
        Assert.Contains("not a valid header name", invalid.Reason);

        // 非字符串的 type 数组条目按不合法标注处理，而不是让服务端输入触发异常。
        var malformed = Assert.IsType<McpHttpHeaders.ToolHeaderBindings.Invalid>(
            McpHttpHeaders.ReadToolHeaderBindings(new JsonObject
            {
                ["properties"] = new JsonObject
                {
                    ["flag"] = new JsonObject
                    {
                        ["type"] = new JsonArray("string", 7),
                        ["x-mcp-header"] = "Flag",
                    },
                },
            }));
        Assert.Contains("must be on a string, integer, or boolean property", malformed.Reason);
    }

    [Fact]
    public void ToolParamHeadersSkipMissingAndComplexValues()
    {
        var bindings = new List<McpHttpHeaders.ToolHeaderBinding>
        {
            new(["region"], "Region"),
            new(["count"], "Count"),
            new(["flag"], "Flag"),
            new(["missing"], "Missing"),
        };
        var headers = McpHttpHeaders.ToolParamHeaders(bindings, new JsonObject
        {
            ["region"] = "eu-west",
            ["count"] = 3,
            ["flag"] = true,
        });
        Assert.Equal("eu-west", headers["Mcp-Param-Region"]);
        Assert.Equal("3", headers["Mcp-Param-Count"]);
        Assert.Equal("true", headers["Mcp-Param-Flag"]);
        Assert.False(headers.ContainsKey("Mcp-Param-Missing"));
    }

    [Fact]
    public async Task ClientDiscoversStatelessServer()
    {
        var clientTransport = new InMemoryTransport();
        var serverTransport = new InMemoryTransport();
        await clientTransport.StartAsync();
        await serverTransport.StartAsync();
        clientTransport.ConnectPeer(serverTransport);
        serverTransport.ConnectPeer(clientTransport);
        serverTransport.OnMessage(message =>
        {
            if (message is JsonRpcMessage.Request request && request.Method == "server/discover")
            {
                _ = serverTransport.SendAsync(new JsonRpcMessage.SuccessResponse(request.Id, new JsonObject
                {
                    ["supportedVersions"] = new JsonArray("2026-07-28"),
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["_meta"] = new JsonObject
                    {
                        [McpStatelessProtocol.ServerInfoMetaKey] = new JsonObject
                        {
                            ["name"] = "fake",
                            ["version"] = "1.0",
                        },
                    },
                }));
            }
        });

        var client = new McpClient(new McpClientOptions
        {
            Name = "pi",
            Version = "1.8.0",
            Protocol = McpProtocolMode.Stateless,
        });
        var result = await client.ConnectAsync(clientTransport);

        Assert.Equal(McpStatelessProtocol.Version, result.ProtocolVersion);
        Assert.Equal("fake", result.ServerInfo.Name);
        Assert.True(result.Capabilities.Raw.ContainsKey("tools"));
        await client.CloseAsync();
    }
}
