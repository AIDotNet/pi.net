using Pi.Tui.Components;
using Pi.Tui.Marked;
using Xunit;

namespace Pi.Tui.Tests;

public class V110PerformanceParityTests
{
    private sealed class RecordingTerminal(int columns = 40, int rows = 4) : ITerminal
    {
        public int Columns { get; set; } = columns;
        public int Rows { get; set; } = rows;
        public bool KittyProtocolActive => false;
        public List<string> Writes { get; } = [];
        public void Start(Action<string> onInput, Action onResize) { }
        public void Stop() { }
        public Task DrainInputAsync(int maxMs = 1000, int idleMs = 50) => Task.CompletedTask;
        public void Write(string data) => Writes.Add(data);
        public void MoveBy(int lines) { }
        public void HideCursor() { }
        public void ShowCursor() { }
        public void ClearLine() { }
        public void ClearFromCursor() { }
        public void ClearScreen() { }
        public void SetTitle(string title) { }
        public void SetProgress(bool active) { }
    }

    private sealed class StaticLinesComponent(string[] lines) : IComponent
    {
        public string[] Lines { get; set; } = lines;
        public string[] Render(int width) => Lines;
    }

    private static MarkdownTheme PlainTheme() => new()
    {
        Heading = s => $"[H:{s}]",
        Link = s => s,
        LinkUrl = s => s,
        Code = s => $"`{s}`",
        CodeBlock = s => s,
        CodeBlockBorder = s => s,
        Quote = s => s,
        QuoteBorder = s => s,
        Hr = s => s,
        ListBullet = s => s,
        Bold = s => $"*{s}*",
        Italic = s => $"_{s}_",
        Strikethrough = s => $"~{s}~",
        Underline = s => $"__{s}__",
    };

    [Fact]
    public void UnicodeWidthStandaloneFastPathMatchesComplexGraphemes()
    {
        string[] samples =
        [
            "hello world",
            "café naïve",
            "Привет мир Ελληνικά",
            "日本語テスト 한글 测试",
            "ＡＢＣ１２３",
            "a\u0301b\u0308c",
            "👨‍👩‍👧‍👦🇺🇸",
            "\x1b[31mred\x1b[0m\t中文",
            "→ ── ✓ こんにちは",
        ];

        foreach (var sample in samples)
        {
            var fromGraphemes = UnicodeWidth.Graphemes(Ansi.StripTerminalSequences(sample.Replace("\t", "   ")))
                .Sum(UnicodeWidth.GraphemeWidth);
            Assert.Equal(fromGraphemes, UnicodeWidth.VisibleWidth(sample));

            var withIndex = UnicodeWidth.GraphemesWithIndex(sample).ToList();
            var plain = UnicodeWidth.Graphemes(sample).ToList();
            Assert.Equal(plain, withIndex.Select(x => x.Segment).ToList());
            var expectedIndex = 0;
            foreach (var (index, segment) in withIndex)
            {
                Assert.Equal(expectedIndex, index);
                expectedIndex += segment.Length;
            }
        }

        Assert.True(UnicodeWidth.IsStandaloneGraphemeRun("abc你好こんにちは→─"));
        Assert.False(UnicodeWidth.IsStandaloneGraphemeRun("e\u0301"));
        Assert.False(UnicodeWidth.IsStandaloneGraphemeRun("👨‍👩‍👧‍👦"));
        Assert.False(UnicodeWidth.IsStandaloneGraphemeRun("한글")); // Hangul syllables are outside standalone table
    }

    [Fact]
    public void TuiMainScreenReusesPureRowsEmitsSegmentResetAndInvalidatesOnHardwareCursorChange()
    {
        var terminal = new RecordingTerminal(columns: 40, rows: 3);
        var tui = new TuiMainScreen(terminal, showHardwareCursor: false);
        var line0 = "top-0";
        var line1 = "top-1";
        var line2 = "top-2";
        var line3 = $"{Tui.CursorMarker}{Tui.FakeCursorStart}x{Tui.FakeCursorEnd}";
        var line4 = "bot-4";
        var comp = new StaticLinesComponent([line0, line1, line2, line3, line4]);
        tui.AddChild(comp);

        tui.RenderNow();
        var first = string.Concat(terminal.Writes);
        Assert.Contains("top-0" + Tui.SegmentReset, first);
        Assert.Contains("\x1b[7mx\x1b[27m" + Tui.SegmentReset, first);
        Assert.DoesNotContain(Tui.CursorMarker, first);
        var initialRedraws = tui.FullRedraws;

        // Change only the bottom line; top lines stay same string objects above viewport.
        terminal.Writes.Clear();
        comp.Lines = [line0, line1, line2, line3, "bot-4-updated"];
        tui.RenderNow();
        Assert.Equal(initialRedraws, tui.FullRedraws);
        var diff = string.Concat(terminal.Writes);
        Assert.Contains("bot-4-updated" + Tui.SegmentReset, diff);
        Assert.DoesNotContain("top-0", diff);

        // PreviousLines stores text without trailing SegmentReset.
        var state = tui.CaptureRenderState();
        Assert.Equal("top-0", state.PreviousLines[0]);
        Assert.DoesNotContain(Tui.SegmentReset, state.PreviousLines[0]);

        // Toggling hardware cursor invalidates pure rows so fake cursor re-resolves cleanly.
        terminal.Writes.Clear();
        tui.SetShowHardwareCursor(true);
        tui.RenderNow();
        var afterToggle = string.Concat(terminal.Writes);
        Assert.DoesNotContain("\x1b[7mx\x1b[27m", afterToggle);
    }

    [Fact]
    public void TuiMainScreenTracksKittyImageRowsWithoutAppendingSegmentReset()
    {
        var terminal = new RecordingTerminal(columns: 40, rows: 4);
        var tui = new TuiMainScreen(terminal);
        var imgLine = "\x1b_Gf=100,a=T,i=42,r=2;AAAA\x1b\\";
        var comp = new StaticLinesComponent([imgLine, "", "after"]);
        tui.AddChild(comp);

        tui.RenderNow();
        var output = string.Concat(terminal.Writes);
        Assert.Contains(imgLine, output);
        Assert.DoesNotContain(imgLine + Tui.SegmentReset, output);
        Assert.Contains("after" + Tui.SegmentReset, output);

        // Trigger full clear redraw; previously tracked Kitty image id 42 must be deleted.
        terminal.Writes.Clear();
        terminal.Columns = 50;
        tui.RenderNow();
        var cleared = string.Concat(terminal.Writes);
        Assert.Contains(TerminalImage.DeleteKittyImage(42), cleared);
    }

    [Fact]
    public void LatexBlockStartCutsOffAtBlankLineWithoutChangingTokens()
    {
        var src = "Paragraph one.\n\n$$\nx^2 + y^2 = z^2\n$$\n\nParagraph two.";
        var tokens = MarkedLexer.Lex(src, new MarkedOptions { Extensions = MarkedLatexExtensions.Create() });
        Assert.Contains(tokens, t => t.Type == "paragraph" && t.Text == "Paragraph one.");
        Assert.Contains(tokens, t => t.Type == "latexBlock");
        Assert.Contains(tokens, t => t.Type == "paragraph" && t.Text == "Paragraph two.");

        var plain = "First paragraph.\n   \nSecond paragraph with $a+b$.";
        var plainTokens = MarkedLexer.Lex(plain, new MarkedOptions { Extensions = MarkedLatexExtensions.Create() });
        Assert.Equal(2, plainTokens.Count(t => t.Type == "paragraph"));
    }

    [Fact]
    public void MarkdownStreamingReuseMatchesFreshRender()
    {
        var steps = new[]
        {
            "# Title\n\nFirst **bold** paragraph.\n\n",
            "# Title\n\nFirst **bold** paragraph.\n\n- item *one*\n- item `two`\n\n",
            "# Title\n\nFirst **bold** paragraph.\n\n- item *one*\n- item `two`\n\n| A | B |\n|---|---|\n| 1 | 2 |\n\n",
            "# Title\n\nFirst **bold** paragraph.\n\n- item *one*\n- item `two`\n\n| A | B |\n|---|---|\n| 1 | 2 |\n\n<!-- hidden -->\n\n```cs\nvar x = 1;\n`",
            "# Title\n\nFirst **bold** paragraph.\n\n- item *one*\n- item `two`\n\n| A | B |\n|---|---|\n| 1 | 2 |\n\n<!-- hidden -->\n\n```cs\nvar x = 1;\n```\n\nSee [ref][r].\n\n[r]: https://example.test\n",
        };

        var streaming = new Markdown("", 0, 0, PlainTheme());
        foreach (var step in steps)
        {
            streaming.SetText(step);
            var actual = streaming.Render(60);
            var expected = new Markdown(step, 0, 0, PlainTheme()).Render(60);
            Assert.Equal(expected, actual);
        }
    }
}
