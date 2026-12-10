using System.Text.Json.Nodes;
using Pi.Mcp.Protocol;
using Pi.Mcp.Transports;
using Xunit;

namespace Pi.Mcp.Tests;

/// <summary>
/// 上游 #12205 / #12430：服务器把客户端的整数请求 id 以字符串回显（<c>"1"</c> for <c>1</c>）时，
/// 客户端必须仍能匹配响应与 progressToken。回归用例覆盖归一化函数、initialize、工具调用和进度回调。
/// </summary>
public class StringRequestIdTests
{
    [Theory]
    [InlineData("0", 0L)]
    [InlineData("1", 1L)]
    [InlineData("42", 42L)]
    [InlineData("12345678901", 12345678901L)]
    public void NormalizeOwnRequestId_MapsCanonicalDecimalStrings(string text, long expected)
    {
        Assert.Equal(JsonRpcId.FromNumber(expected), JsonRpcId.NormalizeOwnRequestId(JsonRpcId.FromString(text)));
    }

    [Theory]
    [InlineData("01")]
    [InlineData("+1")]
    [InlineData("-1")]
    [InlineData(" 1")]
    [InlineData("1.0")]
    [InlineData("")]
    [InlineData("abc")]
    public void NormalizeOwnRequestId_LeavesNonCanonicalIdsUnchanged(string text)
    {
        var id = JsonRpcId.FromString(text);
        Assert.Equal(id, JsonRpcId.NormalizeOwnRequestId(id));
    }

    [Fact]
    public void NormalizeOwnRequestId_LeavesNumbersAndServerIdsUnchanged()
    {
        var number = JsonRpcId.FromNumber(7);
        Assert.Equal(number, JsonRpcId.NormalizeOwnRequestId(number));
    }

    [Fact]
    public async Task ClientMatchesInitializeAndToolCall_WhenServerEchoesIdsAsStrings()
    {
        var (clientTransport, serverTransport) = InMemoryTransportPair.Create();
        using var serverCts = new CancellationTokenSource();
        var errors = new List<Exception>();

        _ = RunEchoAsStringServerAsync(serverTransport, serverCts.Token, progress: false);

        var client = new McpClient(new McpClientOptions
        {
            Name = "test-client",
            Version = "0.1.0",
            RequestTimeoutMs = 2_000,
        });
        client.OnError(error =>
        {
            lock (errors) errors.Add(error);
        });

        try
        {
            // 未归一化时：initialize 的响应 id "1" 找不到挂起请求，握手会一直等到超时。
            var result = await client.ConnectAsync(clientTransport);
            Assert.Equal("fake-server", result.ServerInfo.Name);

            var tools = await client.ListToolsAsync();
            Assert.Equal("read_file", Assert.Single(tools).Name);

            var call = await client.CallToolAsync("read_file", new JsonObject { ["path"] = "a.txt" });
            Assert.False(call.IsError);
            Assert.Equal("文件内容", call.Content[0].Raw["text"]?.GetValue<string>());

            lock (errors) Assert.Empty(errors);
        }
        finally
        {
            await client.CloseAsync();
            serverCts.Cancel();
        }
    }

    [Fact]
    public async Task ClientMatchesProgressToken_WhenServerEchoesTokenAsString()
    {
        var (clientTransport, serverTransport) = InMemoryTransportPair.Create();
        using var serverCts = new CancellationTokenSource();

        _ = RunEchoAsStringServerAsync(serverTransport, serverCts.Token, progress: true);

        var client = new McpClient(new McpClientOptions
        {
            Name = "test-client",
            Version = "0.1.0",
            RequestTimeoutMs = 2_000,
        });
        var progressSeen = new List<double>();

        try
        {
            await client.ConnectAsync(clientTransport);
            await client.RequestAsync("tools/list", options: new McpRequestOptions
            {
                OnProgress = notification =>
                {
                    progressSeen.Add(notification.Progress);
                    return Task.CompletedTask;
                },
            });

            Assert.Equal([0.5], progressSeen);
        }
        finally
        {
            await client.CloseAsync();
            serverCts.Cancel();
        }
    }

    /// <summary>模拟服务器：按方法应答，但把响应 id 和 progressToken 一律以字符串回显。</summary>
    private static async Task RunEchoAsStringServerAsync(
        InMemoryTransport serverTransport, CancellationToken ct, bool progress)
    {
        await serverTransport.StartAsync();
        serverTransport.OnMessage(message =>
        {
            _ = Task.Run(async () =>
            {
                if (message is not JsonRpcMessage.Request request) return;
                // 反向验证的前置条件：客户端的 id 是整数，字符串回显与之不相等。
                var echoed = JsonRpcId.FromString(request.Id.ToString());
                JsonNode? result = request.Method switch
                {
                    "initialize" => JsonNode.Parse("""
                        {"protocolVersion":"2025-11-25","capabilities":{"tools":{}},"serverInfo":{"name":"fake-server","version":"1.0.0"}}
                        """),
                    "tools/list" => JsonNode.Parse("""
                        {"tools":[{"name":"read_file","description":"读文件","inputSchema":{"type":"object"}}]}
                        """),
                    "tools/call" => JsonNode.Parse("""
                        {"content":[{"type":"text","text":"文件内容"}],"isError":false}
                        """),
                    _ => new JsonObject(),
                };

                if (progress && request.Method == "tools/list")
                {
                    await serverTransport.SendAsync(new JsonRpcMessage.Notification(
                        "notifications/progress",
                        new JsonObject
                        {
                            ["progressToken"] = echoed.ToJson(),
                            ["progress"] = 0.5,
                        }));
                }
                await serverTransport.SendAsync(new JsonRpcMessage.SuccessResponse(echoed, result));
            });
        });

        while (!ct.IsCancellationRequested)
            await Task.Delay(10, ct);
    }
}
