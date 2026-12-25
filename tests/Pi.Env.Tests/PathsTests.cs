using Xunit;

namespace Pi.Env.Tests;

public class PathsTests
{
    private static readonly IReadOnlyDictionary<string, string?> Empty = new Dictionary<string, string?>();

    [Fact]
    public void EnvPathsOn_MatchesPlatformDefaults()
    {
        var mac = PiEnvPaths.EnvPathsOn("darwin", new Dictionary<string, string?> { ["XDG_DATA_HOME"] = "/ignored" }, "/Users/me");
        Assert.Equal("/Users/me/Library/Application Support/Pi/env", mac.Data);
        Assert.Equal("/Users/me/Library/Logs/Pi/env", mac.State);
        Assert.Equal("/Users/me/Library/Application Support/Pi/tools", mac.Tools);
        Assert.Equal("/Users/me/Library/Application Support/Pi/uploads", mac.Uploads);

        var linux = PiEnvPaths.EnvPathsOn("linux", new Dictionary<string, string?> { ["XDG_DATA_HOME"] = "/custom/data", ["XDG_STATE_HOME"] = "/custom/state" }, "/home/me");
        Assert.Equal("/home/me/.local/share/pi/env", linux.Data);
        Assert.Equal("/home/me/.local/state/pi/env", linux.State);
        Assert.Equal("/home/me/.local/share/pi/tools", linux.Tools);
        Assert.Equal("/home/me/.local/share/pi/uploads", linux.Uploads);

        var android = PiEnvPaths.EnvPathsOn("android", new Dictionary<string, string?> { ["XDG_DATA_HOME"] = "/custom" }, "/data/data/com.termux/files/home");
        Assert.Equal("/data/data/com.termux/files/home/.local/share/pi/env", android.Data);
        Assert.Equal("/data/data/com.termux/files/home/.local/share/pi/tools", android.Tools);
        Assert.Equal("/data/data/com.termux/files/home/.local/share/pi/uploads", android.Uploads);

        var win = PiEnvPaths.EnvPathsOn("win32", new Dictionary<string, string?> { ["LOCALAPPDATA"] = @"D:\Local", ["APPDATA"] = @"E:\Roaming" }, @"C:\Users\me");
        Assert.Equal(@"D:\Local\Pi\env", win.Data);
        Assert.Equal(@"D:\Local\Pi\logs\env", win.State);
        Assert.Equal(@"D:\Local\Pi\tools", win.Tools);
        Assert.Equal(@"D:\Local\Pi\uploads", win.Uploads);

        var winFolders = PiEnvPaths.PiFoldersOn("win32", new Dictionary<string, string?> { ["LOCALAPPDATA"] = @"D:\Local", ["APPDATA"] = @"E:\Roaming" }, @"C:\Users\me");
        Assert.Equal(@"C:\Users\me\.config\pi", winFolders.Config);
        Assert.Equal(@"D:\Local\Pi\cache", winFolders.Cache);

        var winRelative = PiEnvPaths.EnvPathsOn("windows", new Dictionary<string, string?> { ["LOCALAPPDATA"] = @"relative\local" }, @"C:\Users\me");
        Assert.Equal(@"C:\Users\me\AppData\Local\Pi\tools", winRelative.Tools);
    }

    [Fact]
    public void PiFoldersOn_HonorsAbsoluteXdgOnLinux()
    {
        var linux = PiEnvPaths.PiFoldersOn("linux", new Dictionary<string, string?>
        {
            ["XDG_CONFIG_HOME"] = "/xdg/cfg",
            ["XDG_DATA_HOME"] = "/xdg/data",
            ["XDG_STATE_HOME"] = "relative/state",
            ["XDG_CACHE_HOME"] = "/xdg/cache",
        }, "/home/me");

        Assert.Equal("/xdg/cfg/pi", linux.Config);
        Assert.Equal("/xdg/data/pi", linux.Data);
        Assert.Equal("/home/me/.local/state/pi", linux.State);
        Assert.Equal("/xdg/cache/pi", linux.Cache);

        var fallback = PiEnvPaths.PiFoldersOn("linux", Empty, "/home/me");
        Assert.Equal("/home/me/.config/pi", fallback.Config);
        Assert.Equal("/home/me/.cache/pi", fallback.Cache);
    }

    [Fact]
    public void RemoteToolsDir_UsesReportedDataHomeOnWindowsOnly()
    {
        Assert.Equal(
            @"D:\Local\Pi\tools",
            PiEnvPaths.RemoteToolsDir(new RemotePlatform { Platform = "windows", Arch = "x64", Home = @"C:\Users\me", DataHome = @"D:\Local" }));
        Assert.Equal(
            @"C:\Users\me\AppData\Local\Pi\tools",
            PiEnvPaths.RemoteToolsDir(new RemotePlatform { Platform = "windows", Arch = "x64", Home = @"C:\Users\me" }));
        Assert.Equal(
            "/home/me/.local/share/pi/tools",
            PiEnvPaths.RemoteToolsDir(new RemotePlatform { Platform = "linux", Arch = "arm64", Home = "/home/me", DataHome = @"D:\Ignored" }));
    }

    [Fact]
    public void RemoteUploadsDir_MatchesReportedMachineInfo()
    {
        var winInfo = new RemoteInfo(1, "1.11.0", "windows", "x64", @"C:\Users\me", @"C:\Temp", "\\", @"C:\Users\me",
            new Dictionary<string, string>(), 1, DataHome: @"D:\Local");
        Assert.Equal(@"D:\Local\Pi\uploads", PiEnvPaths.RemoteUploadsDir(winInfo));

        var macInfo = new RemoteInfo(1, "1.11.0", "macos", "arm64", "/Users/me", "/tmp", "/", "/Users/me",
            new Dictionary<string, string>(), 1);
        Assert.Equal("/Users/me/Library/Application Support/Pi/uploads", PiEnvPaths.RemoteUploadsDir(macInfo));
    }
}
