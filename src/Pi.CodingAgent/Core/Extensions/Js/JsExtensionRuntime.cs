// ============================================================================
// JavaScript extension runtime
// ============================================================================
//
// One runtime per extension entry file:
//
//   engine  → Jint instance that owns the extension's module graph
//   prelude → globals an extension expects (console / process / timers / Buffer)
//   shims   → node:* built-ins and the @earendil-works/* runtime surface
//   modules → CommonJS registry, keyed by resolved path
//
// Loading model: the entry file (and everything it imports) is transpiled from
// TypeScript to CommonJS, with `import()` rewritten to `__pi_dynamic_import` and
// `import.meta` to a module-scoped parameter. Every module runs inside an
// `async function (module, exports, require, __filename, __dirname, __pi_import_meta)`
// wrapper so top-level `await` is legal; the entry module's completion is settled
// before its `exports.default` is read as the extension factory. Dynamic `import()`
// never blocks inside a Jint microtask (Jint's job queue cannot pump re-entrantly);
// it chains promises instead and the outer host entry's pump drives them to settlement.
//
// Threading: a Jint engine is single-threaded. Every entry into JavaScript goes
// through <see cref="gate"/>; a nested host call (JS → C# → JS) re-enters on the
// same thread and is allowed, because `lock` is re-entrant.

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;

namespace Pi.CodingAgent.Core.Extensions.Js;

/// <summary>One module in the extension's CommonJS registry.</summary>
internal sealed class JsModule(string id, string fileName, string directory, ObjectInstance moduleObject)
{
    public string Id { get; } = id;

    public string FileName { get; } = fileName;

    public string Directory { get; } = directory;

    /// <summary>The `{ exports }` object handed to the wrapper; survives cycles and `module.exports = …`.</summary>
    public ObjectInstance ModuleObject { get; } = moduleObject;

    /// <summary>Promise returned by the async module wrapper, or null for JSON modules.</summary>
    public JsValue? Completion { get; set; }

    /// <summary>Whether the module body itself contains top-level await (so it can suspend mid-load).</summary>
    public bool HasTopLevelAwait { get; set; }

    public JsValue Exports { get; set; } = moduleObject.Get("exports");
}

internal sealed class JsExtensionRuntime : IDisposable
{
    private readonly object gate = new();
    private readonly Engine engine;
    private readonly string entryPath;
    private readonly Dictionary<string, JsModule> modules = new(StringComparer.Ordinal);
    private readonly JsExtensionHost host;

    /// <summary>Non-zero while <see cref="Await"/> is on the stack pumping tasks/timers.</summary>
    private int pumpDepth;

    private JsValue importFromModule = JsValue.Undefined;
    private JsValue importValue = JsValue.Undefined;
    private JsValue importRejected = JsValue.Undefined;

    private JsExtensionRuntime(Engine engine, string entryPath, JsExtensionHost host)
    {
        this.engine = engine;
        this.entryPath = entryPath;
        this.host = host;
    }

    /// <summary>Create a runtime for <paramref name="entryPath"/> and load its module graph.</summary>
    internal static JsExtensionRuntime Create(string entryPath, string cwd)
    {
        var fullPath = Path.GetFullPath(entryPath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Cannot find extension module '{entryPath}'.", fullPath);
        }

        var engine = new Engine(options =>
        {
            options.Constraints.StackOverflowGuard = true;
            // An extension handler may legitimately block on a host dialog; the
            // timeout only guards runaway JavaScript (an infinite loop).
            options.TimeoutInterval(TimeSpan.FromMinutes(10));
        });

        var host = new JsExtensionHost(cwd, engine);
        var runtime = new JsExtensionRuntime(engine, fullPath, host);
        host.Invoke = runtime.InvokeCallback;
        runtime.Initialize();
        return runtime;
    }

    private void Initialize()
    {
        // Plain JS object + ClrFunction rather than a CLR Dictionary of delegates:
        // under Native AOT, Jint's reflective IDictionary member lookup and delegate
        // wrapper need code the ILC has no reason to generate, failing every JS extension.
        var hostObject = engine.Evaluate("({})").AsObject();
        hostObject.Set("call", new Jint.Runtime.Interop.ClrFunction(engine, "call", (_, args) =>
        {
            var method = args.Length > 0 ? args[0].AsString() : "";
            var argsJson = args.Length > 1 && !args[1].IsNull() && !args[1].IsUndefined() ? args[1].AsString() : null;
            var raw = host.Call(method, argsJson);
            return raw is null ? JsValue.Null : JsValue.FromObject(engine, raw);
        }));
        hostObject.Set("log", new Jint.Runtime.Interop.ClrFunction(engine, "log", (_, args) =>
        {
            host.Log(args.Length > 0 ? args[0].AsString() : "log", args.Length > 1 ? args[1].AsString() : "");
            return JsValue.Undefined;
        }));
        hostObject.Set("env", new Jint.Runtime.Interop.ClrFunction(engine, "env", (_, _) => JsValue.FromObject(engine, host.EnvironmentJson())));
        hostObject.Set("platform", new Jint.Runtime.Interop.ClrFunction(engine, "platform", (_, _) => JsValue.FromObject(engine, host.Platform())));
        hostObject.Set("cwd", new Jint.Runtime.Interop.ClrFunction(engine, "cwd", (_, _) => JsValue.FromObject(engine, host.Cwd)));
        hostObject.Set("importModule", new Jint.Runtime.Interop.ClrFunction(engine, "importModule", (_, args) =>
            ImportModule(
                args.Length > 0 ? args[0].AsString() : "",
                args.Length > 1 ? args[1].AsString() : host.Cwd)));
        engine.SetValue("__piHost", hostObject);

        engine.Execute("globalThis.__pi_builtins = new Map();");
        engine.Execute(ExtensionRuntimeAssets.ReadText("prelude.js"), "pi:prelude");

        // Node built-ins and the pi-* surface are ordinary modules in the same
        // registry; the shims register themselves while they evaluate.
        engine.Execute(ExtensionRuntimeAssets.ReadText(Path.Combine("shims", "node-builtins.js")), "pi:node-builtins");
        importFromModule = engine.Evaluate("__pi_import_from_module");
        importValue = engine.Evaluate("__pi_import_value");
        importRejected = engine.Evaluate("__pi_import_rejected");
    }

    /// <summary>The extension factory (`export default`), or null when the module exports none.</summary>
    internal JsValue? GetDefaultExport()
    {
        lock (gate)
        {
            var exports = RequireFile(entryPath);
            if (!exports.IsObject())
            {
                return null;
            }

            var value = exports.AsObject().Get("default");
            return value.IsUndefined() || value.IsNull() ? null : value;
        }
    }

    /// <summary>Run the extension factory against <paramref name="api"/>.</summary>
    internal void InvokeFactory(JsValue factory, IExtensionApi api)
    {
        lock (gate)
        {
            // Bound for the lifetime of the extension, not just the factory call:
            // commands, tools and event handlers reach `pi.*` later, and upstream
            // allows that. A reload re-runs the factory and rebinds the new api.
            host.Bind(api);
            var apiObject = engine.Evaluate("__pi_make_api()");
            var result = engine.Call(factory, JsValue.Undefined, [apiObject]);
            Await(result, "extension factory");
        }
    }

    /// <summary>
    /// Invoke a registered JavaScript callback by id, awaiting its promise.
    /// </summary>
    internal JsValue InvokeCallback(string callbackId, params JsValue[] args)
    {
        lock (gate)
        {
            var invoke = engine.Evaluate("__pi_invoke_callback");
            var array = engine.Evaluate("[]").AsArray();
            foreach (var arg in args)
            {
                array.Push(arg);
            }

            var result = engine.Call(invoke, JsValue.Undefined, [JsValue.FromObject(engine, callbackId), array]);
            return Await(result, $"extension callback {callbackId}");
        }
    }

    /// <summary>
    /// Settle a JavaScript value: promises yield to the host's task pump and timer
    /// queue, plain values return as-is.
    /// </summary>
    private JsValue Await(JsValue value, string what)
    {
        if (!value.IsPromise() && (!value.IsObject() || value.AsObject() is not { } instance || !IsThenable(instance)))
        {
            return value;
        }

        pumpDepth++;
        try
        {
            var box = engine.Evaluate("__pi_track()").AsObject();
            engine.Call(box.Get("settle"), box, [value]);

            var stopwatch = Stopwatch.StartNew();
            var idlePasses = 0;
            while (!box.Get("done").AsBoolean())
            {
                var before = engine.Evaluate("__pi_pending_timers()").AsNumber();
                engine.Advanced.ProcessTasks();
                var fired = engine.Evaluate("__pi_fire_timers()").AsNumber();

                if (box.Get("done").AsBoolean())
                {
                    break;
                }

                if (fired == 0 && before == engine.Evaluate("__pi_pending_timers()").AsNumber())
                {
                    idlePasses++;
                }
                else
                {
                    idlePasses = 0;
                }

                if (idlePasses > 5000)
                {
                    throw new InvalidOperationException(
                        $"The {what} returned a promise that never settled. The host settles promises "
                        + "synchronously and cannot wait on external I/O the extension started itself.");
                }

                if (stopwatch.Elapsed > TimeSpan.FromMinutes(10))
                {
                    throw new TimeoutException($"The {what} did not finish within 10 minutes.");
                }
            }

            if (!box.Get("ok").AsBoolean())
            {
                throw RejectionError(box.Get("value"));
            }

            return box.Get("value");
        }
        finally
        {
            pumpDepth--;
        }
    }

    private static InvalidOperationException RejectionError(JsValue error) =>
        error.IsObject() && error.AsObject().HasProperty("message")
            ? new InvalidOperationException(error.AsObject().Get("message").ToString())
            : new InvalidOperationException(error.ToString());

    private static bool IsThenable(ObjectInstance instance)
    {
        var then = instance.Get("then");
        return !then.IsUndefined() && !then.IsNull();
    }

    // ---------------------------------------------------------------- modules

    /// <summary>
    /// CommonJS `require`: built-in shims first, then the pi-* virtual packages,
    /// then the file system (relative and node_modules lookup).
    /// </summary>
    internal JsValue Require(string specifier, string fromDirectory)
    {
        var builtin = ResolveBuiltin(specifier);
        if (builtin is not null)
        {
            return engine.Evaluate($"__pi_builtins.get({JsonSerializer.Serialize(builtin)})");
        }

        var asset = ResolveAsset(specifier);
        if (asset is not null)
        {
            return RequireAsset(asset, specifier);
        }

        return RequireFile(ResolveFile(specifier, fromDirectory));
    }

    private static string? ResolveBuiltin(string specifier)
    {
        var normalized = specifier.StartsWith("node:", StringComparison.Ordinal) ? specifier : "node:" + specifier;
        return normalized switch
        {
            "node:path" or "node:fs" or "node:fs/promises" or "node:os" or "node:process" or "node:timers"
                or "node:timers/promises" or "node:url" or "node:crypto" or "node:util" or "node:events"
                or "node:child_process" or "node:buffer" or "node:module" or "node:zlib" or "node:readline"
                or "node:readline/promises" => normalized,
            _ => null,
        };
    }

    /// <summary>The pi-* packages the host answers for, mapped to their shim file.</summary>
    private static string? ResolveAsset(string specifier) => specifier switch
    {
        "@earendil-works/pi-ai" or "@earendil-works/pi-ai/compat" => Path.Combine("shims", "pi-ai.js"),
        "@earendil-works/pi-coding-agent" => Path.Combine("shims", "pi-coding-agent.js"),
        "@earendil-works/pi-tui" => Path.Combine("shims", "pi-tui.js"),
        _ => null,
    };

    private JsValue RequireAsset(string assetRelativePath, string specifier)
    {
        var id = "asset:" + specifier;
        if (modules.TryGetValue(id, out var cached))
        {
            EnsureCompleted(cached);
            return cached.Exports;
        }

        var path = ExtensionRuntimeAssets.RequirePath(assetRelativePath);
        var moduleObject = engine.Evaluate("({ exports: {} })").AsObject();
        var module = new JsModule(id, path, Path.GetDirectoryName(path)!, moduleObject);
        modules[id] = module;
        try
        {
            module.Completion = Evaluate(module, ExtensionRuntimeAssets.ReadText(assetRelativePath), transpile: false);
            EnsureCompleted(module);
            return module.Exports;
        }
        catch
        {
            modules.Remove(id);
            throw;
        }
    }

    private JsValue RequireFile(string absolutePath)
    {
        var module = StartModule(absolutePath);
        EnsureCompleted(module);
        return module.Exports;
    }

    /// <summary>
    /// Start (or return the already-started) module without waiting for top-level await.
    /// The module enters the registry before its body runs, so a circular `require()`
    /// gets the live, partially filled `exports` object instead of re-executing the module.
    /// </summary>
    private JsModule StartModule(string absolutePath)
    {
        var id = "file:" + absolutePath;
        if (modules.TryGetValue(id, out var cached))
        {
            return cached;
        }

        var moduleObject = engine.Evaluate("({ exports: {} })").AsObject();
        var module = new JsModule(id, absolutePath, Path.GetDirectoryName(absolutePath)!, moduleObject);
        modules[id] = module;
        try
        {
            if (absolutePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                moduleObject.Set("exports", ParseJsonModule(File.ReadAllText(absolutePath)));
                module.Exports = moduleObject.Get("exports");
                return module;
            }

            var source = File.ReadAllText(absolutePath);
            // `.cjs` is CommonJS by definition; everything else goes through Babel with
            // `sourceType: unambiguous`, so TypeScript, ESM inside node_modules and plain
            // CommonJS all take the same path.
            var transpile = !absolutePath.EndsWith(".cjs", StringComparison.OrdinalIgnoreCase);
            module.Completion = Evaluate(module, source, transpile);
            module.Exports = moduleObject.Get("exports");
            return module;
        }
        catch
        {
            // Never cache a module that failed to load: a later import/require would
            // otherwise silently receive the initial empty `exports` object.
            modules.Remove(id);
            throw;
        }
    }

    /// <summary>
    /// Settle a top-level-await module's completion on the current synchronous stack.
    /// Modules without top-level await already finished their body during `Evaluate`.
    /// Waiting is only safe when not already inside a pumped job (`pumpDepth == 0`): Jint's
    /// job queue refuses re-entrant draining, so nested waits would spin without running microtasks.
    /// </summary>
    private void EnsureCompleted(JsModule module)
    {
        if (!module.HasTopLevelAwait || module.Completion is null)
        {
            return;
        }

        if (pumpDepth > 0)
        {
            throw new InvalidOperationException(
                $"Module '{module.FileName}' uses top-level await and cannot be loaded through a synchronous "
                + "require() from inside an asynchronous continuation. Use await import(...) instead.");
        }

        try
        {
            Await(module.Completion, $"module '{module.FileName}'");
        }
        catch
        {
            modules.Remove(module.Id);
            throw;
        }

        module.Exports = module.ModuleObject.Get("exports");
    }

    /// <summary>
    /// Backing implementation of `__pi_dynamic_import(specifier, fromDir)`. Always
    /// returns a promise for the module namespace and never blocks on microtasks, so
    /// it is safe to call from module top-level code, tool handlers or timer callbacks.
    /// Errors are returned as JS promise rejections (never raw CLR exceptions, which
    /// Jint's JS `try/catch` does not intercept).
    /// </summary>
    internal JsValue ImportModule(string specifier, string fromDirectory)
    {
        try
        {
            lock (gate)
            {
                var builtin = ResolveBuiltin(specifier);
                if (builtin is not null)
                {
                    var exports = engine.Evaluate($"__pi_builtins.get({JsonSerializer.Serialize(builtin)})");
                    return engine.Call(importValue, JsValue.Undefined, [exports]);
                }

                var asset = ResolveAsset(specifier);
                if (asset is not null)
                {
                    return engine.Call(importValue, JsValue.Undefined, [RequireAsset(asset, specifier)]);
                }

                var module = StartModule(ResolveFile(specifier, fromDirectory));
                return engine.Call(
                    importFromModule,
                    JsValue.Undefined,
                    [module.ModuleObject, module.Completion ?? JsValue.Undefined]);
            }
        }
        catch (Exception error)
        {
            lock (gate)
            {
                return engine.Call(importRejected, JsValue.Undefined, [error.Message]);
            }
        }
    }

    /// <summary>Evaluate one module inside an async wrapper and return its completion promise.</summary>
    private JsValue Evaluate(JsModule module, string source, bool transpile)
    {
        string code;
        if (transpile)
        {
            (code, module.HasTopLevelAwait) = TypeScriptTranspiler.Transpile(source, module.FileName);
        }
        else
        {
            code = source;
        }

        // `__pi_import_meta` is passed as a wrapper parameter rather than global state,
        // so it stays bound to this module even across top-level await or later dynamic imports.
        // AbsoluteUri produces a WHATWG file: URL (file:///C:/... on Windows, percent-encoded
        // segments) that new URL(rel, import.meta.url) and fileURLToPath both accept.
        var moduleFileUrl = new Uri(Path.GetFullPath(module.FileName)).AbsoluteUri;
        var importMeta = engine.Evaluate(
            $"({{\"url\": {JsonSerializer.Serialize(moduleFileUrl)}}})");

        var wrapped = new StringBuilder(code.Length + 160)
            .Append("(async function (module, exports, require, __filename, __dirname, __pi_import_meta) {\n")
            .Append(code)
            .Append("\n})")
            .ToString();

        JsValue factory;
        try
        {
            factory = engine.Evaluate(wrapped, module.FileName);
        }
        catch (JavaScriptException error)
        {
            throw new InvalidOperationException(
                $"Failed to parse '{module.FileName}': {error.Message}", error);
        }

        var moduleObject = module.ModuleObject;
        var requireFunction = new Jint.Runtime.Interop.ClrFunction(engine, "require", (_, arguments) =>
        {
            var specifier = arguments.Length > 0 ? arguments[0].AsString() : throw new ArgumentException("require() needs a specifier");
            return Require(specifier, module.Directory);
        });

        // `node:module`'s createRequire hands this back to code that cannot use the
        // module-scoped require directly.
        engine.SetValue("__pi_require", requireFunction);

        JsValue completion;
        try
        {
            completion = engine.Call(factory, JsValue.Undefined,
            [
                moduleObject,
                moduleObject.Get("exports"),
                requireFunction,
                JsValue.FromObject(engine, module.FileName),
                JsValue.FromObject(engine, module.Directory),
                importMeta,
            ]);
        }
        catch (JavaScriptException error)
        {
            throw new InvalidOperationException(
                $"Extension module '{module.FileName}' threw while loading: {error.Message}", error);
        }

        // `module.exports = …` replaces the object the wrapper received.
        module.Exports = moduleObject.Get("exports");
        return completion;
    }

    private JsValue ParseJsonModule(string text)
    {
        engine.SetValue("__pi_json_text", text);
        try
        {
            return engine.Evaluate("JSON.parse(__pi_json_text)");
        }
        finally
        {
            engine.SetValue("__pi_json_text", JsValue.Undefined);
        }
    }

    // ------------------------------------------------------------- resolution

    private static string ResolveFile(string specifier, string fromDirectory)
    {
        if (specifier.StartsWith('.') || Path.IsPathRooted(specifier) || specifier.StartsWith("file:", StringComparison.Ordinal))
        {
            var candidate = specifier.StartsWith("file:", StringComparison.Ordinal)
                ? new Uri(specifier).LocalPath
                : Path.GetFullPath(Path.Combine(fromDirectory, specifier));
            return ResolvePath(candidate)
                ?? throw new FileNotFoundException(
                    $"Cannot find module '{specifier}' imported from '{fromDirectory}'.", candidate);
        }

        // node_modules lookup, walking up from the importing directory.
        var directory = new DirectoryInfo(fromDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "node_modules", specifier);
            var resolved = ResolvePath(candidate);
            if (resolved is not null)
            {
                return resolved;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException(
            $"Cannot find module '{specifier}' imported from '{fromDirectory}'. The JavaScript extension host "
            + "provides node:* built-ins and the @earendil-works/* runtime, and resolves other packages from "
            + "node_modules next to the extension.");
    }

    /// <summary>Resolve a path to a file: exact, with an extension, or a directory entry.</summary>
    private static string? ResolvePath(string candidate)
    {
        if (File.Exists(candidate))
        {
            return Path.GetFullPath(candidate);
        }

        foreach (var extension in (string[])[".ts", ".tsx", ".js", ".mjs", ".cjs", ".json"])
        {
            if (File.Exists(candidate + extension))
            {
                return Path.GetFullPath(candidate + extension);
            }
        }

        if (!Directory.Exists(candidate))
        {
            return null;
        }

        var packageJson = Path.Combine(candidate, "package.json");
        if (File.Exists(packageJson))
        {
            var entry = ReadPackageEntry(packageJson);
            if (entry is not null)
            {
                var resolved = ResolvePath(Path.Combine(candidate, entry));
                if (resolved is not null)
                {
                    return resolved;
                }
            }
        }

        foreach (var extension in (string[])[".ts", ".tsx", ".js", ".mjs", ".cjs", ".json"])
        {
            var index = Path.Combine(candidate, "index" + extension);
            if (File.Exists(index))
            {
                return Path.GetFullPath(index);
            }
        }

        return null;
    }

    /// <summary>Read `exports` / `module` / `main` from a package.json, CommonJS first.</summary>
    private static string? ReadPackageEntry(string packageJsonPath)
    {
        try
        {
            var manifest = JsonNode.Parse(File.ReadAllText(packageJsonPath)) as JsonObject;
            if (manifest is null)
            {
                return null;
            }

            if (manifest["exports"] is JsonValue exportValue && exportValue.TryGetValue<string>(out var direct))
            {
                return direct;
            }

            if (manifest["exports"] is JsonObject exports)
            {
                var root = exports["."] ?? exports;
                if (root is JsonValue rootValue && rootValue.TryGetValue<string>(out var rootPath))
                {
                    return rootPath;
                }

                if (root is JsonObject conditions)
                {
                    foreach (var condition in (string[])["require", "import", "default"])
                    {
                        if (conditions[condition] is JsonValue value && value.TryGetValue<string>(out var path))
                        {
                            return path;
                        }
                    }
                }
            }

            foreach (var field in (string[])["module", "main"])
            {
                if (manifest[field] is JsonValue value && value.TryGetValue<string>(out var path))
                {
                    return path;
                }
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }

    public void Dispose() => host.Dispose();
}
