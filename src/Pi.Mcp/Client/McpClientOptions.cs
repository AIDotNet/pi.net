using System.Text.Json.Nodes;
using System.Text.Json;
using Pi.Mcp.Protocol;

namespace Pi.Mcp;

/// <summary>单次请求选项。对应 TS <c>McpRequestOptions</c>。</summary>
public sealed record McpRequestOptions
{
    /// <summary>共享的默认选项实例。</summary>
    public static readonly McpRequestOptions None = new();

    /// <summary>请求超时（毫秒；缺省 30s）。</summary>
    public long? TimeoutMs { get; init; }

    /// <summary>
    /// 进度回调。非 null 时请求携带 <c>_meta.progressToken</c>，服务器的
    /// <c>notifications/progress</c> 会重置超时并回调；对应 TS <c>onProgress</c>。
    /// </summary>
    public Func<McpProgressNotification, Task>? OnProgress { get; init; }

    /// <summary>
    /// 回答扩展结果类型（如 <c>upload_required</c>）并返回再次发送请求时的 <c>requestState</c>。
    /// 对应 TS <c>onExtensionResult</c>。
    /// </summary>
    public Func<JsonObject, CancellationToken, Task<string>>? OnExtensionResult { get; init; }
}

/// <summary>客户端构造选项。对应 TS <c>McpClientOptions</c>（名称与版本必填）。</summary>
public sealed class McpClientOptions
{
    /// <summary>客户端实现名称（必填）。</summary>
    public required string Name { get; init; }

    /// <summary>客户端实现版本（必填）。</summary>
    public required string Version { get; init; }

    /// <summary>实现标题（可选展示名）。</summary>
    public string? Title { get; init; }

    /// <summary>客户端能力声明。</summary>
    public ClientCapabilities? Capabilities { get; init; }

    /// <summary>请求的协议版本（缺省为最新版本）。</summary>
    public string? ProtocolVersion { get; init; }

    /// <summary>
    /// 如何选择协议。默认 <see cref="McpProtocolMode.Auto"/>：先 <c>initialize</c>，只有服务器拒绝它时才用
    /// 无状态修订的 <c>server/discover</c>；<see cref="McpProtocolMode.Stateless"/> 只讲无状态修订。
    /// </summary>
    public McpProtocolMode Protocol { get; init; } = McpProtocolMode.Auto;

    /// <summary>
    /// 无状态修订下，服务器只对指定级别的请求回 <c>notifications/message</c>，因此每个请求都带上该级别。
    /// 为 null 时不带，服务器也不发日志。
    /// </summary>
    public string? LogLevel { get; init; }

    /// <summary>打开连接的请求（<c>initialize</c> 或 <c>server/discover</c>）的超时；缺省同 <see cref="RequestTimeoutMs"/>。</summary>
    public long? ConnectTimeoutMs { get; init; }

    /// <summary>请求超时（毫秒；缺省 30s）。</summary>
    public long? RequestTimeoutMs { get; init; }

    /// <summary>声明的根目录（roots/list 服务器请求的应答来源）。</summary>
    public IReadOnlyList<McpRoot>? Roots { get; init; }
}
