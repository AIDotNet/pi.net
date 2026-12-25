namespace Pi.Tui.Components;

/// <summary>Spacer component that renders empty lines (port of <c>components/spacer.ts</c>).</summary>
public sealed class Spacer : IComponent
{
    private int _lines;
    private string[] _cached = Array.Empty<string>();

    public Spacer(int lines = 1) => _lines = lines;

    /// <summary>Number of blank lines. TS <c>private lines</c> (readable at runtime).</summary>
    public int Lines => _lines;

    public void SetLines(int lines) => _lines = lines;

    public string[] Render(int width)
    {
        var count = Math.Max(0, _lines);
        // Reuse the same array across frames so parent containers detect unchanged children by identity (#13060).
        if (_cached.Length != count)
        {
            var next = count == 0 ? Array.Empty<string>() : new string[count];
            Array.Fill(next, "");
            _cached = next;
        }

        return _cached;
    }
}
