using System.Text.Json.Nodes;

namespace Pi.Mcp.Protocol;

/// <summary>
/// 无状态 MCP 修订（2026-07-28）的 wire 规则：请求元数据、结果类型与
/// <c>server/discover</c> 结果。对应 TS <c>protocol/stateless.ts</c>。
/// </summary>
/// <summary>如何选择 MCP 协议。对应 TS <c>McpProtocolMode</c>。</summary>
public enum McpProtocolMode
{
    /// <summary>先 <c>initialize</c>；只有服务器拒绝它时才用无状态修订。</summary>
    Auto,

    /// <summary>只讲无状态修订，对两种修订都支持的服务器也如此。</summary>
    Stateless,
}

public static class McpStatelessProtocol
{
    /// <summary>无状态修订：没有 <c>initialize</c> 握手与会话，每个请求在 <c>_meta</c> 里带版本与客户端信息。</summary>
    public const string Version = "2026-07-28";

    /// <summary>请求的 <c>Mcp-*</c> 头与请求体不一致时的错误码。</summary>
    public const long HeaderMismatchErrorCode = -32020;

    /// <summary>无状态修订保留的错误码：头不匹配、缺少必需的客户端能力、协议版本不支持。</summary>
    public static readonly IReadOnlyList<long> ErrorCodes = [HeaderMismatchErrorCode, -32021, -32022];

    public const string ProtocolVersionMetaKey = "io.modelcontextprotocol/protocolVersion";
    public const string ClientInfoMetaKey = "io.modelcontextprotocol/clientInfo";
    public const string ClientCapabilitiesMetaKey = "io.modelcontextprotocol/clientCapabilities";
    public const string LogLevelMetaKey = "io.modelcontextprotocol/logLevel";
    public const string ServerInfoMetaKey = "io.modelcontextprotocol/serverInfo";
    public const string SubscriptionIdMetaKey = "io.modelcontextprotocol/subscriptionId";

    /// <summary>每个无状态请求在 <c>_meta</c> 里声明的客户端信息。</summary>
    public sealed record RequestMeta(
        McpImplementation ClientInfo, JsonObject ClientCapabilities, string? LogLevel);

    /// <summary>在 <paramref name="parameters"/> 的 <c>_meta</c> 里加入无状态元数据，保留已有键。</summary>
    public static JsonObject WithMeta(JsonObject? parameters, RequestMeta meta)
    {
        var result = parameters?.DeepClone() as JsonObject ?? new JsonObject();
        var existing = result["_meta"] as JsonObject ?? new JsonObject();
        result["_meta"] = existing;
        existing[ProtocolVersionMetaKey] = Version;
        var clientInfo = new JsonObject
        {
            ["name"] = meta.ClientInfo.Name,
            ["version"] = meta.ClientInfo.Version,
        };
        if (meta.ClientInfo.Title is { } title) clientInfo["title"] = title;
        existing[ClientInfoMetaKey] = clientInfo;
        existing[ClientCapabilitiesMetaKey] = meta.ClientCapabilities.DeepClone();
        if (meta.LogLevel is { } level) existing[LogLevelMetaKey] = level;
        return result;
    }

    /// <summary><c>server/discover</c> 的结果。对应 TS <c>DiscoverResult</c>。</summary>
    public sealed record DiscoverResult(
        IReadOnlyList<string> SupportedVersions, ServerCapabilities Capabilities,
        string? Instructions, JsonObject? Meta);

    /// <summary>无状态结果：完成、需要输入，或扩展自定义的结果类型。</summary>
    public abstract record Result
    {
        /// <summary>读取完成的原始结果。</summary>
        public sealed record Complete(JsonNode? Value) : Result;

        /// <summary>需要服务器输入后才能完成。</summary>
        public sealed record InputRequired(
            IReadOnlyDictionary<string, InputRequest> InputRequests, string? RequestState) : Result;

        /// <summary>扩展定义的结果类型（如 <c>upload_required</c>），整个结果原样保留。</summary>
        public sealed record Extension(string ResultType, JsonObject Value) : Result;
    }

    /// <summary>服务器在完成某个请求前需要客户端回答的请求。对应 TS <c>InputRequest</c>。</summary>
    public sealed record InputRequest(string Method, JsonObject? Params);

    /// <summary>读取无状态结果的 <c>resultType</c>；没有该字段即完成。</summary>
    public static Result ReadResult(string method, JsonNode? value)
    {
        if (value is not JsonObject result) throw Invalid($"Invalid MCP {method} result");
        var resultType = Str(result, "resultType");
        if (resultType is null && result.ContainsKey("resultType"))
        {
            throw Invalid($"Unsupported MCP {method} result type: {result["resultType"]?.ToJsonString()}");
        }
        if (resultType is null || resultType == "complete") return new Result.Complete(result);
        if (resultType != "input_required") return new Result.Extension(resultType, result);
        var inputRequests = result["inputRequests"];
        if (inputRequests is not null && !IsInputRequests(inputRequests))
        {
            throw Invalid($"Invalid input requests in MCP {method} result");
        }
        var requestState = Str(result, "requestState");
        if (result.ContainsKey("requestState") && requestState is null)
        {
            throw Invalid($"Invalid request state in MCP {method} result");
        }
        if (inputRequests is null && !result.ContainsKey("requestState"))
        {
            throw Invalid($"MCP {method} result requires input but names neither input requests nor request state");
        }
        return new Result.InputRequired(inputRequests is null ? new Dictionary<string, InputRequest>() : ReadInputRequests(inputRequests), requestState);
    }

    /// <summary>校验 <c>server/discover</c> 结果，并从 <c>_meta</c> 读服务器名与版本。</summary>
    public static (DiscoverResult Result, McpImplementation? ServerInfo) ValidateDiscoverResult(JsonNode? value)
    {
        if (value is not JsonObject result
            || result["supportedVersions"] is not JsonArray versions
            || versions.Any(version => version is not JsonValue { } node || !node.TryGetValue<string>(out _))
            || result["capabilities"] is not JsonObject capabilities
            || (result.ContainsKey("instructions") && Str(result, "instructions") is null))
        {
            throw Invalid("Invalid MCP server/discover result");
        }
        var discover = new DiscoverResult(
            [.. versions.Select(version => version!.GetValue<string>())],
            new ServerCapabilities(capabilities.DeepClone() as JsonObject ?? new JsonObject()),
            Str(result, "instructions"),
            result["_meta"] as JsonObject);
        if (result["_meta"] is not JsonObject meta
            || meta[ServerInfoMetaKey] is not JsonObject info
            || Str(info, "name") is not { } name
            || Str(info, "version") is not { } versionText)
        {
            return (discover, null);
        }
        return (discover, new McpImplementation(name, versionText, Str(info, "title")));
    }

    /// <summary>通知所属的订阅（<c>_meta</c>），按 <c>subscriptions/listen</c> 请求 id。</summary>
    public static JsonNode? SubscriptionIdOf(JsonNode? parameters)
        => parameters is JsonObject payload && payload["_meta"] is JsonObject meta
            ? meta[SubscriptionIdMetaKey]
            : null;

    /// <summary>订阅类型过滤器。对应 TS <c>SubscriptionFilter</c>。</summary>
    public sealed record SubscriptionFilter
    {
        public bool? ToolsListChanged { get; init; }
        public bool? PromptsListChanged { get; init; }
        public bool? ResourcesListChanged { get; init; }
        public IReadOnlyList<string>? ResourceSubscriptions { get; init; }

        public JsonObject ToJson()
        {
            var value = new JsonObject();
            if (ToolsListChanged is { } tools) value["toolsListChanged"] = tools;
            if (PromptsListChanged is { } prompts) value["promptsListChanged"] = prompts;
            if (ResourcesListChanged is { } resources) value["resourcesListChanged"] = resources;
            if (ResourceSubscriptions is { } uris) value["resourceSubscriptions"] = new JsonArray([.. uris.Select(uri => (JsonNode)uri)]);
            return value;
        }
    }

    /// <summary>读取 <c>notifications/subscriptions/acknowledged</c> 同意的通知类型；其余忽略。</summary>
    public static SubscriptionFilter ReadSubscriptionFilter(JsonNode? parameters)
    {
        var value = parameters is JsonObject payload ? payload["notifications"] : null;
        if (value is not JsonObject notifications) return new SubscriptionFilter();
        var uris = notifications["resourceSubscriptions"] is JsonArray array
            && array.All(uri => uri is JsonValue { } node && node.TryGetValue<string>(out _))
                ? array.Select(uri => uri!.GetValue<string>()).ToList()
                : null;
        return new SubscriptionFilter
        {
            ToolsListChanged = Bool(notifications, "toolsListChanged"),
            PromptsListChanged = Bool(notifications, "promptsListChanged"),
            ResourcesListChanged = Bool(notifications, "resourcesListChanged"),
            ResourceSubscriptions = uris,
        };
    }

    private static bool IsInputRequests(JsonNode? value)
        => value is JsonObject requests
            && requests.All(pair => pair.Value is JsonObject request
                && Str(request, "method") is not null
                && (request["params"] is null || request["params"] is JsonObject));

    private static Dictionary<string, InputRequest> ReadInputRequests(JsonNode? value)
    {
        var requests = new Dictionary<string, InputRequest>(StringComparer.Ordinal);
        foreach (var (key, node) in (JsonObject)value!)
        {
            var request = (JsonObject)node!;
            requests[key] = new InputRequest(Str(request, "method")!, request["params"]?.DeepClone() as JsonObject);
        }
        return requests;
    }

    private static string? Str(JsonObject value, string key)
        => value[key] is JsonValue node && node.TryGetValue<string>(out var text) ? text : null;

    private static bool? Bool(JsonObject value, string key)
        => value[key] is JsonValue node && node.TryGetValue<bool>(out var flag) ? flag : null;

    private static McpError Invalid(string message)
        => new(JsonRpcErrorCodes.InvalidRequest, message);
}
