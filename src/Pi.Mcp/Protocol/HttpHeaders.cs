using System.Text;
using System.Text.Json.Nodes;

namespace Pi.Mcp.Protocol;

/// <summary>
/// MCP 2026-07-28 从请求体镜像到 HTTP 头的规则：<c>Mcp-Method</c>、<c>Mcp-Name</c>，以及工具
/// 输入 schema 用 <c>x-mcp-header</c> 标注的工具参数（<c>Mcp-Param-*</c>）。对应 TS
/// <c>protocol/http-headers.ts</c>。
/// </summary>
public static class McpHttpHeaders
{
    /// <summary>一个被镜像到头的工具参数：到它的 <c>properties</c> 路径与头名部分。</summary>
    public sealed record ToolHeaderBinding(IReadOnlyList<string> Path, string Header);

    /// <summary>绑定结果，或标注不合法及其原因。</summary>
    public abstract record ToolHeaderBindings
    {
        public sealed record Valid(IReadOnlyList<ToolHeaderBinding> Bindings) : ToolHeaderBindings;

        public sealed record Invalid(string Reason) : ToolHeaderBindings;
    }

    private const string HeaderAnnotation = "x-mcp-header";
    private const int MaxSchemaDepth = 64;

    private static readonly System.Text.RegularExpressions.Regex Base64Sentinel =
        new(@"^=\?base64\?.*\?=$", System.Text.RegularExpressions.RegexOptions.Singleline);

    private static readonly System.Text.RegularExpressions.Regex HeaderToken =
        new(@"^[!#$%&'*+\-.^_`|~0-9A-Za-z]+$");

    private static readonly HashSet<string> PrimitiveTypes = ["string", "integer", "boolean"];

    // 这些关键字的值是实例数据而不是 schema，其中的 x-mcp-header 不是标注。
    private static readonly HashSet<string> DataKeywords = ["const", "default", "enum", "examples"];

    /// <summary>
    /// 头值：纯 ASCII、无首尾空白且不像 base64 标记时原样，否则用 UTF-8 的 base64 包成
    /// <c>=?base64?…?=</c>。看起来就像该形式的值也会编码，避免被误认。
    /// </summary>
    public static string EncodeHeaderValue(string value)
    {
        var plain = value == value.Trim() && !Base64Sentinel.IsMatch(value);
        foreach (var character in value)
        {
            if (character < 0x20 || character > 0x7e)
            {
                plain = false;
                break;
            }
        }
        return plain ? value : $"=?base64?{Convert.ToBase64String(Encoding.UTF8.GetBytes(value))}?=";
    }

    /// <summary><c>Mcp-Method</c>；工具、提示或资源方法另加 <c>Mcp-Name</c>。</summary>
    public static Dictionary<string, string> StandardRequestHeaders(string method, JsonNode? parameters)
    {
        var headers = new Dictionary<string, string>(StringComparer.Ordinal) { ["Mcp-Method"] = method };
        string? name = method switch
        {
            "resources/read" => parameters is JsonObject p ? Str(p, "uri") : null,
            "tools/call" or "prompts/get" => parameters is JsonObject p ? Str(p, "name") : null,
            _ => null,
        };
        if (name is not null) headers["Mcp-Name"] = EncodeHeaderValue(name);
        return headers;
    }

    /// <summary>
    /// 工具镜像到头的参数（输入 schema 原样）。标注只在从根经 <c>properties</c> 到达的
    /// <c>string</c> / <c>integer</c> / <c>boolean</c> 属性上合法，名字必须是非空 token 且忽略大小写唯一。
    /// HTTP 客户端会排除标注不合法的工具。
    /// </summary>
    public static ToolHeaderBindings ReadToolHeaderBindings(JsonObject inputSchema)
    {
        var bindings = new List<ToolHeaderBinding>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? problem = null;

        void Visit(JsonNode? schema, IReadOnlyList<string>? path, int depth)
        {
            if (problem is not null || depth > MaxSchemaDepth) return;
            if (schema is JsonArray array)
            {
                foreach (var item in array) Visit(item, null, depth + 1);
                return;
            }
            if (schema is not JsonObject obj) return;
            if (obj.ContainsKey(HeaderAnnotation))
            {
                if (path is null)
                {
                    problem = $"{HeaderAnnotation} outside of nested properties";
                    return;
                }
                var (annotation, reason) = ReadAnnotation(obj, seen);
                if (reason is not null)
                {
                    problem = reason;
                    return;
                }
                seen.Add(annotation!);
                bindings.Add(new ToolHeaderBinding(path, annotation!));
            }
            foreach (var (key, child) in obj)
            {
                if (key == "properties" && path is not null && child is JsonObject properties)
                {
                    foreach (var (name, property) in properties)
                    {
                        Visit(property, [.. path, name], depth + 1);
                    }
                }
                else if (key != HeaderAnnotation && !DataKeywords.Contains(key))
                {
                    Visit(child, null, depth + 1);
                }
            }
        }

        if (inputSchema["properties"] is JsonObject rootProperties)
        {
            foreach (var (name, property) in rootProperties) Visit(property, [name], 1);
        }
        foreach (var (key, value) in inputSchema)
        {
            if (key == HeaderAnnotation) problem ??= $"{HeaderAnnotation} on the schema root";
            else if (key != "properties" && !DataKeywords.Contains(key)) Visit(value, null, 1);
        }
        return problem is null
            ? new ToolHeaderBindings.Valid(bindings)
            : new ToolHeaderBindings.Invalid(problem);
    }

    /// <summary>属性的标注头名；不合法时给出原因。</summary>
    private static (string? Header, string? Reason) ReadAnnotation(JsonObject schema, HashSet<string> seen)
    {
        var header = Str(schema, HeaderAnnotation);
        string Invalid(string reason) => $"{HeaderAnnotation} {reason}";
        if (string.IsNullOrEmpty(header)) return (null, Invalid("must be a non-empty string"));
        if (!HeaderToken.IsMatch(header)) return (null, Invalid($"\"{header}\" is not a valid header name"));
        if (seen.Contains(header)) return (null, Invalid($"\"{header}\" is not unique"));
        // 服务器提供的 schema 不可信：type 数组里的非字符串条目按不合法标注处理，不能抛异常。
        var types = schema["type"] is JsonArray typeArray
            ? typeArray.Select(node => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null)
                .Where(type => type != "null")
                .ToList()
            : [Str(schema, "type")];
        if (types.Count != 1 || types[0] is not { } only || !PrimitiveTypes.Contains(only))
        {
            return (null, Invalid($"\"{header}\" must be on a string, integer, or boolean property"));
        }
        return (header, null);
    }

    /// <summary>工具调用的 <c>Mcp-Param-*</c>：缺失、为 null 或非原始值的参数不给头。</summary>
    public static Dictionary<string, string> ToolParamHeaders(
        IReadOnlyList<ToolHeaderBinding> bindings, JsonObject? arguments)
    {
        var headers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, header) in bindings)
        {
            JsonNode? value = arguments;
            foreach (var key in path) value = value is JsonObject obj ? obj[key] : null;
            var encoded = ParamHeaderValue(value);
            if (encoded is not null) headers[$"Mcp-Param-{header}"] = encoded;
        }
        return headers;
    }

    private static string? ParamHeaderValue(JsonNode? value)
    {
        if (value is not JsonValue node) return null;
        if (node.TryGetValue<string>(out var text)) return EncodeHeaderValue(text);
        if (node.TryGetValue<bool>(out var flag)) return flag ? "true" : "false";
        if (node.TryGetValue<long>(out var integer)) return integer.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (node.TryGetValue<int>(out var small)) return small.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (node.TryGetValue<double>(out var number) && number == Math.Floor(number))
        {
            return ((long)number).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return null;
    }

    private static string? Str(JsonObject value, string key)
        => value[key] is JsonValue node && node.TryGetValue<string>(out var text) ? text : null;
}
