using System.Text.Json.Nodes;
using Xunit;

namespace Pi.Env.Tests;

/// <summary>v1.11.0 协议与路径回归测试：TerminalForeground 标记联合解析与 RemoteUploadsDir。</summary>
public sealed class V1110ProtocolTests
{
    [Fact]
    public void ParseForegroundReply_ParsesV1110TaggedUnionAndLegacyFallback()
    {
        var job = RemoteTerminal.ParseForegroundReply(new JsonObject
        {
            ["kind"] = "job",
            ["name"] = "vim",
            ["pid"] = 4242,
        });
        Assert.Equal(TerminalForegroundKind.Job, job.Kind);
        Assert.Equal("vim", job.Name);
        Assert.Equal(4242, job.Pid);

        var program = RemoteTerminal.ParseForegroundReply(new JsonObject { ["kind"] = "program" });
        Assert.Equal(TerminalForegroundKind.Program, program.Kind);
        Assert.Null(program.Name);

        var unknown = RemoteTerminal.ParseForegroundReply(new JsonObject { ["kind"] = "unknown" });
        Assert.Equal(TerminalForegroundKind.Unknown, unknown.Kind);

        // 旧版守护进程仅返回 { foreground: { name, pid } | null }
        var legacyBusy = RemoteTerminal.ParseForegroundReply(new JsonObject
        {
            ["foreground"] = new JsonObject { ["name"] = "less", ["pid"] = 99 },
        });
        Assert.Equal(TerminalForegroundKind.Job, legacyBusy.Kind);
        Assert.Equal("less", legacyBusy.Name);
        Assert.Equal(99, legacyBusy.Pid);

        var legacyIdle = RemoteTerminal.ParseForegroundReply(new JsonObject { ["foreground"] = null });
        Assert.Equal(TerminalForegroundKind.Program, legacyIdle.Kind);
    }

    [Fact]
    public void RemoteUploadsDir_UsesPlatformDefaultsAndWindowsDataHome()
    {
        var emptyDrives = new Dictionary<string, string>();
        // Linux 忽略 XDG/DataHome，始终落在 ~/.local/share/pi/uploads。
        var linux = new RemoteInfo(
            1, "1.11.0", "linux", "x86_64", "/home/u", "/tmp", "/", "/home/u", emptyDrives, 1,
            DataHome: "/srv/data");
        Assert.Equal("/home/u/.local/share/pi/uploads", PiEnvPaths.RemoteUploadsDir(linux));

        // Windows 使用 LOCALAPPDATA（来自 DataHome）或默认 AppData\Local\Pi\uploads。
        var windowsWithDataHome = new RemoteInfo(
            1, "1.11.0", "windows", "x86_64", @"C:\Users\u", @"C:\Temp", @"\", @"C:\Users\u", emptyDrives, 1,
            DataHome: @"D:\LocalData");
        Assert.Equal(@"D:\LocalData\Pi\uploads", PiEnvPaths.RemoteUploadsDir(windowsWithDataHome));

        var windowsDefault = new RemoteInfo(
            1, "1.11.0", "windows", "x86_64", @"C:\Users\u", @"C:\Temp", @"\", @"C:\Users\u", emptyDrives, 1);
        Assert.Equal(@"C:\Users\u\AppData\Local\Pi\uploads", PiEnvPaths.RemoteUploadsDir(windowsDefault));
    }
}
