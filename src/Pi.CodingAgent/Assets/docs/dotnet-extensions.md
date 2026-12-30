# .NET Extensions

The .NET port loads extensions two ways:

- **TypeScript / JavaScript**, exactly as the upstream guide describes. The host compiles the module
  in-process (Babel on Jint) and executes it, so `~/.pi/agent/extensions/hello.ts` works without a build
  step or a Node install. This covers the upstream extension ecosystem.
- **Compiled C# assemblies** (`.dll`), for extensions written natively against the port's contracts.

`CompositeExtensionModuleLoader` picks between them by file extension. Both kinds live in the same
directories, are discovered the same way, and register against the same `IExtensionApi`.

Extensions execute inside the Pi process with that process's operating-system permissions. They can
read prompts, tool arguments, files, credentials, and session history. Load only trusted extensions.
An extension is not a security boundary.

## JavaScript / TypeScript extensions

The upstream [Extensions](extensions.md) page is the authoritative guide for the API: `pi.on()`,
`registerTool`, `registerCommand`, `ctx.ui`, and the rest. Write the extension the same way you would
for upstream pi and drop it in `.pi/extensions/`.

What the host provides:

| Area | Coverage |
|---|---|
| Compilation | TypeScript (enums, generics, `satisfies`, decorators), TSX/JSX via `__pi_jsx`, ESM in `node_modules`, top-level `await` and dynamic `import()` in `.ts` / `.tsx` / `.js` / `.mjs` / `.jsx` |
| Module resolution | relative paths, `file:` URLs, directory `index.*`, `node_modules` lookup, `package.json` `exports` / `module` / `main`, JSON modules, for both static `import` / `require` and dynamic `import()` |
| Node built-ins | `fs`, `path`, `os`, `process`, `timers`, `url`, `crypto`, `util`, `events`, `child_process`, `buffer`, `module`, `zlib`, `readline` (other `node:*` modules such as `node:perf_hooks` are not bridged) |
| `URL` / `node:url` | Global `URL` and `URLSearchParams`; `new URL(input, base)` with string or `URL` bases, relative `file:` resolution against `import.meta.url`, string `href` property (`toString()` / `toJSON()` / settable `href`); `fileURLToPath` (strings and `URL` instances, host-platform rules) and `pathToFileURL` |
| `@earendil-works/pi-ai` | `Type` (TypeBox-shaped schemas), `StringEnum`, `uuidv7`, `Value` |
| `@earendil-works/pi-coding-agent` | `defineTool`, `getAgentDir`, `withFileMutationQueue`, `keyHint`, `CONFIG_DIR_NAME`, `truncateHead` / `truncateTail` / `formatSize`, `create*Tool(Definition)` |
| `@earendil-works/pi-tui` | `Text`, `Box`, `Container`, `Spacer`, `SettingsList`, `matchesKey`, `Key`, `visibleWidth`, `truncateToWidth` |
| `pi` API | tools, commands, shortcuts, flags, `on()`, `exec`, `sendMessage`, `sendUserMessage`, `appendEntry`, session name/label, active tools, settings, model + thinking level, `pi.events` |
| `ctx` | `cwd`, `mode`, `hasUI`, `model`, `thinkingLevel`, `sessionManager`, `ui.*` (notify / select / confirm / input / editor / status / widget), command-context session actions |

Not bridged yet, and how each behaves:

| API | Behaviour |
|---|---|
| `registerMessageRenderer`, `registerEntryRenderer`, `registerToolRenderer`, `registerMarkdownTransformer` | Degrades to a warning: the extension loads, custom rendering is not applied. |
| `registerProvider`, `unregisterProvider`, `registerVirtualModel`, `registerMcpServer` | Throws. Silently ignoring these would make a user believe a provider is registered. |
| `ctx.ui.custom()` | Throws. The component protocol needs the terminal render loop in the same process. |
| `process.exit()`, `crypto.createHash` | Throws. An extension shares the host process; exiting it would kill the session. |
| `fs.watch`, `fs.watchFile`, `fs.promises.watch` | Throws. There is no background event loop to deliver an event into an idle extension; poll from a command or tool instead. |

Notes that matter when porting an extension:

- **Top-level `await` and dynamic `import()` are supported by the host module loader.** Modules run in an
  `async` wrapper, so bundle entries such as `const register = (await import("./chunk.js")).default` load
  before the default-export factory is read. Dynamic `import()` uses the same resolution rules as static
  `import` and returns a promise for the module namespace (`.default` plus named exports for ESM and
  built-ins; `{ default: module.exports }` interop for plain CommonJS). Failed imports reject their
  promise with the underlying cause (missing file, thrown error, syntax error), so `try { await import(...) } catch`
  and `.catch(...)` behave as expected and load errors report the real failure rather than a parse/module-loader error.
- **Module loading limits.** `.cjs` files are executed as plain CommonJS without Babel, so write `require()`
  there rather than `import()`. Synchronous `require()` of a module that uses top-level `await` from inside
  an already-running async continuation throws (use `await import()` instead), matching Node's refusal to
  `require()` async ESM graphs. Top-level and dynamic-import promises are driven by the same host pump as
  `async` factories, so they can only wait on work the host drives (resolved promises, other modules, timers).
- **Relative `file:` URLs resolve against both string bases and `import.meta.url`.** `import.meta.url` is a
  well-formed `file:` URL (for example `file:///C:/...` on Windows, with percent-encoded path segments), so
  `fileURLToPath(new URL("../src/shared/package-version.js", import.meta.url).href)` resolves relative to the
  importing module's directory on Windows, macOS and Linux. Invalid inputs or invalid bases throw a JavaScript
  `TypeError` that extension `try/catch` can handle. `URL` implements the WHATWG subset for hierarchical and
  opaque URLs, dot-segment folding, Windows drive letters and `localhost` folding; IDNA punycode conversion and
  full IPv4/IPv6 canonicalization are not modelled.
- **Entry loading is not full Node / SDK parity.** Loading an installed package's entry proves its module
  graph evaluated and its default export ran; it does not prove every Node.js or `@earendil-works/*` API the
  package touches later is bridged. Plugins that also rely on unbridged APIs (for example `pi.registerProvider`,
  `ctx.ui.custom()`, native Node addons, or unshimmed Node modules) fail or degrade as described in the tables
  above. Check `GetExtensions().Errors` and the registered tool/command counts, not only package installation.
- **Promises are pumped, not awaited by a loop.** The host settles `async` factories and handlers by
  running Jint's task continuations plus a timer queue it owns. A promise waiting on something the host
  does not drive (a socket, a worker) never settles and is reported as an error rather than hanging.
- **Contexts are scoped to the callback that received them.** A `ctx` captured beyond its handler is
  stale, matching upstream's documented reload/session-replacement rule.
- **No background work.** `setTimeout` fires while a handler is running (the host pumps timers while
  it waits for the handler's promise), but a timer that outlives the handler only runs when the
  extension is next called. Anything that must react between turns has to be a command, a tool or an
  event handler.
- **`create*ToolDefinition()` returns a permissive schema.** The real built-in schema is not marshalled
  to JavaScript yet; execution still runs the host's tool through `ctx.executeTool`.
- **No npm install step.** Packages are resolved from `node_modules` next to the extension. Install them
  the way you would for upstream pi (a `package.json` beside the extension, or `pi install`).

`Assets/examples/extensions-typescript/` holds the upstream examples unchanged and they are loadable as
is — copy one into `.pi/extensions/` to try it.

## Assembly extensions

An assembly contains exactly one public concrete implementation of `IExtensionEntry`; its `Factory` is
the .NET equivalent of a TypeScript extension's default export. `samples/Pi.Sample.Extension` is a
complete, buildable example: one tool, one slash command, a status-line update, and the project file
that keeps Pi's contract assemblies out of the output directory (`ProjectReference Private="false"`).

```bash
dotnet build samples/Pi.Sample.Extension
cp samples/Pi.Sample.Extension/bin/Debug/net10.0/Pi.Sample.Extension.dll .pi/extensions/
```

```csharp
using Pi.CodingAgent.Core.Extensions;

public sealed class HelloExtension : IExtensionEntry
{
    public ExtensionFactory Factory => pi =>
    {
        pi.RegisterCommand("hello", new CommandRegistration
        {
            Description = "Show a greeting",
            Handler = (args, ctx) =>
            {
                ctx.Ui.Notify($"Hello, {(args.Length > 0 ? args : "world")}!", "info");
                return Task.CompletedTask;
            },
        });
        return Task.CompletedTask;
    };
}
```

Assembly extensions resolve their dependencies from their own directory first, then from the host, so
contract assemblies such as `Pi.CodingAgent` stay single-identity. A `package.json` `pi.extensions`
manifest can name assembly entries alongside script entries.

The .NET eval harness has a restricted `compile_dotnet_extension` helper for its generated-extension
scenario. It accepts C# files from the isolated agent extension directory and is not a general-purpose
compiler command for interactive Pi sessions.

## Choosing between them

Use a TypeScript extension when one already exists upstream, or when you want the ecosystem's idioms
(`defineTool`, TUI components, `pi.on`). Use an assembly when the extension needs .NET libraries, must
stay strongly typed against the host contracts, or performs work that should not cross the JSON bridge
per call.
