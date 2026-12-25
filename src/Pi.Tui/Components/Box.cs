namespace Pi.Tui.Components;

/// <summary>Box component - a container that applies padding and background to all children.</summary>
/// <remarks>
/// Not sealed: the edit tool's call component is a <c>Box</c> with extra renderer fields, exactly as the
/// TS models it (<c>type EditCallRenderComponent = Box &amp; {...}</c>). <see cref="Pi.Tui.Components.Text"/>
/// is unsealed for the same reason — <c>Loader</c> derives from it.
/// Unlike TS (single-threaded event loop), the render timer enumerates children on a pool thread while
/// agent events mutate them, so child access mirrors <see cref="Pi.Tui.Container"/>'s gate + snapshot
/// scheme (T35).
/// </remarks>
public class Box : IComponent
{
    private sealed record RenderCache(string[] ChildLines, int Width, string[] Lines);

    public List<IComponent> Children { get; } = new();

    private readonly object _childrenGate = new();
    private long _childrenVersion;

    private int _paddingX;
    private readonly int _paddingY;
    private Func<string, string>? _bgFn;
    private ChildLines? _childLines;
    private RenderCache? _cache;

    /// <summary>
    /// Child heights observed during the last render, reused for mouse hit-testing when the content
    /// width is unchanged (port of the TS <c>Box.mouseLayout</c>).
    /// </summary>
    private (int Width, List<(IComponent Component, int Height)> Children)? _mouseLayout;

    public Box(int paddingX = 1, int paddingY = 1, Func<string, string>? bgFn = null)
    {
        _paddingX = paddingX;
        _paddingY = paddingY;
        _bgFn = bgFn;
    }

    /// <summary>Current left/right padding. TS <c>private paddingX</c>.</summary>
    /// <remarks>
    /// TS's <c>private</c> is erased at runtime, so a renderer (or a test) can read a component's
    /// state directly. C#'s is not, and the tool renderers of 4f-1 build boxes whose shape the
    /// differential corpus has to observe, so the state is exposed read-only here.
    /// </remarks>
    public int PaddingX => _paddingX;

    /// <summary>Current top/bottom padding. TS <c>private paddingY</c>.</summary>
    public int PaddingY => _paddingY;

    /// <summary>The background function, if any. TS <c>private bgFn</c> (readable at runtime).</summary>
    public Func<string, string>? BgFn => _bgFn;

    public void AddChild(IComponent component)
    {
        lock (_childrenGate)
        {
            Children.Add(component);
            MarkChildrenChanged();
        }
        InvalidateCache();
    }

    public void RemoveChild(IComponent component)
    {
        lock (_childrenGate)
        {
            if (!Children.Remove(component))
            {
                return;
            }
            MarkChildrenChanged();
        }
        InvalidateCache();
    }

    public void Clear()
    {
        lock (_childrenGate)
        {
            Children.Clear();
            MarkChildrenChanged();
        }
        InvalidateCache();
    }

    /// <summary>Copy of the child list taken under the gate; enumerating the live list races the
    /// render timer against agent-event mutations (T35).</summary>
    private (IComponent[] Children, long Version) TakeChildrenSnapshot()
    {
        lock (_childrenGate)
        {
            return (Children.ToArray(), _childrenVersion);
        }
    }

    /// <summary>Must run inside <c>_childrenGate</c>: <see cref="_mouseLayout"/> is a value tuple,
    /// so its write would tear without the lock.</summary>
    private void MarkChildrenChanged()
    {
        _childrenVersion++;
        _mouseLayout = null;
    }

    /// <summary>
    /// Set the background function and drop the render cache (#13061). Theme-driven closures that
    /// change output without calling <see cref="SetBgFn"/> trigger <see cref="Invalidate"/>.
    /// </summary>
    public void SetBgFn(Func<string, string>? bgFn)
    {
        _bgFn = bgFn;
        InvalidateCache();
    }

    /// <summary>Set the left/right padding and drop the render cache. TS <c>setPaddingX</c>.</summary>
    public void SetPaddingX(int paddingX)
    {
        _paddingX = paddingX;
        InvalidateCache();
    }

    private void InvalidateCache() => _cache = null;

    /// <summary>
    /// Drops the render cache and invalidates children. Virtual so subclasses can rebuild their
    /// content on invalidation, exactly as the TS <c>Box</c> subclasses override
    /// <c>Container.invalidate()</c> (TS <c>Box extends Container</c>).
    /// </summary>
    public virtual void Invalidate()
    {
        InvalidateCache();
        foreach (var child in TakeChildrenSnapshot().Children)
        {
            child.Invalidate();
        }
    }

    /// <summary>
    /// Optional keyboard handler. <see cref="Box"/> is the class that lists <see cref="IComponent"/>, so
    /// the interface map is built here; a subclass that merely declares a matching public method would
    /// never become the implementation and an <see cref="IComponent"/>-typed call (exactly how
    /// <see cref="Tui"/> drives the focused component) would hit the empty default. Subclasses must
    /// therefore write <c>override</c> (C233).
    /// </summary>
    public virtual void HandleInput(string data)
    {
    }

    /// <summary>
    /// Mouse hit-testing across children with padding-aware coordinate mapping (port of the TS
    /// <c>Box.handleMouse</c>). The event coordinates are local to the padded box: content space
    /// strips <c>paddingX</c>/<c>paddingY</c>, and the hit child receives coordinates local to it.
    /// </summary>
    public TuiMouseEventResult? HandleMouse(TuiMouseEvent @event)
    {
        var contentWidth = Math.Max(1, @event.Width - _paddingX * 2);
        var contentY = @event.Y - _paddingY;
        var contentX = @event.X - _paddingX;
        if (contentY < 0 || contentX < 0 || contentX >= contentWidth)
        {
            return null;
        }

        List<(IComponent Component, int Height)>? mouseChildren;
        lock (_childrenGate)
        {
            mouseChildren = _mouseLayout is { } cached && cached.Width == contentWidth
                ? cached.Children
                : null;
        }
        if (mouseChildren is null)
        {
            mouseChildren = TakeChildrenSnapshot().Children
                .Select(child => (Component: child, Height: child.Render(contentWidth).Length))
                .ToList();
        }

        var childY = 0;
        foreach (var (child, childHeight) in mouseChildren)
        {
            if (contentY >= childY && contentY < childY + childHeight)
            {
                var childEvent = @event.Clone();
                childEvent.X = contentX;
                childEvent.Y = contentY - childY;
                childEvent.Width = contentWidth;
                childEvent.Height = childHeight;
                return MouseDispatch.Dispatch(child, childEvent);
            }

            childY += childHeight;
        }

        return null;
    }

    public string[] Render(int width)
    {
        var (children, version) = TakeChildrenSnapshot();
        if (children.Length == 0)
        {
            return Array.Empty<string>();
        }

        var contentWidth = Math.Max(1, width - _paddingX * 2);

        // Keep child lines unpadded so unchanged children preserve array identity across frames (#13060 / #13061).
        var rendered = ChildLines.Render(children, contentWidth, _childLines);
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
                _mouseLayout = (contentWidth, mouseChildren);
            }
        }

        var childLines = rendered.JoinLines();
        if (childLines.Length == 0)
        {
            return Array.Empty<string>();
        }

        // Single read: a concurrent InvalidateCache() (mutation thread) can null the field between
        // the match and the use (T35). No per-frame bgFn("test") sampling (#13061): theme changes call Invalidate().
        var cache = _cache;
        if (cache is not null && ReferenceEquals(cache.ChildLines, childLines) && cache.Width == width)
        {
            return cache.Lines;
        }

        var leftPad = _paddingX > 0 ? new string(' ', _paddingX) : "";
        var result = new string[childLines.Length + _paddingY * 2];
        var outIndex = 0;
        for (var i = 0; i < _paddingY; i++)
        {
            result[outIndex++] = ApplyBg("", width);
        }
        for (var i = 0; i < childLines.Length; i++)
        {
            var line = leftPad.Length > 0 ? leftPad + childLines[i] : childLines[i];
            result[outIndex++] = ApplyBg(line, width);
        }
        for (var i = 0; i < _paddingY; i++)
        {
            result[outIndex++] = ApplyBg("", width);
        }

        var newCache = new RenderCache(childLines, width, result);
        _cache = newCache;
        return newCache.Lines;
    }

    private string ApplyBg(string line, int width)
    {
        var visLen = UnicodeWidth.VisibleWidth(line);
        var padNeeded = Math.Max(0, width - visLen);
        var padded = line + new string(' ', padNeeded);
        return _bgFn is { } bg ? TextLayout.ApplyBackgroundToLine(padded, width, bg) : padded;
    }
}
