namespace Pi.Tui;

/// <summary>
/// A place in a container's rendered output that survives rewrapping when terminal width changes
/// (port of upstream <c>ChildLinesAnchor</c>, #13299).
/// </summary>
public sealed record ChildLinesAnchor
{
    public required IReadOnlyList<int> Path { get; init; }

    public required IComponent Component { get; init; }

    /// <summary>Visible characters of the leaf child above the anchored row.</summary>
    public required int TextBefore { get; init; }

    /// <summary>True when anchored on a blank row; false when anchored on a row with text.</summary>
    public required bool IsBlank { get; init; }

    /// <summary>Consecutive blank rows immediately above the anchored blank row.</summary>
    public int BlankRowsAbove { get; init; }
}

/// <summary>
/// One child's output inside <see cref="ChildLines"/>: either rendered lines or a nested plain
/// <see cref="Container"/>'s own <see cref="ChildLines"/>, avoiding intermediate array copies (#13064).
/// </summary>
internal abstract record ChildLinesEntry
{
    public abstract int Height { get; }

    public sealed record Lines(string[] Value) : ChildLinesEntry
    {
        public override int Height => Value.Length;
    }

    public sealed record Nested(ChildLines Value) : ChildLinesEntry
    {
        public override int Height => Value.Height;
    }
}

/// <summary>
/// Child output of a container kept across frames (port of upstream <c>ChildLines</c>, #13060 / #13064 / #13299).
/// Lines are joined lazily on <see cref="JoinLines"/> so nested plain containers only copy once at the outermost level.
/// </summary>
public sealed class ChildLines
{
    private string[]? _joined;

    internal ChildLines(int width, IComponent[] children, ChildLinesEntry[] entries)
    {
        Width = width;
        Children = children;
        Entries = entries;
        var height = 0;
        for (var i = 0; i < entries.Length; i++)
        {
            height += entries[i].Height;
        }

        Height = height;
    }

    public int Width { get; }

    public IComponent[] Children { get; }

    internal ChildLinesEntry[] Entries { get; }

    public int Height { get; }

    /// <summary>
    /// All children's lines as a single array. Joined lazily once and cached across frames while unchanged.
    /// </summary>
    public string[] JoinLines()
    {
        if (_joined is { } existing)
        {
            return existing;
        }

        if (Height == 0)
        {
            _joined = Array.Empty<string>();
            return _joined;
        }

        var lines = new string[Height];
        AppendEntries(Entries, lines, 0);
        _joined = lines;
        return lines;
    }

    /// <summary>Anchor identifying the content displayed at <paramref name="row"/> across width changes.</summary>
    public ChildLinesAnchor? AnchorAt(int row)
    {
        if (row < 0 || row >= Height)
        {
            return null;
        }

        var path = new List<int>();
        var current = this;
        var offset = row;
        while (true)
        {
            var index = 0;
            while (index < current.Entries.Length && offset >= current.Entries[index].Height)
            {
                offset -= current.Entries[index].Height;
                index++;
            }

            if (index >= current.Entries.Length)
            {
                return null;
            }

            path.Add(index);
            var entry = current.Entries[index];
            if (entry is ChildLinesEntry.Nested nested)
            {
                current = nested.Value;
                continue;
            }

            var lines = ((ChildLinesEntry.Lines)entry).Value;
            var textBefore = 0;
            for (var line = 0; line < offset; line++)
            {
                textBefore += CountText(lines[line]);
            }

            var isBlank = CountText(lines[offset]) == 0;
            var blankRowsAbove = 0;
            if (isBlank)
            {
                while (blankRowsAbove < offset && CountText(lines[offset - blankRowsAbove - 1]) == 0)
                {
                    blankRowsAbove++;
                }
            }

            return new ChildLinesAnchor
            {
                Path = path,
                Component = current.Children[index],
                TextBefore = textBefore,
                IsBlank = isBlank,
                BlankRowsAbove = blankRowsAbove,
            };
        }
    }

    /// <summary>Row showing <paramref name="anchor"/> in this output, or null if the component at that path changed.</summary>
    public int? RowOf(ChildLinesAnchor anchor)
    {
        var found = FollowPath(this, anchor.Path, anchor.Component);
        if (found is null)
        {
            return null;
        }

        var (baseRow, lines) = found.Value;
        var index = 0;
        var count = 0;
        if (!anchor.IsBlank)
        {
            while (index < lines.Length && count + CountText(lines[index]) <= anchor.TextBefore)
            {
                count += CountText(lines[index]);
                index++;
            }
        }
        else
        {
            while (index < lines.Length && count < anchor.TextBefore)
            {
                count += CountText(lines[index++]);
            }

            for (var blank = 0; blank < anchor.BlankRowsAbove && index + 1 < lines.Length; blank++)
            {
                if (CountText(lines[index + 1]) > 0)
                {
                    break;
                }

                index++;
            }
        }

        return baseRow + Math.Min(index, Math.Max(0, lines.Length - 1));
    }

    private static (int Row, string[] Lines)? FollowPath(
        ChildLines childLines, IReadOnlyList<int> path, IComponent component)
    {
        var current = childLines;
        var row = 0;
        for (var depth = 0; depth < path.Count; depth++)
        {
            var index = path[depth];
            if (index < 0 || index >= current.Entries.Length)
            {
                return null;
            }

            for (var previous = 0; previous < index; previous++)
            {
                row += current.Entries[previous].Height;
            }

            var entry = current.Entries[index];
            if (depth == path.Count - 1)
            {
                return entry is ChildLinesEntry.Lines lines && ReferenceEquals(current.Children[index], component)
                    ? (row, lines.Value)
                    : null;
            }

            if (entry is not ChildLinesEntry.Nested nested)
            {
                return null;
            }

            current = nested.Value;
        }

        return null;
    }

    /// <summary>
    /// Visible character count stable across rewrapping: skips ANSI escape sequences, spaces, NBSP,
    /// and box-drawing / block characters whose repetition follows width.
    /// </summary>
    private static int CountText(string line)
    {
        var count = 0;
        for (var index = 0; index < line.Length; index++)
        {
            var code = line[index];
            if (code == '\x1b')
            {
                if (Ansi.ExtractAnsiCode(line, index) is { Length: > 0 } ansi)
                {
                    index += ansi.Length - 1;
                }
            }
            else if (code > 0x20 && code != 0xA0 && (code < 0x2500 || code > 0x259F))
            {
                count++;
            }
        }

        return count;
    }

    private static int AppendEntries(ChildLinesEntry[] entries, string[] target, int at)
    {
        for (var i = 0; i < entries.Length; i++)
        {
            if (entries[i] is ChildLinesEntry.Nested nested)
            {
                at = AppendEntries(nested.Value.Entries, target, at);
                continue;
            }

            var part = ((ChildLinesEntry.Lines)entries[i]).Value;
            Array.Copy(part, 0, target, at, part.Length);
            at += part.Length;
        }

        return at;
    }

    internal static bool SameLines(string[] a, string[] b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }

        if (a.Length != b.Length)
        {
            return false;
        }

        for (var i = 0; i < a.Length; i++)
        {
            if (!string.Equals(a[i], b[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Render <paramref name="children"/> and reuse <paramref name="previous"/> when every child's output
    /// is unchanged (#13060 / #13064). Plain <see cref="Container"/> children are kept nested without copying.
    /// </summary>
    internal static ChildLines Render(IComponent[] children, int width, ChildLines? previous)
    {
        var count = children.Length;
        var reusable = previous is not null
            && previous.Width == width
            && previous.Children.Length == count
            ? previous
            : null;
        ChildLinesEntry[]? entries = reusable is null ? new ChildLinesEntry[count] : null;

        for (var index = 0; index < count; index++)
        {
            var child = children[index];
            var prevEntry = reusable is not null && ReferenceEquals(reusable.Children[index], child)
                ? reusable.Entries[index]
                : null;
            var entry = RenderEntry(child, width, prevEntry);

            if (entries is not null)
            {
                entries[index] = entry;
                continue;
            }

            var existingEntry = reusable!.Entries[index];
            if (ReferenceEquals(entry, existingEntry))
            {
                continue;
            }

            if (ReferenceEquals(child, reusable.Children[index])
                && entry is ChildLinesEntry.Lines newLines
                && existingEntry is ChildLinesEntry.Lines oldLines
                && SameLines(newLines.Value, oldLines.Value))
            {
                // Replace with latest array reference so the next unchanged frame hits ReferenceEquals.
                reusable.Entries[index] = entry;
                continue;
            }

            entries = new ChildLinesEntry[count];
            Array.Copy(reusable.Entries, 0, entries, 0, index);
            entries[index] = entry;
        }

        return entries is null ? reusable! : new ChildLines(width, children, entries);
    }

    private static ChildLinesEntry RenderEntry(IComponent child, int width, ChildLinesEntry? previous)
    {
        // Only plain Container (not subclasses with custom Render overrides) can be kept nested without Render().
        if (child.GetType() == typeof(Container))
        {
            var childLines = ((Container)child).RenderChildLines(width);
            return previous is ChildLinesEntry.Nested prevNested && ReferenceEquals(prevNested.Value, childLines)
                ? previous
                : new ChildLinesEntry.Nested(childLines);
        }

        var lines = child.Render(width);
        return previous is ChildLinesEntry.Lines prevLines && ReferenceEquals(prevLines.Value, lines)
            ? previous
            : new ChildLinesEntry.Lines(lines);
    }

    /// <summary>Last rendered <see cref="ChildLines"/> of a container, or null for non-containers.</summary>
    public static ChildLines? GetRendered(IComponent component)
        => component is Container container ? container.GetRenderedChildLines() : null;
}
