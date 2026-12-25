using Pi.Tui.Components;
using Xunit;

namespace Pi.Tui.Tests;

/// <summary>上游 v1.11.0 的 TUI 契约变更：AutocompleteItem.trigger、MarkdownTheme.resolveLink/showLinkUrls。</summary>
public class V1110Tests
{
    [Fact]
    public async Task ApplyCompletion_KeepsValueOnProviderAndEditorStripsTriggerOnce()
    {
        // 上游 1.11.0（#13028）：provider 仍按 item.Value 插入，由 Editor 统一剥离一次 trigger，
        // 避免 `@types/` 被双重剥离成 `types/`，并保留 _removedTrigger 以支持目录内连续补全。
        var provider = new CombinedAutocompleteProvider(Environment.CurrentDirectory);
        var item = new AutocompleteItem
        {
            Value = "@src/app.ts",
            Label = "app.ts",
            Trigger = "@",
        };
        var result = provider.ApplyCompletion(["@src/ap"], 0, 7, item, "@src/ap");
        Assert.Equal("@src/app.ts ", result.Lines[0]);
        Assert.Equal(12, result.CursorCol);

        // 真实 Editor 集成：普通路径移除 `@`，以 `@` 开头的目录名保留自身 `@`，且目录后继续补全生效。
        var tempRoot = Path.Combine(Path.GetTempPath(), $"pi-tui-trigger-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(tempRoot, "src", "utils"));
        File.WriteAllText(Path.Combine(tempRoot, "src", "utils", "helper.ts"), "");
        Directory.CreateDirectory(Path.Combine(tempRoot, "@types"));
        File.WriteAllText(Path.Combine(tempRoot, "@types", "global.d.ts"), "");
        try
        {
            var tui = new TuiMainScreen(new StubTerminal(80, 24));
            var editor = new Editor(tui, PlainEditorTheme());
            CombinedAutocompleteProvider.FdProcessOverride = args =>
            {
                // 模拟 `fd` 返回目录与文件列表（含真实以 `@` 开头的 `@types/`）。
                var joined = string.Join(" ", args);
                if (joined.Contains("src", StringComparison.Ordinal))
                {
                    return (0, "utils/\nutils/helper.ts\n");
                }
                return (0, "src/\nsrc/utils/\nsrc/utils/helper.ts\n@types/\n@types/global.d.ts\n");
            };
            editor.SetAutocompleteProvider(new CombinedAutocompleteProvider(tempRoot, null, "fd"));

            static async Task WaitForAutocompleteAsync(Editor ed)
            {
                for (var i = 0; i < 100 && !ed.IsShowingAutocomplete(); i++)
                {
                    await Task.Delay(10);
                }
                Assert.True(ed.IsShowingAutocomplete());
            }

            // 1. `@sr` -> Tab 选中 `src/` -> 文本为 `src/`（不带 `@`），继续输入 `u` -> Tab 选中 `utils/` -> `src/utils/`。
            foreach (var ch in "@sr") editor.HandleInput(ch.ToString());
            await WaitForAutocompleteAsync(editor);
            editor.HandleInput("\t");
            Assert.Equal("src/", editor.GetText());

            editor.HandleInput("u");
            await WaitForAutocompleteAsync(editor);
            editor.HandleInput("\t");
            Assert.Equal("src/utils/", editor.GetText());

            // 2. `@ty` -> Tab 选中 `@types/` -> 文本保留目录自身的 `@`，为 `@types/` 而非 `types/`。
            editor.SetText("");
            foreach (var ch in "@ty") editor.HandleInput(ch.ToString());
            await WaitForAutocompleteAsync(editor);
            editor.HandleInput("\t");
            Assert.Equal("@types/", editor.GetText());
        }
        finally
        {
            CombinedAutocompleteProvider.FdProcessOverride = null;
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    private sealed class StubTerminal(int columns, int rows) : ITerminal
    {
        public int Columns { get; set; } = columns;
        public int Rows { get; set; } = rows;
        public bool KittyProtocolActive => false;
        public void Start(Action<string> onInput, Action onResize) { }
        public void Stop() { }
        public Task DrainInputAsync(int maxMs = 1000, int idleMs = 50) => Task.CompletedTask;
        public void Write(string data) { }
        public void MoveBy(int lines) { }
        public void HideCursor() { }
        public void ShowCursor() { }
        public void ClearLine() { }
        public void ClearFromCursor() { }
        public void ClearScreen() { }
        public void SetTitle(string title) { }
        public void SetProgress(bool active) { }
    }

    private static EditorTheme PlainEditorTheme() => new()
    {
        BorderColor = text => text,
        SelectList = new SelectListTheme
        {
            SelectedPrefix = text => text,
            SelectedText = text => text,
            Description = text => text,
            ScrollInfo = text => text,
            NoMatch = text => text,
        },
    };

    [Fact]
    public void ApplyCompletion_KeepsValueWhenTriggerMissing()
    {
        var provider = new CombinedAutocompleteProvider(Environment.CurrentDirectory);
        var item = new AutocompleteItem { Value = "plain/path.ts", Label = "path.ts" };
        var result = provider.ApplyCompletion(["plain/pa"], 0, 8, item, "plain/pa");
        Assert.Equal("plain/path.ts", result.Lines[0]);
    }

    [Fact]
    public void BuildCompletionValue_ProtectsPromptLikePathsWhenTriggerIsRemoved()
    {
        // 上游 1.11.0：Editor 去掉 `@` 后，`!date` 与 `/export` 必须仍是路径而非命令。
        Assert.Equal("@./!date", CombinedAutocompleteProvider.BuildCompletionValue("!date", true, false));
        Assert.Equal("@\"/export\"", CombinedAutocompleteProvider.BuildCompletionValue("/export", true, false));
        Assert.Equal("@src/main.ts", CombinedAutocompleteProvider.BuildCompletionValue("src/main.ts", true, false));
    }

    [Fact]
    public void Markdown_UnresolvableLink_RendersAsPlainTextWithTarget()
    {
        var markdown = new Markdown("[notes](notes/plan.md)", 0, 0, PlainTheme());
        var text = string.Concat(markdown.Render(80));
        Assert.Contains("notes", text);
        Assert.Contains("(notes/plan.md)", text);
        Assert.DoesNotContain("\x1b]8;;", text);
    }

    [Fact]
    public void Markdown_ResolveLink_AllowsCustomFileUrlAndShowLinkUrls()
    {
        TerminalImage.SetCapabilityOverrides(new CapabilityOverrides { Hyperlinks = true });
        try
        {
            var theme = PlainTheme(
                resolveLink: href => href.StartsWith("notes/", StringComparison.Ordinal) ? "file:///tmp/" + href : null);
            var markdown = new Markdown("[notes](notes/plan.md)", 0, 0, theme);
            var text = string.Concat(markdown.Render(80));
            Assert.Contains("\x1b]8;;file:///tmp/notes/plan.md\x1b\\", text);
            Assert.DoesNotContain("(notes/plan.md)", text);

            theme = PlainTheme(
                resolveLink: href => href.StartsWith("notes/", StringComparison.Ordinal) ? "file:///tmp/" + href : null,
                showLinkUrls: true);
            markdown = new Markdown("[notes](notes/plan.md)", 0, 0, theme);
            var withUrls = string.Concat(markdown.Render(80));
            Assert.Contains("\x1b]8;;file:///tmp/notes/plan.md\x1b\\", withUrls);
            Assert.Contains("(notes/plan.md)", withUrls);
        }
        finally
        {
            TerminalImage.SetCapabilityOverrides(new CapabilityOverrides());
        }
    }

    [Fact]
    public void UndoStack_CapsAt1000Entries()
    {
        var stack = new UndoStack<int>(value => value);
        for (var i = 0; i < 1050; i++)
        {
            stack.Push(i);
        }

        Assert.Equal(1000, stack.Length);
        Assert.Equal(1049, stack.Pop());
        var popped = 1;
        int? last = null;
        while (stack.Length > 0)
        {
            last = stack.Pop();
            popped++;
        }

        Assert.Equal(1000, popped);
        Assert.Equal(50, last);
    }

    [Fact]
    public void Spacer_ReusesCachedEmptyLineArray()
    {
        var spacer = new Spacer(3);
        var first = spacer.Render(80);
        var second = spacer.Render(40);
        Assert.Same(first, second);
        Assert.Equal(["", "", ""], first);

        spacer.SetLines(2);
        var resized = spacer.Render(80);
        Assert.NotSame(first, resized);
        Assert.Equal(["", ""], resized);
    }

    [Fact]
    public void Box_DoesNotSampleBgFnPerFrameAndInvalidatesOnSetBgFn()
    {
        var calls = 0;
        var box = new Box(1, 0, text =>
        {
            calls++;
            return $"[bg1:{text}]";
        });
        box.AddChild(new Text("hello", 0, 0));

        var first = box.Render(20);
        var callsAfterFirst = calls;
        Assert.Equal(1, callsAfterFirst);
        var second = box.Render(20);
        Assert.Equal(callsAfterFirst, calls);
        Assert.Equal(first, second);

        box.SetBgFn(text =>
        {
            calls++;
            return $"[bg2:{text}]";
        });
        var third = box.Render(20);
        Assert.Contains("[bg2:", third[0]);
    }

    [Fact]
    public void Container_ReusesChildLinesAndFlattensNestedContainers()
    {
        var renders = 0;
        var counting = new CountingComponent(() => renders++, ["line-a", "line-b"]);
        var inner = new Container();
        inner.AddChild(counting);
        var outer = new Container();
        outer.AddChild(inner);
        outer.AddChild(new Text("tail", 0, 0));

        var first = outer.Render(40);
        Assert.Equal(1, renders);
        Assert.Equal(["line-a", "line-b", "tail"], first.Select(line => line.TrimEnd()).ToArray());

        // Width unchanged: ChildLines reuses cached child arrays (nested plain container single-join).
        var second = outer.Render(40);
        Assert.Equal(first, second);
        Assert.Equal(2, renders); // CountingComponent doesn't cache internally, but Container flattens into one ChildLines
        var childLines = outer.GetRenderedChildLines();
        Assert.NotNull(childLines);
        Assert.Equal(3, childLines!.Height);
    }

    [Fact]
    public void ScrollView_AnchorsScrollPositionAcrossWidthChanges()
    {
        var content = new Container();
        for (var i = 0; i < 30; i++)
        {
            content.AddChild(new Text($"item-{i:D2}: " + new string('x', 30), 0, 0));
        }

        var scrollView = new ScrollView(content);
        var wideLines = content.Render(60);
        scrollView.UpdateLayout(wideLines.Length, 5, () => { });
        // 滚动到第 15 条可见处。
        scrollView.ScrollTo(15);
        var topMarkerBefore = wideLines[scrollView.ScrollTop].Split(':')[0];

        // 终端变窄导致每条换行成多行，锚点应让顶部仍停留在同一条目处。
        var narrowLines = content.Render(25);
        scrollView.UpdateLayout(narrowLines.Length, 5, () => { });
        var visibleNarrow = string.Join("\n", narrowLines.Skip(scrollView.ScrollTop).Take(5));
        Assert.Contains(topMarkerBefore, visibleNarrow);
    }

    private sealed class CountingComponent(Action onRender, string[] lines) : IComponent
    {
        public string[] Render(int width)
        {
            onRender();
            return lines;
        }
    }

    private static MarkdownTheme PlainTheme(
        Func<string, string?>? resolveLink = null, bool showLinkUrls = false) => new()
    {
        ResolveLink = resolveLink,
        ShowLinkUrls = showLinkUrls,
        Heading = text => text,
        Link = text => text,
        LinkUrl = text => text,
        Code = text => text,
        CodeBlock = text => text,
        CodeBlockBorder = text => text,
        Quote = text => text,
        QuoteBorder = text => text,
        Hr = text => text,
        ListBullet = text => text,
        Bold = text => text,
        Italic = text => text,
        Strikethrough = text => text,
        Underline = text => text,
    };
}
