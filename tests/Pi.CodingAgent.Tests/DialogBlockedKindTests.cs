using Pi.CodingAgent.Core.Extensions;
using Pi.Tui;
using Xunit;

namespace Pi.CodingAgent.Tests;

/// <summary>上游 1.6.1：扩展对话框可通过 blockedKind 指定 permission/question/login 状态。</summary>
public class DialogBlockedKindTests
{
    [Fact]
    public void BlockedKindIsCarriedInDialogOptions()
    {
        var permission = new ExtensionUIDialogOptions { BlockedKind = ProgramStatusKind.Permission };
        var auth = new ExtensionUIDialogOptions { BlockedKind = ProgramStatusKind.Auth };
        var none = new ExtensionUIDialogOptions();

        Assert.Equal(ProgramStatusKind.Permission, permission.BlockedKind);
        Assert.Equal(ProgramStatusKind.Auth, auth.BlockedKind);
        Assert.Null(none.BlockedKind);
        Assert.Equal(ProgramStatusKind.Question, none.BlockedKind ?? ProgramStatusKind.Question);
    }
}
