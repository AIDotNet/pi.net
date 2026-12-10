using Pi.Tui.Components;
using Xunit;

namespace Pi.Tui.Tests;

/// <summary>
/// 上游 1.8.0 #12676 / #12677：Input.setValue() 把光标放到新值末尾，且成为一次可撤销操作、
/// 结束当前 typing/kill/yank 序列。预填字段（/model、/login、会话重命名、扩展输入框）之后输入的
/// 字符应接在预填文本后面，而不是排在它前面。
/// </summary>
public class InputSetValueTests
{
    private const string UndoKey = "\x1f"; // ctrl+-

    [Fact]
    public void TypingAfterPrefillAppendsInsteadOfPrepending()
    {
        var input = new Input();
        input.SetValue("son");

        input.HandleInput("net");

        Assert.Equal("sonnet", input.GetValue());
    }

    [Fact]
    public void SetValueIsAnUndoStep()
    {
        var input = new Input();
        input.HandleInput("old");
        input.SetValue("new");

        input.HandleInput(UndoKey);

        Assert.Equal("old", input.GetValue());
    }

    [Fact]
    public void UndoAfterPrefillRestoresThePrefill()
    {
        var input = new Input();
        input.SetValue("prefilled");
        input.HandleInput("!");

        input.HandleInput(UndoKey);

        Assert.Equal("prefilled", input.GetValue());
    }
}
