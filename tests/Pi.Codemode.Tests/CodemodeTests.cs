using System.Text.Json.Nodes;
using Pi.Codemode;
using Pi.Codemode.Runtime;
using Xunit;

namespace Pi.Codemode.Tests;

/// <summary>identifier.ts 测试（工具名 → JavaScript 标识符）。</summary>
public class IdentifierTests
{
    [Fact]
    public void KeepsValidIdentifiersAndReplacesTheRest()
    {
        Assert.Equal("mcp__docs__search", CodemodeIdentifiers.ToCodemodeIdentifier("mcp__docs__search"));
        Assert.Equal("my_tool", CodemodeIdentifiers.ToCodemodeIdentifier("my-tool"));
        Assert.Equal("_abc", CodemodeIdentifiers.ToCodemodeIdentifier("1abc"));
        Assert.Equal("_", CodemodeIdentifiers.ToCodemodeIdentifier(""));
        Assert.Equal("$x", CodemodeIdentifiers.ToCodemodeIdentifier("$x"));
        Assert.Equal("a_b_c", CodemodeIdentifiers.ToCodemodeIdentifier("a.b.c"));
    }
}

/// <summary>source.ts 测试（@options 行解析）。</summary>
public class SourceTests
{
    [Fact]
    public void ParsesPlainSourceAndOptionsLine()
    {
        var plain = CodemodeSource.Parse("const x = 1;");
        Assert.Equal("const x = 1;", plain.Code);
        Assert.Null(plain.Options.MaxOutputTokens);
        Assert.Null(plain.Options.TimeoutMs);

        var withOptions = CodemodeSource.Parse(
            "// @options: {\"max_output_tokens\": 2000, \"timeout_ms\": 30000}\nconst x = 1;");
        Assert.Equal(2000, withOptions.Options.MaxOutputTokens);
        Assert.Equal(30000, withOptions.Options.TimeoutMs);
        // 选项行被替换为空行，行号不变。
        Assert.StartsWith("\nconst x = 1;", withOptions.Code);
    }

    [Fact]
    public void RejectsEmptyInputAndOptionsWithoutCode()
    {
        Assert.Throws<CodemodeSourceError>(() => CodemodeSource.Parse("   "));
        var error = Assert.Throws<CodemodeSourceError>(() => CodemodeSource.Parse("// @options: {}"));
        Assert.Contains("must be followed by JavaScript source", error.Message);
    }

    [Fact]
    public void RejectsAnOptionsLineThatIsNotTheFirstLine()
    {
        // 放错位置的 options 行原本会被无声忽略，timeout 之类的设置因此失效（上游 #10631）。
        var error = Assert.Throws<CodemodeSourceError>(() =>
            CodemodeSource.Parse("const x = 1;\n  // @options: {\"timeout_ms\": 30000}\nreturn x;"));
        Assert.Contains("must be the first line of the input", error.Message);
        Assert.Contains("line 2", error.Message);

        // 首行带缩进仍然是首行。
        var parsed = CodemodeSource.Parse("   // @options: {\"timeout_ms\": 30000}\ncode");
        Assert.Equal(30000, parsed.Options.TimeoutMs);
    }

    [Fact]
    public void RejectsUnsupportedFieldsAndInvalidValues()
    {
        Assert.Contains("only supports", Assert.Throws<CodemodeSourceError>(() =>
            CodemodeSource.Parse("// @options: {\"other\": 1}\ncode")).Message);
        Assert.Contains("valid JSON", Assert.Throws<CodemodeSourceError>(() =>
            CodemodeSource.Parse("// @options: {oops\ncode")).Message);
        Assert.Contains("must be a JSON object", Assert.Throws<CodemodeSourceError>(() =>
            CodemodeSource.Parse("// @options: [1]\ncode")).Message);
        Assert.Contains("non-negative safe integer", Assert.Throws<CodemodeSourceError>(() =>
            CodemodeSource.Parse("// @options: {\"max_output_tokens\": -1}\ncode")).Message);
        Assert.Contains("positive integer", Assert.Throws<CodemodeSourceError>(() =>
            CodemodeSource.Parse("// @options: {\"timeout_ms\": 0}\ncode")).Message);
        Assert.Contains("positive integer", Assert.Throws<CodemodeSourceError>(() =>
            CodemodeSource.Parse("// @options: {\"timeout_ms\": 2147483648}\ncode")).Message);
    }

    [Fact]
    public void OptionsLineMustBeOnTheFirstLine()
    {
        // 上游 #10631：错位的 options 行会被无声忽略（timeout 等设置失效），现在直接报错。
        var error = Assert.Throws<CodemodeSourceError>(() => CodemodeSource.Parse("const x = 1;\n// @options: {}\n"));
        Assert.Contains("must be the first line", error.Message);
    }
}

/// <summary>declarations.ts 测试（JSON Schema → TypeScript 类型/声明）。</summary>
public class DeclarationTests
{
    private static JsonNode Schema(string json) => JsonNode.Parse(json)!;

    [Fact]
    public void RendersPrimitiveAndContainerTypes()
    {
        Assert.Equal("string", CodemodeDeclarations.SchemaToType(Schema("""{"type":"string"}""")));
        Assert.Equal("number", CodemodeDeclarations.SchemaToType(Schema("""{"type":"integer"}""")));
        Assert.Equal("boolean", CodemodeDeclarations.SchemaToType(Schema("""{"type":"boolean"}""")));
        Assert.Equal("null", CodemodeDeclarations.SchemaToType(Schema("""{"type":"null"}""")));
        Assert.Equal("unknown", CodemodeDeclarations.SchemaToType(Schema("true")));
        Assert.Equal("never", CodemodeDeclarations.SchemaToType(Schema("false")));
        Assert.Equal("unknown", CodemodeDeclarations.SchemaToType(null));
        Assert.Equal("Array<string>", CodemodeDeclarations.SchemaToType(Schema("""{"type":"array","items":{"type":"string"}}""")));
        Assert.Equal("unknown[]", CodemodeDeclarations.SchemaToType(Schema("""{"type":"array"}""")));
        Assert.Equal("[string, number]",
            CodemodeDeclarations.SchemaToType(Schema("""{"type":"array","prefixItems":[{"type":"string"},{"type":"number"}]}""")));
    }

    [Fact]
    public void RendersObjectsWithSortedOptionalProperties()
    {
        var type = CodemodeDeclarations.SchemaToType(Schema("""
        {
          "type": "object",
          "properties": { "b": { "type": "number" }, "a": { "type": "string" } },
          "required": ["b"]
        }
        """));
        Assert.Equal("{ a?: string; b: number; }", type);
        Assert.Equal("{ [key: string]: unknown; }",
            CodemodeDeclarations.SchemaToType(Schema("""{"type":"object","properties":{}}""")));
        // 无 properties 且无 additionalProperties → 开放对象。
        Assert.Equal("{ [key: string]: unknown; }",
            CodemodeDeclarations.SchemaToType(Schema("""{"type":"object"}""")));
        Assert.Equal("{ [key: string]: string; }",
            CodemodeDeclarations.SchemaToType(Schema("""{"type":"object","additionalProperties":{"type":"string"}}""")));
        // additionalProperties: false 不生成索引签名。
        Assert.Equal("{}", CodemodeDeclarations.SchemaToType(
            Schema("""{"type":"object","properties":{},"additionalProperties":false}""")));
    }

    [Fact]
    public void RendersDescriptionsAsLineComments()
    {
        var type = CodemodeDeclarations.SchemaToType(Schema("""
        {
          "type": "object",
          "properties": { "a": { "type": "string", "description": "first line\nsecond line" } }
        }
        """));
        Assert.Equal("{\n  // first line\n  // second line\n  a?: string;\n}", type);
    }

    [Fact]
    public void RendersConstEnumAndComposites()
    {
        Assert.Equal("\"x\"", CodemodeDeclarations.SchemaToType(Schema("""{"const":"x"}""")));
        Assert.Equal("1 | 2", CodemodeDeclarations.SchemaToType(Schema("""{"enum":[1,2]}""")));
        Assert.Equal("string | number",
            CodemodeDeclarations.SchemaToType(Schema("""{"anyOf":[{"type":"string"},{"type":"number"}]}""")));
        // 含 unknown 的联合退化为 unknown。
        Assert.Equal("unknown", CodemodeDeclarations.SchemaToType(Schema("""{"anyOf":[{"type":"string"},{}]}""")));
        Assert.Equal("string & number",
            CodemodeDeclarations.SchemaToType(Schema("""{"allOf":[{"type":"string"},{"type":"number"}]}""")));
        // 联合类型成员在 allOf 中加括号。
        Assert.Equal("(string | number) & boolean", CodemodeDeclarations.SchemaToType(
            Schema("""{"allOf":[{"anyOf":[{"type":"string"},{"type":"number"}]},{"type":"boolean"}]}""")));
        // type 数组 → 联合。
        Assert.Equal("string | null",
            CodemodeDeclarations.SchemaToType(Schema("""{"type":["string","null"]}""")));
    }

    [Fact]
    public void ResolvesLocalRefsAndStopsAtRecursion()
    {
        var withDefs = Schema("""
        {
          "$defs": { "name": { "type": "string" } },
          "type": "object",
          "properties": { "a": { "$ref": "#/$defs/name" } }
        }
        """);
        Assert.Equal("{ a?: string; }", CodemodeDeclarations.SchemaToType(withDefs));

        var recursive = Schema("""
        {
          "$defs": { "node": { "type": "object", "properties": { "next": { "$ref": "#/$defs/node" } } } },
          "$ref": "#/$defs/node"
        }
        """);
        Assert.Equal("{ next?: unknown; }", CodemodeDeclarations.SchemaToType(recursive));

        // 远程引用 → unknown。
        Assert.Equal("unknown", CodemodeDeclarations.SchemaToType(Schema("""{"$ref":"https://example.com/s.json"}""")));
    }

    /// <summary>上游 1.5.1 #11803：畸形百分号转义的本地 $ref 不能让整个脚本渲染抛 URI malformed，
    /// 参数退化为 unknown；并新增公开的 resolveSchemaRef 供宿主复用。</summary>
    [Fact]
    public void MalformedLocalRefRendersUnknownAndResolveSchemaRefIsPublic()
    {
        var malformed = Schema("""{"$defs":{"Bad":{"$ref":"#/$defs/%E0"}},"type":"object","properties":{"a":{"$ref":"#/$defs/%E0"}}}""");
        Assert.Equal("{ a?: unknown; }", CodemodeDeclarations.SchemaToType(malformed));

        var root = Schema("""{"$defs":{"Item":{"type":"string"}}}""");
        Assert.NotNull(CodemodeDeclarations.ResolveSchemaRef("#/$defs/Item", root));
        Assert.Equal("string", CodemodeDeclarations.ResolveSchemaRef("#/$defs/Item", root)!["type"]!.GetValue<string>());
        Assert.Null(CodemodeDeclarations.ResolveSchemaRef("#/$defs/%E0", root));
        Assert.Null(CodemodeDeclarations.ResolveSchemaRef("https://example.com/x", root));
        Assert.Null(CodemodeDeclarations.ResolveSchemaRef("#/$defs/Missing", root));
    }

    [Fact]
    public void MaxCharsFallsBackToUnknown()
    {
        var schema = Schema("""{"type":"object","properties":{"a":{"type":"string"}}}""");
        Assert.Equal("{ a?: string; }", CodemodeDeclarations.SchemaToType(schema, 100));
        Assert.Equal("unknown", CodemodeDeclarations.SchemaToType(schema, 3));
    }

    [Fact]
    public void RendersAnMcpResultSchemaAsAPlainObject()
    {
        // 上游 24382bedd 后 codemode 不再认识 MCP：MCP 工具的 CallToolResult 就是一个普通对象
        // schema，输出类型照普通 schema 渲染，没有 CallToolResult<T> 特化。
        var schema = Schema("""
        {
          "type": "object",
          "properties": {
            "content": { "type": "array", "items": { "type": "object" } },
            "isError": { "type": "boolean" },
            "structuredContent": { "type": "object", "properties": { "id": { "type": "string" } } }
          }
        }
        """);
        Assert.Equal("{ content?: Array<{ [key: string]: unknown; }>; isError?: boolean; structuredContent?: { id?: string; }; }",
            CodemodeDeclarations.RenderToolOutputType(schema));
        Assert.Equal("unknown", CodemodeDeclarations.RenderToolOutputType(null));
    }

    [Fact]
    public void RendersToolSignaturesSamplesAndDeclarations()
    {
        var tool = new CodemodeTool
        {
            Name = "my-tool",
            Description = "Reads a file",
            InputSchema = Schema("""{"type":"object","properties":{"path":{"type":"string"}}}"""),
            OutputSchema = Schema("""{"type":"string"}"""),
            Execute = (_, _) => Task.FromResult<JsonNode?>(null),
        };
        Assert.Equal("my_tool(args: { path?: string; }): Promise<string>;",
            CodemodeDeclarations.RenderToolSignature(tool));

        var sample = CodemodeDeclarations.RenderToolSample(tool);
        Assert.StartsWith("Reads a file\n\ncodemode tool declaration:", sample);
        Assert.Contains("declare const tools: { my_tool(args: { path?: string; }): Promise<string>; };", sample);

        var declarations = CodemodeDeclarations.RenderDeclarations(new RenderDeclarationsOptions
        {
            Tools = [tool],
            Globals =
            [
                new CodemodeTool
                {
                    Name = "text",
                    Description = "Emits text",
                    Signature = "(value: string): void",
                    Execute = (_, _) => Task.FromResult<JsonNode?>(null),
                },
                new CodemodeTool
                {
                    Name = "images.attach",
                    InputSchema = Schema("""{"type":"string"}"""),
                    OutputSchema = Schema("""{"type":"boolean"}"""),
                    Execute = (_, _) => Task.FromResult<JsonNode?>(null),
                },
            ],
        });
        Assert.Contains("declare const tools: {", declarations);
        Assert.Contains("/** Emits text */\ndeclare function text(value: string): void;", declarations);
        Assert.Contains("declare const images: {\n  attach(args: string): Promise<boolean>;\n};", declarations);
    }

    [Fact]
    public void QuotesNonIdentifierPropertyKeys()
    {
        Assert.Equal("{ \"a-b\"?: string; }",
            CodemodeDeclarations.SchemaToType(Schema("""{"type":"object","properties":{"a-b":{"type":"string"}}}""")));
    }

    [Fact]
    public void DeclarationLimitsAreExported()
    {
        Assert.Equal(16_000, CodemodeDeclarations.DefaultInputSchemaMaxChars);
    }

    // #10707：类型表达不出来的约束，进属性注释。
    [Fact]
    public void PutsConstraintsTheTypeCannotExpressOnPropertyCommentLines()
    {
        var type = CodemodeDeclarations.SchemaToType(Schema("""
        {
          "type": "object",
          "properties": {
            "timeoutMs": { "type": "integer", "minimum": 0, "maximum": 30000, "default": 0,
                           "description": "Wait in milliseconds." },
            "id": { "type": "string", "pattern": "^[a-z]+$", "maxLength": 8 },
            "tags": { "type": "array", "items": { "type": "string" }, "maxItems": 5,
                      "uniqueItems": true, "deprecated": true },
            "name": { "type": "string" }
          },
          "required": ["id"]
        }
        """));
        Assert.Equal(string.Join("\n",
        [
            "{",
            "  // @maxLength 8 @pattern ^[a-z]+$",
            "  id: string;",
            "  name?: string;",
            "  // @maxItems 5 @uniqueItems @deprecated",
            "  tags?: Array<string>;",
            "  // Wait in milliseconds.",
            "  // @integer @minimum 0 @maximum 30000 @default 0",
            "  timeoutMs?: number;",
            "}",
        ]), type);
    }

    [Fact]
    public void ReadsConstraintsOfOptionalFieldsFromTheNonNullBranch()
    {
        // Pydantic 的 `limit: int | None = Field(None, ge=1, le=100)`。
        Assert.Equal("{\n  // @integer @minimum 1 @maximum 100\n  limit?: number | null;\n}",
            CodemodeDeclarations.SchemaToType(Schema("""
            {"type":"object","properties":{"limit":{
              "anyOf":[{"type":"integer","minimum":1,"maximum":100},{"type":"null"}],
              "default":null,"title":"Limit"}}}
            """)));
        // 属性自身与分支的约束同时成立：下界取大、上界取小，其余按值去重后各自成标签。
        Assert.Equal("{\n  // @integer @minimum 10 @maximum 20 @format port @format int32\n  n?: number | null;\n}",
            CodemodeDeclarations.SchemaToType(Schema("""
            {"type":"object","properties":{"n":{
              "anyOf":[{"type":"integer","minimum":10,"maximum":50,"format":"int32"},{"type":"null"}],
              "minimum":0,"maximum":20,"format":"port"}}}
            """)));
    }

    [Fact]
    public void ReadsDraft04BooleanExclusiveBounds()
    {
        var type = CodemodeDeclarations.SchemaToType(Schema("""
        {
          "type": "object",
          "properties": {
            "n": { "type": "integer", "minimum": 0, "exclusiveMinimum": true,
                   "maximum": 10, "exclusiveMaximum": false },
            "m": { "anyOf": [{ "type": "number", "maximum": 5, "exclusiveMaximum": true },
                             { "type": "null" }], "maximum": 8 }
          }
        }
        """));
        Assert.Equal(string.Join("\n",
        [
            "{",
            "  // @maximum 8 @exclusiveMaximum 5",
            "  m?: number | null;",
            "  // @integer @exclusiveMinimum 0 @maximum 10",
            "  n?: number;",
            "}",
        ]), type);
    }

    [Fact]
    public void LeavesOutLongTagsAndEscapesLineTerminators()
    {
        // 超长 default 整条略去，于是只剩单行类型。
        var longDefault = """{"type":"object","properties":{"config":{"type":"object","default":{"text":"PLACEHOLDER"}}}}"""
            .Replace("PLACEHOLDER", new string('x', 100));
        Assert.Equal("{ config?: { [key: string]: unknown; }; }",
            CodemodeDeclarations.SchemaToType(Schema(longDefault)));
        // 说明里的 U+2028 分段；pattern / default 里的行终止符转成 \uXXXX。
        var type = CodemodeDeclarations.SchemaToType(Schema(
            """{"type":"object","properties":{"sep":{"type":"string","pattern":"^[\r\n\u2028\u2029]$","default":"\u2028","description":"a\u2028b"}}}"""));
        Assert.Equal(string.Join("\n",
        [
            "{",
            "  // a",
            "  // b",
            "  // @pattern ^[\\u000d\\u000a\\u2028\\u2029]$ @default \"\\u2028\"",
            "  sep?: string;",
            "}",
        ]), type);
    }

    [Fact]
    public void DropsConstraintTagsBeforeRenderingATypeOverTheBudgetAsUnknown()
    {
        var schema = Schema("""{"type":"object","properties":{"n":{"type":"integer","minimum":1}}}""");
        Assert.Equal("{\n  // @integer @minimum 1\n  n?: number;\n}", CodemodeDeclarations.SchemaToType(schema));
        Assert.Equal("{ n?: number; }", CodemodeDeclarations.SchemaToType(schema, 20));
        Assert.Equal("unknown", CodemodeDeclarations.SchemaToType(schema, 10));
    }
}

/// <summary>runtime/protocol.ts 测试（消息形状判定）。</summary>
public class ProtocolTests
{
    [Fact]
    public void RecognizesMessageShapes()
    {
        Assert.True(CodemodeProtocol.IsWorkerToHostMessage(JsonNode.Parse("""{"type":"call"}""")));
        Assert.True(CodemodeProtocol.IsWorkerToHostMessage(JsonNode.Parse("""{"type":"done"}""")));
        Assert.False(CodemodeProtocol.IsWorkerToHostMessage(JsonNode.Parse("""{"type":"result"}""")));
        Assert.False(CodemodeProtocol.IsWorkerToHostMessage(null));

        Assert.True(CodemodeProtocol.IsHostToWorkerMessage(JsonNode.Parse("""{"type":"result"}""")));
        Assert.False(CodemodeProtocol.IsHostToWorkerMessage(JsonNode.Parse("""{"type":"call"}""")));
    }

/// <summary>上游 d3a56cf94 的 codemode/names.ts 叶子规则。</summary>
public class CodemodeNamesTests
{
    [Fact]
    public void ComparableName_IgnoresCaseAndPunctuation()
    {
        Assert.Equal("deletefile", CodemodeNames.ComparableName("Delete-File"));
        Assert.Equal("deletefile", CodemodeNames.ComparableName("delete_file"));
        Assert.Equal("deletefile", CodemodeNames.ComparableName("deleteFile"));
    }

    [Fact]
    public void FindToolNamed_PrefersExactThenUniqueComparableMatch()
    {
        var tools = new[]
        {
            new CodemodeTool { Name = "read_file", Execute = (_, _) => Task.FromResult<JsonNode?>(null) },
            new CodemodeTool { Name = "write_file", Execute = (_, _) => Task.FromResult<JsonNode?>(null) },
        };
        Assert.Equal("read_file", CodemodeNames.FindToolNamed(tools, "read_file")!.Name);
        Assert.Equal("read_file", CodemodeNames.FindToolNamed(tools, "ReadFile")!.Name);
        Assert.Equal("write_file", CodemodeNames.FindToolNamed(tools, "WRITE-FILE")!.Name);
        // 两个工具可比名相同 → 不猜。
        var ambiguous = new[]
        {
            new CodemodeTool { Name = "a-b", Execute = (_, _) => Task.FromResult<JsonNode?>(null) },
            new CodemodeTool { Name = "a_b", Execute = (_, _) => Task.FromResult<JsonNode?>(null) },
        };
        Assert.Null(CodemodeNames.FindToolNamed(ambiguous, "AB"));
    }

    [Fact]
    public void PendingNamespaceOf_PicksLongestPrefix()
    {
        var namespaces = new[] { "mcp", "mcp__docs" };
        Assert.Equal("mcp__docs", CodemodeNames.PendingNamespaceOf("mcp__docs__search", namespaces));
        Assert.Equal("mcp", CodemodeNames.PendingNamespaceOf("mcp__other", namespaces));
        Assert.Null(CodemodeNames.PendingNamespaceOf("other__tool", namespaces));
    }
}

}
