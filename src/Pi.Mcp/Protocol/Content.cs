// ============================================================================
// MCP content → model-facing content — port of packages/mcp/src/protocol/content.ts
// ============================================================================
//
// The MCP protocol layer of the .NET port (Pi.Mcp) carried the result types but not the content
// conversion the coding-agent MCP extension needs (`toLlmContent` in TS). This file lands it:
// text and images pass through, embedded text resources become text, embedded image resources
// become images, and other blocks (audio, resource links, binary resources) become a short text
// placeholder. A result without content blocks but with `structuredContent` becomes its JSON,
// since servers should, but do not always, mirror structured results as text.

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Pi.Mcp.Protocol;

/// <summary>Model-facing content of an MCP result. TS <c>LlmContent</c>.</summary>
public abstract record LlmContent;

/// <summary>Text for the model.</summary>
public sealed record LlmTextContent(string Text) : LlmContent;

/// <summary>Base64 image for the model.</summary>
public sealed record LlmImageContent(string Data, string MimeType) : LlmContent;

/// <summary>
/// Options of <see cref="McpContent.ToMcpModelContentAsync"/>. Port of TS <c>McpModelContentOptions</c>.
/// </summary>
public sealed record McpModelContentOptions
{
    /// <summary>
    /// Saves binary resources other than images where the model can read them. Without one they are
    /// left out (the usual "omitted" placeholder).
    /// </summary>
    public Func<ReadOnlyMemory<byte>, string, Task<string>>? SaveOutput { get; init; }

    /// <summary>The tool that reads the server's resources, which resource links then name.</summary>
    public string? ReadResourceTool { get; init; }
}

/// <summary>Content conversion of the MCP protocol. Port of TS <c>toLlmContent</c> / <c>blockToLlmContent</c>.</summary>
public static partial class McpContent
{
    // JSON.stringify always writes "\n"; .NET 9+ defaults the writer to Environment.NewLine.
    private static readonly JsonSerializerOptions Indented = AotJson.Configure(new() { WriteIndented = true, NewLine = "\n" });

    /// <summary>
    /// Convert a tool result to text and image content for a model. A result without content
    /// blocks but with <paramref name="structuredContent"/> becomes its JSON. The structured value
    /// may be any JSON value, not only an object (MCP 2026-07-28).
    /// </summary>
    public static IReadOnlyList<LlmContent> ToLlmContent(
        IReadOnlyList<McpContentBlock> blocks,
        JsonNode? structuredContent)
    {
        var content = blocks.Select(BlockToLlmContent).ToList();
        // JSON null 也是合法的结构化内容：序列化成 "null" 交给模型，而不是当成“没有内容”。
        if (content.Count == 0 && structuredContent is not null)
        {
            content.Add(new LlmTextContent(JsonSerializer.Serialize(structuredContent, Indented)));
        }

        return content;
    }

    /// <summary>
    /// Model-facing content of <paramref name="server"/>'s result as the coding agent shows it: embedded
    /// text blobs as text, binary resources saved through the caller's saver (left out without one), and
    /// resource links that name the caller's <c>readResourceTool</c>. Port of TS <c>toMcpModelContent</c>.
    /// </summary>
    public static async Task<IReadOnlyList<LlmContent>> ToMcpModelContentAsync(
        string server,
        IReadOnlyList<McpContentBlock> blocks,
        JsonNode? structuredContent,
        McpModelContentOptions? options = null)
    {
        options ??= new McpModelContentOptions();
        if (blocks.Count == 0)
        {
            return ToLlmContent(blocks, structuredContent);
        }

        var content = new List<LlmContent>(blocks.Count);
        foreach (var block in blocks)
        {
            content.AddRange(await BlockToModelContentAsync(server, block, options).ConfigureAwait(false));
        }

        return content;
    }

    /// <summary>Model-facing content of one block of <paramref name="server"/>'s result.</summary>
    private static async Task<IReadOnlyList<LlmContent>> BlockToModelContentAsync(
        string server, McpContentBlock block, McpModelContentOptions options)
    {
        var raw = block.Raw;
        var type = Optional(raw, "type");

        if (type == "resource_link")
        {
            var details = new List<string>();
            if (Optional(raw, "mimeType") is { Length: > 0 } mimeType)
            {
                details.Add(mimeType);
            }

            if (raw["size"] is JsonValue sizeValue
                && double.TryParse(sizeValue.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var size))
            {
                details.Add(FormatSize(size));
            }

            var read = options.ReadResourceTool is { Length: > 0 } tool
                ? $". Read it with {tool} (server \"{server}\")"
                : "";
            var description = Optional(raw, "description") is { Length: > 0 } described ? $": {described}" : "";
            var title = Optional(raw, "title") ?? Optional(raw, "name") ?? "";
            var suffix = details.Count > 0 ? $" ({string.Join(", ", details)})" : "";
            return [new LlmTextContent($"[Resource {Optional(raw, "uri")} \"{title}\"{suffix}{description}{read}]")];
        }

        if (type == "resource"
            && raw["resource"] is JsonObject resource
            && resource["blob"] is JsonValue blobValue
            && blobValue.TryGetValue<string>(out var blob)
            && Optional(resource, "mimeType")?.StartsWith("image/", StringComparison.Ordinal) != true)
        {
            var uri = Optional(resource, "uri") ?? "";
            var mimeType = Optional(resource, "mimeType");
            var data = Convert.FromBase64String(blob);
            if (IsTextMimeType(mimeType))
            {
                return [new LlmTextContent(Encoding.UTF8.GetString(data))];
            }

            if (options.SaveOutput is null)
            {
                return ToLlmContent([block], null);
            }

            var kind = $"{mimeType ?? "unknown type"}, {FormatSize(data.Length)}";
            try
            {
                var path = await options.SaveOutput(data, ExtensionOf(uri)).ConfigureAwait(false);
                return [new LlmTextContent($"[Binary resource {uri} ({kind}) saved to {path}]")];
            }
            catch (Exception error)
            {
                return [new LlmTextContent($"[Binary resource {uri} ({kind}) could not be saved: {error.Message}]")];
            }
        }

        return ToLlmContent([block], null);
    }

    [GeneratedRegex(@"\.[A-Za-z0-9]{1,8}\z", RegexOptions.CultureInvariant)]
    private static partial Regex FileExtension();

    /// <summary>A byte count as pi's coding agent shows sizes: <c>512B</c>, <c>2.0KB</c>, <c>1.5MB</c>.</summary>
    private static string FormatSize(double bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes.ToString("0", CultureInfo.InvariantCulture)}B";
        }

        if (bytes < 1024 * 1024)
        {
            return $"{(bytes / 1024).ToString("F1", CultureInfo.InvariantCulture)}KB";
        }

        return $"{(bytes / (1024 * 1024)).ToString("F1", CultureInfo.InvariantCulture)}MB";
    }

    /// <summary>Blobs of these types are shown as text.</summary>
    private static bool IsTextMimeType(string? mimeType)
    {
        if (string.IsNullOrEmpty(mimeType))
        {
            return false;
        }

        var type = mimeType.Split(';', 2)[0].Trim().ToLowerInvariant();
        return type.StartsWith("text/", StringComparison.Ordinal)
            || type == "application/json"
            || type.EndsWith("+json", StringComparison.Ordinal)
            || type.EndsWith("+xml", StringComparison.Ordinal);
    }

    /// <summary>File extension for a saved binary resource: the one its URI ends in, else <c>.bin</c>.</summary>
    private static string ExtensionOf(string uri)
    {
        var path = Uri.TryCreate(uri, UriKind.Absolute, out var absolute) ? absolute.AbsolutePath : uri;
        var match = FileExtension().Match(path);
        return match.Success ? match.Value : ".bin";
    }

    /// <summary>Model-facing content of one block.</summary>
    public static LlmContent BlockToLlmContent(McpContentBlock block)
    {
        var raw = block.Raw;
        var type = raw.TryGetPropertyValue("type", out var typeNode) && typeNode is JsonValue typeValue
            && typeValue.TryGetValue<string>(out var typeText)
                ? typeText
                : null;

        switch (type)
        {
            case "text":
                return new LlmTextContent(Text(raw));

            case "image":
                return new LlmImageContent(Text(raw, "data"), String(raw, "mimeType"));

            case "audio":
                return new LlmTextContent($"[audio {Optional(raw, "mimeType")} omitted]");

            case "resource_link":
                return new LlmTextContent($"{Text(raw, "name")}: {Text(raw, "uri")}");

            case "resource":
                return ResourceToLlmContent(raw);

            default:
                return new LlmTextContent($"[unsupported MCP content {type}]");
        }
    }

    private static LlmContent ResourceToLlmContent(JsonObject raw)
    {
        if (raw["resource"] is not JsonObject resource)
        {
            return new LlmTextContent("[unsupported MCP content resource]");
        }

        if (resource.TryGetPropertyValue("text", out var textNode) && textNode is JsonValue textValue
            && textValue.TryGetValue<string>(out var text))
        {
            return new LlmTextContent(text);
        }

        var mimeType = Optional(resource, "mimeType");
        if (mimeType?.StartsWith("image/", StringComparison.Ordinal) == true)
        {
            return new LlmImageContent(Text(resource, "blob"), mimeType);
        }

        return new LlmTextContent(
            $"[binary resource {Text(resource, "uri")} ({mimeType ?? "unknown type"}) omitted]");
    }

    private static string Text(JsonObject raw, string key) =>
        raw.TryGetPropertyValue(key, out var node) && node is JsonValue value
        && value.TryGetValue<string>(out var text)
            ? text
            : "";

    private static string Text(JsonObject raw) => Text(raw, "text");

    private static string String(JsonObject raw, string key) => Text(raw, key);

    private static string? Optional(JsonObject raw, string key) =>
        raw.TryGetPropertyValue(key, out var node) && node is JsonValue value
        && value.TryGetValue<string>(out var text)
            ? text
            : null;
}
