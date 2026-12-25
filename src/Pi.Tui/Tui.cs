using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Pi.Tui;

/// <summary>Component interface - all components must implement this (port of <c>tui.ts</c>'s <c>Component</c>).</summary>
public interface IComponent
{
    /// <summary>Render the component to lines for the given viewport width.</summary>
    string[] Render(int width);

    /// <summary>Optional handler for keyboard input when the component has focus.</summary>
    void HandleInput(string data)
    {
    }

    /// <summary>
    /// 聚焦时是否截获全屏视口键（<c>tui.altScreen.*</c> 的滚动与提示符跳转）：true 表示这些键交给本组件，
    /// 不再滚动转录，与聚焦的 overlay 一致。缺省 false。对应 TS <c>Component.capturesViewportInput</c>（`3bae85274`）。
    /// </summary>
    bool CapturesViewportInput => false;

    /// <summary>
    /// Optional handler for normalized mouse events. Returning null means "not interested"; a result
    /// with <see cref="TuiMouseEventResult.Handled"/>, <see cref="TuiMouseEventResult.Capture"/> or
    /// <see cref="TuiMouseEventResult.Focus"/> set makes the event stop propagating.
    /// </summary>
    TuiMouseEventResult? HandleMouse(TuiMouseEvent @event) => null;

    /// <summary>If true, the component receives key release events (Kitty protocol). Default false.</summary>
    bool WantsKeyRelease => false;

    /// <summary>Invalidate any cached rendering state.</summary>
    void Invalidate()
    {
    }
}

/// <summary>Components that can receive focus and display a hardware cursor.</summary>
public interface IFocusable
{
    /// <summary>Set by TUI when focus changes. The component should emit <see cref="Tui.CursorMarker"/> when true.</summary>
    bool Focused { get; set; }
}

/// <summary>Anchor position for overlays.</summary>
public enum OverlayAnchor
{
    Center,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
    TopCenter,
    BottomCenter,
    LeftCenter,
    RightCenter,
}

/// <summary>Value that can be absolute (number) or a percentage (e.g. "50%").</summary>
public readonly struct SizeValue
{
    public bool IsPercent { get; }

    /// <summary>Absolute value when <see cref="IsPercent"/> is false, otherwise the percentage (0..100).</summary>
    public double Value { get; }

    private SizeValue(bool isPercent, double value)
    {
        IsPercent = isPercent;
        Value = value;
    }

    public static SizeValue Absolute(double value) => new(false, value);

    public static SizeValue Percent(double percent) => new(true, percent);

    public static implicit operator SizeValue(int value) => Absolute(value);

    public static implicit operator SizeValue(double value) => Absolute(value);

    public static implicit operator SizeValue(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.EndsWith('%') && double.TryParse(trimmed.AsSpan(0, trimmed.Length - 1), out var pct))
        {
            return Percent(pct);
        }
        if (double.TryParse(trimmed, out var abs))
        {
            return Absolute(abs);
        }
        throw new FormatException($"Invalid SizeValue: '{value}'");
    }

    /// <summary>Resolve against a reference size, or null when unset/invalid.</summary>
    public double? Resolve(double referenceSize)
    {
        if (!IsPercent)
        {
            return Value;
        }
        return Math.Floor(referenceSize * Value / 100.0);
    }
}

/// <summary>Margin configuration for overlays.</summary>
public readonly struct OverlayMargin
{
    public int Top { get; init; }
    public int Right { get; init; }
    public int Bottom { get; init; }
    public int Left { get; init; }

    public static implicit operator OverlayMargin(int all) => new() { Top = all, Right = all, Bottom = all, Left = all };
}

/// <summary>Options for overlay positioning and sizing.</summary>
public sealed class OverlayOptions
{
    public SizeValue? Width { get; set; }
    public int? MinWidth { get; set; }
    public SizeValue? MaxHeight { get; set; }
    public OverlayAnchor? Anchor { get; set; }
    public int? OffsetX { get; set; }
    public int? OffsetY { get; set; }
    public SizeValue? Row { get; set; }
    public SizeValue? Col { get; set; }
    public OverlayMargin? Margin { get; set; }
    public Func<int, int, bool>? Visible { get; set; }
    public bool NonCapturing { get; set; }
}

/// <summary>Options for <see cref="OverlayHandle.Unfocus"/>.</summary>
public sealed class OverlayUnfocusOptions
{
    public IComponent? Target { get; set; }
}

/// <summary>Last rendered terminal-relative overlay rectangle (port of <c>OverlayBounds</c>).</summary>
public sealed class OverlayBounds
{
    public required int Row { get; init; }
    public required int Col { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
}

/// <summary>Handle returned by <see cref="TuiBase.ShowOverlay"/> for controlling an overlay.</summary>
public interface IOverlayHandle
{
    void Hide();
    void SetHidden(bool hidden);
    bool IsHidden();
    void Focus();
    void Unfocus(OverlayUnfocusOptions? options = null);
    bool IsFocused();

    /// <summary>Get the most recent rendered bounds for a visible overlay.</summary>
    OverlayBounds? GetBounds();
}

/// <summary>Result of a TUI input listener: consume the event and/or replace the data.</summary>
public sealed class TuiInputListenerResult
{
    public bool Consume { get; init; }
    public string? Data { get; set; }

    public static readonly TuiInputListenerResult Consumed = new() { Consume = true };
}

/// <summary>TUI mode.</summary>
public enum TuiMode
{
    Regular,
    Fullscreen,
}

/// <summary>Options for <see cref="ITui.Stop"/>.</summary>
public sealed class TuiStopOptions
{
    public bool PreserveScreen { get; set; }
}

/// <summary>Shared interface for TUI renderers (port of <c>tui.ts</c>'s <c>TUI</c>).</summary>
public interface ITui : IComponent
{
    TuiMode Mode { get; }
    List<IComponent> Children { get; }
    ITerminal Terminal { get; }
    Action? OnDebug { get; set; }
    int FullRedraws { get; }
    void AddChild(IComponent component);
    void RemoveChild(IComponent component);
    void Clear();
    bool GetShowHardwareCursor();
    void SetShowHardwareCursor(bool enabled);
    bool GetClearOnShrink();
    void SetClearOnShrink(bool enabled);
    void SetFocus(IComponent? component);
    IOverlayHandle ShowOverlay(IComponent component, OverlayOptions? options = null);
    void HideOverlay();
    bool HasOverlay();
    void Start();
    void Stop(TuiStopOptions? options = null);
    void RenderNow(bool force = false);
    void RequestRender(bool force = false);
    Action AddInputListener(Func<string, TuiInputListenerResult?> listener);
    void RemoveInputListener(Func<string, TuiInputListenerResult?> listener);
    Action OnTerminalColorSchemeChange(Action<TerminalColorScheme> listener);
    void SetTerminalColorSchemeNotifications(bool enabled);

    /// <summary>
    /// 设置「TUI 拥有终端期间收到 SIGTSTP」时的处理器（<c>null</c> 清除）。监听器在
    /// <see cref="Stop"/> 时移除，之后接管终端的子进程仍可被正常挂起。
    /// </summary>
    void SetSuspendSignalHandler(Action? handler);

    /// <summary>
    /// Query the terminal's default foreground/background and ANSI palette 0-15. Resolves when the DA1
    /// reply or all color replies arrive, or when the timeout expires; colors the terminal did not report
    /// stay <see langword="null"/>. Port of the TS <c>queryTerminalColors()</c>.
    /// </summary>
    Task<TerminalColorsSnapshot> QueryTerminalColorsAsync(TerminalColorQueryOptions options);

    /// <summary>Convenience accessor over <see cref="QueryTerminalColorsAsync"/> (not in TS).</summary>
    Task<RgbColor?> QueryTerminalBackgroundColorAsync(int timeoutMs);

    /// <summary>Convenience accessor over the DSR 997 report (not in TS).</summary>
    Task<TerminalColorScheme?> QueryTerminalColorSchemeAsync(int timeoutMs);
}

/// <summary>
/// TUI renderer with an application-owned viewport (port of <c>ViewportTUI</c>). TS keys this off the
/// <c>VIEWPORT_TUI</c> symbol so the check survives duplicate module instances; C# uses the interface
/// itself as the runtime marker.
/// </summary>
public interface IViewportTui : ITui
{
    /// <summary>Replace the component tree rendered into the viewport, or null to fall back to the mounted roots.</summary>
    void SetLayoutRoot(IComponent? component);
}

/// <summary>Base class for TUI renderers: component container, focus, overlays, render scheduling.</summary>
public abstract partial class TuiBase : Container, ITui
{
    private const int MinRenderIntervalMs = 16;
    // 内容变更帧按最近 5 帧中位渲染耗时的 2 倍动态拉长间隔，上限 100ms，避免长转录流式输出打满单核（#13053）。
    private const int MaxRenderIntervalMs = 100;
    private const int FrameCostSamples = 5;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    private readonly object _renderLock = new();
    // 渲染必须串行：.NET 的 Timer/ThreadPool 回调可以并发进入 DoRender，而主屏差分渲染依赖
    // 上一帧的光标状态，两帧交错写出会重复/错位（上游单线程事件循环不存在这个问题）。
    private readonly object _renderExecutionLock = new();
    private bool _resetRenderStatePending;
    private readonly long[] _frameCosts = new long[FrameCostSamples];
    private int _frameCostCount;
    private int _frameCostIndex;
    private bool _contentChanged;
    private bool _viewChangeRequested;
    private readonly HashSet<Func<string, TuiInputListenerResult?>> _inputListeners = new();
    private readonly List<OverlayStackEntry> _overlayStack = new();

    /// <summary>
    /// Overlay rectangles produced by the most recent compositing pass, in stack order. Mouse dispatch
    /// walks this backwards so the visually topmost overlay under the pointer wins.
    /// </summary>
    private List<RenderedOverlayLayout> _renderedOverlayLayouts = new();
    private readonly List<(Action<TerminalColorScheme> Listener, Action Unsubscribe)> _colorSchemeListeners = new();

    private IComponent? _focusedComponent;
    private bool _renderRequested;
    private bool _immediateRenderScheduled;
    private int _rendersInProgress;
    private readonly Dictionary<int, int> _renderThreadsInProgress = [];
    private Timer? _renderTimer;
    private long _lastRenderAt;
    private int _focusOrderCounter;
    private OverlayFocusRestoreState _overlayFocusRestore = OverlayFocusRestoreState.Inactive;
    private bool _terminalColorSchemeNotificationsEnabled;
    private bool _showHardwareCursor;
    private bool _clearOnShrink;

    /// <summary>
    /// Color queries waiting for their DA1 reply, oldest first. Terminals answer in order, so color
    /// replies belong to the oldest one. Queries stay here after a timeout to collect late replies.
    /// </summary>
    private readonly List<PendingTerminalColorQuery> _pendingTerminalColorQueries = new();

    private bool _stopped;
    private Action? _suspendSignalHandler;
    private System.Runtime.InteropServices.PosixSignalRegistration? _suspendSignalRegistration;
    // 从 Start() 到 Stop() 之间为 true；与 _stopped 不同，首次 Start() 之前是 false。
    private bool _ownsTerminal;
    private bool _suspendSignalListening;

    protected int FullRedrawCount;

    /// <summary>Whether the renderer has been stopped.</summary>
    protected bool Stopped => _stopped;

    protected TuiBase(ITerminal terminal, bool? showHardwareCursor = null)
    {
        Terminal = terminal;
        // 让首次 RequestRender 也遵守 16ms 节流间隔：.NET 的 Timer(0) 可以在调用线程返回前
        // 就在线程池上开跑（JS 的 nextTick 不会），Start() 后的同步代码会与首帧写入交错。
        _lastRenderAt = NowMs();
        _showHardwareCursor = showHardwareCursor ?? Environment.GetEnvironmentVariable("PI_HARDWARE_CURSOR") == "1";
        _clearOnShrink = Environment.GetEnvironmentVariable("PI_CLEAR_ON_SHRINK") == "1";
    }

    public abstract TuiMode Mode { get; }

    public ITerminal Terminal { get; }

    public Action? OnDebug { get; set; }

    public int FullRedraws => FullRedrawCount;

    protected abstract void DoRender();

    protected virtual void ResetRenderState()
    {
    }

    protected virtual void BeforeTerminalStart()
    {
    }

    protected virtual void AfterTerminalStart()
    {
    }

    protected virtual void BeforeTerminalStop(TuiStopOptions options)
    {
    }

    protected virtual void AfterTerminalStop(TuiStopOptions options)
    {
    }

    protected virtual IReadOnlyList<IComponent> GetMountedRoots() => GetChildrenSnapshot();

    protected bool HasOverlayEntries => _overlayStack.Count > 0;

    /// <summary>Mode resets written before the terminal's own resets when the process exits without stop.</summary>
    protected virtual string GetExitRestorePrefix() =>
        (_terminalColorSchemeNotificationsEnabled ? "\x1b[?2031l" : "") + "\x1b[?25h";

    /// <summary>Mode resets written after the terminal's own resets when the process exits without stop.</summary>
    protected virtual string GetExitRestoreSuffix() => "";

    /// <summary>
    /// Last-resort restore for exit paths that skip <see cref="Stop"/>, e.g. a direct
    /// <c>Environment.Exit</c> (#11170). Hard kills and native aborts run no managed code and cannot be
    /// covered. Registered on <see cref="Start"/> and unregistered on <see cref="Stop"/>; tests call it
    /// directly instead of exiting the process.
    /// </summary>
    internal void HandleProcessExit()
    {
        if (_stopped)
        {
            return;
        }
        try
        {
            Terminal.RestoreOnExit(GetExitRestorePrefix(), GetExitRestoreSuffix());
        }
        catch
        {
            // Never throw from an exit handler.
        }
    }

    private void OnProcessExit(object? sender, EventArgs e) => HandleProcessExit();

    private static long NowMs() => Clock.ElapsedMilliseconds;

    // ------------------------------------------------------------------
    // Hardware cursor / shrink
    // ------------------------------------------------------------------

    public bool GetShowHardwareCursor() => _showHardwareCursor;

    public virtual void SetShowHardwareCursor(bool enabled)
    {
        if (_showHardwareCursor == enabled)
        {
            return;
        }
        _showHardwareCursor = enabled;
        if (!enabled)
        {
            HideTerminalCursor();
        }
        RequestRender();
    }

    public bool GetClearOnShrink() => _clearOnShrink;

    public void SetClearOnShrink(bool enabled) => _clearOnShrink = enabled;

    public IComponent? GetFocusedComponent() => _focusedComponent;

    // ------------------------------------------------------------------
    // Focus
    // ------------------------------------------------------------------

    public void SetFocus(IComponent? component) => SetFocusInternal(component, OverlayFocusRestorePolicy.Clear);

    private void SetFocusInternal(IComponent? component, OverlayFocusRestorePolicy overlayFocusRestore)
    {
        var previousFocus = _focusedComponent;
        var nextFocus = component;
        var previousFocusedOverlay = previousFocus is not null
            ? FindOverlay(previousFocus, visibleOnly: true)
            : null;
        var nextFocusIsOverlay = nextFocus is not null && _overlayStack.Any(e => e.Component == nextFocus);
        var restoreState = GetVisibleOverlayFocusRestore();

        if (nextFocus is not null && !nextFocusIsOverlay)
        {
            if (restoreState is BlockedOverlayFocusRestoreState blocked && blocked.BlockedBy == previousFocus)
            {
                if (blocked.Resume is FocusTargetResume || !IsComponentMounted(blocked.BlockedBy!))
                {
                    nextFocus = ResolveBlockedOverlayFocusResume(blocked);
                }
                else
                {
                    _overlayFocusRestore = new BlockedOverlayFocusRestoreState(blocked.Overlay, nextFocus, blocked.Resume);
                }
            }
            else if (previousFocusedOverlay is not null
                && restoreState is EligibleOverlayFocusRestoreState eligible
                && eligible.Overlay == previousFocusedOverlay
                && !IsOverlayFocusAncestor(previousFocusedOverlay, nextFocus))
            {
                _overlayFocusRestore = new BlockedOverlayFocusRestoreState(
                    previousFocusedOverlay, nextFocus, new RestoreOverlayResume());
            }
        }
        else if (nextFocus is null)
        {
            if (restoreState is BlockedOverlayFocusRestoreState blocked && blocked.BlockedBy == previousFocus)
            {
                nextFocus = ResolveBlockedOverlayFocusResume(blocked);
            }
            else if (overlayFocusRestore == OverlayFocusRestorePolicy.Clear)
            {
                ClearOverlayFocusRestore();
            }
        }

        if (_focusedComponent is IFocusable prev)
        {
            prev.Focused = false;
        }

        _focusedComponent = nextFocus;

        if (nextFocus is IFocusable next)
        {
            next.Focused = true;
        }

        var focusedOverlay = nextFocus is not null ? FindOverlay(nextFocus, visibleOnly: true) : null;
        if (focusedOverlay is not null)
        {
            _overlayFocusRestore = new EligibleOverlayFocusRestoreState(focusedOverlay);
        }
    }

    private void ClearOverlayFocusRestore() => _overlayFocusRestore = OverlayFocusRestoreState.Inactive;

    private void ClearOverlayFocusRestoreFor(OverlayStackEntry overlay)
    {
        if (_overlayFocusRestore is not OverlayFocusRestoreState.InactiveState && _overlayFocusRestore.Overlay == overlay)
        {
            ClearOverlayFocusRestore();
        }
    }

    private IComponent? ResolveBlockedOverlayFocusResume(BlockedOverlayFocusRestoreState restoreState)
    {
        if (restoreState.Resume is RestoreOverlayResume)
        {
            return restoreState.Overlay.Component;
        }
        ClearOverlayFocusRestore();
        return ((FocusTargetResume)restoreState.Resume).Target;
    }

    private OverlayFocusRestoreState GetVisibleOverlayFocusRestore()
    {
        var state = _overlayFocusRestore;
        if (state is OverlayFocusRestoreState.InactiveState)
        {
            return state;
        }
        if (state.Overlay is null || !_overlayStack.Contains(state.Overlay) || !IsOverlayVisible(state.Overlay))
        {
            return OverlayFocusRestoreState.Inactive;
        }
        return state;
    }

    private bool IsOverlayFocusAncestor(OverlayStackEntry entry, IComponent component)
    {
        var visited = new HashSet<IComponent>();
        var current = entry.PreFocus;
        while (current is not null && visited.Add(current))
        {
            if (current == component)
            {
                return true;
            }
            current = _overlayStack.FirstOrDefault(o => o.Component == current)?.PreFocus;
        }
        return false;
    }

    private void RetargetOverlayPreFocus(OverlayStackEntry removed)
    {
        foreach (var overlay in _overlayStack)
        {
            if (overlay != removed && overlay.PreFocus == removed.Component)
            {
                overlay.PreFocus = removed.PreFocus;
            }
        }
    }

    private bool IsComponentMounted(IComponent component) =>
        GetMountedRoots().Any(root => ContainsComponent(root, component));

    private static bool ContainsComponent(IComponent root, IComponent target)
    {
        if (root == target)
        {
            return true;
        }
        if (root is not Container container)
        {
            return false;
        }
        return container.GetChildrenSnapshot().Any(child => ContainsComponent(child, target));
    }

    // ------------------------------------------------------------------
    // Overlays
    // ------------------------------------------------------------------

    private OverlayStackEntry? FindOverlay(IComponent component, bool visibleOnly)
    {
        foreach (var entry in _overlayStack)
        {
            if (entry.Component == component && (!visibleOnly || IsOverlayVisible(entry)))
            {
                return entry;
            }
        }
        return null;
    }

    public IOverlayHandle ShowOverlay(IComponent component, OverlayOptions? options = null)
    {
        var entry = new OverlayStackEntry
        {
            Component = component,
            Options = options,
            PreFocus = _focusedComponent,
            Hidden = false,
            FocusOrder = ++_focusOrderCounter,
        };
        _overlayStack.Add(entry);
        if (!(options?.NonCapturing ?? false) && IsOverlayVisible(entry))
        {
            SetFocus(component);
        }
        HideTerminalCursor();
        RequestRender();
        return new OverlayHandleImpl(this, entry);
    }

    public void HideOverlay()
    {
        if (_overlayStack.Count == 0)
        {
            return;
        }
        var overlay = _overlayStack[^1];
        RemoveOverlayEntry(overlay);
        if (_focusedComponent == overlay.Component)
        {
            var topVisible = GetTopmostVisibleOverlay();
            SetFocus(topVisible?.Component ?? overlay.PreFocus);
        }
        if (_overlayStack.Count == 0)
        {
            HideTerminalCursor();
        }
        RequestRender();
    }

    /// <summary>Hide the cursor while running. After stop(), the shell owns the cursor and it must stay visible.</summary>
    private void HideTerminalCursor()
    {
        if (!_stopped)
        {
            Terminal.HideCursor();
        }
    }

    private void RemoveOverlayEntry(OverlayStackEntry entry)
    {
        ClearOverlayFocusRestoreFor(entry);
        RetargetOverlayPreFocus(entry);
        _overlayStack.Remove(entry);
    }

    public bool HasOverlay() => _overlayStack.Any(IsOverlayVisible);

    /// <summary>Check if the focused component is a visible overlay.</summary>
    protected bool IsOverlayFocused() =>
        _overlayStack.Any(entry => entry.Component == _focusedComponent && IsOverlayVisible(entry));

    /// <summary>Keep overlay containers as keyboard focus owners when a nested control is clicked.</summary>
    protected IComponent ResolveMouseFocusTarget(IComponent component)
    {
        for (var index = _overlayStack.Count - 1; index >= 0; index--)
        {
            var overlay = _overlayStack[index];
            if (IsOverlayVisible(overlay) && ContainsComponent(overlay.Component, component))
            {
                return overlay.Component;
            }
        }
        return component;
    }

    /// <summary>Dispatch to the visually topmost overlay under the pointer.</summary>
    protected (bool Hit, TuiMouseDispatchResult? Result) DispatchMouseToOverlay(TuiMouseEvent @event)
    {
        for (var index = _renderedOverlayLayouts.Count - 1; index >= 0; index--)
        {
            var layout = _renderedOverlayLayouts[index];
            if (@event.ScreenX < layout.Col
                || @event.ScreenX >= layout.Col + layout.Width
                || @event.ScreenY < layout.Row
                || @event.ScreenY >= layout.Row + layout.Height)
            {
                continue;
            }
            var local = @event.Clone();
            local.X = @event.ScreenX - layout.Col;
            local.Y = @event.ScreenY - layout.Row;
            local.Width = layout.Width;
            local.Height = layout.Height;
            var result = MouseDispatch.Dispatch(layout.Entry.Component, local);
            if (result is null)
            {
                return (true, null);
            }
            if (result.Focus == true)
            {
                result.FocusTarget = layout.Entry.Component;
            }
            return (true, result);
        }
        return (false, null);
    }

    private bool IsOverlayVisible(OverlayStackEntry entry)
    {
        if (entry.Hidden)
        {
            return false;
        }
        if (entry.Options?.Visible is { } visible)
        {
            return visible(Terminal.Columns, Terminal.Rows);
        }
        return true;
    }

    private OverlayStackEntry? GetTopmostVisibleOverlay()
    {
        OverlayStackEntry? topmost = null;
        foreach (var overlay in _overlayStack)
        {
            if ((overlay.Options?.NonCapturing ?? false) || !IsOverlayVisible(overlay))
            {
                continue;
            }
            if (topmost is null || overlay.FocusOrder > topmost.FocusOrder)
            {
                topmost = overlay;
            }
        }
        return topmost;
    }

    private sealed class OverlayHandleImpl : IOverlayHandle
    {
        private readonly TuiBase _tui;
        private readonly OverlayStackEntry _entry;

        public OverlayHandleImpl(TuiBase tui, OverlayStackEntry entry)
        {
            _tui = tui;
            _entry = entry;
        }

        public void Hide()
        {
            if (!_tui._overlayStack.Contains(_entry))
            {
                return;
            }
            _tui.RemoveOverlayEntry(_entry);
            if (_tui._focusedComponent == _entry.Component)
            {
                var topVisible = _tui.GetTopmostVisibleOverlay();
                _tui.SetFocus(topVisible?.Component ?? _entry.PreFocus);
            }
            if (_tui._overlayStack.Count == 0)
            {
                _tui.HideTerminalCursor();
            }
            _tui.RequestRender();
        }

        public void SetHidden(bool hidden)
        {
            if (_entry.Hidden == hidden)
            {
                return;
            }
            _entry.Hidden = hidden;
            if (hidden)
            {
                _tui.ClearOverlayFocusRestoreFor(_entry);
                if (_tui._focusedComponent == _entry.Component)
                {
                    var topVisible = _tui.GetTopmostVisibleOverlay();
                    _tui.SetFocus(topVisible?.Component ?? _entry.PreFocus);
                }
            }
            else if (!(_entry.Options?.NonCapturing ?? false) && _tui.IsOverlayVisible(_entry))
            {
                _entry.FocusOrder = ++_tui._focusOrderCounter;
                _tui.SetFocus(_entry.Component);
            }
            _tui.RequestRender();
        }

        public bool IsHidden() => _entry.Hidden;

        public void Focus()
        {
            if (!_tui._overlayStack.Contains(_entry) || !_tui.IsOverlayVisible(_entry))
            {
                return;
            }
            _entry.FocusOrder = ++_tui._focusOrderCounter;
            _tui.SetFocus(_entry.Component);
            _tui.RequestRender();
        }

        public void Unfocus(OverlayUnfocusOptions? options = null)
        {
            var isFocused = _tui._focusedComponent == _entry.Component;
            var restoreState = _tui._overlayFocusRestore;
            var hasPendingRestore = restoreState is not OverlayFocusRestoreState.InactiveState && restoreState.Overlay == _entry;
            if (!isFocused && !hasPendingRestore)
            {
                return;
            }
            if (restoreState is BlockedOverlayFocusRestoreState blocked
                && blocked.Overlay == _entry
                && _tui._focusedComponent == blocked.BlockedBy)
            {
                if (options is not null)
                {
                    _tui._overlayFocusRestore = new BlockedOverlayFocusRestoreState(
                        _entry, blocked.BlockedBy, new FocusTargetResume(options.Target));
                }
                else
                {
                    _tui.ClearOverlayFocusRestore();
                }
                _tui.RequestRender();
                return;
            }
            _tui.ClearOverlayFocusRestoreFor(_entry);
            if (isFocused || options is not null)
            {
                var topVisible = _tui.GetTopmostVisibleOverlay();
                var fallbackTarget = topVisible is not null && topVisible != _entry ? topVisible.Component : _entry.PreFocus;
                _tui.SetFocus(options is not null ? options.Target : fallbackTarget);
            }
            _tui.RequestRender();
        }

        public bool IsFocused() => _tui._focusedComponent == _entry.Component;

        public OverlayBounds? GetBounds()
        {
            if (!_tui._overlayStack.Contains(_entry) || !_tui.IsOverlayVisible(_entry) || _entry.Bounds is null)
            {
                return null;
            }
            var bounds = _entry.Bounds;
            return new OverlayBounds { Row = bounds.Row, Col = bounds.Col, Width = bounds.Width, Height = bounds.Height };
        }
    }

    public override void Invalidate()
    {
        foreach (var root in GetMountedRoots())
        {
            root.Invalidate();
        }
        foreach (var overlay in _overlayStack)
        {
            overlay.Component.Invalidate();
        }
    }

    // ------------------------------------------------------------------
    // Lifecycle
    // ------------------------------------------------------------------

    public void Start()
    {
        _stopped = false;
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        _ownsTerminal = true;
        UpdateSuspendSignalListener();
        BeforeTerminalStart();
        Terminal.Start(HandleTerminalInput, () => RequestRender());
        AfterTerminalStart();
        Terminal.HideCursor();
        if (_terminalColorSchemeNotificationsEnabled)
        {
            Terminal.Write("\x1b[?2031h");
        }
        RequestRender();
    }

    public void Stop(TuiStopOptions? options = null)
    {
        options ??= new TuiStopOptions();
        lock (_renderLock)
        {
            _stopped = true;
            AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
            CancelRenderTimerLocked();
            // TS 的单线程事件循环保证 stop() 之后不会再跑渲染回调；.NET 的 Timer 回调可能已在
            // 另一个线程上越过 _stopped 检查，故等待进行中的渲染结束，避免 Stop 返回后仍访问终端/主题。
            // 渲染线程自身会调用 Stop（超宽行触发致命错误），不能等待自己，否则死锁。
            var currentThread = Environment.CurrentManagedThreadId;
            while (_rendersInProgress - _renderThreadsInProgress.GetValueOrDefault(currentThread) > 0)
            {
                Monitor.Wait(_renderLock);
            }
        }
        if (_terminalColorSchemeNotificationsEnabled)
        {
            Terminal.Write("\x1b[?2031l");
        }
        BeforeTerminalStop(options);
        Terminal.ShowCursor();
        Terminal.Stop();
        AfterTerminalStop(options);
        // 放在最后：恢复终端期间收到的 SIGTSTP 仍会被监听器接住（监听器移除时随队列丢弃），
        // 不会以「终端只恢复了一半」的状态挂起进程。
        _ownsTerminal = false;
        UpdateSuspendSignalListener();
    }

    /// <summary>设置/清除 SIGTSTP 处理器。对应 TS <c>setSuspendSignalHandler</c>。</summary>
    public void SetSuspendSignalHandler(Action? handler)
    {
        _suspendSignalHandler = handler;
        UpdateSuspendSignalListener();
    }

    // 只在 TUI 拥有终端时监听。Stop() 之后由子进程（外部编辑器、交互命令）接管，
    // 若继续监听，SIGTSTP 就停不下那个进程。只在真正需要变化时增删监听器：
    // 移除最后一个监听器会恢复默认动作，来回增删会让中间的 SIGTSTP 停掉正在运行的 TUI。
    private void UpdateSuspendSignalListener()
    {
        var listen = _ownsTerminal && _suspendSignalHandler is not null;
        if (listen == _suspendSignalListening) return;
        _suspendSignalListening = listen;
        if (OperatingSystem.IsWindows())
        {
            // Windows 没有 SIGTSTP。
            return;
        }
        if (listen)
        {
            try
            {
                _suspendSignalRegistration ??= System.Runtime.InteropServices.PosixSignalRegistration.Create(
                    System.Runtime.InteropServices.PosixSignal.SIGTSTP,
                    context =>
                    {
                        context.Cancel = true;
                        _suspendSignalHandler?.Invoke();
                    });
            }
            catch (PlatformNotSupportedException)
            {
                // 宿主平台不支持该信号；保持「未监听」状态。
                _suspendSignalListening = false;
            }
        }
        else
        {
            _suspendSignalRegistration?.Dispose();
            _suspendSignalRegistration = null;
        }
    }

    public Action AddInputListener(Func<string, TuiInputListenerResult?> listener)
    {
        _inputListeners.Add(listener);
        return () => _inputListeners.Remove(listener);
    }

    public void RemoveInputListener(Func<string, TuiInputListenerResult?> listener) => _inputListeners.Remove(listener);

    public void RenderNow(bool force = false)
    {
        lock (_renderLock)
        {
            if (force)
            {
                _resetRenderStatePending = true;
            }
            _contentChanged = true;
            _renderRequested = false;
            CancelRenderTimerLocked();
            _lastRenderAt = NowMs();
        }
        RenderGuarded();
    }

    public void RequestRender(bool force = false)
    {
        // 内容（或尺寸/主题）变化的帧：先丢跨帧渲染缓存，再安排渲染。
        OnRenderInvalidated();
        lock (_renderLock)
        {
            _contentChanged = true;
        }
        RequestFrame(force);
    }

    /// <summary>
    /// 内容已变化的帧：丢弃跨帧渲染缓存。子类可扩展（例如清布局缓存）。
    /// </summary>
    protected virtual void OnRenderInvalidated()
    {
    }

    /// <summary>
    /// 只改视口位置的帧（滚动）：复用上一帧的组件输出，不清缓存；并以最小间隔渲染，
    /// 即使高成本内容帧正在拉长间隔（#13053）。对应上游 #11968 的 <c>requestViewRender()</c>。
    /// </summary>
    protected void RequestViewRender()
    {
        var reschedule = false;
        lock (_renderLock)
        {
            _viewChangeRequested = true;
            if (_renderTimer is not null)
            {
                CancelRenderTimerLocked();
                reschedule = true;
            }
        }
        if (reschedule)
        {
            ScheduleRender();
            return;
        }
        RequestFrame(force: false);
    }

    private void RequestFrame(bool force)
    {
        if (force)
        {
            lock (_renderLock)
            {
                _resetRenderStatePending = true;
            }
            RequestImmediateRender();
            return;
        }
        lock (_renderLock)
        {
            if (_renderRequested)
            {
                return;
            }
            _renderRequested = true;
        }
        ScheduleRender();
    }

    private void RequestImmediateRender()
    {
        // 输入等立即渲染同样代表内容已变（上游 requestImmediateRender 会置 contentChanged = true）；
        // 否则全屏渲染器的跨帧布局缓存不会失效，输入框改了状态也会继续画上一帧的行。
        OnRenderInvalidated();
        lock (_renderLock)
        {
            _contentChanged = true;
            CancelRenderTimerLocked();
            _renderRequested = true;
            if (_immediateRenderScheduled)
            {
                return;
            }
            _immediateRenderScheduled = true;
        }
        ThreadPool.QueueUserWorkItem(_ =>
        {
            lock (_renderLock)
            {
                _immediateRenderScheduled = false;
                if (_stopped || !_renderRequested)
                {
                    return;
                }
                CancelRenderTimerLocked();
                _renderRequested = false;
                _lastRenderAt = NowMs();
            }
            RenderGuarded();
        });
    }

    /// <summary>
    /// 在 <see cref="Stop"/> 可观察的停止点内执行渲染：Stop 会等待已开始的渲染结束，
    /// 从而保证返回后不再访问终端或主题。内容变化帧顺带采样渲染耗时供自适应步调使用（#13053）。
    /// </summary>
    private void RenderGuarded()
    {
        var threadId = Environment.CurrentManagedThreadId;
        lock (_renderExecutionLock)
        {
            bool resetState;
            bool measured;
            lock (_renderLock)
            {
                if (_stopped) return;
                resetState = _resetRenderStatePending;
                _resetRenderStatePending = false;
                measured = _contentChanged;
                _contentChanged = false;
                _viewChangeRequested = false;
                _rendersInProgress++;
                _renderThreadsInProgress[threadId] = _renderThreadsInProgress.GetValueOrDefault(threadId) + 1;
            }
            var startedAt = NowMs();
            try
            {
                if (resetState)
                {
                    ResetRenderState();
                }
                DoRender();
            }
            finally
            {
                var costMs = Math.Max(0, NowMs() - startedAt);
                lock (_renderLock)
                {
                    if (measured)
                    {
                        _frameCosts[_frameCostIndex] = costMs;
                        _frameCostIndex = (_frameCostIndex + 1) % FrameCostSamples;
                        if (_frameCostCount < FrameCostSamples) _frameCostCount++;
                    }
                    _rendersInProgress--;
                    var remaining = _renderThreadsInProgress.GetValueOrDefault(threadId) - 1;
                    if (remaining == 0) _renderThreadsInProgress.Remove(threadId);
                    else _renderThreadsInProgress[threadId] = remaining;
                    if (_rendersInProgress == 0) Monitor.PulseAll(_renderLock);
                }
            }
        }
    }

    private int GetRenderIntervalMsLocked()
    {
        if (_viewChangeRequested || _frameCostCount == 0)
        {
            return MinRenderIntervalMs;
        }

        Span<long> sorted = stackalloc long[_frameCostCount];
        for (var i = 0; i < _frameCostCount; i++) sorted[i] = _frameCosts[i];
        sorted.Sort();
        var interval = 2 * sorted[_frameCostCount / 2];
        return (int)Math.Clamp(interval, MinRenderIntervalMs, MaxRenderIntervalMs);
    }

    private void CancelRenderTimerLocked()
    {
        _renderTimer?.Dispose();
        _renderTimer = null;
    }

    private void ScheduleRender()
    {
        lock (_renderLock)
        {
            if (_stopped || _renderTimer is not null || !_renderRequested)
            {
                return;
            }
            var elapsed = NowMs() - _lastRenderAt;
            var delay = Math.Max(0, GetRenderIntervalMsLocked() - (int)elapsed);
            _renderTimer = new Timer(_ => OnRenderTimer(), null, delay, Timeout.Infinite);
        }
    }

    private void OnRenderTimer()
    {
        lock (_renderLock)
        {
            _renderTimer?.Dispose();
            _renderTimer = null;
            if (_stopped || !_renderRequested)
            {
                return;
            }
            _renderRequested = false;
            _lastRenderAt = NowMs();
        }
        RenderGuarded();
        lock (_renderLock)
        {
            if (_renderRequested)
            {
                ScheduleRender();
            }
        }
    }

    private void HandleTerminalInput(string data)
    {
        if (ConsumeTerminalColorResponse(data))
        {
            return;
        }
        if (ConsumeTerminalColorSchemeReport(data))
        {
            return;
        }

        if (_inputListeners.Count > 0)
        {
            var current = data;
            foreach (var listener in _inputListeners.ToArray())
            {
                var result = listener(current);
                if (result?.Consume ?? false)
                {
                    return;
                }
                if (result?.Data is not null)
                {
                    current = result.Data;
                }
            }
            if (current.Length == 0)
            {
                return;
            }
            data = current;
        }

        // Consume terminal cell size responses without blocking unrelated input.
        if (ConsumeCellSizeResponse(data))
        {
            return;
        }

        if (Keys.MatchesKey(data, "shift+ctrl+d") && OnDebug is { } onDebug)
        {
            onDebug();
            return;
        }

        var focusedOverlay = _overlayStack.FirstOrDefault(o => o.Component == _focusedComponent);
        if (focusedOverlay is not null && !IsOverlayVisible(focusedOverlay))
        {
            var topVisible = GetTopmostVisibleOverlay();
            if (topVisible is not null)
            {
                SetFocus(topVisible.Component);
            }
            else
            {
                SetFocusInternal(focusedOverlay.PreFocus, OverlayFocusRestorePolicy.Preserve);
            }
        }

        var focusIsOverlay = _overlayStack.Any(o => o.Component == _focusedComponent);
        if (!focusIsOverlay)
        {
            var restoreState = GetVisibleOverlayFocusRestore();
            if (restoreState is EligibleOverlayFocusRestoreState eligible)
            {
                SetFocus(eligible.Overlay.Component);
            }
            else if (restoreState is BlockedOverlayFocusRestoreState blocked && blocked.BlockedBy != _focusedComponent)
            {
                if (blocked.Resume is RestoreOverlayResume)
                {
                    SetFocus(blocked.Overlay.Component);
                }
                else
                {
                    ClearOverlayFocusRestore();
                    SetFocus(((FocusTargetResume)blocked.Resume).Target);
                }
            }
        }

        if (_focusedComponent is not null)
        {
            if (Keys.IsKeyRelease(data) && !_focusedComponent.WantsKeyRelease)
            {
                return;
            }
            _focusedComponent.HandleInput(data);
            RequestImmediateRender();
        }
    }

    // ------------------------------------------------------------------
    // Overlay layout / compositing
    // ------------------------------------------------------------------

    protected string[] CompositeOverlays(string[] lines, int termWidth, int termHeight)
    {
        if (_overlayStack.Count == 0)
        {
            _renderedOverlayLayouts = new List<RenderedOverlayLayout>();
            return lines;
        }
        var result = new List<string>(lines);

        foreach (var entry in _overlayStack)
        {
            entry.Bounds = null;
        }

        var rendered = new List<(OverlayStackEntry Entry, string[] OverlayLines, int Row, int Col, int Width)>();
        var minLinesNeeded = result.Count;

        var visibleEntries = _overlayStack.Where(IsOverlayVisible).OrderBy(e => e.FocusOrder).ToList();
        foreach (var entry in visibleEntries)
        {
            var initialLayout = ResolveOverlayLayoutFull(entry.Options, 0, termWidth, termHeight);
            var width = initialLayout.Width;
            var maxHeight = initialLayout.MaxHeight;
            var overlayLines = ResolveFakeCursors(entry.Component.Render(width));
            if (maxHeight is { } mh && overlayLines.Length > mh)
            {
                overlayLines = overlayLines.Take(mh).ToArray();
            }
            var finalLayout = ResolveOverlayLayoutFull(entry.Options, overlayLines.Length, termWidth, termHeight);
            entry.Bounds = new OverlayBounds
            {
                Row = finalLayout.Row,
                Col = finalLayout.Col,
                Width = width,
                Height = overlayLines.Length,
            };
            rendered.Add((entry, overlayLines, finalLayout.Row, finalLayout.Col, width));
            minLinesNeeded = Math.Max(minLinesNeeded, finalLayout.Row + overlayLines.Length);
        }

        _renderedOverlayLayouts = rendered
            .Select(item => new RenderedOverlayLayout
            {
                Entry = item.Entry,
                Row = item.Row,
                Col = item.Col,
                Width = item.Width,
                Height = item.OverlayLines.Length,
            })
            .ToList();

        var workingHeight = Math.Max(Math.Max(result.Count, termHeight), minLinesNeeded);
        while (result.Count < workingHeight)
        {
            result.Add("");
        }

        var viewportStart = Math.Max(0, workingHeight - termHeight);
        foreach (var (_, overlayLines, row, col, w) in rendered)
        {
            // 由下往上叠加时，逐个 overlay 移除被它遮住的图像 placement：终端总把图像画在
            // 文字之上，不先移除就会盖住 overlay（#11584）。叠加的 overlay 也顺带遮住下层
            // overlay 里的图像，而 overlay 自己的图像保留。
            Tui.HideImagesUnderOverlay(result, new OverlayBounds
            {
                Row = row,
                Col = col,
                Width = w,
                Height = overlayLines.Length,
            }, viewportStart);
            for (var i = 0; i < overlayLines.Length; i++)
            {
                var idx = viewportStart + row + i;
                if (idx >= 0 && idx < result.Count)
                {
                    var truncated = UnicodeWidth.VisibleWidth(overlayLines[i]) > w
                        ? TextLayout.SliceByColumn(overlayLines[i], 0, w, strict: true)
                        : overlayLines[i];
                    result[idx] = Tui.CompositeTuiLine(result[idx], truncated, col, w, termWidth);
                }
            }
        }

        return result.ToArray();
    }

    private (int Width, int? MaxHeight) ResolveOverlayLayout(OverlayOptions? options, int overlayHeight, int termWidth, int termHeight)
    {
        var layout = ResolveOverlayLayoutFull(options, overlayHeight, termWidth, termHeight);
        return (layout.Width, layout.MaxHeight);
    }

    private (int Width, int Row, int Col, int? MaxHeight) ResolveOverlayLayoutFull(        OverlayOptions? options, int overlayHeight, int termWidth, int termHeight)
    {
        var opt = options ?? new OverlayOptions();
        var margin = opt.Margin ?? new OverlayMargin();
        var marginTop = Math.Max(0, margin.Top);
        var marginRight = Math.Max(0, margin.Right);
        var marginBottom = Math.Max(0, margin.Bottom);
        var marginLeft = Math.Max(0, margin.Left);

        var availWidth = Math.Max(1, termWidth - marginLeft - marginRight);
        var availHeight = Math.Max(1, termHeight - marginTop - marginBottom);

        double width = opt.Width?.Resolve(termWidth) ?? Math.Min(80, availWidth);
        if (opt.MinWidth is { } minWidth)
        {
            width = Math.Max(width, minWidth);
        }
        width = Math.Max(1, Math.Min(width, availWidth));
        var widthInt = (int)width;

        double? maxHeight = opt.MaxHeight?.Resolve(termHeight);
        if (maxHeight is { } mh)
        {
            maxHeight = Math.Max(1, Math.Min(mh, availHeight));
        }
        var effectiveHeight = maxHeight is { } eh ? Math.Min(overlayHeight, (int)eh) : overlayHeight;

        int row;
        if (opt.Row is { } rowValue)
        {
            if (rowValue.IsPercent)
            {
                var maxRow = Math.Max(0, availHeight - effectiveHeight);
                row = marginTop + (int)Math.Floor(maxRow * rowValue.Value / 100.0);
            }
            else
            {
                row = (int)rowValue.Value;
            }
        }
        else
        {
            row = ResolveAnchorRow(opt.Anchor ?? OverlayAnchor.Center, effectiveHeight, availHeight, marginTop);
        }

        int col;
        if (opt.Col is { } colValue)
        {
            if (colValue.IsPercent)
            {
                var maxCol = Math.Max(0, availWidth - widthInt);
                col = marginLeft + (int)Math.Floor(maxCol * colValue.Value / 100.0);
            }
            else
            {
                col = (int)colValue.Value;
            }
        }
        else
        {
            col = ResolveAnchorCol(opt.Anchor ?? OverlayAnchor.Center, widthInt, availWidth, marginLeft);
        }

        if (opt.OffsetY is { } offsetY)
        {
            row += offsetY;
        }
        if (opt.OffsetX is { } offsetX)
        {
            col += offsetX;
        }

        row = Math.Max(marginTop, Math.Min(row, termHeight - marginBottom - effectiveHeight));
        col = Math.Max(marginLeft, Math.Min(col, termWidth - marginRight - widthInt));

        return (widthInt, row, col, maxHeight is { } mh2 ? (int)mh2 : null);
    }

    private static int ResolveAnchorRow(OverlayAnchor anchor, int height, int availHeight, int marginTop) => anchor switch
    {
        OverlayAnchor.TopLeft or OverlayAnchor.TopCenter or OverlayAnchor.TopRight => marginTop,
        OverlayAnchor.BottomLeft or OverlayAnchor.BottomCenter or OverlayAnchor.BottomRight => marginTop + availHeight - height,
        _ => marginTop + (availHeight - height) / 2,
    };

    private static int ResolveAnchorCol(OverlayAnchor anchor, int width, int availWidth, int marginLeft) => anchor switch
    {
        OverlayAnchor.TopLeft or OverlayAnchor.LeftCenter or OverlayAnchor.BottomLeft => marginLeft,
        OverlayAnchor.TopRight or OverlayAnchor.RightCenter or OverlayAnchor.BottomRight => marginLeft + availWidth - width,
        _ => marginLeft + (availWidth - width) / 2,
    };

    protected string PrepareTextLine(string line) =>
        // 上游 1.5.1 #9441：内部光标标记是渲染元数据，绝不能进入终端输出。
        // 多个标记 / 水平裁剪时可能残留，故在 normalize 前全部剥离。
        Ansi.NormalizeTerminalOutput(
            line.Replace(Tui.CursorMarker, "", StringComparison.Ordinal));

    protected string[] ApplyLineResets(string[] lines)
    {
        for (var i = 0; i < lines.Length; i++)
        {
            lines[i] = PrepareTextLine(lines[i]) + Tui.SegmentReset;
        }
        return lines;
    }

    /// <summary>
    /// (1) <c>CURSOR_MARKER</c> + <c>FAKE_CURSOR_START</c> + (2) text + <c>FAKE_CURSOR_END</c>.
    /// Truncating the line right after the cursor cell drops the end marker, which is why the group
    /// may run to the end of the line.
    /// </summary>
    [GeneratedRegex(@"(\x1b_pi:c\x07)\x1b_pi:fc\x07(.*?)(?:\x1b_pi:/fc\x07|\z)", RegexOptions.Singleline)]
    private static partial Regex FocusedFakeCursorRegex();

    /// <summary>
    /// Resolve fake cursor markers to reverse video. When the hardware cursor is shown, a fake cursor
    /// directly after <see cref="Tui.CursorMarker"/> is dropped because the terminal cursor is drawn
    /// there. Fake cursors of components without focus have no marker and stay visible.
    /// </summary>
    protected string ResolveFakeCursor(string line)
    {
        if (!line.Contains(Tui.FakeCursorStart, StringComparison.Ordinal))
        {
            return line;
        }
        if (_showHardwareCursor)
        {
            line = FocusedFakeCursorRegex().Replace(line, "$1$2");
        }
        return line
            .Replace(Tui.FakeCursorStart, "\x1b[7m", StringComparison.Ordinal)
            .Replace(Tui.FakeCursorEnd, "\x1b[27m", StringComparison.Ordinal);
    }

    protected string[] ResolveFakeCursors(string[] lines)
    {
        var resolved = new string[lines.Length];
        for (var i = 0; i < lines.Length; i++)
        {
            resolved[i] = ResolveFakeCursor(lines[i]);
        }
        return resolved;
    }

    protected (int Row, int Col)? ExtractCursorPosition(string[] lines, int height)
    {
        var viewportTop = Math.Max(0, lines.Length - height);
        for (var row = lines.Length - 1; row >= viewportTop; row--)
        {
            var line = lines[row];
            var markerIndex = line.IndexOf(Tui.CursorMarker, StringComparison.Ordinal);
            if (markerIndex != -1)
            {
                var beforeMarker = line.Substring(0, markerIndex);
                var col = UnicodeWidth.VisibleWidth(beforeMarker);
                // #9441：首个标记决定硬件光标位置，其余标记是过时的内部哨兵，全部剥离。
                lines[row] = line.Replace(Tui.CursorMarker, "", StringComparison.Ordinal);
                return (row, col);
            }
        }
        return null;
    }

    // ------------------------------------------------------------------
    // Terminal color queries
    // ------------------------------------------------------------------

    /// <summary>ANSI palette colors 0-15.</summary>
    private const int TerminalPaletteSize = 16;

    /// <summary>OSC 10 and 11 plus OSC 4 for every palette color.</summary>
    private const int TerminalColorReplyCount = 2 + TerminalPaletteSize;

    /// <summary>
    /// Default colors, palette colors 0-15, and a trailing primary device attributes (DA1) request.
    /// Every terminal answers DA1 and terminals answer in order, so the DA1 reply marks the end of the
    /// color replies, including for terminals that ignore the color queries.
    /// </summary>
    private static readonly string TerminalColorQuery =
        "\x1b]10;?\x07\x1b]11;?\x07"
        + string.Concat(Enumerable.Range(0, TerminalPaletteSize).Select(index => $"\x1b]4;{index};?\x07"))
        + "\x1b[c";

    [GeneratedRegex(@"\A\x1b\[\?[0-9;]*c\z")]
    private static partial Regex DeviceAttributesResponseRegex();

    [GeneratedRegex(@"\A\x1b\[6;([0-9]+);([0-9]+)t\z")]
    private static partial Regex CellSizeResponseRegex();

    public void SetTerminalColorSchemeNotifications(bool enabled)
    {
        if (_terminalColorSchemeNotificationsEnabled == enabled)
        {
            return;
        }
        _terminalColorSchemeNotificationsEnabled = enabled;
        if (!_stopped)
        {
            Terminal.Write(enabled ? "\x1b[?2031h" : "\x1b[?2031l");
        }
    }

    public Action OnTerminalColorSchemeChange(Action<TerminalColorScheme> listener)
    {
        _colorSchemeListeners.Add((listener, () => { }));
        return () => _colorSchemeListeners.RemoveAll(x => x.Listener == listener);
    }

    public Task<TerminalColorsSnapshot> QueryTerminalColorsAsync(TerminalColorQueryOptions options)
    {
        var tcs = new TaskCompletionSource<TerminalColorsSnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var query = new PendingTerminalColorQuery(tcs, options.OnLateReply)
        {
            // Until the timeout, replies resolve the task; afterwards they go to `OnLateReply`.
            Deliver = snapshot => tcs.TrySetResult(snapshot),
        };
        // Resolve with the replies so far, and keep collecting late replies for `OnLateReply`.
        query.Timer = new Timer(
            _ =>
            {
                query.Deliver = options.OnLateReply;
                tcs.TrySetResult(TerminalColorQueryResult(query));
            },
            null,
            options.TimeoutMs,
            Timeout.Infinite);
        _pendingTerminalColorQueries.Add(query);
        Terminal.Write(TerminalColorQuery);
        return tcs.Task;
    }

    /// <summary>Whether <paramref name="data"/> was a terminal color/scheme/cell-size response, and consumed.</summary>
    private bool ConsumeTerminalColorResponse(string data)
    {
        if (_pendingTerminalColorQueries.Count == 0)
        {
            return false;
        }
        var query = _pendingTerminalColorQueries[0];
        if (DeviceAttributesResponseRegex().IsMatch(data))
        {
            _pendingTerminalColorQueries.RemoveAt(0);
            CompleteTerminalColorQuery(query);
            return true;
        }

        var response = TerminalColors.ParseOscColorResponse(data);
        if (response is not { } reply)
        {
            return false;
        }

        var key = reply.Target switch
        {
            OscColorTarget.Foreground => "foreground",
            OscColorTarget.Background => "background",
            OscColorTarget.Palette palette => palette.Index.ToString(CultureInfo.InvariantCulture),
            _ => throw new InvalidOperationException($"Unknown OSC color target: {reply.Target}"),
        };
        if (query.Deliver is null || !query.Replied.Add(key))
        {
            return true;
        }
        switch (reply.Target)
        {
            case OscColorTarget.Foreground:
                query.Foreground = reply.Rgb;
                break;
            case OscColorTarget.Background:
                query.Background = reply.Rgb;
                break;
            case OscColorTarget.Palette palette when palette.Index < TerminalPaletteSize:
                query.Palette[palette.Index] = reply.Rgb;
                break;
        }
        if (query.Replied.Count == TerminalColorReplyCount)
        {
            CompleteTerminalColorQuery(query);
        }
        return true;
    }

    private static TerminalColorsSnapshot TerminalColorQueryResult(PendingTerminalColorQuery query)
    {
        var palette = query.Palette.All(color => color is not null)
            ? query.Palette.Select(color => color!.Value).ToArray()
            : null;
        return new TerminalColorsSnapshot(query.Foreground, query.Background, palette);
    }

    private static void CompleteTerminalColorQuery(PendingTerminalColorQuery query)
    {
        var deliver = query.Deliver;
        query.Deliver = null;
        query.Timer?.Dispose();
        query.Timer = null;
        deliver?.Invoke(TerminalColorQueryResult(query));
    }

    private bool ConsumeTerminalColorSchemeReport(string data)
    {
        var scheme = TerminalColors.ParseTerminalColorSchemeReport(data);
        if (scheme is null)
        {
            return false;
        }

        foreach (var (listener, _) in _colorSchemeListeners.ToArray())
        {
            listener(scheme.Value);
        }
        return true;
    }

    private bool ConsumeCellSizeResponse(string data)
    {
        // Response format: ESC [ 6 ; height ; width t
        var match = CellSizeResponseRegex().Match(data);
        if (!match.Success)
        {
            return false;
        }

        var heightPx = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var widthPx = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        if (heightPx <= 0 || widthPx <= 0)
        {
            return true;
        }

        TerminalImage.SetCellDimensions(new CellDimensions(widthPx, heightPx));
        // Invalidate all components so images re-render with correct dimensions.
        Invalidate();
        RequestRender();
        return true;
    }

    public async Task<RgbColor?> QueryTerminalBackgroundColorAsync(int timeoutMs)
    {
        var colors = await QueryTerminalColorsAsync(new TerminalColorQueryOptions { TimeoutMs = timeoutMs })
            .ConfigureAwait(false);
        return colors.Background;
    }

    public Task<TerminalColorScheme?> QueryTerminalColorSchemeAsync(int timeoutMs)
    {
        var tcs = new TaskCompletionSource<TerminalColorScheme?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Action<TerminalColorScheme>? handler = null;
        Timer? timer = null;
        var settled = false;

        void Settle(TerminalColorScheme? scheme)
        {
            if (settled)
            {
                return;
            }
            settled = true;
            timer?.Dispose();
            if (handler is not null)
            {
                _colorSchemeListeners.RemoveAll(x => x.Listener == handler);
            }
            tcs.TrySetResult(scheme);
        }

        handler = scheme => Settle(scheme);
        _colorSchemeListeners.Add((handler, () => { }));
        timer = new Timer(_ => Settle(null), null, timeoutMs, Timeout.Infinite);
        Terminal.Write("\x1b[?996n");
        return tcs.Task;
    }

    // ------------------------------------------------------------------
    // Nested overlay state
    // ------------------------------------------------------------------

    private enum OverlayFocusRestorePolicy
    {
        Clear,
        Preserve,
    }

    private sealed class OverlayStackEntry
    {
        public required IComponent Component { get; init; }
        public OverlayOptions? Options { get; init; }
        public required IComponent? PreFocus { get; set; }
        public required bool Hidden { get; set; }
        public required int FocusOrder { get; set; }

        /// <summary>Last rendered bounds, cleared at the start of every compositing pass.</summary>
        public OverlayBounds? Bounds { get; set; }
    }

    /// <summary>A visible overlay's on-screen rectangle, used for pointer hit testing.</summary>
    private sealed class RenderedOverlayLayout
    {
        public required OverlayStackEntry Entry { get; init; }
        public required int Row { get; init; }
        public required int Col { get; init; }
        public required int Width { get; init; }
        public required int Height { get; init; }
    }

    private abstract class OverlayFocusRestoreState
    {
        public static readonly InactiveState InactiveInstance = new();
        public abstract OverlayStackEntry? Overlay { get; }
        public static OverlayFocusRestoreState Inactive => InactiveInstance;

        public sealed class InactiveState : OverlayFocusRestoreState
        {
            public override OverlayStackEntry? Overlay => null;
        }
    }

    private sealed class EligibleOverlayFocusRestoreState : OverlayFocusRestoreState
    {
        public EligibleOverlayFocusRestoreState(OverlayStackEntry overlay) => Overlay = overlay;
        public override OverlayStackEntry Overlay { get; }
    }

    private sealed class BlockedOverlayFocusRestoreState : OverlayFocusRestoreState
    {
        public BlockedOverlayFocusRestoreState(OverlayStackEntry overlay, IComponent? blockedBy, OverlayFocusResume resume)
        {
            Overlay = overlay;
            BlockedBy = blockedBy;
            Resume = resume;
        }

        public override OverlayStackEntry Overlay { get; }
        public IComponent? BlockedBy { get; }
        public OverlayFocusResume Resume { get; }
    }

    private abstract class OverlayFocusResume
    {
    }

    private sealed class RestoreOverlayResume : OverlayFocusResume
    {
    }

    private sealed class FocusTargetResume : OverlayFocusResume
    {
        public FocusTargetResume(IComponent? target) => Target = target;
        public IComponent? Target { get; }
    }

    /// <summary>
    /// One in-flight <see cref="QueryTerminalColorsAsync"/> call. Port of the TS
    /// <c>PendingTerminalColorQuery</c>; <see cref="Deliver"/> is the task's completion until the
    /// timeout replaces it with <c>onLateReply</c>, and <see langword="null"/> once the query completed,
    /// so later replies are ignored.
    /// </summary>
    private sealed class PendingTerminalColorQuery(
        TaskCompletionSource<TerminalColorsSnapshot> completion,
        Action<TerminalColorsSnapshot>? onLateReply)
    {
        public TaskCompletionSource<TerminalColorsSnapshot> Completion { get; } = completion;

        public Action<TerminalColorsSnapshot>? OnLateReply { get; } = onLateReply;

        public RgbColor? Foreground { get; set; }

        public RgbColor? Background { get; set; }

        public RgbColor?[] Palette { get; } = new RgbColor?[TerminalPaletteSize];

        /// <summary>Targets that already replied, so duplicates do not count twice.</summary>
        public HashSet<string> Replied { get; } = new(StringComparer.Ordinal);

        public Action<TerminalColorsSnapshot>? Deliver { get; set; }

        public Timer? Timer { get; set; }
    }
}

/// <summary>Container - a component that contains other components.</summary>
public class Container : IComponent
{
    public List<IComponent> Children { get; } = new();
    private readonly object _childrenGate = new();
    private long _childrenVersion;

    /// <summary>
    /// Child heights observed during the last render, reused for hit-testing when the width is
    /// unchanged (port of <c>Container.mouseLayout</c>).
    /// </summary>
    private (int Width, long Version, List<(IComponent Component, int Height)> Children)? _mouseLayout;

    /// <summary>Cached child lines kept across frames (#13060 / #13064 / #13299).</summary>
    private ChildLines? _childLines;

    public IReadOnlyList<IComponent> GetChildrenSnapshot() => TakeChildrenSnapshot().Children;

    private (IComponent[] Children, long Version) TakeChildrenSnapshot()
    {
        lock (_childrenGate)
        {
            return (Children.ToArray(), _childrenVersion);
        }
    }

    private void MarkChildrenChanged()
    {
        _childrenVersion++;
        _mouseLayout = null;
    }

    public virtual void AddChild(IComponent component)
    {
        lock (_childrenGate)
        {
            Children.Add(component);
            MarkChildrenChanged();
        }
    }

    public void InsertChild(int index, IComponent component)
    {
        lock (_childrenGate)
        {
            Children.Insert(index, component);
            MarkChildrenChanged();
        }
    }

    public bool InsertChildBefore(IComponent sibling, IComponent component)
    {
        lock (_childrenGate)
        {
            var index = Children.IndexOf(sibling);
            if (index < 0)
            {
                return false;
            }

            Children.Insert(index, component);
            MarkChildrenChanged();
            return true;
        }
    }

    public bool ReplaceChild(IComponent existing, IComponent replacement)
    {
        lock (_childrenGate)
        {
            var index = Children.IndexOf(existing);
            if (index < 0)
            {
                return false;
            }

            Children[index] = replacement;
            MarkChildrenChanged();
            return true;
        }
    }

    public void ReplaceChildAt(int index, IComponent component)
    {
        lock (_childrenGate)
        {
            Children[index] = component;
            MarkChildrenChanged();
        }
    }

    public virtual void RemoveChild(IComponent component)
    {
        lock (_childrenGate)
        {
            if (Children.Remove(component))
            {
                MarkChildrenChanged();
            }
        }
    }

    public virtual void Clear()
    {
        lock (_childrenGate)
        {
            Children.Clear();
            MarkChildrenChanged();
        }
    }

    /// <summary>
    /// Optional keyboard handler. Declared here rather than left to <see cref="IComponent"/>'s default
    /// implementation, because the interface map is built for the class that <em>lists</em>
    /// <see cref="IComponent"/>: a subclass that merely declares a matching public method never becomes
    /// the implementation, so <c>((IComponent)child).HandleInput(data)</c> — which is exactly how
    /// <see cref="Tui"/> drives the focused component — would silently hit the empty default (C233).
    /// Subclasses must therefore write <c>override</c>.
    /// </summary>
    public virtual void HandleInput(string data)
    {
    }

    public virtual void Invalidate()
    {
        foreach (var child in GetChildrenSnapshot())
        {
            child.Invalidate();
        }
    }

    private List<(IComponent Component, int Height)> GetMouseChildren(int width)
    {
        lock (_childrenGate)
        {
            if (_mouseLayout is { } cached
                && cached.Width == width
                && cached.Version == _childrenVersion)
            {
                return cached.Children;
            }
        }

        var (children, version) = TakeChildrenSnapshot();
        var mouseChildren = children
            .Select(child => (Component: child, Height: child.Render(width).Length))
            .ToList();

        lock (_childrenGate)
        {
            if (_childrenVersion == version)
            {
                _mouseLayout = (width, version, mouseChildren);
            }
        }

        return mouseChildren;
    }

    public virtual TuiMouseEventResult? HandleMouse(TuiMouseEvent @event)
    {
        if (@event.Y < 0 || @event.Y >= @event.Height)
        {
            return null;
        }

        var mouseChildren = GetMouseChildren(@event.Width);

        var childY = 0;
        foreach (var (child, childHeight) in mouseChildren)
        {
            if (@event.Y >= childY && @event.Y < childY + childHeight)
            {
                var childEvent = @event.Clone();
                childEvent.Y = @event.Y - childY;
                childEvent.Height = childHeight;
                var result = MouseDispatch.Dispatch(child, childEvent);
                if (result is not null && result.Focus == true && TuiComponents.HasHandleInput(this))
                {
                    result.FocusTarget = this;
                    return result;
                }
                return result;
            }
            childY += childHeight;
        }
        return null;
    }

    public virtual string[] Render(int width) => RenderChildLines(width).JoinLines();

    /// <summary>
    /// Render children without joining nested plain containers' lines (#13060 / #13064).
    /// </summary>
    internal ChildLines RenderChildLines(int width)
    {
        var (children, version) = TakeChildrenSnapshot();
        var rendered = ChildLines.Render(children, width, _childLines);
        _childLines = rendered;

        var mouseChildren = new List<(IComponent Component, int Height)>(children.Length);
        for (var i = 0; i < children.Length; i++)
        {
            mouseChildren.Add((children[i], rendered.Entries[i].Height));
        }

        lock (_childrenGate)
        {
            if (_childrenVersion == version)
            {
                _mouseLayout = (width, version, mouseChildren);
            }
        }

        return rendered;
    }

    /// <summary>The <see cref="ChildLines"/> kept from the last render, read by <see cref="Components.ScrollView"/>.</summary>
    internal ChildLines? GetRenderedChildLines() => _childLines;
}

/// <summary>Static helpers from <c>tui.ts</c>.</summary>
public static class Tui
{
    public const string CursorMarker = "\x1b_pi:c\x07";

    /// <summary>
    /// Zero-width APC markers around the text a component draws as the cursor. They stay unresolved
    /// in the component output so the renderer can decide how to draw them - see
    /// <see cref="TuiBase.ResolveFakeCursors"/>.
    /// </summary>
    public const string FakeCursorStart = "\x1b_pi:fc\x07";

    /// <inheritdoc cref="FakeCursorStart"/>
    public const string FakeCursorEnd = "\x1b_pi:/fc\x07";

    /// <summary>Segment reset: SGR reset plus OSC 8 hyperlink close.</summary>
    public const string SegmentReset = "\x1b[0m\x1b]8;;\x07";

    /// <summary>Wrap text in fake cursor markers.</summary>
    public static string RenderFakeCursor(string text) => FakeCursorStart + text + FakeCursorEnd;

    /// <summary>Type guard for <see cref="IFocusable"/>.</summary>
    public static bool IsFocusable(IComponent? component) => component is IFocusable;

    /// <summary>Composite overlay content into a terminal line at a fixed column.</summary>
    /// <summary>
    /// 丢弃与 overlay 矩形（按行和列）相交的图像 placement。<paramref name="viewportStart"/> 之上的
    /// 行坐标是视口相对的；Kitty 图像向下延伸，所以视口上方的图像行也可能伸进来。
    /// </summary>
    internal static void HideImagesUnderOverlay(List<string> lines, OverlayBounds overlay, int viewportStart)
    {
        if (overlay.Height == 0) return;
        for (var index = Math.Max(0, viewportStart - TerminalImage.MaxKittyImageRows);
             index < lines.Count;
             index++)
        {
            if (TerminalImage.GetImageLineExtent(lines[index]) is not { } extent) continue;
            var firstRow = index + extent.FirstRow - viewportStart;
            var lastRow = index + extent.LastRow - viewportStart;
            if (firstRow < overlay.Row + overlay.Height
                && lastRow >= overlay.Row
                && extent.StartCol < overlay.Col + overlay.Width
                && extent.EndCol > overlay.Col)
            {
                lines[index] = TerminalImage.StripImageSequences(lines[index]);
            }
        }
    }

    public static string CompositeTuiLine(string baseLine, string overlayLine, int startCol, int overlayWidth, int totalWidth)
    {
        if (TerminalImage.IsImageLine(baseLine))
        {
            return baseLine;
        }

        var afterStart = startCol + overlayWidth;
        var (before, beforeWidth, after, afterWidth) =
            TextLayout.ExtractSegments(baseLine, startCol, afterStart, totalWidth - afterStart, strictAfter: true);
        var (overlayText, overlayTextWidth) = TextLayout.SliceWithWidth(overlayLine, 0, overlayWidth, strict: true);
        var beforePad = Math.Max(0, startCol - beforeWidth);
        var overlayPad = Math.Max(0, overlayWidth - overlayTextWidth);
        var actualBeforeWidth = Math.Max(startCol, beforeWidth);
        var actualOverlayWidth = Math.Max(overlayWidth, overlayTextWidth);
        var afterTarget = Math.Max(0, totalWidth - actualBeforeWidth - actualOverlayWidth);
        var afterPad = Math.Max(0, afterTarget - afterWidth);
        var result = before
            + new string(' ', beforePad)
            + SegmentReset
            + overlayText
            + new string(' ', overlayPad)
            + SegmentReset
            + after
            + new string(' ', afterPad);

        return UnicodeWidth.VisibleWidth(result) <= totalWidth
            ? result
            : TextLayout.SliceByColumn(result, 0, totalWidth, strict: true);
    }
}
