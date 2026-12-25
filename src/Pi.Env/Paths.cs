using System.Text.RegularExpressions;

namespace Pi.Env;

/// <summary>
/// Pi 工具在各平台上的分类目录（按目标平台自己的写法拼接，与当前宿主 OS 无关）。
/// 对应 TS <c>packages/env/src/paths.ts</c> 的 <c>PiFolders</c>。
/// </summary>
public sealed record PiFolders(string Config, string Data, string State, string Cache);

/// <summary>
/// <c>pi-env</c> 自身的数据、状态、Tools 与 Uploads 目录（按目标平台自己的写法拼接）。
/// 对应 TS v1.11.0 <c>packages/env/src/paths.ts</c> 的 <c>EnvPaths</c>。
/// </summary>
public sealed record EnvPaths(string Data, string State, string Tools, string Uploads = "");

/// <summary>
/// 跨平台路径规则（对齐上游 v1.10.0 <c>packages/env/src/paths.ts</c> 与 <c>docs/paths.md</c>）。
/// </summary>
public static partial class PiEnvPaths
{
    [GeneratedRegex(@"^(?:[A-Za-z]:[\\/]|\\\\)")]
    private static partial Regex WindowsAbsolutePathRegex();

    internal static bool IsWindowsAbsolute(string path) => WindowsAbsolutePathRegex().IsMatch(path);

    internal static bool IsPosixAbsolute(string path) => path.StartsWith('/');

    /// <summary>按目标平台的分隔符拼接路径段，不受宿主 OS 影响。</summary>
    internal static string JoinForPlatform(bool isWindows, params string[] parts)
    {
        var sep = isWindows ? '\\' : '/';
        var result = "";
        foreach (var raw in parts)
        {
            if (string.IsNullOrEmpty(raw)) continue;
            var part = isWindows ? raw.Replace('/', '\\') : raw;
            if (result.Length == 0)
            {
                result = part;
                continue;
            }
            var resultEnds = result[^1] == sep || (isWindows && result[^1] == '/');
            var partStarts = part[0] == sep || (isWindows && part[0] == '/');
            if (resultEnds && partStarts) result += part[1..];
            else if (!resultEnds && !partStarts) result += sep + part;
            else result += part;
        }
        return result;
    }

    private static string AbsoluteOr(bool isWindows, string? value, string fallback)
    {
        if (string.IsNullOrEmpty(value)) return fallback;
        return (isWindows ? IsWindowsAbsolute(value) : IsPosixAbsolute(value)) ? value : fallback;
    }

    private static string? GetEnv(IReadOnlyDictionary<string, string?> env, string name)
        => env.TryGetValue(name, out var value) ? value : null;

    /// <summary>
    /// 某平台（<c>darwin</c> / <c>win32</c> / <c>windows</c> / <c>linux</c> / <c>android</c>）的 Pi 工具分类目录。
    /// 对应 TS <c>piFoldersOn(platform, env, home)</c>。
    /// </summary>
    public static PiFolders PiFoldersOn(string platform, IReadOnlyDictionary<string, string?> env, string home)
    {
        if (platform == "darwin")
        {
            var library = JoinForPlatform(false, home, "Library");
            return new PiFolders(
                Config: JoinForPlatform(false, home, ".config", "pi"),
                Data: JoinForPlatform(false, library, "Application Support", "Pi"),
                State: JoinForPlatform(false, library, "Logs", "Pi"),
                Cache: JoinForPlatform(false, library, "Caches", "Pi"));
        }

        if (platform is "win32" or "windows")
        {
            var local = JoinForPlatform(
                true,
                AbsoluteOr(true, GetEnv(env, "LOCALAPPDATA"), JoinForPlatform(true, home, "AppData", "Local")),
                "Pi");
            return new PiFolders(
                Config: JoinForPlatform(true, home, ".config", "pi"),
                Data: local,
                State: JoinForPlatform(true, local, "logs"),
                Cache: JoinForPlatform(true, local, "cache"));
        }

        string Base(string variable, string fallback)
            => JoinForPlatform(false, AbsoluteOr(false, GetEnv(env, variable), JoinForPlatform(false, home, fallback)), "pi");

        return new PiFolders(
            Config: Base("XDG_CONFIG_HOME", ".config"),
            Data: Base("XDG_DATA_HOME", ".local/share"),
            State: Base("XDG_STATE_HOME", ".local/state"),
            Cache: Base("XDG_CACHE_HOME", ".cache"));
    }

    /// <summary>
    /// 某平台的 <c>pi-env</c> 目录（全平台小写 <c>env</c>/<c>tools</c>/<c>uploads</c>）。
    /// Linux 与 Android 忽略所有 <c>XDG_*</c> 变量，确保各 shell / ssh / 服务管理器看到同一份安装与数据目录。
    /// 对应 TS v1.11.0 <c>envPathsOn(platform, env, home)</c>。
    /// </summary>
    public static EnvPaths EnvPathsOn(string platform, IReadOnlyDictionary<string, string?> env, string home)
    {
        var isWindows = platform is "win32" or "windows";
        var effectiveEnv = isWindows ? env : new Dictionary<string, string?>(StringComparer.Ordinal);
        var folders = PiFoldersOn(platform, effectiveEnv, home);
        return new EnvPaths(
            Data: JoinForPlatform(isWindows, folders.Data, "env"),
            State: JoinForPlatform(isWindows, folders.State, "env"),
            Tools: JoinForPlatform(isWindows, folders.Data, "tools"),
            Uploads: JoinForPlatform(isWindows, folders.Data, "uploads"));
    }

    /// <summary>
    /// 远端系统上放置 <c>pi-env-&lt;hash&gt;</c> 的 tools 目录。
    /// 对应 TS <c>remoteToolsDir(remote)</c>。
    /// </summary>
    public static string RemoteToolsDir(RemotePlatform remote)
    {
        var platform = remote.Platform == "windows" ? "win32" : remote.Platform;
        var env = remote.DataHome is null
            ? new Dictionary<string, string?>(StringComparer.Ordinal)
            : new Dictionary<string, string?>(StringComparer.Ordinal) { ["LOCALAPPDATA"] = remote.DataHome };
        return EnvPathsOn(platform, env, remote.Home).Tools;
    }

    /// <summary>
    /// 远端机器上的 uploads 目录（依据 <c>hello</c> 返回的 <see cref="RemoteInfo"/>）。
    /// 对应 TS v1.11.0 <c>remoteUploadsDir(info)</c>。
    /// </summary>
    public static string RemoteUploadsDir(RemoteInfo info)
    {
        var platform = info.Os == "macos" ? "darwin" : info.Os == "windows" ? "win32" : "linux";
        var env = info.DataHome is null
            ? new Dictionary<string, string?>(StringComparer.Ordinal)
            : new Dictionary<string, string?>(StringComparer.Ordinal) { ["LOCALAPPDATA"] = info.DataHome };
        return EnvPathsOn(platform, env, info.Home).Uploads;
    }
}
