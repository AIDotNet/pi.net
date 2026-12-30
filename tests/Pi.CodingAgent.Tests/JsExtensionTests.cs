using System.Text.Json.Nodes;
using Pi.Agent.Types;
using Pi.Ai.Types;
using Pi.CodingAgent.Core;
using Pi.CodingAgent.Core.Extensions;
using Pi.CodingAgent.Core.Extensions.Js;
using Xunit;

namespace Pi.CodingAgent.Tests;

/// <summary>
/// End-to-end tests for the JavaScript extension host: real TypeScript files from the
/// upstream example corpus are loaded through Jint, transpiled with Babel and registered
/// against the same <see cref="IExtensionApi"/> a compiled extension uses.
/// </summary>
public sealed class JsExtensionTests
{
    private static readonly string ExamplesDirectory = FindExamplesDirectory();

    [Fact]
    public async Task LoadsUpstreamHelloExtension_AndRunsItsTool()
    {
        var factory = await JsExtensionModuleLoader.Instance.LoadAsync(
            Path.Combine(ExamplesDirectory, "hello.ts"));

        Assert.NotNull(factory);

        var extension = await ExtensionLoader.LoadExtensionFromFactory(
            factory!, ExamplesDirectory, EventBusController.CreateEventBus(), ExtensionLoader.CreateExtensionRuntime());

        var registered = Assert.Single(extension.Tools.Values);
        var definition = registered.Definition;
        Assert.Equal("hello", definition.Name);
        Assert.Equal("Hello", definition.Label);
        Assert.Equal("A simple greeting tool", definition.Description);

        // Type.Object({ name: Type.String() }) must arrive as plain JSON Schema, with
        // `name` in `required` because it was not wrapped in Type.Optional.
        var parameters = definition.Parameters.JsonSchema;
        Assert.Equal("object", parameters["type"]);
        var properties = Assert.IsType<Dictionary<string, object?>>(parameters["properties"]);
        Assert.True(properties.ContainsKey("name"));
        var required = Assert.IsAssignableFrom<IEnumerable<object?>>(parameters["required"]);
        Assert.Contains("name", required);

        var result = await definition.Execute(
            "call-1",
            new Dictionary<string, object?> { ["name"] = "Ada" },
            CancellationToken.None,
            null,
            null);

        Assert.False(result.IsError);
        var text = Assert.IsType<TextContent>(Assert.Single(result.Content));
        Assert.Equal("Hello, Ada!", text.Text);

        // `details` survives the JSON round trip.
        var details = Assert.IsType<Dictionary<string, object?>>(result.Details);
        Assert.Equal("Ada", details["greeted"]);
    }

    [Fact]
    public async Task LoadsExtensionThatUsesNodeBuiltins()
    {
        var directory = NewTempDir();
        var dataFile = Path.Combine(directory, "data.txt");
        await File.WriteAllTextAsync(dataFile, "from-node-fs");

        var extensionPath = Path.Combine(directory, "reader.ts");
        await File.WriteAllTextAsync(extensionPath, $$"""
            import { readFileSync } from "node:fs";
            import { basename } from "node:path";
            import { defineTool } from "@earendil-works/pi-coding-agent";
            import type { ExtensionAPI } from "@earendil-works/pi-coding-agent";

            export default function (pi: ExtensionAPI) {
              pi.registerTool(defineTool({
                name: "read-text",
                label: "Read text",
                description: "Reads the fixture file.",
                parameters: { type: "object", properties: {}, additionalProperties: false },
                async execute() {
                  return {
                    content: [{ type: "text", text: readFileSync({{JsonString(dataFile)}}, "utf8") + "|" + basename({{JsonString(dataFile)}}) }],
                  };
                },
              }));
            }
            """);

        var factory = await JsExtensionModuleLoader.Instance.LoadAsync(extensionPath);
        Assert.NotNull(factory);

        var extension = await ExtensionLoader.LoadExtensionFromFactory(
            factory!, directory, EventBusController.CreateEventBus(), ExtensionLoader.CreateExtensionRuntime());

        var result = await Assert.Single(extension.Tools.Values).Definition.Execute(
            "call-1", new Dictionary<string, object?>(), CancellationToken.None, null, null);

        var text = Assert.IsType<TextContent>(Assert.Single(result.Content));
        Assert.Equal("from-node-fs|data.txt", text.Text);
    }

    [Fact]
    public async Task RegistersCommandsFlagsAndEventHandlers()
    {
        var directory = NewTempDir();
        var extensionPath = Path.Combine(directory, "surface.ts");
        await File.WriteAllTextAsync(extensionPath, """
            import type { ExtensionAPI } from "@earendil-works/pi-coding-agent";

            export default async function (pi: ExtensionAPI) {
              pi.registerCommand("greet", { description: "Say hi", handler: async () => {} });
              pi.registerFlag("loud", { type: "boolean", default: false });
              pi.registerShortcut("ctrl+g", { description: "Greet", handler: async () => {} });
              pi.on("session_start", async () => {});
            }
            """);

        var factory = await JsExtensionModuleLoader.Instance.LoadAsync(extensionPath);
        var extension = await ExtensionLoader.LoadExtensionFromFactory(
            factory!, directory, EventBusController.CreateEventBus(), ExtensionLoader.CreateExtensionRuntime());

        Assert.Equal("Say hi", extension.Commands["greet"].Description);
        Assert.Equal(FlagType.Boolean, extension.Flags["loud"].Type);
        Assert.True(extension.Shortcuts.ContainsKey("ctrl+g"));
        Assert.True(extension.Handlers.ContainsKey("session_start"));
    }

    [Fact]
    public async Task ModuleWithoutDefaultExport_YieldsNoFactory()
    {
        var directory = NewTempDir();
        var extensionPath = Path.Combine(directory, "no-default.ts");
        await File.WriteAllTextAsync(extensionPath, "export const value = 1;");

        var factory = await JsExtensionModuleLoader.Instance.LoadAsync(extensionPath);
        Assert.Null(factory);
    }

    [Fact]
    public async Task TranspilesTypeScriptSyntaxBeyondPlainAnnotations()
    {
        var directory = NewTempDir();
        var extensionPath = Path.Combine(directory, "syntax.ts");
        await File.WriteAllTextAsync(extensionPath, """
            import type { ExtensionAPI } from "@earendil-works/pi-coding-agent";

            enum Mode { Fast = "fast", Slow = "slow" }

            interface Options { readonly mode: Mode; readonly retries?: number }

            const options = { mode: Mode.Fast } satisfies Options;

            export default function (pi: ExtensionAPI) {
              const label = `${options.mode}:${(options as Options).retries ?? 3}`;
              pi.registerCommand(label, { description: "syntax probe", handler: async () => {} });
            }
            """);

        var factory = await JsExtensionModuleLoader.Instance.LoadAsync(extensionPath);
        var extension = await ExtensionLoader.LoadExtensionFromFactory(
            factory!, directory, EventBusController.CreateEventBus(), ExtensionLoader.CreateExtensionRuntime());

        Assert.True(extension.Commands.ContainsKey("fast:3"));
    }

    [Fact]
    public void CompositeLoader_RoutesScriptsToTheJavaScriptHost()
    {
        Assert.True(CompositeExtensionModuleLoader.IsScript("a.ts"));
        Assert.True(CompositeExtensionModuleLoader.IsScript("a.tsx"));
        Assert.True(CompositeExtensionModuleLoader.IsScript("a.mjs"));
        Assert.True(CompositeExtensionModuleLoader.IsScript("a.cjs"));
        Assert.False(CompositeExtensionModuleLoader.IsScript("a.dll"));
    }

    [Fact]
    public async Task TopLevelAwaitDynamicImport_LoadsPackageThroughDefaultResourceLoader()
    {
        // Issue #9 minimal reproduction shape: a package whose entry picks an implementation
        // with a top-level `(await import(...)).default` before exporting its factory.
        var cwd = NewTempDir();
        var agentDir = NewTempDir();
        var pkgDir = Path.Combine(cwd, "pkg");
        Directory.CreateDirectory(pkgDir);
        await File.WriteAllTextAsync(Path.Combine(pkgDir, "package.json"),
            """{"name":"local-import-repro","version":"1.0.0","type":"module","pi":{"extensions":["./index.js"]}}""");
        await File.WriteAllTextAsync(Path.Combine(pkgDir, "chunk.js"), """
            export default function register(pi) {
              pi.registerTool({
                name: "chunk-tool",
                description: "registered from dynamically imported chunk",
                parameters: { type: "object", properties: {} },
                execute: async () => ({ content: [{ type: "text", text: "ok" }] }),
              });
            }
            """);
        await File.WriteAllTextAsync(Path.Combine(pkgDir, "index.js"), """
            const register = (await import("./chunk.js")).default;
            export default function extension(pi) { register(pi); }
            """);
        Directory.CreateDirectory(Path.Combine(cwd, Config.ConfigDirName));
        await File.WriteAllTextAsync(
            Path.Combine(cwd, Config.ConfigDirName, "settings.json"),
            "{\"packages\":[" + JsonString(pkgDir) + "]}");

        var settings = SettingsManager.Create(cwd, agentDir, new SettingsManagerCreateOptions { ProjectTrusted = true });
        var loader = new DefaultResourceLoader(
            cwd,
            agentDir,
            settings,
            noSkills: true,
            noPromptTemplates: true,
            noThemes: true,
            noContextFiles: true);

        await loader.ReloadAsync(null, CancellationToken.None);

        var result = loader.GetExtensions();
        Assert.True(result.Errors.Count == 0, string.Join(Environment.NewLine, result.Errors.Select(e => e.Error)));
        var extension = Assert.Single(result.Extensions);
        Assert.Contains("chunk-tool", extension.Tools.Keys);
    }

    [Fact]
    public async Task TopLevelAwaitDynamicImport_SupportsConditionalAndNestedTopLevelAwait()
    {
        var directory = NewTempDir();
        var extensionPath = Path.Combine(directory, "index.mjs");
        await File.WriteAllTextAsync(Path.Combine(directory, "a.js"), """
            const base = await Promise.resolve("alpha");
            export default function register(pi) {
              pi.registerCommand("mode-" + base, { handler: async () => {} });
            }
            """);
        await File.WriteAllTextAsync(Path.Combine(directory, "b.js"),
            "export default function register(pi) { pi.registerCommand('mode-beta', { handler: async () => {} }); }");
        await File.WriteAllTextAsync(extensionPath, """
            const isAlpha = (await Promise.resolve(1)) === 1;
            const register = isAlpha ? (await import("./a.js")).default : (await import("./b.js")).default;
            export default function extension(pi) { register(pi); }
            """);

        var factory = await JsExtensionModuleLoader.Instance.LoadAsync(extensionPath);
        Assert.NotNull(factory);
        var extension = await ExtensionLoader.LoadExtensionFromFactory(
            factory!, directory, EventBusController.CreateEventBus(), ExtensionLoader.CreateExtensionRuntime());

        Assert.True(extension.Commands.ContainsKey("mode-alpha"));
    }

    [Fact]
    public async Task DynamicImport_WorksInFactoryAndInToolExecute_AndCachesModule()
    {
        var directory = NewTempDir();
        var extensionPath = Path.Combine(directory, "lazy.ts");
        await File.WriteAllTextAsync(Path.Combine(directory, "chunk.ts"), """
            globalThis.__chunkEvalCount = (globalThis.__chunkEvalCount || 0) + 1;
            export const label = "lazy:" + globalThis.__chunkEvalCount;
            export default function run() { return label; }
            """);
        await File.WriteAllTextAsync(extensionPath, """
            export default function extension(pi: any) {
              // Dynamic import inside the factory (not awaited at module top level).
              pi.registerCommand("lazy-cmd", {
                description: "registers after lazy import",
                handler: async () => {
                  const mod = await import("./chunk.ts");
                  pi.setSessionName(mod.label);
                },
              });
              pi.registerTool({
                name: "lazy-tool",
                description: "loads chunk on demand",
                parameters: { type: "object", properties: {} },
                execute: async () => {
                  const first = await import("./chunk.ts");
                  const second = await import("./chunk.ts");
                  return {
                    content: [{ type: "text", text: first.default() + "|" + first.label + "|" + second.label }],
                  };
                },
              });
            }
            """);

        var factory = await JsExtensionModuleLoader.Instance.LoadAsync(extensionPath);
        Assert.NotNull(factory);
        var extension = await ExtensionLoader.LoadExtensionFromFactory(
            factory!, directory, EventBusController.CreateEventBus(), ExtensionLoader.CreateExtensionRuntime());

        Assert.True(extension.Commands.ContainsKey("lazy-cmd"));
        var result = await extension.Tools["lazy-tool"].Definition.Execute(
            "call-1", new Dictionary<string, object?>(), CancellationToken.None, null, null);
        var text = Assert.IsType<TextContent>(Assert.Single(result.Content)).Text;
        Assert.Equal("lazy:1|lazy:1|lazy:1", text);
    }

    [Fact]
    public async Task DynamicImport_ResolvesRelativeToImportingModuleAndKeepsImportMetaPerModule()
    {
        var directory = NewTempDir();
        var subDir = Path.Combine(directory, "sub");
        Directory.CreateDirectory(subDir);
        var entryPath = Path.Combine(directory, "entry.ts");

        await File.WriteAllTextAsync(Path.Combine(subDir, "chunk.js"),
            "export const tag = 'sub-chunk';\nexport default function () { return 'sub-default'; }");
        await File.WriteAllTextAsync(Path.Combine(subDir, "middle.js"), """
            export async function load() {
              const before = import.meta.url;
              const chunk = await import("./chunk.js");
              const after = import.meta.url;
              return { chunk, before, after, literal: "import.meta.url" };
            }
            """);
        await File.WriteAllTextAsync(entryPath, """
            const middle = await import("./sub/middle.js");
            export default function extension(pi: any) {
              pi.registerCommand("check-meta", {
                handler: async () => {
                  const loaded = await middle.load();
                  const expectedChunkSuffix = "sub/chunk.js";
                  if (!loaded.chunk.default || loaded.chunk.tag !== "sub-chunk") throw new Error("bad namespace");
                  if (!loaded.before.endsWith("sub/middle.js")) throw new Error("wrong before url: " + loaded.before);
                  if (!loaded.after.endsWith("sub/middle.js")) throw new Error("wrong after url: " + loaded.after);
                  if (loaded.literal !== "import.meta.url") throw new Error("string literal was rewritten");
                  if (!import.meta.url.endsWith("entry.ts")) throw new Error("wrong entry url: " + import.meta.url);
                },
              });
            }
            """);

        var harnessFactory = await JsExtensionModuleLoader.Instance.LoadAsync(entryPath);
        Assert.NotNull(harnessFactory);
        var extension = await ExtensionLoader.LoadExtensionFromFactory(
            harnessFactory!, directory, EventBusController.CreateEventBus(), ExtensionLoader.CreateExtensionRuntime());
        Assert.True(extension.Commands.ContainsKey("check-meta"));

        await extension.Commands["check-meta"].Handler(string.Empty, null!);
    }

    [Fact]
    public async Task DynamicImport_InteropsWithCjsNodeBuiltinsAndJson()
    {
        var directory = NewTempDir();
        var extensionPath = Path.Combine(directory, "interop.mjs");
        await File.WriteAllTextAsync(Path.Combine(directory, "legacy.cjs"),
            "module.exports = function legacy() { return 'legacy-ok'; };");
        await File.WriteAllTextAsync(Path.Combine(directory, "data.json"), """{"answer": 42}""");
        await File.WriteAllTextAsync(extensionPath, """
            const legacyNs = await import("./legacy.cjs");
            const pathNs = await import("node:path");
            const jsonNs = await import("./data.json");
            const piAiNs = await import("@earendil-works/pi-ai");
            export default function extension(pi) {
              if (typeof piAiNs.Type !== "object" || piAiNs.default.Type !== piAiNs.Type) {
                throw new Error("pi-* asset namespace interop failed");
              }
              if (typeof legacyNs.default !== "function" || legacyNs.default() !== "legacy-ok") {
                throw new Error("CJS default interop failed");
              }
              if (pathNs.basename("a/b.txt") !== "b.txt" || typeof pathNs.default.join !== "function") {
                throw new Error("builtin namespace interop failed");
              }
              if (jsonNs.default.answer !== 42) throw new Error("json namespace interop failed");
            }
            """);

        var factory = await JsExtensionModuleLoader.Instance.LoadAsync(extensionPath);
        Assert.NotNull(factory);
        var extension = await ExtensionLoader.LoadExtensionFromFactory(
            factory!, directory, EventBusController.CreateEventBus(), ExtensionLoader.CreateExtensionRuntime());
        Assert.NotNull(extension);
    }

    [Fact]
    public async Task DynamicImport_MissingOrThrowingChunk_RejectsAndReportsRealCause()
    {
        var directory = NewTempDir();

        // A failed dynamic import rejects its promise, so extension code can catch it.
        var catchPath = Path.Combine(directory, "catching.mjs");
        await File.WriteAllTextAsync(catchPath, """
            let message = "";
            try {
              await import("./does-not-exist.js");
            } catch (error) {
              message = String(error && error.message ? error.message : error);
            }
            export default function extension(pi) {
              if (!message) throw new Error("expected dynamic import rejection to be catchable");
              pi.registerCommand("caught", { description: message, handler: async () => {} });
            }
            """);
        var caughtFactory = await JsExtensionModuleLoader.Instance.LoadAsync(catchPath);
        Assert.NotNull(caughtFactory);
        var caughtExtension = await ExtensionLoader.LoadExtensionFromFactory(
            caughtFactory!, directory, EventBusController.CreateEventBus(), ExtensionLoader.CreateExtensionRuntime());
        Assert.True(caughtExtension.Commands.ContainsKey("caught"));

        // A top-level await failure in the entry graph must surface its real error, not a parse error.
        await File.WriteAllTextAsync(Path.Combine(directory, "broken.js"), """
            await Promise.resolve();
            throw new Error("chunk exploded after await");
            """);
        var failingPath = Path.Combine(directory, "failing.mjs");
        await File.WriteAllTextAsync(failingPath, """
            const register = (await import("./broken.js")).default;
            export default function extension(pi) { register(pi); }
            """);

        var loaded = await ExtensionLoader.LoadExtensions([failingPath], directory);
        Assert.Empty(loaded.Extensions);
        var error = Assert.Single(loaded.Errors).Error;
        Assert.Contains("chunk exploded after await", error, StringComparison.Ordinal);
        Assert.DoesNotContain("Unexpected token 'import'", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TopLevelAwaitDynamicImport_ChainsAcrossModulesAndInsideMicrotasks()
    {
        var directory = NewTempDir();
        var extensionPath = Path.Combine(directory, "chain.mjs");
        await File.WriteAllTextAsync(Path.Combine(directory, "c.mjs"), """
            const v = await Promise.resolve("c-leaf");
            export default { label: v };
            """);
        await File.WriteAllTextAsync(Path.Combine(directory, "b.mjs"), """
            const inner = await import("./c.mjs");
            export default { label: "b->" + inner.default.label };
            """);
        await File.WriteAllTextAsync(Path.Combine(directory, "a.mjs"), """
            const b = (await import("./b.mjs")).default;
            export default function register(pi) {
              pi.registerCommand("chain-" + b.label, { handler: async () => {} });
            }
            """);
        await File.WriteAllTextAsync(extensionPath, """
            const register = (await import("./a.mjs")).default;
            // Also exercise import() of a TLA module from inside a running microtask (.then chain),
            // where the host must not try to block-drain Jint's queue re-entrantly.
            const viaMicrotask = await Promise.resolve().then(() => import("./b.mjs"));
            export default function extension(pi) {
              register(pi);
              pi.registerCommand("microtask-" + viaMicrotask.default.label, { handler: async () => {} });
            }
            """);

        var factory = await JsExtensionModuleLoader.Instance.LoadAsync(extensionPath);
        Assert.NotNull(factory);
        var extension = await ExtensionLoader.LoadExtensionFromFactory(
            factory!, directory, EventBusController.CreateEventBus(), ExtensionLoader.CreateExtensionRuntime());

        Assert.True(extension.Commands.ContainsKey("chain-b->c-leaf"));
        Assert.True(extension.Commands.ContainsKey("microtask-b->c-leaf"));
    }

    [Fact]
    public async Task StaticImport_OfModuleWithTopLevelAwait_SettlesBeforeImporterBody()
    {
        var directory = NewTempDir();
        await File.WriteAllTextAsync(Path.Combine(directory, "dep.ts"), """
            const value: number = await Promise.resolve(21);
            export const doubled: number = value * 2;
            export default doubled;
            """);
        var extensionPath = Path.Combine(directory, "entry.ts");
        await File.WriteAllTextAsync(extensionPath, """
            import def, { doubled } from "./dep.ts";
            if (def !== 42 || doubled !== 42) throw new Error("TLA dep not settled: " + def + "/" + doubled);
            export default function extension(pi: any) {
              pi.registerFlag("tla-dep-" + def, { type: "boolean", default: true });
            }
            """);

        var factory = await JsExtensionModuleLoader.Instance.LoadAsync(extensionPath);
        Assert.NotNull(factory);
        var extension = await ExtensionLoader.LoadExtensionFromFactory(
            factory!, directory, EventBusController.CreateEventBus(), ExtensionLoader.CreateExtensionRuntime());

        Assert.True(extension.Flags.ContainsKey("tla-dep-42"));
    }

    [Fact]
    public async Task FileRelativeUrl_LoadsPackageThroughDefaultResourceLoader()
    {
        // Issue #10: bundle entry resolves ../src/shared/package-version.js via
        // fileURLToPath(new URL(rel, import.meta.url).href), and also uses a string file: base.
        var cwd = NewTempDir();
        var agentDir = NewTempDir();
        var pkgDir = Path.Combine(cwd, "pkg");
        Directory.CreateDirectory(Path.Combine(pkgDir, "bundle"));
        Directory.CreateDirectory(Path.Combine(pkgDir, "src", "shared"));
        await File.WriteAllTextAsync(Path.Combine(pkgDir, "package.json"),
            """{"name":"local-url-repro","version":"1.0.0","type":"module","pi":{"extensions":["./bundle/index.js"]}}""");
        await File.WriteAllTextAsync(Path.Combine(pkgDir, "src", "shared", "package-version.js"), """
            export const PACKAGE_VERSION = "0.91.0";
            """);
        await File.WriteAllTextAsync(Path.Combine(pkgDir, "bundle", "index.js"), """
            import { readFileSync } from "node:fs";
            import { fileURLToPath } from "node:url";

            const fromStringBase = new URL("../src/shared/package-version.js", "file:///demo/bundle/index.js").href;
            if (fromStringBase !== "file:///demo/src/shared/package-version.js") {
              throw new Error("string base mismatch: " + fromStringBase);
            }

            const versionModuleUrl = new URL("../src/shared/package-version.js", import.meta.url);
            const versionPath = fileURLToPath(versionModuleUrl.href);
            const source = readFileSync(versionPath, "utf8");
            if (!source.includes("0.91.0")) throw new Error("unexpected version source: " + source);

            const loaded = await import(versionModuleUrl.href);
            export default function extension(pi) {
              pi.registerTool({
                name: "version-tool",
                description: "registered after resolving file: URL relative to import.meta.url",
                parameters: { type: "object", properties: {} },
                execute: async () => ({
                  content: [{ type: "text", text: loaded.PACKAGE_VERSION + "|" + versionModuleUrl.pathname.endsWith("src/shared/package-version.js") }],
                }),
              });
            }
            """);
        Directory.CreateDirectory(Path.Combine(cwd, Config.ConfigDirName));
        await File.WriteAllTextAsync(
            Path.Combine(cwd, Config.ConfigDirName, "settings.json"),
            "{\"packages\":[" + JsonString(pkgDir) + "]}");

        var settings = SettingsManager.Create(cwd, agentDir, new SettingsManagerCreateOptions { ProjectTrusted = true });
        var loader = new DefaultResourceLoader(
            cwd,
            agentDir,
            settings,
            noSkills: true,
            noPromptTemplates: true,
            noThemes: true,
            noContextFiles: true);

        await loader.ReloadAsync(null, CancellationToken.None);

        var result = loader.GetExtensions();
        Assert.True(result.Errors.Count == 0, string.Join(Environment.NewLine, result.Errors.Select(e => e.Error)));
        var extension = Assert.Single(result.Extensions);
        Assert.Contains("version-tool", extension.Tools.Keys);

        var toolResult = await extension.Tools["version-tool"].Definition.Execute(
            "call-1", new Dictionary<string, object?>(), CancellationToken.None, null, null);
        var text = Assert.IsType<TextContent>(Assert.Single(toolResult.Content)).Text;
        Assert.Equal("0.91.0|true", text);
    }

    [Fact]
    public async Task UrlShim_ResolvesRelativeFormsAndFilePathsConsistently()
    {
        var directory = NewTempDir();
        var extensionPath = Path.Combine(directory, "url-probe.mjs");
        await File.WriteAllTextAsync(extensionPath, """
            import { fileURLToPath, pathToFileURL } from "node:url";
            import { readFileSync } from "node:fs";

            export default function extension(pi) {
                function expectEqual(actual, expected, label) {
                  if (actual !== expected) throw new Error(label + ": expected " + expected + ", got " + actual);
                }

                expectEqual(
                  new URL("../src/shared/package-version.js", "file:///demo/bundle/index.js").href,
                  "file:///demo/src/shared/package-version.js",
                  "issue minimal repro");
                expectEqual(
                  new URL("./sibling.js", "file:///demo/bundle/index.js?old=1#frag").href,
                  "file:///demo/bundle/sibling.js",
                  "relative with query/hash base");
                expectEqual(
                  new URL("/root.js", "file:///demo/bundle/index.js").href,
                  "file:///root.js",
                  "root-relative");
                expectEqual(
                  new URL("", "file:///demo/bundle/index.js?x=1#h").href,
                  "file:///demo/bundle/index.js?x=1",
                  "empty ref inherits query");
                expectEqual(
                  new URL("?y=2", "file:///demo/bundle/index.js?x=1#h").href,
                  "file:///demo/bundle/index.js?y=2",
                  "query ref drops hash");
                expectEqual(
                  new URL("#z", "file:///demo/bundle/index.js?x=1#h").href,
                  "file:///demo/bundle/index.js?x=1#z",
                  "hash ref keeps query");
                expectEqual(
                  new URL("..", "file:///demo/bundle/index.js").href,
                  "file:///demo/",
                  "double dot trailing slash");
                expectEqual(
                  new URL("a b.js", "file:///demo/").href,
                  "file:///demo/a%20b.js",
                  "space percent-encoding");
                expectEqual(
                  new URL("sibling.js", new URL("file:///demo/bundle/index.js")).href,
                  "file:///demo/bundle/sibling.js",
                  "URL instance as base");
                expectEqual(
                  new URL("../../x.js", "file:///C:/demo/index.js").href,
                  "file:///C:/x.js",
                  "windows drive root clamp");
                expectEqual(
                  new URL("file://C:/demo/a.js").href,
                  "file:///C:/demo/a.js",
                  "drive letter after authority slashes");
                expectEqual(
                  new URL("file://LOCALHOST/demo/a.js").href,
                  "file:///demo/a.js",
                  "localhost folds to empty host");
                expectEqual(new URL("file:///demo/a.js").origin, "null", "file origin");

                const web = new URL("https://user:pass@EXAMPLE.com:8080/a/../b?x=1&y=2#top");
                expectEqual(web.protocol, "https:", "protocol");
                expectEqual(web.username, "user", "username");
                expectEqual(web.password, "pass", "password");
                expectEqual(web.host, "example.com:8080", "host");
                expectEqual(web.hostname, "example.com", "hostname");
                expectEqual(web.port, "8080", "port");
                expectEqual(web.pathname, "/b", "pathname");
                expectEqual(web.search, "?x=1&y=2", "search");
                expectEqual(web.hash, "#top", "hash");
                expectEqual(web.origin, "https://example.com:8080", "web origin");
                expectEqual(web.searchParams.get("y"), "2", "searchParams.get");
                expectEqual(String(web), web.href, "String(url)");
                expectEqual(web.toString(), web.href, "toString");
                expectEqual(web.toJSON(), web.href, "toJSON");
                if (typeof web.href !== "string" || !(web instanceof URL)) throw new Error("href must be a string property and instanceof URL");

                expectEqual(new URL("data:text/plain,hi").pathname, "text/plain,hi", "opaque pathname");

                const importMetaPath = fileURLToPath(import.meta.url);
                expectEqual(importMetaPath, __filename, "fileURLToPath(import.meta.url) matches __filename");
                expectEqual(new URL("./url-probe.mjs", import.meta.url).href, import.meta.url, "self URL round-trip");

            const samplePath = process.platform === "win32" ? "C:\\dir with space\\file#1.txt" : "/tmp/dir with space/file#1.txt";
            expectEqual(fileURLToPath(pathToFileURL(samplePath)), samplePath, "pathToFileURL round-trip");

                // Invalid URLs and bases must throw JS TypeError that extension code can catch.
                const mustThrow = [
                  () => new URL("../no-base.js"),
                  () => new URL("https://example.com/", "not a url"),
                  () => new URL("http://[::1"),
                  () => fileURLToPath("https://example.com/x"),
                ];
                for (const fn of mustThrow) {
                  let caught = false;
                  try { fn(); } catch (error) { caught = error instanceof TypeError; }
                  if (!caught) throw new Error("expected TypeError from invalid URL/base");
                }
              pi.registerCommand("url-probe", { handler: async () => {} });
            }
            """);

        var factory = await JsExtensionModuleLoader.Instance.LoadAsync(extensionPath);
        Assert.NotNull(factory);
        var extension = await ExtensionLoader.LoadExtensionFromFactory(
            factory!, directory, EventBusController.CreateEventBus(), ExtensionLoader.CreateExtensionRuntime());

        Assert.True(extension.Commands.ContainsKey("url-probe"));
        await extension.Commands["url-probe"].Handler(string.Empty, null!);
    }

    private static string JsonString(string value) => System.Text.Json.JsonSerializer.Serialize(value);

    private static string NewTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "pi-js-ext-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Walk up from the test binary to the upstream examples in the source tree.</summary>
    private static string FindExamplesDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(
                directory.FullName, "src", "Pi.CodingAgent", "Assets", "examples", "extensions-typescript");
            if (File.Exists(Path.Combine(candidate, "hello.ts")))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException(
            "Could not locate src/Pi.CodingAgent/Assets/examples/extensions-typescript from " + AppContext.BaseDirectory);
    }
}
