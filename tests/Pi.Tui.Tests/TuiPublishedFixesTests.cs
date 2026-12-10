using Pi.Tui;
using Pi.Tui.Components;
using Xunit;

namespace Pi.Tui.Tests;

/// <summary>上游 1.6.1 / 1.7.0 / 1.8.0 的若干 TUI 叶子修复回归。</summary>
public class TuiPublishedFixesTests
{
    /// <summary>#12416：超长 URL 不再发 OSC 8 超链接（终端属性缓冲可能耗尽堆）。</summary>
    [Fact]
    public void HyperlinkSkipsUrlsOver8192Characters()
    {
        Assert.Equal("label", TerminalImage.Hyperlink("label", new string('a', 8193)));
        Assert.Contains("\x1b]8;;", TerminalImage.Hyperlink("label", new string('a', 8192)));
    }

    /// <summary>#12541：SettingsList 提示取配置键位，未硬编码 Enter/Esc。</summary>
    [Fact]
    public void SettingsListHintUsesConfiguredKeybindings()
    {
        SettingsList.UseLegacyHintsForCorpus = false;
        var theme = new SettingsListTheme
        {
            Label = (text, _) => text,
            Value = (text, _) => text,
            Description = text => text,
            Cursor = ">",
            Hint = text => text,
        };
        var list = new SettingsList([new SettingItem { Id = "x", Label = "X" }], 5, theme,
            (_, _) => { }, () => { });
        var hint = string.Join("\n", list.Render(60));
        Assert.Contains("enter/space to change", hint);
        Assert.Contains("escape/ctrl+c to cancel", hint);
        Assert.DoesNotContain("Esc to cancel", hint);
    }

    /// <summary>#12727/#12728 配套的键位默认值：shift+backspace / shift+delete 纳入删除键位。</summary>
    [Fact]
    public void DeleteKeybindingsIncludeShiftVariants()
    {
        var kb = GlobalKeybindings.Get();
        Assert.Contains("shift+backspace", kb.GetKeys(TuiKeybindingIds.EditorDeleteCharBackward));
        Assert.Contains("shift+delete", kb.GetKeys(TuiKeybindingIds.EditorDeleteCharForward));
    }

    /// <summary>#12389：未闭合的货币 $ 之后仍按 Markdown 渲染，不把整段变成原始文本。</summary>
    [Fact]
    public void MarkdownAfterUnclosedCurrencyDollarStillRendersBold()
    {
        var options = new MarkdownOptions { RenderLatex = true };
        var markdown = new Markdown("Costs +$50 for **this** option.", 0, 0, Theme(), null, options);
        var rendered = string.Join("\n", markdown.Render(60));
        Assert.Contains("[this]", rendered);
        Assert.DoesNotContain("**this**", rendered);
    }

    private static MarkdownTheme Theme() => new()
    {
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
        Bold = text => $"[{text}]",
        Italic = text => text,
        Strikethrough = text => text,
        Underline = text => text,
    };
}
