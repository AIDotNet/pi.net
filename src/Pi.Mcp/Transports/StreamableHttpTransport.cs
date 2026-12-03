using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using Pi.Mcp.Protocol;

namespace Pi.Mcp.Transports;

/// <summary>SSE 事件。对应 TS <c>SseEvent</c>。</summary>
public sealed record SseEvent(string Data, string? Event = null, string? Id = null);

/// <summary>SSE 消费选项。对应 TS <c>ConsumeSseOptions</c>。</summary>
public sealed record ConsumeSseOptions
{
    public int? MaxEventBytes { get; init; }
    public required Action<SseEvent> OnEvent { get; init; }
    /// <summary>每个 id 字段都会回调（包括无 data 的恢复预热事件）。</summary>
    public Action<string>? OnId { get; init; }
    /// <summary>每个合法 retry 字段回调（毫秒）。</summary>
    public Action<long>? OnRetry { get; init; }
}

/// <summary>
/// SSE 流解析器。对应 TS <c>consumeSseStream</c>：按行处理 field: value，
/// 空行分发事件；data 多行以 \n 连接；字节上限防无界增长；冒号开头的注释行跳过。
/// </summary>
public static class SseStream
{
    public const int DefaultMaxMessageBytes = TransportDefaults.MaxMessageBytes;

    public static async Task ConsumeAsync(Stream stream, ConsumeSseOptions options,
        CancellationToken cancellationToken = default)
    {
        var maxEventBytes = options.MaxEventBytes ?? DefaultMaxMessageBytes;
        var eventName = null as string;
        var eventId = null as string;
        var dataLines = new List<string>();
        var dataBytes = 0;

        void Dispatch()
        {
            if (dataLines.Count > 0)
            {
                options.OnEvent(new SseEvent(string.Join("\n", dataLines), eventName, eventId));
                dataLines = [];
                dataBytes = 0;
            }
            eventName = null;
            eventId = null;
        }

        void ProcessLine(string line)
        {
            if (line.Length == 0) { Dispatch(); return; }
            if (line.StartsWith(':')) return; // 注释行
            var colon = line.IndexOf(':');
            var field = colon < 0 ? line : line[..colon];
            var value = colon < 0 ? "" : line[(colon + 1)..];
            if (value.StartsWith(' ')) value = value[1..];

            if (field == "data")
            {
                dataBytes += Encoding.UTF8.GetByteCount(value) + (dataLines.Count > 0 ? 1 : 0);
                if (dataBytes > maxEventBytes)
                    throw new InvalidOperationException($"MCP SSE event exceeds {maxEventBytes} bytes");
                dataLines.Add(value);
            }
            else if (field == "event") eventName = value;
            else if (field == "id" && !value.Contains('\0')) { eventId = value; options.OnId?.Invoke(value); }
            else if (field == "retry" && long.TryParse(value, out var delay)) options.OnRetry?.Invoke(delay);
        }

        // 上游 1.5.1 #11764：SSE 行以 CRLF、LF 或孤立 CR 结尾；CRLF 可能被拆到两个 chunk，
        // 下一个 chunk 开头的 LF 要跳过（否则会被当成空行分发事件，导致 "stream ended without a response"）。
        var skipLeadingLf = false;
        var buffered = new StringBuilder();
        var buffer = new byte[8192];

        void ConsumeLines()
        {
            var text = buffered.ToString();
            var start = 0;
            for (var i = 0; i < text.Length; i++)
            {
                var ch = text[i];
                if (ch != '\r' && ch != '\n') continue;
                ProcessLine(text[start..i]);
                if (ch == '\r')
                {
                    if (i + 1 < text.Length)
                    {
                        if (text[i + 1] == '\n') i++;
                    }
                    else
                    {
                        // CR 在本 chunk 末尾，标记下个 chunk 开头的 LF 属于同一 CRLF。
                        skipLeadingLf = true;
                    }
                }
                start = i + 1;
            }
            buffered.Clear();
            buffered.Append(text[start..]);
        }

        try
        {
            while (true)
            {
                var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                var chunk = Encoding.UTF8.GetString(buffer, 0, read);
                if (skipLeadingLf && chunk.Length > 0)
                {
                    if (chunk[0] == '\n') chunk = chunk[1..];
                    skipLeadingLf = false;
                }
                buffered.Append(chunk);
                ConsumeLines();
                if (Encoding.UTF8.GetByteCount(buffered.ToString()) > maxEventBytes)
                    throw new InvalidOperationException($"MCP SSE event exceeds {maxEventBytes} bytes");
            }
            if (skipLeadingLf && buffered.Length > 0 && buffered[0] == '\n') buffered.Remove(0, 1);
            ConsumeLines();
            if (buffered.Length > 0) ProcessLine(buffered.ToString());
            Dispatch();
        }
        catch
        {
            // 上游 1.5.1 #11729：超限等错误时释放 response body（cancel reader），否则带心跳的
            // 长连接会一直被这个失败请求占住。取消失败不影响原错误抛出。
            try { stream.Dispose(); } catch { /* 原错误优先 */ }
            throw;
        }
    }
}

/// <summary>MCP HTTP 错误（携带状态码与响应体摘要）。对应 TS <c>McpHttpError</c>。</summary>
public class McpHttpError(long status, string message, string body = "") : Exception(message)
{
    public long Status { get; } = status;

    public string Body { get; } = body;
}

/// <summary>服务器要求认证（401，或 403 insufficient_scope 阶梯授权）。对应 TS <c>McpAuthRequiredError</c>。</summary>
public sealed class McpAuthRequiredError(string? wwwAuthenticate = null, string body = "")
    : McpHttpError(401, "MCP server requires authentication", body)
{
    public string? WwwAuthenticate { get; } = wwwAuthenticate;
}

/// <summary>会话过期（404 且已持会话 id）。对应 TS <c>McpSessionExpiredError</c>。</summary>
public sealed class McpSessionExpiredError(string body = "")
    : McpHttpError(404, "MCP session expired", body);

/// <summary>HTTP 传输选项。对应 TS <c>StreamableHttpTransportOptions</c>。</summary>
public sealed record StreamableHttpTransportOptions
{
    public required string Url { get; init; }
    public IReadOnlyDictionary<string, string>? Headers { get; init; }
    /// <summary>握手完成后是否打开服务器到客户端的 GET 流（默认 true）。</summary>
    public bool OpenGetStream { get; init; } = true;
    public int? MaxMessageBytes { get; init; }

    /// <summary>bearer 令牌提供者；401（或 403 insufficient_scope）交给它刷新一次后重试。对应 TS <c>authProvider</c>。</summary>
    public AuthProvider? AuthProvider { get; init; }
}

/// <summary>
/// Streamable HTTP 传输。对应 TS <c>StreamableHttpTransport</c>：
/// POST 发送消息（响应可能是 application/json 或 text/event-stream）、
/// 初始化后打开 GET 监听流、捕获 Mcp-Session-Id、回设 MCP-Protocol-Version、
/// 401/404 → 专用错误、DELETE 关闭会话。
/// </summary>
public sealed partial class StreamableHttpTransport : TransportEvents
{
    private const int MaxErrorBodyBytes = 8 * 1024;

    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly CancellationTokenSource _closedCts = new();
    private readonly StreamableHttpTransportOptions _options;
    private bool _started;
    private bool _closed;
    private string? _sessionId;
    private string? _protocolVersion;
    /// <summary>
    /// MCP 2026-07-28：没有会话，每个请求带 <c>Mcp-Method</c>/<c>Mcp-Name</c> 头，
    /// 关闭请求的响应流即取消请求。
    /// </summary>
    private bool _stateless;
    /// <summary>最近一次请求携带的 access token，供 <see cref="CloseAsync"/> 复用而不去问认证提供者。</summary>
    private string? _lastToken;

    /// <param name="options">端点 URL 与可选头。</param>
    /// <param name="httpClient">外部 HttpClient（缺省内部创建）。</param>
    public StreamableHttpTransport(StreamableHttpTransportOptions options, HttpClient? httpClient = null)
    {
        _options = options;
        if (httpClient is null) { _http = new HttpClient(); _ownsHttpClient = true; }
        else _http = httpClient;
    }

    /// <summary>当前会话 id（服务器在 initialize 响应头里下发）。</summary>
    public string? SessionId => _sessionId;

    /// <inheritdoc />
    public override Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_started) throw new InvalidOperationException("MCP Streamable HTTP transport already started");
        if (_closed) throw new McpConnectionClosedError();
        _started = true;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public bool SendsHeaders => true;

    /// <inheritdoc />
    public void SetProtocolVersion(string version)
    {
        _protocolVersion = version;
        _stateless = version == McpStatelessProtocol.Version;
        // 以无状态修订应答 initialize 的服务器可能已开始会话：不再使用它。
        if (_stateless) _sessionId = null;
    }

    /// <inheritdoc />
    public override Task SendAsync(JsonRpcMessage message, CancellationToken cancellationToken = default)
        => SendAsync(message, new McpTransportSendOptions { CancellationToken = cancellationToken });

    /// <inheritdoc />
    public async Task SendAsync(JsonRpcMessage message, McpTransportSendOptions options)
    {
        var cancellationToken = options.CancellationToken;
        if (!_started || _closed) throw new McpConnectionClosedError();
        var statelessRequest = _stateless && message is JsonRpcMessage.Request;
        // 中止请求的响应流已经取消了它。
        if (_stateless && message is JsonRpcMessage.Notification { Method: "notifications/cancelled" }) return;
        var requestHeaders = new Dictionary<string, string>(StringComparer.Ordinal);
        if (statelessRequest)
        {
            if (options.Headers is not null)
                foreach (var (name, value) in options.Headers) requestHeaders[name] = value;
            foreach (var (name, value) in McpHttpHeaders.StandardRequestHeaders(
                         ((JsonRpcMessage.Request)message).Method, ((JsonRpcMessage.Request)message).Params))
            {
                requestHeaders[name] = value;
            }
        }

        using var response = await SendAuthorizedAsync(
            HttpMethod.Post,
            request =>
            {
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            },
            JsonRpc.Serialize(message).ToJsonString(),
            includeSession: true,
            cancellationToken,
            requestHeaders).ConfigureAwait(false);
        if (statelessRequest && (int)response.StatusCode is >= 400 and < 500 and not 401)
        {
            var body = string.Empty;
            try { body = (await ReadBodyTextAsync(response, MaxErrorBodyBytes, cancellationToken).ConfigureAwait(false)).Text; }
            catch { /* 体不可读时按普通 HTTP 失败处理 */ }
            if (JsonRpcErrorIn(body) is not { } error)
            {
                throw new McpHttpError((long)response.StatusCode, DescribeHttpFailure((int)response.StatusCode, body), body);
            }
            EmitMessage(new JsonRpcMessage.ErrorResponse(((JsonRpcMessage.Request)message).Id, error));
            return;
        }
        await CheckResponseAsync(response, cancellationToken).ConfigureAwait(false);
        CaptureSession(response);

        if (message is not JsonRpcMessage.Request)
        {
            // 通知/响应以 202 确认，无应答体；notifications/initialized 之后才允许开 GET 流。
            if (message is JsonRpcMessage.Notification { Method: "notifications/initialized" })
                StartGetStream();
            return;
        }

        var contentType = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
        if (contentType == "application/json")
        {
            // 上游 1.5.1 #11335：JSON 应答同样受 maxMessageBytes 约束，超限时取消剩余响应体并拒绝，
            // 不能把整个应答读进内存（SSE 分支早已有此上限）。
            var maxBytes = _options.MaxMessageBytes ?? SseStream.DefaultMaxMessageBytes;
            var (body, truncated) = await ReadBodyTextAsync(response, maxBytes, cancellationToken).ConfigureAwait(false);
            if (truncated)
                throw new InvalidOperationException($"MCP JSON response exceeds {maxBytes} bytes");
            var node = JsonNode.Parse(body);
            foreach (var item in node is JsonArray array ? array : [node])
                EmitMessage(JsonRpc.Parse(item));
            return;
        }
        if (contentType == "text/event-stream")
        {
            // 请求的应答走 SSE：解析流并把其中的消息分发出去。
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await SseStream.ConsumeAsync(stream, new ConsumeSseOptions
            {
                MaxEventBytes = _options.MaxMessageBytes,
                OnEvent = @event =>
                {
                    if (@event.Data.Length == 0) return;
                    EmitMessage(JsonRpc.ParseText(@event.Data));
                },
            }, cancellationToken).ConfigureAwait(false);
            return;
        }
        throw new McpHttpError((long)response.StatusCode, $"Unsupported MCP response content type: {contentType ?? "missing"}");
    }

    /// <inheritdoc />
    public override async Task CloseAsync(CancellationToken cancellationToken = default)
    {
        if (_closed) return;
        _closed = true;
        _closedCts.Cancel();
        // DELETE 会话（服务器端过期清理）；失败不影响本地关闭。
        if (_started && _sessionId is not null)
        {
            // 尽力而为：会话本来也会在服务器侧过期。认证提供者可能顺带做网络刷新，所以这里不问它，
            // 关闭流程永远不会等一次刷新（上游 f10993bc7）。
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Delete, _options.Url);
                ApplyHeaders(request, includeSession: true, token: _lastToken);
                using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                using var response = await _http.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
            }
            catch
            {
                // 会话会在服务器侧自然过期。
            }
        }
        EmitClose();
        if (_ownsHttpClient) _http.Dispose();
    }

    // ---------- 内部 ----------

    /// <summary>初始化完成后打开服务器到客户端的 GET 监听流（后台常驻）。</summary>
    private void StartGetStream()
    {
        if (_options.OpenGetStream is false || _closed) return;
        _ = Task.Run(async () =>
        {
            while (!_closed)
            {
                try
                {
                    using var response = await SendAuthorizedAsync(
                        HttpMethod.Get,
                        request => request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream")),
                        body: null,
                        includeSession: true,
                        _closedCts.Token).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        // 405 表示服务器不支持 GET 流：合法，静默放弃。
                        if (response.StatusCode == System.Net.HttpStatusCode.MethodNotAllowed) return;
                        throw new McpHttpError((long)response.StatusCode,
                            $"MCP GET stream failed with status {(int)response.StatusCode}");
                    }
                    var stream = await response.Content.ReadAsStreamAsync(_closedCts.Token).ConfigureAwait(false);
                    await SseStream.ConsumeAsync(stream, new ConsumeSseOptions
                    {
                        MaxEventBytes = _options.MaxMessageBytes,
                        OnEvent = @event =>
                        {
                            if (@event.Data.Length == 0) return;
                            EmitMessage(JsonRpc.ParseText(@event.Data));
                        },
                    }, _closedCts.Token).ConfigureAwait(false);
                    return; // 正常 EOF：不重连（服务端主动关闭监听流是合法行为）。
                }
                catch (OperationCanceledException) { return; }
                catch (Exception error)
                {
                    EmitError(error);
                    return;
                }
            }
        });
    }

    private void ApplyHeaders(
        HttpRequestMessage request, bool includeSession, string? token = null,
        IReadOnlyDictionary<string, string>? extraHeaders = null)
    {
        if (_options.Headers is not null)
            foreach (var (name, value) in _options.Headers)
                request.Headers.TryAddWithoutValidation(name, value);
        if (includeSession && _sessionId is not null)
            request.Headers.TryAddWithoutValidation("Mcp-Session-Id", _sessionId);
        if (_protocolVersion is not null)
            request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", _protocolVersion);
        if (!string.IsNullOrEmpty(token))
            request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
        // MCP 2026-07-28 的消息头最后应用，覆盖同名自定义头（不能出现两个值）。
        if (extraHeaders is not null)
        {
            foreach (var (name, value) in extraHeaders)
            {
                request.Headers.Remove(name);
                request.Headers.TryAddWithoutValidation(name, value);
            }
        }
    }

    /// <summary>
    /// 带认证头发送。401（或带 <c>insufficient_scope</c> 挑战的 403）交给认证提供者处理一次，
    /// 之后用其留下的凭据重试一次。对应 TS <c>authorizedFetch</c>。
    /// <para><paramref name="cancellationToken"/> 只阻止**派发**：取令牌与授权恢复都可能耗时，
    /// 其间调用方已经放弃的请求不应再打到服务器上（上游 da0eadf04）；它不会中断其他请求正在等待的
    /// 共享授权恢复。</para>
    /// 返回的响应由调用方释放；每次尝试都新建 <see cref="HttpRequestMessage"/>（不可重发）。
    /// </summary>
    private async Task<HttpResponseMessage> SendAuthorizedAsync(
        HttpMethod method,
        Action<HttpRequestMessage> configure,
        string? body,
        bool includeSession,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? extraHeaders = null)
    {
        var onUnauthorized = _options.AuthProvider?.OnUnauthorized;
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, _options.Url);
            configure(request);
            if (body is not null)
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            ApplyHeaders(request, includeSession, extraHeaders: extraHeaders);
            var token = await ApplyAuthHeaderAsync(request, cancellationToken).ConfigureAwait(false);
            // 取令牌/恢复授权期间调用方可能已取消：此时代替 HttpClient 的 TaskCanceledException
            // 抛出 MCP 自己的中止错误，语义与上游一致。
            if (cancellationToken.IsCancellationRequested) throw new McpAbortError();

            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (attempt > 0 || onUnauthorized is null || !NeedsAuthorization(response)) return response;
            try
            {
                await onUnauthorized(new UnauthorizedContext
                {
                    Response = response,
                    ServerUrl = new Uri(_options.Url),
                    Fetch = FetchAsync,
                    Token = token,
                }, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                response.Dispose();
            }
        }
    }

    /// <summary>设置 <c>Authorization: Bearer</c>，返回本次请求携带的令牌（供 401 时判断是否已被替换）。</summary>
    private async Task<string?> ApplyAuthHeaderAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (_options.AuthProvider is null) return null;
        var token = await _options.AuthProvider.Token(cancellationToken).ConfigureAwait(false);
        // 记下最近一次请求的令牌：关闭会话时直接复用它，不再触发一次可能的网络刷新。
        _lastToken = token;
        if (!string.IsNullOrEmpty(token))
            request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
        return token;
    }

    /// <summary>暴露给认证提供者的获取委托（用于刷新令牌等自建请求）。</summary>
    private Task<HttpResponseMessage> FetchAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

    /// <summary>401，或带 <c>insufficient_scope</c> bearer 挑战的 403（阶梯授权）。对应 TS <c>needsAuthorization</c>。</summary>
    private static bool NeedsAuthorization(HttpResponseMessage response)
    {
        if ((int)response.StatusCode == 401) return true;
        if ((int)response.StatusCode != 403) return false;
        var wwwAuthenticate = response.Headers.TryGetValues("WWW-Authenticate", out var values)
            ? values.FirstOrDefault()
            : null;
        return NeedsAuthorizationRegex().IsMatch(wwwAuthenticate ?? string.Empty);
    }

    [GeneratedRegex("(?:^|[\\s,])error=\"?insufficient_scope\"?", RegexOptions.IgnoreCase)]
    private static partial Regex NeedsAuthorizationRegex();

    private void CaptureSession(HttpResponseMessage response)
    {
        if (_stateless) return;
        if (response.Headers.TryGetValues("Mcp-Session-Id", out var values))
        {
            var sessionId = values.FirstOrDefault();
            if (sessionId is not null) _sessionId = sessionId;
        }
    }

    /// <summary>HTTP 错误体里的 JSON-RPC 错误（无状态修订以 4xx 状态返回）。</summary>
    private static JsonRpcErrorObject? JsonRpcErrorIn(string body)
    {
        try
        {
            if (JsonNode.Parse(body) is not JsonObject parsed
                || parsed["jsonrpc"]?.GetValue<string>() != "2.0"
                || parsed["error"] is not JsonObject error
                || error["code"] is not JsonValue codeValue
                || !codeValue.TryGetValue<long>(out var code)
                || error["message"] is not JsonValue messageValue
                || !messageValue.TryGetValue<string>(out var message))
            {
                return null;
            }
            return new JsonRpcErrorObject(code, message, error["data"]?.DeepClone());
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>与 TS <c>describeHttpFailure</c> 一致的失败文案。</summary>
    private static string DescribeHttpFailure(int status, string body)
    {
        var snippet = body.Trim();
        if (snippet.Length > 200) snippet = snippet[..200];
        return $"MCP HTTP request failed with status {status}{(snippet.Length > 0 ? $": {snippet}" : "")}";
    }

    private async Task CheckResponseAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;
        // 上游 1.5.1 #11335：只读错误体前 8 KiB、其余取消，避免超大错误体被整体缓冲。
        var body = string.Empty;
        try { body = (await ReadBodyTextAsync(response, MaxErrorBodyBytes, cancellationToken).ConfigureAwait(false)).Text; }
        catch { /* 体不可读时保留空摘要 */ }
        if ((int)response.StatusCode == 401)
        {
            response.Headers.TryGetValues("WWW-Authenticate", out var www);
            throw new McpAuthRequiredError(www?.FirstOrDefault(), body);
        }
        if ((int)response.StatusCode == 404 && _sessionId is not null)
            throw new McpSessionExpiredError(body);
        throw new McpHttpError((long)response.StatusCode,
            $"MCP HTTP request failed with status {(int)response.StatusCode}", body);
    }

    /// <summary>
    /// 分块读取响应体，最多保留 <paramref name="maxBytes"/> 字节；一旦超限即停止读取并释放流（取消
    /// 剩余响应体、关闭连接），返回 <c>truncated: true</c>。对齐上游 <c>readBodyText</c>（#11335）。
    /// </summary>
    private static async Task<(string Text, bool Truncated)> ReadBodyTextAsync(
        HttpResponseMessage response, int maxBytes, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var kept = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            var remaining = maxBytes - (int)kept.Length;
            if (read > remaining)
            {
                kept.Write(buffer, 0, remaining);
                // 释放流会取消剩余响应体；只保留已读到的前缀进入应答/错误文本。
                return (Encoding.UTF8.GetString(kept.ToArray()), true);
            }
            kept.Write(buffer, 0, read);
        }
        return (Encoding.UTF8.GetString(kept.ToArray()), false);
    }
}
