using Pi.Tui.Components;
using Xunit;

namespace Pi.Tui.Tests;

/// <summary>上游 v1.11.0 的 TUI 契约变更：AutocompleteItem.trigger、MarkdownTheme.resolveLink/showLinkUrls。</summary>
public class V1110Tests
{
    [Fact]
    public void ApplyCompletion_StripsTriggerFromInsertedText()
    {
        var provider = new CombinedAutocompleteProvider(Environment.CurrentDirectory);
        var item = new AutocompleteItem
        {
            Value = "@src/app.ts",
            Label = "app.ts",
            Trigger = "@",
        };
        var result = provider.ApplyCompletion(["@src/ap"], 0, 7, item, "@src/ap");
        Assert.Equal("src/app.ts ", result.Lines[0]);
        Assert.Equal(11, result.CursorCol);
    }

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
