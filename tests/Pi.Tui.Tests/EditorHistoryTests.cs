using Pi.Tui.Components;
using Xunit;

namespace Pi.Tui.Tests;

/// <summary>上游 1.6.1 #12279：已在历史里的提示移到最前，不再重复累积（/tree 导航、/fork、/resume）。</summary>
public class EditorHistoryTests
{
    private static Editor Create() => new(new FakeTui(), new EditorTheme
    {
        BorderColor = static text => text,
        SelectList = SelectListTheme.Plain,
    });

    [Fact]
    public void RepeatedPromptMovesToFrontInsteadOfBeingStoredTwice()
    {
        var editor = Create();
        editor.AddToHistory("first");
        editor.AddToHistory("second");
        editor.AddToHistory("first");

        editor.HandleInput("\x1b[A"); // up -> first（最近一次提交）
        Assert.Equal("first", editor.GetText());
        editor.HandleInput("\x1b[A"); // up -> second
        Assert.Equal("second", editor.GetText());
        editor.HandleInput("\x1b[A"); // 没有第三条：仍停在 second
        Assert.Equal("second", editor.GetText());
    }

    [Fact]
    public void IgnoresEmptyPrompts()
    {
        var editor = Create();
        editor.AddToHistory("   ");
        editor.HandleInput("\x1b[A");
        Assert.Equal("", editor.GetText());
    }
}
