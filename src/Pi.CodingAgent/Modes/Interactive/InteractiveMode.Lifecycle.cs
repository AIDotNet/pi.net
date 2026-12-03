// ============================================================================
// InteractiveMode — lifecycle, slice 3 of 4f-4m.
//
// Port of interactive-mode.ts's init (L936-1119), run (L1138-1253), the startup
// helpers (L1255-1271 checkForPackageUpdates, L1324-1368 getChangelogForDisplay +
// reportInstallTelemetry, L1410-1422 startup gates, L3784-3795
// showManagedToolStatus, L3174-3177 handleStartupSubmit, L4646-4664
// showPackageUpdateNotification, L1255-1318 tmux query), the key-exit path
// (L4248-4261 handleCtrlC/D), shutdown (L4270-4309), the crash-exit paths
// (L4311-4357), checkShutdownRequested (L4362-4365), the signal handlers
// (L4367-4415) and handleCtrlZ (L4417-4452), plus the parts of setupKeyHandlers
// (L3047-3117) and the clipboard paste family (L3118-3172) that do not belong to
// the command slice.
//
// Seams retired here: InitAsync, CheckShutdownRequested, HandleRightClickPaste.
// New seams (retire in the command slice 4f-4m-4 unless noted):
//   SetupEditorSubmitHandler (the L3179-3375 submit if-chain) → 4f-4m-4
//   SetupCommandKeyHandlers (command-family editor actions)   → 4f-4m-4
//   ShowDoubleEscapeSelector (double-escape → tree/user-message selector) → 4f-4m-4
//   MaybeWarnAboutAnthropicSubscriptionAuth                   → 4f-4m-4
//   TakeUnnotifiedCrashForWarning (crash-log take flow)       → 4f-4m-5
//   RecordCrashForUi (crash-log record flow)                  → 4f-4m-5
// ============================================================================

using System.Globalization;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pi.Ai.Models;
using Pi.Ai.Types;
using Pi.CodingAgent.Core;
using Pi.CodingAgent.Core.Extensions;
using Pi.CodingAgent.Core.Extensions.Types;
using Pi.CodingAgent.Modes.Interactive.Components;
using Pi.CodingAgent.Utils.Image;
using Pi.CodingAgent.Utils;
using Pi.Tui;
using Pi.Tui.Components;

namespace Pi.CodingAgent.Modes.Interactive;

public partial class InteractiveMode
{
    private static bool IsOfflineEnv()
    {
        var value = Environment.GetEnvironmentVariable("PI_OFFLINE");
        return value == "1"
            || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- init (L936-1119)

    internal async Task InitAsync()
    {
        if (_isInitialized)
        {
            return;
        }

        RegisterSignalHandlers();

        // Load changelogs (only show new entries, skip for resumed sessions)
        _changelogMarkdown = GetChangelogForDisplay();
        _extensionChangelogUpdates = GetExtensionChangelogUpdates();

        // Fullscreen 画在备用屏：这里打印到 stdout 会在退出后残留在 shell 里；全屏改到头部显示（#11508，`7391dbb0f`）。
        if (_ui.Mode != TuiMode.Fullscreen)
        {
            var modelScopeNotice = GetModelScopeNotice();
            if (modelScopeNotice is not null) Console.WriteLine(modelScopeNotice);
        }

        // Keep one component tree and remount it when changing renderers.
        RenderWidgets(); // Initialize with default spacer
        var viewport = ChatViewportFactory.CreateChatViewport(new ChatViewportOptions
        {
            Document = _documentContainer,
            PendingMessages = _pendingMessagesContainer,
            Status = _statusContainer,
            WidgetsAbove = _widgetContainerAbove,
            Editor = _editorContainer,
            WidgetsBelow = _widgetContainerBelow,
            Footer = _footerContainer,
            Scrollbar = SettingsManager.GetFullscreenScrollbar(),
            ScrollbarTrackStyle = text => ThemeRuntime.Current.Fg("scrollbarTrack", text),
            ScrollbarThumbStyle = text => ThemeRuntime.Current.Fg("scrollbarThumb", text),
        });
        _transcriptScrollView = viewport.Transcript;
        _fullscreenLayoutRoot = viewport.Root;
        MountInteractiveTui(_renderer,
        [
            _documentContainer,
            _pendingMessagesContainer,
            _statusContainer,
            _widgetContainerAbove,
            _editorContainer,
            _widgetContainerBelow,
            _footerContainer,
        ]);

        // Accept text while startup completes, but only enable interrupt, exit, and submission feedback.
        _defaultEditor.OnAction("app.clear", HandleCtrlC);
        _defaultEditor.OnCtrlD = HandleCtrlD;
        _defaultEditor.OnSubmit = HandleStartupSubmit;
        _ui.SetFocus(_editor);

        // Start the UI before initializing extensions so session_start handlers can use interactive dialogs
        // 外部 SIGTSTP（kill -TSTP）与 Ctrl+Z 一样先恢复终端（#12272）。
        _ui.SetSuspendSignalHandler(HandleCtrlZ);
        _ui.Start();
        _isInitialized = true;
        _programStatus.Report();
        EnsurePngTranscoder();

        _themeController.ApplyFromSettings();
        // The header and startup notices bake theme colors into their text, so build them once the terminal
        // reported its colors. This ends at the terminal's DA1 reply, or after 100 ms if it answers nothing.
        await _themeController.WaitForTerminalColorsAsync().ConfigureAwait(true);

        // Add header with keybindings from config (unless silenced)
        if (ShouldShowStartupHeader())
        {
            var showDetails = ShouldShowStartupDetails();
            // Built on demand so the header follows theme changes. The logo's first line carries the version,
            // its second line the first line of key hints. Terminals that cannot render the logo get a
            // "Pi vX" line instead, with the key hints below it.
            var showLogo = PiLogo.SupportsLogo();
            string WithLogo(string hints)
            {
                if (!showLogo)
                {
                    return $"{PiLogo.Wordmark()} {ThemeRuntime.Current.Fg("dim", $"v{Config.Version}")}\n{hints}";
                }

                var (top, bottom) = PiLogo.LogoLines();
                return $"{top} {ThemeRuntime.Current.Fg("dim", $"v{Config.Version}")}\n{bottom} {hints}";
            }

            static string Hint(string keybinding, string description) => KeybindingHints.KeyHint(keybinding, description);
            static string RawHint(string key, string description) => KeybindingHints.RawKeyHint(key, description);

            string ExpandedInstructions() => string.Join("\n",
                Hint("app.interrupt", "to interrupt"),
                Hint("app.clear", "to clear"),
                RawHint($"{KeybindingHints.KeyText("app.clear")} twice", "to exit"),
                Hint("app.exit", "to exit (empty)"),
                Hint("app.suspend", "to suspend"),
                KeybindingHints.KeyHint("tui.editor.deleteToLineEnd", "to delete to end"),
                Hint("app.thinking.cycle", "to cycle thinking level"),
                RawHint(
                    $"{KeybindingHints.KeyText("app.model.cycleForward")}/{KeybindingHints.KeyText("app.model.cycleBackward")}",
                    "to cycle models"),
                Hint("app.model.select", "to select model"),
                Hint("app.tools.expand", "to expand tools"),
                Hint("app.thinking.toggle", "to expand thinking"),
                Hint("app.editor.external", "for external editor"),
                RawHint("/", "for commands"),
                RawHint("!", "to run bash"),
                RawHint("!!", "to run bash (no context)"),
                Hint("app.message.followUp", "to queue follow-up"),
                Hint("app.message.dequeue", "to edit all queued messages"),
                Hint("app.clipboard.pasteImage", "to paste files on macOS, images, or text"),
                RawHint("drop files", "to attach"));

            string CompactInstructions() => string.Join(
                ThemeRuntime.Current.Fg("muted", " · "),
                Hint("app.interrupt", "interrupt"),
                RawHint($"{KeybindingHints.KeyText("app.clear")}/{KeybindingHints.KeyText("app.exit")}", "clear/exit"),
                RawHint("/", "commands"),
                RawHint("!", "bash"),
                Hint("app.tools.expand", "more"));

            string CompactOnboarding() => ThemeRuntime.Current.Fg(
                "dim",
                $"Press {KeybindingHints.KeyText("app.tools.expand")} to show full startup help{(showDetails ? " and loaded resources" : "")}.");

            string Onboarding() =>
                ThemeRuntime.Current.Fg("dim", "Pi can explain its own features and look up its docs. Ask it how to use or extend Pi.");

            var header = new BuiltInHeader(
                () => $"{WithLogo(CompactInstructions())}\n{CompactOnboarding()}\n\n{Onboarding()}",
                () => $"{WithLogo(ExpandedInstructions())}\n\n{Onboarding()}",
                GetStartupExpansionState(),
                1,
                0);
            if (showLogo)
            {
                header.OnLogoClick = (column, row) => EasterEggPlayer.PlayPiLogo3d(_renderer, column, row);
            }

            _builtInHeader = header;

            // Setup UI layout
            _headerContainer.AddChild(new Spacer(1));
            _headerContainer.AddChild(_builtInHeader);
            _headerContainer.AddChild(new Spacer(1));
        }
        else
        {
            // Minimal header when silenced
            _builtInHeader = new Pi.Tui.Components.Text("", 0, 0);
            _headerContainer.AddChild(_builtInHeader);
        }

        // 全屏模式下头部才需要这条提示；常规模式在启动时已经打到 stdout 了。
        if (_ui.Mode == TuiMode.Fullscreen) ShowFullscreenModelScopeNotice();
        _ui.RequestRender();

        // Ensure fd and rg are available after mounting the TUI (downloads if missing, adds to PATH via getBinDir)
        // so slow downloads do not make startup appear frozen.
        // Both are needed: fd for autocomplete, rg for grep tool and bash commands.
        var fdTask = ToolsManager.EnsureToolAsync("fd", ShowManagedToolStatus);
        var rgTask = ToolsManager.EnsureToolAsync("rg", ShowManagedToolStatus);
        await Task.WhenAll(fdTask, rgTask).ConfigureAwait(true);
        _fdPath = fdTask.Result;

        // Enable the remaining input handlers only after managed-tool setup completes.
        SetupKeyHandlers();
        SetupEditorSubmitHandler();
        _ui.RequestRender();

        // Initialize extensions first so resources are shown before messages
        await RebindCurrentSessionAsync().ConfigureAwait(true);

        // Render initial messages AFTER showing loaded resources
        RenderInitialMessages();

        // Set up theme file watcher
        ThemeRuntime.OnThemeChange(() =>
        {
            _ui.Invalidate();
            UpdateEditorBorderColor();
            _ui.RequestRender();
        });

        // Set up git branch watcher (uses provider instead of footer)
        _footerDataProvider.OnBranchChange(() => _ui.RequestRender());

        // Initialize available provider count for footer display
        UpdateAvailableProviderCount();

        // Flush the completed startup state before loading the remaining syntax grammars.
        _ui.RenderNow();
        _ = SyntaxHighlight.LoadAllLanguagesAsync().ContinueWith(t =>
        {
            if (!_isInitialized)
            {
                return;
            }

            _ui.Invalidate();
            _ui.RequestRender();
        });
    }

    // ---------------------------------------------------------------- startup gates (L1410-1422)

    internal bool GetStartupExpansionState() => _options.Verbose == true || _toolOutputExpanded;

    /// <summary>Startup header (logo, version, key hints). Hidden only by quietStartup: true.</summary>
    internal bool ShouldShowStartupHeader() =>
        _options.Verbose == true || SettingsManager.GetQuietStartup() != "true";

    /// <summary>Startup details (model scope, loaded resources). Hidden by quietStartup: true or "header".</summary>
    internal bool ShouldShowStartupDetails() =>
        _options.Verbose == true || SettingsManager.GetQuietStartup() == "false";

    /// <summary>模型 scope 的启动提示；没有 scope 或启动详情被隐藏时为 null。对应 TS <c>getModelScopeNotice()</c>。</summary>
    internal string? GetModelScopeNotice()
        => FormatModelScopeNotice(Session.ScopedModels, ShouldShowStartupDetails());

    /// <summary>纯格式化助手（便于测试）：scope 列表 + 循环键提示，带主题色。</summary>
    internal static string? FormatModelScopeNotice(
        IReadOnlyList<ScopedModel> scopedModels,
        bool showDetails,
        Func<string, IReadOnlyList<string>>? getKeys = null)
    {
        if (scopedModels.Count == 0 || !showDetails) return null;
        var modelList = string.Join(", ", scopedModels.Select(sm =>
            $"{sm.Model.Id}{(sm.ThinkingLevel is { } level ? $":{ThinkingLevelText.ToText(level)}" : "")}"));
        var cycleKeys = (getKeys ?? (id => GlobalKeybindings.Get().GetKeys(id).ToList()))("app.model.cycleForward");
        var cycleHint = cycleKeys.Count > 0
            ? ThemeRuntime.Current.Fg(
                "muted",
                $" ({KeybindingHints.FormatKeyText(string.Join("/", cycleKeys), new KeyTextFormatOptions { Capitalize = true })} to cycle)")
            : "";
        return ThemeRuntime.Current.Fg("dim", $"Model scope: {modelList}{cycleHint}");
    }

    /// <summary>全屏时把提示挂到头部（而不是打到 shell）。对应 TS <c>showFullscreenModelScopeNotice()</c>。</summary>
    internal void ShowFullscreenModelScopeNotice()
    {
        if (GetModelScopeNotice() is null) return;
        _headerContainer.AddChild(new ThemedText(() => GetModelScopeNotice() ?? "", 1, 0));
        _headerContainer.AddChild(new Spacer(1));
    }

    // ---------------------------------------------------------------- changelog / telemetry (L1324-1368)

    internal string? GetChangelogForDisplay()
    {
        // Skip changelog for resumed/continued sessions (already have messages)
        // TS counts `session.state.messages` (the in-memory transcript); the port derives the same
        // observable from the persisted message entries (C-diff C271, same init-time value).
        if (InteractiveModeLifecycle.ShouldSkipChangelog(
                SessionManager.GetEntries().Count(e => e is SessionMessageEntry)))
        {
            return null;
        }

        var lastVersion = SettingsManager.GetLastChangelogVersion();
        var entries = Changelog.ParseChangelog(Config.GetChangelogPath());

        if (InteractiveModeLifecycle.IsFreshInstall(lastVersion))
        {
            // Fresh install - record the version, send telemetry, don't show changelog
            SettingsManager.SetLastChangelogVersion(Config.Version);
            ReportInstallTelemetry(Config.Version);
            return null;
        }

        var newEntries = Changelog.GetNewEntries(entries, lastVersion!);
        if (newEntries is null)
        {
            // Unreadable saved version (#11703): show nothing and record the current one so later
            // updates compare again.
            SettingsManager.SetLastChangelogVersion(Config.Version);
            return null;
        }
        if (newEntries.Count > 0)
        {
            SettingsManager.SetLastChangelogVersion(Config.Version);
            ReportInstallTelemetry(Config.Version);
            return string.Join("\n\n", newEntries.Select(e => Changelog.NormalizeChangelogLinks(e.Content, e)));
        }

        return null;
    }

    /// <summary>
    /// Changelog entries new since the last launch for every extension package that ships one.
    /// Port of <c>getExtensionChangelogUpdates</c> (TS <c>b4b72a351</c>).
    /// </summary>
    internal List<ExtensionChangelogUpdate> GetExtensionChangelogUpdates()
    {
        var updates = new List<ExtensionChangelogUpdate>();

        // Skip changelog for resumed/continued sessions (already have messages).
        if (SessionManager.GetEntries().Count(e => e is SessionMessageEntry) > 0)
        {
            return updates;
        }

        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var extension in Session.ResourceLoader.GetExtensions().Extensions)
        {
            var sourceInfo = extension.SourceInfo;
            if (sourceInfo.Origin != SourceOrigin.Package
                || sourceInfo.BaseDir is null
                || sourceInfo.ChangelogPath is null)
            {
                continue;
            }

            var key = SourceInfos.GetSourcePackageKey(
                new SourcePackageIdentity(sourceInfo.Source, sourceInfo.Scope));
            if (!seenKeys.Add(key))
            {
                continue;
            }

            var package = ReadPackageJsonForChangelog(sourceInfo.BaseDir);
            if (package?.Version is not { } packageVersion)
            {
                continue;
            }

            var lastVersion = SettingsManager.GetExtensionChangelogVersion(key);
            if (lastVersion is null)
            {
                // Fresh install: record the version, don't show a changelog.
                SettingsManager.SetExtensionChangelogVersion(key, packageVersion);
                continue;
            }

            var newEntries = Changelog.GetNewEntries(
                Changelog.ParseChangelog(sourceInfo.ChangelogPath), lastVersion);
            if (newEntries is null)
            {
                // Unreadable saved version (#11703): show nothing and record the current one so later
                // updates compare again.
                SettingsManager.SetExtensionChangelogVersion(key, packageVersion);
                continue;
            }
            if (newEntries.Count == 0)
            {
                continue;
            }

            SettingsManager.SetExtensionChangelogVersion(key, packageVersion);
            var name = package.Name ?? sourceInfo.Source;
            // Prefix each "## [x.y.z]" heading with the package name so entries read like pi's own.
            var markdown = string.Join(
                "\n\n",
                newEntries.Select(entry => HeadingPrefixRegex().Replace(entry.Content, $"## {name} ", 1)))
                .Trim();
            updates.Add(new ExtensionChangelogUpdate(name, packageVersion, markdown));
        }

        return updates;
    }

    /// <summary>TS <c>/^##\s+/</c> without the <c>m</c> flag: only the entry's own leading heading.</summary>
    [GeneratedRegex(@"^##\s+")]
    private static partial Regex HeadingPrefixRegex();

    private sealed record PackageJsonIdentity(string? Name, string? Version);

    private static PackageJsonIdentity? ReadPackageJsonForChangelog(string packageRoot)
    {
        try
        {
            var path = NodePath.Join(packageRoot, "package.json");
            if (!File.Exists(path))
            {
                return null;
            }

            var parsed = System.Text.Json.Nodes.JsonNode.Parse(
                Utils.Text.StripBom(File.ReadAllText(path)));
            if (parsed is not System.Text.Json.Nodes.JsonObject package)
            {
                return null;
            }

            return new PackageJsonIdentity(
                package["name"] is System.Text.Json.Nodes.JsonValue nameValue
                && nameValue.TryGetValue(out string? name)
                    ? name
                    : null,
                package["version"] is System.Text.Json.Nodes.JsonValue versionValue
                && versionValue.TryGetValue(out string? version)
                    ? version
                    : null);
        }
        catch
        {
            return null;
        }
    }

    private void ReportInstallTelemetry(string version)
    {
        if (IsOfflineEnv())
        {
            return;
        }

        if (!Pi.CodingAgent.Core.Telemetry.IsInstallTelemetryEnabled(SettingsManager))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
                using var request = new HttpRequestMessage(HttpMethod.Get, $"https://pi.dev/api/report-install?version={Uri.EscapeDataString(version)}");
                request.Headers.TryAddWithoutValidation("User-Agent", PiUserAgent.GetPiUserAgent(version));
                await client.SendAsync(request).ConfigureAwait(false);
            }
            catch
            {
                // Telemetry failures are silently ignored (TS `.catch(() => undefined)`).
            }
        });
    }

    // ---------------------------------------------------------------- package / tmux checks (L1255-1318)

    /// <summary>
    /// TS <c>checkForPackageUpdates</c> (L1255-1271)：offline 短路，其余路径失败返回空表。
    /// </summary>
    private async Task<IReadOnlyList<string>> CheckForPackageUpdatesAsync()
    {
        if (IsOfflineEnv())
        {
            return [];
        }

        try
        {
            var updates = await Session.ResourceLoader.CheckForAvailableUpdatesAsync().ConfigureAwait(true);
            return updates.Select(update => update.DisplayName).ToArray();
        }
        catch
        {
            return [];
        }
    }

    private async Task<string?> CheckTmuxKeyboardSetupAsync()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TMUX")))
        {
            return null;
        }

        var (extendedKeys, extendedKeysFormat) = (
            await RunTmuxShowAsync("extended-keys").ConfigureAwait(true),
            await RunTmuxShowAsync("extended-keys-format").ConfigureAwait(true));

        return InteractiveModeLifecycle.ResolveTmuxKeyboardWarning(extendedKeys, extendedKeysFormat);
    }

    /// <summary>TS <c>runTmuxShow</c>: query a tmux option with a 2 s timeout; silence on failure.</summary>
    private static async Task<string?> RunTmuxShowAsync(string option)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("tmux", $"show -gv {option}")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = false,
            UseShellExecute = false,
        };
        try
        {
            using var process = System.Diagnostics.Process.Start(psi);
            if (process is null)
            {
                return null;
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var completed = await Task.WhenAny(stdoutTask, Task.Delay(2000)).ConfigureAwait(true);
            if (completed != stdoutTask)
            {
                try
                {
                    process.Kill();
                }
                catch
                {
                    // 超时/沙箱环境下 kill 失败同样沉默。
                }

                return null;
            }

            var stdout = await stdoutTask.ConfigureAwait(true);
            return process.WaitForExit(2000) && process.ExitCode == 0 ? stdout.Trim() : null;
        }
        catch
        {
            return null;
        }
    }

    // ---------------------------------------------------------------- managed tools / startup submit (L3784-3795, L3174-3177)

    internal void ShowManagedToolStatus(ToolStatus status)
    {
        if (!_managedToolStatusStarted)
        {
            _chatContainer.AddChild(new Spacer(1));
            _managedToolStatusStarted = true;
        }

        var message = status.Type == "warning" ? $"Warning: {status.Message}" : status.Message;
        var color = status.Type == "warning" ? "warning" : "dim";
        _chatContainer.AddChild(new ThemedText(() => ThemeRuntime.Current.Fg(color, message), 1, 0));
        _lastStatusSpacer = null;
        _lastStatusText = null;
        _ui.RequestRender();
    }

    internal void HandleStartupSubmit(string text)
    {
        _editor.SetText(text);
        ShowStatus("Startup is still in progress");
    }

    // ---------------------------------------------------------------- package update notification (L4646-4664)

    private void ShowPackageUpdateNotification(IReadOnlyList<string> packages)
    {
        string UpdateInstruction() =>
            ThemeRuntime.Current.Fg("muted", "Package updates are available. Run ")
            + ThemeRuntime.Current.Fg("accent", $"{Config.AppName} update --extensions");
        var packageLines = string.Join("\n", packages.Select(pkg => $"- {pkg}"));

        _chatContainer.AddChild(new Spacer(1));
        _chatContainer.AddChild(new DynamicBorder(text => ThemeRuntime.Current.Fg("warning", text)));
        _chatContainer.AddChild(new ThemedText(
            () =>
                $"{ThemeRuntime.Current.Bold(ThemeRuntime.Current.Fg("warning", "Package Updates Available"))}\n{UpdateInstruction()}\n{ThemeRuntime.Current.Fg("muted", "Packages:")}\n{packageLines}",
            1,
            0));
        _chatContainer.AddChild(new DynamicBorder(text => ThemeRuntime.Current.Fg("warning", text)));
        _ui.RequestRender();
    }

    // ---------------------------------------------------------------- run (L1138-1253)

    /// <summary>Run the interactive mode. This is the main entry point.</summary>
    public async Task RunAsync()
    {
        await InitAsync().ConfigureAwait(true);

        if (!IsOfflineEnv())
        {
            var timeout = new CancellationTokenSource(15_000);
            _ = ModelCatalogRefresh.RefreshAsync(Session.ModelRuntime, timeout.Token)
                .ContinueWith(async t =>
                {
                    try
                    {
                        if (t.Status == TaskStatus.RanToCompletion)
                        {
                            UpdateAvailableProviderCount();
                        }
                    }
                    finally
                    {
                        timeout.Dispose();
                    }
                });
        }

        // Start version check asynchronously
        _ = VersionCheck.CheckForNewPiVersionAsync(Config.Version).ContinueWith(t =>
        {
            if (t.Status == TaskStatus.RanToCompletion && t.Result is { } newRelease)
            {
                ShowNewVersionNotification(newRelease);
            }
        });

        // Check tmux keyboard setup asynchronously
        _ = CheckTmuxKeyboardSetupAsync().ContinueWith(t =>
        {
            if (t.Status == TaskStatus.RanToCompletion && t.Result is { } warning)
            {
                ShowWarning(warning);
            }
        });

        // Start package update check asynchronously
        _ = CheckForPackageUpdatesAsync().ContinueWith(t =>
        {
            // Match TS: a failed background update check does not interrupt startup.
            if (t.Status == TaskStatus.RanToCompletion && t.Result.Count > 0)
            {
                ShowPackageUpdateNotification(t.Result);
            }

            // On Windows, npm can overwrite the shared console title while checking
            // extension package versions. Restore Pi's title after the startup check.
            if (OperatingSystem.IsWindows() && _isInitialized)
            {
                UpdateTerminalTitle();
            }
        });

        // Show startup warnings
        var options = _options;
        foreach (var diagnostic in options.StartupDiagnostics ?? [])
        {
            switch (diagnostic.Type)
            {
                case AgentSessionDiagnosticType.Error:
                    ShowError(diagnostic.Message);
                    break;
                case AgentSessionDiagnosticType.Warning:
                    ShowWarning(diagnostic.Message);
                    break;
                default:
                    ShowStatus(diagnostic.Message);
                    break;
            }
        }

        if (options.MigratedProviders is { Count: > 0 } migratedProviders)
        {
            ShowWarning($"Migrated credentials to auth.json: {string.Join(", ", migratedProviders)}");
        }

        var modelsJsonError = Session.ModelRuntime.GetError();
        if (modelsJsonError is not null)
        {
            ShowError($"models.json error: {modelsJsonError}");
        }

        if (options.ModelFallbackMessage is { } modelFallbackMessage)
        {
            ShowWarning(modelFallbackMessage);
        }

        var crash = TakeUnnotifiedCrashForWarning();
        if (crash is { } unnotified)
        {
            var when = unnotified.Timestamp.LocalDateTime.ToString("G", CultureInfo.CurrentCulture);
            ShowWarning(
                unnotified.Kind == CrashKind.TerminalLost
                    ? $"{Config.AppName} exited on {when} because its terminal went away ({unnotified.Message}). Use /resume to continue that session."
                    : $"{Config.AppName} crashed on {when} ({unnotified.Message}). Run /bug to report it; the crash details are attached automatically.");
        }

        _ = MaybeWarnAboutAnthropicSubscriptionAuthAsync();

        // Process initial messages
        if (options.InitialMessage is { } initialMessage)
        {
            try
            {
                await Session.PromptAsync(initialMessage, new PromptOptions { Images = options.InitialImages }).ConfigureAwait(true);
            }
            catch (Exception error)
            {
                ShowError(error.Message);
            }
        }

        if (options.InitialMessages is { Count: > 0 } initialMessages)
        {
            foreach (var message in initialMessages)
            {
                try
                {
                    await Session.PromptAsync(message).ConfigureAwait(true);
                }
                catch (Exception error)
                {
                    ShowError(error.Message);
                }
            }
        }

        // Main interactive loop
        while (true)
        {
            var userInput = await GetUserInputAsync().ConfigureAwait(true);
            try
            {
                await Session.PromptAsync(userInput).ConfigureAwait(true);
            }
            catch (Exception error)
            {
                ShowError(error.Message);
            }
        }
    }

    // ---------------------------------------------------------------- key exit path (L4248-4261)

    internal void HandleCtrlC()
    {
        var now = Environment.TickCount64;
        if (now - _lastSigintTime < 500)
        {
            _ = ShutdownAsync();
        }
        else
        {
            ClearEditor();
            _lastSigintTime = now;
        }
    }

    private void HandleCtrlD()
    {
        // Only called when editor is empty (enforced by CustomEditor)
        _ = ShutdownAsync();
    }

    // ---------------------------------------------------------------- shutdown (L4270-4309)

    /// <summary>
    /// Gracefully shutdown the agent. Stops the TUI before emitting shutdown events so extension
    /// UI cleanup cannot repaint the final frame while the process is exiting.
    /// </summary>
    private async Task ShutdownAsync(bool fromSignal = false)
    {
        if (_isShuttingDown)
        {
            return;
        }

        _isShuttingDown = true;
        // Keep signal handlers registered until terminal cleanup has completed.

        if (fromSignal)
        {
            // Signal-triggered shutdown (SIGTERM/SIGHUP). Emit extension cleanup (session_shutdown)
            // BEFORE touching the terminal — see the TS note on #4144.
            await _runtimeHost.DisposeAsync().ConfigureAwait(true);
            _themeController.DisableAutoSync();
            await _ui.Terminal.DrainInputAsync(1000).ConfigureAwait(true);
            Stop();
            Environment.Exit(0);
        }

        // Interactive quit (Ctrl+D, Ctrl+C, /quit, extension shutdown()). Stop the TUI before
        // emitting shutdown events. Drain any in-flight Kitty key release events before stopping
        // (prevents escape sequences leaking to the parent shell over slow SSH).
        _themeController.DisableAutoSync();
        await _ui.Terminal.DrainInputAsync(1000).ConfigureAwait(true);

        Stop();
        await _runtimeHost.DisposeAsync().ConfigureAwait(true);

        // OSC 7577：用户正常退出时清除终端里登记的恢复命令；信号退出（上方分支）保留。
        _programResume?.Clear();

        var sessionFile = SessionManager.GetSessionFile();
        var resumeCommand = InteractiveModeLifecycle.FormatResumeCommand(
            isTty: !Console.IsOutputRedirected,
            isPersisted: SessionManager.IsPersisted(),
            sessionFile: sessionFile,
            sessionFileExists: sessionFile is not null && File.Exists(sessionFile),
            customSessionDir: SessionManager.GetCustomSessionDir(),
            sessionDir: SessionManager.GetSessionDir(),
            sessionId: SessionManager.GetSessionId(),
            appName: Config.AppName);
        if (resumeCommand is not null)
        {
            // 命令单独一行，方便三击选中（#12237）。
            Console.Write($"{Chalk.Dim("To resume this session:")}\n{resumeCommand}\n");
        }

        Environment.Exit(0);
    }

    // ---------------------------------------------------------------- crash exits (L4311-4357)

    private bool _terminalLost;

    /// <summary>
    /// 终端消失后收尾（见 <see cref="InteractiveModeModule.IsDeadTerminalError"/>）：没有输出可显示、
    /// 也没有输入会到达，继续运行只会留下无人可及的进程。与信号退出一样结算会话并发出
    /// <c>session_shutdown</c>，让被中止的回合落盘、扩展停止工作，但不写终端。退出码 129，
    /// 最多等 <see cref="TerminalLostExitTimeoutMs"/>。
    /// </summary>
    private void HandleTerminalLost(Exception error)
    {
        if (_terminalLost) return;
        _terminalLost = true;
        void Exit()
        {
            // dispose 只负责开始杀掉运行中的 `!` 命令（见 shutdown()）。
            Shell.KillTrackedDetachedChildren();
            Environment.Exit(129);
        }
        _ = Task.Delay(TerminalLostExitTimeoutMs).ContinueWith(_ => Exit(), TaskScheduler.Default);
        if (_isShuttingDown) return;
        _isShuttingDown = true;
        RecordCrashForUi(CrashKind.TerminalLost, error);
        Shell.KillTrackedDetachedChildren();
        _ = _runtimeHost.DisposeAsync().ContinueWith(_ => Exit(), TaskScheduler.Default);
    }

    /// <summary>终端消失后会话清理最多允许的时长：没人会来按 Ctrl+C 或关窗口。</summary>
    private const int TerminalLostExitTimeoutMs = 5_000;

    /// <summary>
    /// Last-resort handler for uncaught exceptions. Unlike <see cref="EmergencyTerminalExit"/>, the
    /// terminal is still alive here, so <c>ui.stop()</c> restores cooked mode, the cursor, and
    /// disables bracketed paste / Kitty / modifyOtherKeys sequences.
    /// </summary>
    private void UncaughtCrash(Exception error)
    {
        // 终端消失不是 pi 的缺陷：不恢复终端；记录原因并有限度地收尾。
        if (InteractiveModeSupport.IsDeadTerminalError(error))
        {
            HandleTerminalLost(error);
            return;
        }

        if (_isShuttingDown)
        {
            Environment.Exit(1);
        }

        _isShuttingDown = true;
        try
        {
            UnregisterSignalHandlers();
        }
        catch
        {
        }

        try
        {
            Shell.KillTrackedDetachedChildren();
        }
        catch
        {
        }

        try
        {
            _ui.Stop();
        }
        catch
        {
        }

        Console.Error.WriteLine($"{Config.AppName} exiting due to uncaughtException:");
        Console.Error.WriteLine(error);
        var extensionHint = GetCrashExtensionHintForUi(error);
        if (extensionHint is not null)
        {
            Console.Error.WriteLine($"\n{extensionHint}");
        }

        if (RecordCrashForUi(CrashKind.UncaughtException, error))
        {
            Console.Error.WriteLine(
                $"\n{InteractiveModeDiagnostics.CrashReportInstructions(SessionManager.GetSessionFile() is not null)}");
        }

        Environment.Exit(1);
    }

    // ---------------------------------------------------------------- shutdown check (L4362-4365)

    /// <summary>Check if shutdown was requested and perform shutdown if so.</summary>
    internal void CheckShutdownRequested()
    {
        if (!_shutdownRequested)
        {
            return;
        }

        _ = ShutdownAsync();
    }

    // ---------------------------------------------------------------- signal handlers (L4367-4415)

    /// <summary>Test seam: the private registration path, for idempotency checks.</summary>
    internal void RegisterSignalHandlersForTests() => RegisterSignalHandlers();

    private void RegisterSignalHandlers()
    {
        UnregisterSignalHandlers();

        // Windows 的控制台宿主退出不发信号；.NET 把控制台关闭映射为 SIGHUP，与 POSIX 同路径（上游 1.8.0）。
        RegisterPosixSignal(PosixSignal.SIGHUP);
        RegisterPosixSignal(PosixSignal.SIGTERM);

        // TS also wires stdin/stdout/stderr stream error handlers that convert dead-terminal EIO
        // into EmergencyTerminalExit. .NET has no per-stream error events; the dead-terminal
        // conversion happens in UncaughtCrash, which the AppDomain handler below feeds.

        // Restore the terminal before the process dies on any uncaught throw.
        void UncaughtHandler(object? sender, UnhandledExceptionEventArgs args) =>
            UncaughtCrash((Exception)args.ExceptionObject);
        AppDomain.CurrentDomain.UnhandledException += UncaughtHandler;
        _signalCleanupHandlers.Add(() => AppDomain.CurrentDomain.UnhandledException -= UncaughtHandler);
    }

    /// <summary>TS <c>process.prependListener(signal, handler)</c> for graceful signal shutdown.</summary>
    private void RegisterPosixSignal(PosixSignal signal)
    {
        // Windows 把控制台关闭映射为 SIGHUP（.NET 的 PosixSignalRegistration 支持），
        // 与 POSIX 共用同一条收尾路径（上游 1.8.0，见 #12317）。
        var registration = PosixSignalRegistration.Create(signal, context =>
        {
            // SIGHUP no longer hard-exits: graceful shutdown emits session_shutdown first, then
            // attempts terminal restore (see #4144, #5080).
            Shell.KillTrackedDetachedChildren();
            _ = ShutdownAsync(fromSignal: true);
        });
        _signalCleanupHandlers.Add(registration.Dispose);
    }

    // ---------------------------------------------------------------- suspend (L4417-4452)

    internal void HandleCtrlZ()
    {
        if (OperatingSystem.IsWindows())
        {
            ShowStatus("Suspend to background is not supported on Windows");
            return;
        }

        // Keep the event loop alive while suspended (TS uses a long setInterval; .NET uses a timer).
        using var suspendKeepAlive = new Timer(_ => { }, null, 1 << 30, Timeout.Infinite);

        // Ignore SIGINT while suspended so Ctrl+C in the terminal does not kill the backgrounded
        // process. The handler is removed on resume.
        using var ignoreSigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, _ => { });

        // Set up handler to restore TUI when resumed
        using var sigcont = PosixSignalRegistration.Create(PosixSignal.SIGCONT, _ =>
        {
            _ui.Start();
            _ui.RequestRender(true);
        });

        try
        {
            // Stop the TUI (restore terminal to normal mode)
            _ui.Stop();

            // Send SIGTSTP to process group (pid=0 means all processes in group)
            KillProcessGroup(20 /* SIGTSTP */);
        }
        catch (Exception)
        {
            throw;
        }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int sig);

    private static void KillProcessGroup(int signal)
    {
        if (kill(0, signal) != 0)
        {
            throw new InvalidOperationException($"kill(0, {signal}) failed with errno {Marshal.GetLastWin32Error()}");
        }
    }

    // ---------------------------------------------------------------- key handlers (L3047-3117, partial)

    /// <summary>
    /// Set up handlers on defaultEditor — they use <c>editor</c> for text access so they work
    /// correctly regardless of which editor is active. The command-family actions land with 4f-4m-4
    /// (see <see cref="SetupCommandKeyHandlers"/>).
    /// </summary>
    private void SetupKeyHandlers()
    {
        _defaultEditor.OnEscape = () =>
        {
            if (Session.IsStreaming)
            {
                RestoreQueuedMessagesToEditor(abort: true);
            }
            else if (Session.IsBashRunning)
            {
                Session.AbortBash();
            }
            else if (_isBashMode)
            {
                _editor.SetText("");
                _isBashMode = false;
                UpdateEditorBorderColor();
            }
            else if (string.IsNullOrWhiteSpace(_editor.GetText()))
            {
                // Double-escape with empty editor triggers /tree, /fork, or nothing based on setting
                var action = SettingsManager.GetDoubleEscapeAction();
                if (action != "none")
                {
                    var now = Environment.TickCount64;
                    if (now - _lastEscapeTime < 500)
                    {
                        ShowDoubleEscapeSelector(action);
                        _lastEscapeTime = 0;
                    }
                    else
                    {
                        _lastEscapeTime = now;
                    }
                }
            }
        };

        // Register app action handlers available this slice
        _defaultEditor.OnAction("app.clear", HandleCtrlC);
        _defaultEditor.OnCtrlD = HandleCtrlD;
        _defaultEditor.OnAction("app.suspend", HandleCtrlZ);

        // Command-family actions (4f-4m-4): thinking/model cycles, selectors, message actions.
        SetupCommandKeyHandlers();

        _defaultEditor.OnChange = text =>
        {
            var wasBashMode = _isBashMode;
            _isBashMode = text.TrimStart().StartsWith('!');
            if (wasBashMode != _isBashMode)
            {
                UpdateEditorBorderColor();
            }
        };

        // Handle clipboard paste (triggered on Ctrl+V). Copied files use their original paths,
        // images are attached via temporary files, and plain text is the final fallback.
        _defaultEditor.OnPasteImage = () => _ = HandleClipboardPasteAsync();
    }

    /// <summary>
    /// TS <c>handleClipboardPaste</c> (L3132-3172): clipboard file paths (quoted in bash mode),
    /// then an image written to a temp file, then plain text — inserted at the cursor with
    /// separator-aware spacing.
    /// </summary>
    private async Task HandleClipboardPasteAsync()
    {
        try
        {
            var filePaths = await Clipboard.ReadClipboardFilePathsAsync().ConfigureAwait(true);
            if (filePaths is not null)
            {
                if (filePaths.Any(filePath => ControlCharacterRegex().IsMatch(filePath)))
                {
                    throw new InvalidOperationException("Clipboard file path contains control characters");
                }

                var paths = _isBashMode
                    ? string.Join(" ", filePaths.Select(InteractiveModeSupport.QuoteIfNeeded))
                    : string.Join("\n", filePaths);
                var cursor = _editor.GetCursor();
                var currentLine = _editor.GetText().Split('\n');
                var line = cursor.Line < currentLine.Length ? currentLine[cursor.Line] : "";
                var characterBeforeCursor = cursor.Col > 0 && cursor.Col <= line.Length ? line[cursor.Col - 1].ToString() : "";
                var characterAfterCursor = cursor.Col < line.Length ? line[cursor.Col].ToString() : "";
                var leadingSpace = characterBeforeCursor.Length > 0 && !WhitespaceRegex().IsMatch(characterBeforeCursor) ? " " : "";
                var trailingSpace = characterAfterCursor.Length > 0 && !WhitespaceRegex().IsMatch(characterAfterCursor) ? " " : "";
                _editor.InsertTextAtCursor($"{leadingSpace}{paths}{trailingSpace}");
                _ui.RequestRender();
                return;
            }

            var image = await ClipboardImageApi.ReadClipboardImageAsync().ConfigureAwait(true);
            if (image is not null)
            {
                var tmpDir = Path.GetTempPath();
                var ext = ClipboardImageApi.ExtensionForImageMimeType(image.MimeType) ?? "png";
                var fileName = $"pi-clipboard-{Guid.NewGuid():D}.{ext}";
                var filePath = Path.Combine(tmpDir, fileName);
                File.WriteAllBytes(filePath, image.Bytes);

                _editor.InsertTextAtCursor(filePath);
                _ui.RequestRender();
                return;
            }

            var text = await Clipboard.ReadClipboardTextAsync().ConfigureAwait(true);
            if (!string.IsNullOrEmpty(text))
            {
                _editor.InsertTextAtCursor(text);
                _ui.RequestRender();
            }
        }
        catch (Exception error)
        {
            ShowError($"Failed to paste from clipboard: {error.Message}");
        }
    }

    [GeneratedRegex(@"\p{Cc}")]
    private static partial Regex ControlCharacterRegex();

    [GeneratedRegex(@"\s")]
    private static partial Regex WhitespaceRegex();

    // ---------------------------------------------------------------- clipboard (L3118-3172)

    private async Task HandleRightClickPasteAsync()
    {
        var target = _renderer.GetFocusedComponent();
        if (target is null)
        {
            return;
        }

        try
        {
            var text = await Clipboard.ReadClipboardTextAsync().ConfigureAwait(true);
            if (string.IsNullOrEmpty(text) || _renderer.GetFocusedComponent() != target)
            {
                return;
            }

            target.HandleInput($"\x1b[200~{text}\x1b[201~");
            _ui.RequestRender();
        }
        catch
        {
            // Silently ignore clipboard errors (may not have permission, etc.)
        }
    }

    // ---------------------------------------------------------------- seams

    /// <summary>
    /// TS <c>setupKeyHandlers</c>' command-family actions (L3082-3101). The selector actions
    /// (model/tree/fork/resume) and the debug TUI handler land with the 4f-4m-4 tail slice — see
    /// <see cref="SetupSelectorKeyHandlers"/> and <see cref="HandleDebugCommandForUi"/>.
    /// </summary>
    private void SetupCommandKeyHandlers()
    {
        _defaultEditor.OnAction("app.thinking.cycle", CycleThinkingLevel);
        _defaultEditor.OnAction("app.model.cycleForward", () => _ = CycleModelAsync("forward"));
        _defaultEditor.OnAction("app.model.cycleBackward", () => _ = CycleModelAsync("backward"));

        _defaultEditor.OnAction("app.tools.expand", ToggleToolOutputExpansion);
        _defaultEditor.OnAction("app.thinking.toggle", ToggleThinkingBlockVisibility);
        _defaultEditor.OnAction("app.message.copy", () => _ = HandleCopyCommandAsync(flashConfirmation: true, preferSelection: true));
        _defaultEditor.OnAction("app.message.followUp", () => _ = HandleFollowUpAsync());
        _defaultEditor.OnAction("app.message.dequeue", HandleDequeue);

        _defaultEditor.OnAction("app.session.new", () => _ = HandleClearCommandAsync());
        _defaultEditor.OnAction("app.model.select", () => ShowModelSelector());
        _defaultEditor.OnAction("app.session.fork", () => ShowUserMessageSelector());
        _defaultEditor.OnAction("app.session.resume", () => ShowSessionSelector());
        _ui.OnDebug = HandleDebugCommand;
        SetupTreeKeyHandlers();
    }

    /// <summary>TS <c>setupKeyHandlers</c> 的树动作（L3099）。</summary>
    private void SetupTreeKeyHandlers()
    {
        _defaultEditor.OnAction("app.session.tree", () => ShowTreeSelector());
    }

    // ---------------------------------------------------------------- selectors / clear / debug

    /// <summary>TS <c>showModelSelector</c> (L5321-5355).</summary>
    internal void ShowModelSelector(string? initialSearchInput = null)
    {
        ShowSelector(done =>
        {
            async Task SelectModelAsync(ModelSpec model, bool persist)
            {
                try
                {
                    await Session.SetModelAsync(model, new ModelMutationOptions { Persist = persist }).ConfigureAwait(true);
                    UpdateAvailableProviderCount();
                    _footer.Invalidate();
                    UpdateEditorBorderColor();
                    done();
                    ShowStatus(persist ? $"Default model: {model.Provider}/{model.Id}" : $"Model: {model.Id}");
                    _ = MaybeWarnAboutAnthropicSubscriptionAuthAsync(model);
                }
                catch (Exception error)
                {
                    done();
                    ShowError(error.Message);
                }
            }

            var defaultProvider = SettingsManager.GetDefaultProvider();
            var defaultModel = SettingsManager.GetDefaultModel();
            var selector = new ModelSelectorComponent(
                _ui,
                Session.Model,
                Session.ModelRuntime,
                [.. Session.ScopedModels.Select(sm => new ModelSelectorComponent.ScopedModelItem
                {
                    Model = sm.Model,
                    ThinkingLevel = sm.ThinkingLevel is { } scopedLevel
                        ? Pi.Ai.Types.ThinkingLevelText.ToText(scopedLevel)
                        : null,
                })],
                model => _ = SelectModelAsync(model, persist: false),
                () =>
                {
                    done();
                    _ui.RequestRender();
                },
                initialSearchInput,
                model => _ = SelectModelAsync(model, persist: true),
                defaultProvider is not null && defaultModel is not null
                    ? new ModelSelectorComponent.DefaultModelReference { Provider = defaultProvider, Id = defaultModel }
                    : null);
            return (selector, selector, () => selector.Dispose());
        });
    }

    /// <summary>TS <c>handleClearCommand</c> (L6899-6912).</summary>
    internal async Task HandleClearCommandAsync()
    {
        ClearStatusIndicator();
        try
        {
            var result = await _runtimeHost.NewSessionAsync().ConfigureAwait(true);
            if (result.Cancelled)
            {
                return;
            }

            _chatContainer.AddChild(new Spacer(1));
            _chatContainer.AddChild(new ThemedText(() => ThemeRuntime.Current.Fg("accent", "✓ New session started"), 1, 1));
            _ui.RequestRender();
        }
        catch (Exception error)
        {
            await HandleFatalRuntimeErrorAsync("Failed to create session", error).ConfigureAwait(true);
        }
    }

    /// <summary>TS <c>handleFatalRuntimeError</c> (L2109-2123): report, record, restore terminal, exit.</summary>
    private async Task HandleFatalRuntimeErrorAsync(string prefix, Exception error)
    {
        ShowError($"{prefix}: {error.Message}");
        var extensionHint = GetCrashExtensionHintForUi(error);
        if (extensionHint is not null)
        {
            _chatContainer.AddChild(new ThemedText(
                () => ThemeRuntime.Current.Fg("warning", extensionHint), _outputPad, 0));
        }

        if (RecordCrashForUi(CrashKind.FatalError, error))
        {
            var instructions = InteractiveModeDiagnostics.CrashReportInstructions(SessionManager.GetSessionFile() is not null);
            _chatContainer.AddChild(new ThemedText(
                () => ThemeRuntime.Current.Fg("muted", instructions), _outputPad, 0));
        }

        // TS stopThemeWatcher(): the theme watcher dies with the process here; the port's watcher
        // lifecycle is owned by the ThemeRuntime seams and needs no explicit stop on the fatal path.
        Stop("transcript");
        Environment.Exit(1);
    }

    /// <summary>TS <c>handleDebugCommand</c> (L6914-6945).</summary>
    internal void HandleDebugCommand()
    {
        var width = _ui.Terminal.Columns;
        var height = _ui.Terminal.Rows;
        var allLines = _ui.Render(width);

        var debugLogPath = Config.GetDebugLogPath();
        var debugParts = new List<string>
        {
            $"Debug output at {NowIso()}",
            $"Terminal: {width}x{height}",
            $"Total lines: {allLines.Length}",
            "",
            "=== All rendered lines with visible widths ===",
        };
        debugParts.AddRange(allLines.Select((line, index) =>
            $"[{index}] (w={UnicodeWidth.VisibleWidth(line)}) {JsonSerializer.Serialize(line)}"));
        debugParts.Add("");
        debugParts.Add("=== Agent messages (JSONL) ===");
        debugParts.AddRange(Session.Messages.Select(message => JsonSerializer.Serialize(
            message,
            AotJson.Configure(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))));
        debugParts.Add("");
        var debugData = string.Join("\n", debugParts);

        Directory.CreateDirectory(Path.GetDirectoryName(debugLogPath)!);
        File.WriteAllText(debugLogPath, debugData);

        _chatContainer.AddChild(new Spacer(1));
        _chatContainer.AddChild(new ThemedText(
            () => $"{ThemeRuntime.Current.Fg("accent", "✓ Debug log written")}\n{ThemeRuntime.Current.Fg("muted", debugLogPath)}",
            1,
            1));
        _ui.RequestRender();
    }

    // ---------------------------------------------------------------- /name (L6641-6664)

    /// <summary>TS <c>handleNameCommand</c> (L6641-6664).</summary>
    internal void HandleNameCommand(string text)
    {
        var name = Regex.Replace(text, @"^/name\s*", "").Trim();
        if (name.Length == 0)
        {
            var currentName = SessionManager.GetSessionName();
            if (currentName is not null)
            {
                _chatContainer.AddChild(new Spacer(1));
                _chatContainer.AddChild(new ThemedText(
                    () => ThemeRuntime.Current.Fg("dim", $"Session name: {currentName}"), 1, 0));
            }
            else
            {
                ShowWarning("Usage: /name <name>");
            }

            _ui.RequestRender();
            return;
        }

        Session.SetSessionName(name);
        var sessionName = SessionManager.GetSessionName();
        if (sessionName != name)
        {
            ShowWarning(
                $"Session name was normalized from {JsonSerializer.Serialize(name)} to {JsonSerializer.Serialize(sessionName)}");
        }

        _chatContainer.AddChild(new Spacer(1));
        var displayName = sessionName ?? name;
        _chatContainer.AddChild(new ThemedText(
            () => ThemeRuntime.Current.Fg("dim", $"Session name set: {displayName}"), 1, 0));
        _ui.RequestRender();
    }

    // ---------------------------------------------------------------- fork / resume selectors (L5479-5515, L5687-5765, L2609-2622, L2746-2752)

    /// <summary>TS <c>showUserMessageSelector</c> (L5479-5515).</summary>
    internal void ShowUserMessageSelector()
    {
        var userMessages = Session.GetUserMessagesForForking();

        if (userMessages.Count == 0)
        {
            ShowStatus("No messages to fork from");
            return;
        }

        var initialSelectedId = userMessages[^1].EntryId;

        ShowSelector(done =>
        {
            var selector = new UserMessageSelectorComponent(
                [.. userMessages.Select(m => new UserMessageItem(m.EntryId, m.Text))],
                async entryId =>
                {
                    done();
                    try
                    {
                        var result = await _runtimeHost.ForkAsync(entryId).ConfigureAwait(true);
                        if (result.Cancelled)
                        {
                            _ui.RequestRender();
                            return;
                        }

                        _editor.SetText(result.SelectedText ?? "");
                        ShowStatus("Forked to new session");
                    }
                    catch (Exception error)
                    {
                        ShowError(error.Message);
                    }
                },
                () =>
                {
                    done();
                    _ui.RequestRender();
                },
                initialSelectedId);
            return (selector, selector.GetMessageList(), null);
        });
    }

    /// <summary>TS <c>showSessionSelector</c> (L5687-5728).</summary>
    internal void ShowSessionSelector()
    {
        ShowSelector(done =>
        {
            var selector = new SessionSelectorComponent(
                (onProgress, signal) => SessionManager.ListAsync(
                    SessionManager.GetCwd(),
                    SessionManager.GetCustomSessionDir(),
                    onProgress,
                    signal),
                (onProgress, signal) => SessionManager.GetCustomSessionDir() is { } sessionDir
                    ? SessionManager.ListAllAsync(sessionDir, onProgress, signal)
                    : SessionManager.ListAllAsync(onProgress: onProgress, signal: signal),
                sessionPath =>
                {
                    done();
                    _ = HandleResumeSessionAsync(sessionPath);
                },
                () =>
                {
                    done();
                    _ui.RequestRender();
                },
                () => _ = ShutdownAsync(),
                () => _ui.RequestRender(),
                new SessionSelectorComponent.Options
                {
                    RenameSession = async (sessionFilePath, nextName) =>
                    {
                        var next = (nextName ?? "").Trim();
                        if (next.Length == 0)
                        {
                            return;
                        }

                        var mgr = SessionManager.Open(sessionFilePath);
                        mgr.AppendSessionInfo(next);
                        await Task.CompletedTask.ConfigureAwait(true);
                    },
                    ShowRenameHint = true,
                    Keybindings = _keybindings,
                },
                SessionManager.GetSessionFile());
            return (selector, selector, null);
        });
    }

    /// <summary>TS <c>handleResumeSession</c> (L5730-5765).</summary>
    internal async Task<bool> HandleResumeSessionAsync(string sessionPath, SwitchSessionOptions? options = null)
    {
        ClearStatusIndicator();
        try
        {
            var result = await _runtimeHost.SwitchSessionAsync(sessionPath, new SwitchSessionRuntimeOptions
            {
                WithSession = options?.WithSession,
                ProjectTrustContextFactory = CreateProjectTrustContext,
            }).ConfigureAwait(true);
            if (result.Cancelled)
            {
                return true;
            }

            ShowStatus("Resumed session");
            return false;
        }
        catch (MissingSessionCwdException error)
        {
            var choice = await PromptForMissingSessionCwdAsync(error).ConfigureAwait(true);
            switch (choice)
            {
                case SessionCwd.MissingSessionCwdChoice.Continue:
                {
                    var result = await _runtimeHost.SwitchSessionAsync(sessionPath, new SwitchSessionRuntimeOptions
                    {
                        CwdOverride = error.Issue.FallbackCwd,
                        WithSession = options?.WithSession,
                        ProjectTrustContextFactory = CreateProjectTrustContext,
                    }).ConfigureAwait(true);
                    if (!result.Cancelled)
                    {
                        ShowStatus($"Resumed session in {error.Issue.FallbackCwd}");
                    }

                    return result.Cancelled;
                }
                case SessionCwd.MissingSessionCwdChoice.Fork:
                    return await SwitchToForkedSessionAsync(sessionPath, error.Issue.FallbackCwd).ConfigureAwait(true);
                default:
                    ShowStatus("Resume cancelled");
                    return true;
            }
        }
        catch (Exception error)
        {
            await HandleFatalRuntimeErrorAsync("Failed to resume session", error).ConfigureAwait(true);
            return true;
        }
    }

    /// <summary>
    /// 上游 1.5.1 #11975 <c>promptForMissingSessionCwd</c>：continue / fork / cancel 三选一选择器，
    /// 按被选标签回查 choice（cancel / 取消返回 null）。
    /// </summary>
    private async Task<SessionCwd.MissingSessionCwdChoice?> PromptForMissingSessionCwdAsync(MissingSessionCwdException error)
    {
        var options = SessionCwd.GetMissingSessionCwdOptions(error.Issue);
        var label = await ShowExtensionSelectorAsync(
            SessionCwd.FormatMissingSessionCwdPrompt(error.Issue),
            options.Select(o => o.Label).ToList()).ConfigureAwait(true);
        return options.FirstOrDefault(o => o.Label == label)?.Value;
    }

    /// <summary>
    /// 上游 1.5.1 #11975 <c>switchToForkedSession</c>：把记录 cwd 已丢失的会话 fork 成新会话 ID 并切换；
    /// 扩展否决切换时删除刚创建的 fork 副本，取消后不留残留。
    /// </summary>
    /// <returns>是否被取消（true 表示 cancelled）。</returns>
    private async Task<bool> SwitchToForkedSessionAsync(string sourcePath, string cwd, SwitchSessionOptions? options = null)
    {
        var fork = SessionManager.ForkFrom(sourcePath, cwd, SessionManagerForTests.GetCustomSessionDir());
        var forkPath = fork.GetSessionFile()!;
        var result = await _runtimeHost.SwitchSessionAsync(forkPath, new SwitchSessionRuntimeOptions
        {
            WithSession = options?.WithSession,
            ProjectTrustContextFactory = CreateProjectTrustContext,
        }).ConfigureAwait(true);
        if (result.Cancelled)
        {
            try
            {
                if (File.Exists(forkPath))
                {
                    File.Delete(forkPath);
                }
            }
            catch (IOException)
            {
                // best-effort：取消后不留副本，删除失败不改变取消结论。
            }

            return true;
        }

        ShowStatus($"Forked into new session {fork.GetSessionId()} in {cwd}");
        return false;
    }

    /// <summary>TS <c>createProjectTrustContext</c> (L2609-2622): TUI-mode trust context over the extension dialogs.</summary>
    internal ProjectTrustContext CreateProjectTrustContext(string cwd)
    {
        var ui = CreateExtensionUIContext();
        return new ProjectTrustContext
        {
            Cwd = cwd,
            Mode = "tui",
            HasUI = true,
            Ui = ui,
        };
    }

    /// <summary>TS <c>createExtensionUIContext()</c> (L2624-2666): the interactive UI surface for extensions.</summary>
    internal IExtensionUIContext CreateExtensionUIContext() => new ExtensionUIContextImplementation(this);

    /// <summary>TS <c>setWorkingMessage(message?)</c>: stage the message and live-update a working indicator.</summary>
    internal void SetWorkingMessage(string? message = null)
    {
        _workingMessage = message ?? DefaultWorkingMessage;
        if (_activeStatusIndicator?.Kind == StatusIndicatorKind.Working)
        {
            _activeStatusIndicator.SetMessage(_workingMessage);
        }
    }

    internal void SetEditorText(string text) => _editor.SetText(text);

    internal string GetEditorText() => _editor.GetText();

    /// <summary>TS <c>ui.addAutocompleteProvider</c> (L2650-2653): register a wrapper and rebuild.</summary>
    internal void AddAutocompleteProvider(AutocompleteProviderFactory factory)
    {
        _autocompleteProviderWrappers.Add(factory);
        SetupAutocompleteProvider();
    }

    // ---------------------------------------------------------------- tree selector (L5538-5685)

    /// <summary>TS <c>showTreeSelector</c> (L5538-5685).</summary>
    internal void ShowTreeSelector(string? initialSelectedId = null)
    {
        var tree = SessionManager.GetTree();
        var realLeafId = SessionManager.GetLeafId();
        var initialFilterMode = SettingsManager.GetTreeFilterMode();

        if (tree.Count == 0)
        {
            ShowStatus("No entries in session");
            return;
        }

        ShowSelector(done =>
        {
            var selector = new TreeSelectorComponent(
                tree,
                realLeafId,
                _ui.Terminal.Rows,
                entryId => _ = HandleTreeSelectionAsync(entryId, done),
                () =>
                {
                    done();
                    _ui.RequestRender();
                },
                (entryId, label) =>
                {
                    SessionManager.AppendLabelChange(entryId, label);
                    _ui.RequestRender();
                },
                initialSelectedId,
                initialFilterMode);
            selector.OnCopy = async text =>
            {
                if (string.IsNullOrEmpty(text))
                {
                    ShowError("Selected entry has no text to copy");
                    return;
                }

                try
                {
                    await Clipboard.CopyToClipboardAsync(text).ConfigureAwait(true);
                    ShowStatus("Copied selected message to clipboard");
                }
                catch (Exception error)
                {
                    ShowError(error.Message);
                }
            };
            return (selector, selector, null);
        });
    }

    /// <summary>TS <c>showTreeSelector</c> 的 onSelect 回调体（L5553-5659）。</summary>
    private async Task HandleTreeSelectionAsync(string entryId, Action done)
    {
        // 选中当前叶是空操作，除非它是用户/自定义消息：那会把叶子移到父节点。
        var entry = SessionManager.GetEntry(entryId);
        if (entryId == SessionManager.GetLeafId()
            && entry is not null
            && AgentSession.ResolveTreeNavigationLeaf(entry, entryId).NewLeafId == entryId)
        {
            done();
            ShowStatus("Already at this point");
            return;
        }

        // Ask about summarization
        done(); // Close selector first

        // Loop until user makes a complete choice or cancels to tree
        var wantsSummary = false;
        string? customInstructions = null;

        // Check if we should skip the prompt (user preference to always default to no summary)
        if (!SettingsManager.GetBranchSummarySkipPrompt())
        {
            while (true)
            {
                var summaryChoice = await ShowExtensionSelectorAsync(
                    "Summarize branch?",
                    ["No summary", "Summarize", "Summarize with custom prompt"]).ConfigureAwait(true);

                if (summaryChoice is null)
                {
                    // User pressed escape - re-show tree selector with same selection
                    ShowTreeSelector(entryId);
                    return;
                }

                wantsSummary = summaryChoice != "No summary";

                if (summaryChoice == "Summarize with custom prompt")
                {
                    customInstructions = await ShowExtensionEditorAsync("Custom summarization instructions").ConfigureAwait(true);
                    if (customInstructions is null)
                    {
                        // User cancelled - loop back to summary selector
                        continue;
                    }
                }

                // User made a complete choice
                break;
            }
        }

        // The user committed to navigating: stop the active response first.
        if (Session.IsStreaming)
        {
            RestoreQueuedMessagesToEditor();
            await Session.AbortAsync().ConfigureAwait(true);
        }

        // Recheck after the dialogs and streaming abort, before replacing another operation's UI.
        if (Session.IsCompacting)
        {
            ShowError("Wait for the current compaction or tree navigation to finish before navigating the session tree.");
            return;
        }

        // Set up escape handler and status indicator if summarizing
        var showingSummaryIndicator = false;
        var originalOnEscape = _defaultEditor.OnEscape;

        if (wantsSummary)
        {
            _defaultEditor.OnEscape = () => Session.AbortBranchSummary();
            _chatContainer.AddChild(new Spacer(1));
            ShowStatusIndicator(new BranchSummaryStatusIndicator(_ui));
            showingSummaryIndicator = true;
            _ui.RequestRender();
        }

        try
        {
            var result = await Session.NavigateTreeAsync(entryId, new AgentSession.NavigateTreeSessionOptions
            {
                Summarize = wantsSummary,
                CustomInstructions = customInstructions,
            }).ConfigureAwait(true);

            if (result.Aborted)
            {
                // Summarization aborted - re-show tree selector with same selection
                ShowStatus("Branch summarization cancelled");
                ShowTreeSelector(entryId);
                return;
            }

            if (result.Cancelled)
            {
                ShowStatus("Navigation cancelled");
                return;
            }

            // Update UI
            _chatContainer.Clear();
            RenderInitialMessages();
            if (result.EditorText is not null && string.IsNullOrWhiteSpace(_editor.GetText()))
            {
                _editor.SetText(result.EditorText);
            }

            ShowStatus("Navigated to selected point");
            _ = FlushCompactionQueueAsync(willRetry: false);
        }
        catch (Exception error)
        {
            ShowError(error.Message);
        }
        finally
        {
            if (showingSummaryIndicator)
            {
                ClearStatusIndicator(StatusIndicatorKind.BranchSummary);
            }

            _defaultEditor.OnEscape = originalOnEscape;
        }
    }

    /// <summary>
    /// TS <c>ui.pasteToEditor</c> (L2646): feed the text through the editor as a bracketed paste,
    /// exactly what the right-click paste path does.
    /// </summary>
    internal void PasteToEditor(string text) =>
        _editor.HandleInput($"\x1b[200~{text}\x1b[201~");

    /// <summary>The interactive-mode UI surface handed to extensions and the trust flow.</summary>
    private sealed class ExtensionUIContextImplementation(InteractiveMode owner) : IExtensionUIContext
    {
        public Task<string?> Select(string title, IReadOnlyList<string> options, ExtensionUIDialogOptions? opts = null) =>
            owner.ShowExtensionSelectorAsync(title, options, opts);

        public Task<bool> Confirm(string title, string message, ExtensionUIDialogOptions? opts = null) =>
            owner.ShowExtensionConfirmAsync(title, message, opts);

        public Task<string?> Input(string title, string? placeholder = null, ExtensionUIDialogOptions? opts = null) =>
            owner.ShowExtensionInputAsync(title, placeholder, opts);

        public void Notify(string message, string? type = null) => owner.ShowExtensionNotify(message, type);

        public Action OnTerminalInput(TerminalInputHandler handler) => owner.AddExtensionTerminalInputListener(handler);

        public void SetStatus(string key, string? text) => owner.SetExtensionStatus(key, text);

        public void SetWorkingMessage(string? message = null) => owner.SetWorkingMessage(message);

        public void SetWorkingVisible(bool visible) => owner.SetWorkingVisible(visible);

        public void SetWorkingIndicator(WorkingIndicatorOptions? options = null) => owner.SetWorkingIndicator(options);

        public void SetHiddenThinkingLabel(string? label = null) => owner.SetHiddenThinkingLabel(label);

        public void SetWidget(string key, IReadOnlyList<string>? content, ExtensionWidgetOptions? options = null) =>
            owner.SetExtensionWidget(key, content, options);

        public void SetWidget(string key, Func<ITui, Theme, IComponent>? factory, ExtensionWidgetOptions? options = null) =>
            owner.SetExtensionWidget(key, factory, options);

        public void SetFooter(Func<ITui, Theme, IReadonlyFooterDataProvider, IComponent>? factory) =>
            owner.SetExtensionFooter(factory);

        public void SetHeader(Func<ITui, Theme, IComponent>? factory) => owner.SetExtensionHeader(factory);

        public void SetTitle(string title) => owner.UiForTests.Terminal.SetTitle(title);

        /// <summary>TS <c>ui.custom&lt;T&gt;</c> 的同步工厂半支（L2946-3010）。</summary>
        public Task<T> Custom<T>(
            Func<ITui, Theme, Core.KeybindingsManager, Action<T>, IComponent> factory,
            ExtensionCustomOptions? options = null) =>
            owner.ShowExtensionCustomAsync<T>(
                (tui, theme, keybindings, done) => Task.FromResult(factory(tui, theme, keybindings, done)),
                options);

        /// <summary>TS <c>ui.custom&lt;T&gt;</c> 的异步工厂半支（L2946-3010）。</summary>
        public Task<T> CustomAsync<T>(
            Func<ITui, Theme, Core.KeybindingsManager, Action<T>, Task<IComponent>> factory,
            ExtensionCustomOptions? options = null) =>
            owner.ShowExtensionCustomAsync<T>(factory, options);

        public void PasteToEditor(string text) => owner.PasteToEditor(text);

        public void SetEditorText(string text) => owner.SetEditorText(text);

        public string GetEditorText() => owner.GetEditorText();

        public Task<string?> Editor(string title, string? prefill = null) =>
            owner.ShowExtensionEditorAsync(title, prefill);

        public void AddAutocompleteProvider(AutocompleteProviderFactory factory) =>
            owner.AddAutocompleteProvider(factory);

        public void SetEditorComponent(EditorFactory? factory) => owner.SetCustomEditorComponent(factory);

        /// <summary>TS <c>ui.getEditorComponent</c> (L2655): the stored custom-editor factory.</summary>
        public EditorFactory? GetEditorComponent() => owner._editorComponentFactory;

        public Theme Theme => ThemeRuntime.Current;

        /// <summary>TS <c>ui.getAllThemes</c> (L2659): the registered themes with their paths.</summary>
        public IReadOnlyList<ThemeInfo> GetAllThemes() => ThemeRuntime.GetAvailableThemesWithPaths();

        /// <summary>TS <c>ui.getTheme</c> (L2660): load a registered theme by name.</summary>
        public Theme? GetTheme(string name) => ThemeRuntime.GetThemeByName(name);

        public SetThemeResult SetTheme(string name)
        {
            var result = owner._themeController.SetThemeName(name);
            if (InteractiveModeExtensions.ShouldPersistThemeName(result.Success, owner.SettingsManager.GetThemeSetting(), name))
            {
                owner.SettingsManager.SetTheme(name);
            }

            return result;
        }

        public SetThemeResult SetTheme(Theme theme)
        {
            owner._themeController.SetThemeInstance(theme);
            return new SetThemeResult(true);
        }

        public bool GetToolsExpanded() => owner.ToolOutputExpandedForTests;

        public void SetToolsExpanded(bool expanded) => owner.SetToolsExpanded(expanded);
    }

    // ---------------------------------------------------------------- command methods (L4454-4591, L6610-6639)

    /// <summary>TS <c>handleFollowUp</c> (L4454-4484).</summary>
    internal async Task HandleFollowUpAsync()
    {
        // TS reads `editor.getExpandedText?.() ?? editor.getText()`; the optional expansion API is
        // not part of the editor port yet, so the getText fallback is the only path.
        var text = _editor.GetText().Trim();
        if (text.Length == 0)
        {
            return;
        }

        // Queue input during compaction (extension commands execute immediately)
        if (Session.IsCompacting)
        {
            if (IsExtensionCommand(text))
            {
                _editor.AddToHistory(text);
                _editor.SetText("");
                await Session.PromptAsync(text).ConfigureAwait(true);
            }
            else
            {
                QueueCompactionMessage(text, CompactionQueueModes.FollowUp);
            }

            return;
        }

        // Alt+Enter queues a follow-up message (waits until agent finishes).
        // This handles extension commands (execute immediately), prompt template expansion, and queueing.
        if (Session.IsStreaming)
        {
            _editor.AddToHistory(text);
            _editor.SetText("");
            await Session.PromptAsync(text, new PromptOptions { StreamingBehavior = "followUp" }).ConfigureAwait(true);
            UpdatePendingMessagesDisplay();
            _ui.RequestRender();
        }
        else if (_editor.OnSubmit is { } onSubmit)
        {
            // If not streaming, Alt+Enter acts like regular Enter (trigger onSubmit)
            _editor.SetText("");
            onSubmit(text);
        }
    }

    /// <summary>TS <c>handleDequeue</c> (L4486-4493).</summary>
    internal void HandleDequeue()
    {
        var restored = RestoreQueuedMessagesToEditor();
        if (restored == 0)
        {
            ShowStatus("No queued messages to restore");
        }
        else
        {
            ShowStatus($"Restored {restored} queued message{(restored > 1 ? "s" : "")} to editor");
        }
    }

    /// <summary>TS <c>cycleThinkingLevel</c> (L4506-4515).</summary>
    internal void CycleThinkingLevel()
    {
        var newLevel = Session.CycleThinkingLevel();
        if (newLevel is null)
        {
            ShowStatus("Current model does not support thinking");
        }
        else
        {
            _footer.Invalidate();
            UpdateEditorBorderColor();
            ShowStatus($"Thinking level: {Pi.Ai.Types.ThinkingLevelText.ToText(newLevel.Value)}");
        }
    }

    /// <summary>TS <c>cycleModel</c> (L4517-4534).</summary>
    internal async Task CycleModelAsync(string direction)
    {
        try
        {
            var result = await Session.CycleModelAsync(direction).ConfigureAwait(true);
            if (result is null)
            {
                var msg = Session.ScopedModels.Count > 0 ? "Only one model in scope" : "Only one model available";
                ShowStatus(msg);
            }
            else
            {
                _footer.Invalidate();
                UpdateEditorBorderColor();
                var thinkingStr = result.Model.Reasoning && result.ThinkingLevel != ThinkingLevel.Off
                    ? $" (thinking: {Pi.Ai.Types.ThinkingLevelText.ToText(result.ThinkingLevel)})"
                    : "";
                ShowStatus($"Switched to {result.Model.Name ?? result.Model.Id}{thinkingStr}");
                _ = MaybeWarnAboutAnthropicSubscriptionAuthAsync(result.Model);
            }
        }
        catch (Exception error)
        {
            ShowError(error.Message);
        }
    }

    /// <summary>TS <c>handleOpenExternalEditor</c> (L4575-4591).</summary>
    internal async Task HandleOpenExternalEditorAsync()
    {
        var editorCommand = SettingsManager.GetExternalEditorCommand();
        var content = _editor.GetText();
        _ui.Stop();
        try
        {
            var result = await ExternalEditor.EditInExternalEditorAsync(new ExternalEditorOptions
            {
                Command = editorCommand,
                Content = content,
            }).ConfigureAwait(true);
            if (result is ExternalEditorResult.Complete complete)
            {
                _editor.SetText(complete.Content);
            }
            else if (result is ExternalEditorResult.Failed failed)
            {
                // TS `6454d07ec`: surface the launcher/exit failure in the status line.
                ShowStatus(failed.Message);
            }
        }
        finally
        {
            _ui.Start();
            _ui.RequestRender(true);
        }
    }

    /// <summary>TS <c>handleCopyCommand</c> (L6610-6639).</summary>
    internal async Task HandleCopyCommandAsync(bool flashConfirmation = false, bool preferSelection = false)
    {
        if (preferSelection
            && _renderer is TuiAltScreen selectionScreen
            && !selectionScreen.GetCopyOnSelect()
            && selectionScreen.HasActiveSelection())
        {
            await selectionScreen.CopyActiveSelectionToClipboardAsync().ConfigureAwait(true);
            return;
        }

        var text = Session.GetLastAssistantText();
        if (string.IsNullOrEmpty(text))
        {
            ShowError("No agent messages to copy yet.");
            return;
        }

        try
        {
            await Clipboard.CopyToClipboardAsync(text).ConfigureAwait(true);
            if (flashConfirmation && _renderer is TuiAltScreen flashScreen)
            {
                flashScreen.Flash("Copied!");
            }
            else
            {
                ShowStatus("Copied last agent message to clipboard");
            }
        }
        catch (Exception error)
        {
            ShowError(error.Message);
        }
    }

    /// <summary>TS double-escape with empty editor: /tree or /fork based on the setting (L3065-3070).</summary>
    internal void ShowDoubleEscapeSelector(string action)
    {
        if (action == "tree")
        {
            ShowTreeSelector();
        }
        else
        {
            ShowUserMessageSelector();
        }
    }

    /// <summary>Test seam: the default-arg path of the anthropic warning check.</summary>
    internal Task MaybeWarnAboutAnthropicSubscriptionAuthForTestsAsync() =>
        MaybeWarnAboutAnthropicSubscriptionAuthAsync();

    /// <summary>TS <c>maybeWarnAboutAnthropicSubscriptionAuth</c> (L5240-5268).</summary>
    private async Task MaybeWarnAboutAnthropicSubscriptionAuthAsync(Pi.Ai.Models.ModelSpec? model = null)
    {
        var warnings = SettingsManager.GetWarnings();
        if (warnings.TryGetPropertyValue("anthropicExtraUsage", out var flag)
            && flag is JsonValue { } jsonValue
            && jsonValue.TryGetValue<bool>(out var enabled)
            && !enabled)
        {
            return;
        }

        if (_anthropicSubscriptionWarningShown)
        {
            return;
        }

        model ??= Session.Model;
        if (model is null || model.Provider != "anthropic")
        {
            return;
        }

        try
        {
            if ((await Session.ModelRuntime.CheckAuthAsync("anthropic").ConfigureAwait(true))?.Type == Pi.Ai.Auth.CredentialKind.OAuth)
            {
                _anthropicSubscriptionWarningShown = true;
                ShowWarning(InteractiveModeSupport.AnthropicSubscriptionAuthWarning);
                return;
            }

            var apiKey = (await Session.ModelRuntime.GetAuthAsync(model.Provider).ConfigureAwait(true))?.Auth?.ApiKey;
            if (!InteractiveModeSupport.IsAnthropicSubscriptionAuthKey(apiKey))
            {
                return;
            }

            _anthropicSubscriptionWarningShown = true;
            ShowWarning(InteractiveModeSupport.AnthropicSubscriptionAuthWarning);
        }
        catch
        {
            // Ignore auth lookup failures for warning-only checks.
        }
    }

    /// <summary>TS <c>takeUnnotifiedCrash()</c>: the newest recent crash, marked as announced.</summary>
    internal (DateTimeOffset Timestamp, string Message, string Kind)? TakeUnnotifiedCrashForWarning(string? path = null)
    {
        var crash = CrashLog.TakeUnnotified(path);
        if (crash is null)
        {
            return null;
        }

        var timestamp = DateTimeOffset.TryParse(crash.Timestamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : DateTimeOffset.UtcNow;
        var message = crash.Members?.TryGetValue("message", out var messageElement) == true
            ? messageElement.GetString() ?? ""
            : "";
        var kind = crash.Members?.TryGetValue("kind", out var kindElement) == true
            ? kindElement.GetString() ?? CrashKind.UncaughtException
            : CrashKind.UncaughtException;
        return (timestamp, message, kind);
    }

    /// <summary>TS instance <c>recordCrash(kind, error)</c>: best-effort persistence; returns whether it recorded.</summary>
    internal bool RecordCrashForUi(string kind, Exception error, string? path = null) =>
        CrashLog.Record(new CrashInput
        {
            Kind = kind,
            Error = error,
            SessionFile = SessionManager.GetSessionFile(),
            Cwd = SessionManager.GetCwd(),
        }, path) is not null;

    /// <summary>
    /// TS <c>this.getCrashExtensionHint(error)</c>: the error stack matched against the loaded
    /// extensions (try/catch upstream — any throw collapses rather than breaking the crash report).
    /// </summary>
    internal string? GetCrashExtensionHintForUi(Exception error)
    {
        try
        {
            return InteractiveModeExtensions.GetCrashExtensionHint(
                error.StackTrace,
                Session.ExtensionRunner.GetExtensionStackMetadata());
        }
        catch
        {
            return null;
        }
    }

    /// <summary>TS <c>showNewVersionNotification</c> (L4620-4644).</summary>
    internal void ShowNewVersionNotification(LatestPiRelease release)
    {
        string UpdateInstruction() =>
            ThemeRuntime.Current.Fg("muted", $"New version {release.Version} is available. Run ")
            + ThemeRuntime.Current.Fg("accent", $"{Config.AppName} update");
        const string changelogUrl = "https://pi.dev/changelog";
        string ChangelogLine()
        {
            var changelogLink = TerminalImage.GetCapabilities().Hyperlinks
                ? TerminalImage.Hyperlink(ThemeRuntime.Current.Fg("accent", changelogUrl), changelogUrl)
                : ThemeRuntime.Current.Fg("accent", changelogUrl);
            return ThemeRuntime.Current.Fg("muted", "Changelog: ") + changelogLink;
        }

        var note = release.Note?.Trim();

        _chatContainer.AddChild(new Spacer(1));
        _chatContainer.AddChild(new DynamicBorder(text => ThemeRuntime.Current.Fg("warning", text)));
        _chatContainer.AddChild(new ThemedText(
            () => $"{ThemeRuntime.Current.Bold(ThemeRuntime.Current.Fg("warning", "Update Available"))}\n{UpdateInstruction()}",
            1,
            0));
        if (!string.IsNullOrEmpty(note))
        {
            _chatContainer.AddChild(new Spacer(1));
            _chatContainer.AddChild(new Markdown(
                note,
                1,
                0,
                GetMarkdownThemeWithSettings(),
                new DefaultTextStyle { Color = text => ThemeRuntime.Current.Fg("muted", text) }));
            _chatContainer.AddChild(new Spacer(1));
        }

        _chatContainer.AddChild(new ThemedText(ChangelogLine, 1, 0));
        _chatContainer.AddChild(new DynamicBorder(text => ThemeRuntime.Current.Fg("warning", text)));
        _ui.RequestRender();
    }
}
