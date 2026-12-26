# 上游 v1.11.0 → v1.12.0 发布说明（delta）

范围：上游 `v1.11.0`(`968e93846`) .. `v1.12.0`(`145f6b3a1`，2026-12-25)。
逐条处置见 [v1.12.0-disposition.md](./v1.12.0-disposition.md)。

本文按 `packages/*/CHANGELOG.md` 的 `## [1.12.0]` 段原文摘录。

## agent（0 条）

（无 1.12.0 条目）

## ai（3 条）

### Added

- Added `@earendil-works/pi-ai/providers/preferred` with `PREFERRED_PROVIDER_IDS`, `isPreferredProvider()` and `compareProviders()` to show preferred providers first, then the rest by name, without loading the model catalog.
- Added optional `verificationUriComplete` to the `device_code` login event (`AuthEvent`): the verification address with the code filled in, for a link or a QR code. The Radius login sets it.

### Changed

- Changed the Google AI Ultra plan's sign-in errors to say "Please sign in again" instead of naming pi's `/login` command, so other apps signing in with the plan can show them, and to read a pasted redirect address with the shared `authorizationCodeFromRedirect()`.

## chord（11 条）

### Breaking Changes

- `@earendil-works/chord/workers/child` is now `@earendil-works/chord/workers`: `processLock`, `processLockState`, the crossing of errors and reload reports, and the comparison of what a worker runs. Import them from there.
- `flushDir` is in `@earendil-works/chord/files` (it was in `@earendil-works/chord/app/files`).
- The build memo (`BuildMemo`, `@earendil-works/chord/surfaces`) keeps base bundles only: `workerBase` is gone with the workers component.

### Added

- `plugins.acceptInstall(accept, ctx)` (`@earendil-works/chord/plugins`, type `AcceptInstall`): an app accepts installs someone else ran (an author's own `npm install` in their folder, which Chord can't see: nothing under `node_modules` is watched). One discovery; for each install top a plugin of it (chosen or excluded) asks an install for, by the bytes that discovery read, `accept(top, sharers, ctx)` judges with every plugin sharing that top as it read them; each top it accepts is credited as `installDependencies` credits (the bytes read count as installed, its chosen sharers and every running facet that bundled from it dirty), then one verify, so the next apply builds them from `node_modules` as it is. The caller's abort or the component's close ends it while a judge runs: no judge starts after it, and the tops credited before it stay credited.
- `packageHashOf(own, top)` (`@earendil-works/chord/plugins`): a `PluginPackage.hash` of `package.json` bytes an app read, to tell whether they are the bytes discovery read.
- `buildFailure(built)` (`@earendil-works/chord/plugins`): the error a load reports for a facet whose build failed, for an app that shows a failed build no host loaded.
- `watchStore(member).subscribe(changed, onFirstFailure?)` (`@earendil-works/chord/react`): a reader that tells loading from failure can ask to re-read `member.value` once if a JSON member fails before its first value. The watch still waits for recovery; `changed` and `useWatch` are unchanged.

### Fixed

- Discovery no longer refuses a plugin whose `node_modules` holds another root's plugins (an app's built-ins installed in a plugin author's folder, as a plugin's own tests run them) as overlapping it: nothing in `node_modules` is part of the plugin around it.
- A plugin no longer shows as changed (`dirty`) with no file edited: a facet whose build copied a file from a folder watched only since another facet that copied from it runs (an installed root's contract, both facets' first sets made in one apply, or a page asked for as a worker starts) is built again at once instead of counting as differing until the next apply.

### Removed

- The app kit: `@earendil-works/chord/app` (`startServer`, `startWorker`, sign-ins, the owner link, device pairing, invites, users, ephemeral login, export and import per address) and `@earendil-works/chord/app/files` (`Files`, `FilesFolder`, `filesFacet`, `copyFiles`, `privateDirectory`, `privateStore`). An app wires Chord's components itself; `test/examples/56-web/start.ts` shows one.
- The workers component: `createWorkers`, `workerMain` and their types. An app runs its worker processes itself, over `host.route` and `createPluginRuntime`.

## codemode（0 条）

（无 1.12.0 条目）

## coding-agent（4 条）

### Changed

- Changed the Radius MCP install description
- Changed the Google AI Ultra plan's expired sign-in and sign-in errors to say "Please sign in again" instead of "Run /login to sign in again"

### Fixed

- Fixed a moderate ReDoS in version range parsing by updating `semver` to 7.8.6 ([GHSA-rfgr-cjwv-66j6](https://github.com/advisories/GHSA-rfgr-cjwv-66j6))
- Fixed the `bash` tool's timeout message for a shell that had already exited counting the shell's run time from after the setup that follows `spawn()` instead of from when `spawn()` returned, so slow setup made a shell that ran `sleep 0.2` report "exited with code 3 after 0 seconds" ([#11613](https://github.com/earendil-works/pi/issues/11613))

## durable（5 条）

### Added

- `ExecutionError.exited` (`{ exitCode, afterMs }`): on a timeout, set when the command's own process had exited before the deadline, so the call was only waiting for output from processes it left running. `NodeExecutionEnv` sets it ([#11613](https://github.com/earendil-works/pi/issues/11613))
- `ToolExecutionApi.caller` (`"model"` or `"tools"`): who made the call, so a tool can do costly work for `structuredOutput` only when a program reads it

### Changed

- The `structuredOutput` of `bash` and `powershell`, which code mode scripts and other calling tools get, holds up to 1 MiB of output (or the tool's `maxBytes`, when higher) instead of the model's last 2,000 lines or 50 KB, as in the coding agent; longer output keeps its start and end around an omission marker. A script that read a file through `base64` got only its end. `truncated` now says whether this value omits output. What the model sees and the progress commits keep their limits. A wrapper that transforms `api.output` must set `api.outputWindow` to `undefined`, as before for skipped text: else programs now get the full output's file, which holds the text before the transform

### Fixed

- Fixed the `bash` and `powershell` tools reporting only "Command timed out after N seconds" for a command whose shell had exited before the timeout, while a background process it started kept writing to its output: the message now adds the shell's exit code and run time, as the coding agent's `bash` tool does, so a command that finished and failed is not taken for a slow one ([#11613](https://github.com/earendil-works/pi/issues/11613))
- Compaction summary requests set no `maxTokens`: they were capped at `0.8 * reserveTokens` (13,107 tokens by default), thinking included, so at `high` or `max` thinking the summary stopped at the limit, compaction failed with "Summarization hit the token limit; the summary is incomplete", and every later message of the conversation failed the same way. The provider now sizes the output from the model's limit and the request's context, as for a turn, and as the coding agent does since [#11036](https://github.com/earendil-works/pi/pull/11036); `reserveTokens` only decides when compaction starts. `SummaryRequest` has no `maxTokens` field ([#13546](https://github.com/earendil-works/pi/issues/13546))

## env（5 条）

### Added

- `exec`'s `timeout` and `aborted` errors carry `exitCode` and `exitedAfterMs` when the command's process had exited before, so only what it left running still wrote to its pipes; `RemoteExecutionEnv` and `DaemonCommandsExecutionEnv` give them as `ExecutionError.exited` on a timeout ([#11613](https://github.com/earendil-works/pi/issues/11613)).

### Changed

- On macOS, `pi-env install` starts the agent through the Pi Roam app when it is installed, so the agent and what it runs have the app's privacy permissions and prompts name Pi Roam (`docs/agent.md`, "Services").

### Fixed

- On Windows the daemon, `ssh` and `ssh-keygen` start without a console window: a Pi worker starting its pi-env daemon no longer opens a terminal window ([#13537](https://github.com/earendil-works/pi/pull/13537)).
- On macOS, kept terminals open under a `TMPDIR` too long for their socket paths (a Nix shell's): the runtime folder is then in the per-user temporary folder, where daemons with the default `TMPDIR` find them too ([#13550](https://github.com/earendil-works/pi/issues/13550)).
- `RemoteExecutionEnv.writeFile` no longer leaves a truncated file when the connection drops or the write is aborted midway: content over 512 KiB is staged in the daemon and written only once all of it arrived (feature `stagedWrite`: `write`'s `stage`, `stageChunk` and `commit`, `docs/protocol.md`); daemons released before it are written to as before ([#13621](https://github.com/earendil-works/pi/issues/13621)).

## mcp（0 条）

（无 1.12.0 条目）

## schema（0 条）

（无 1.12.0 条目）

## telemetry（0 条）

（无 1.12.0 条目）

## tui（0 条）

（无 1.12.0 条目）

## 条目计数

| 包 | 条目 |
|---|---|
| agent | 0 |
| ai | 3 |
| chord | 11 |
| codemode | 0 |
| coding-agent | 4 |
| durable | 5 |
| env | 5 |
| mcp | 0 |
| schema | 0 |
| telemetry | 0 |
| tui | 0 |
| **合计** | **28** |
