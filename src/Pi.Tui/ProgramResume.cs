using System.Security.Cryptography;
using System.Text;

namespace Pi.Tui;

/// <summary>终端在重启后用来恢复程序的命令。对应 TS <c>ProgramResumeCommand</c>。</summary>
public sealed record ProgramResumeCommand(
    IReadOnlyList<string> Argv,
    string? Cwd = null);

/// <summary>报告发送方。time 为 Unix 秒。对应 TS <c>ProgramResumeSender</c>。</summary>
public sealed record ProgramResumeSender(string Token, long Pid, long Time);

/// <summary>
/// Program Resume Protocol（OSC 7577）：程序告诉终端重启后用哪条命令恢复自己。
/// 对应 TS <c>packages/tui/src/program-resume.ts</c>（1.7.0）。
/// </summary>
public static class ProgramResume
{
    /// <summary>终端把认证 token 放进首个进程的环境变量。</summary>
    public const string TokenEnvironmentVariable = "OSC7577_TOKEN";

    private const int MaxSequenceBytes = 2048;
    private const int MaxArgvElements = 64;

    /// <summary>取走环境中的 token：报告程序不能把它传给子进程，否则子进程可冒用权限注册命令。</summary>
    public static string? TakeProgramResumeToken(IDictionary<string, string?> environment)
    {
        if (!environment.TryGetValue(TokenEnvironmentVariable, out var token)) return null;
        environment.Remove(TokenEnvironmentVariable);
        return string.IsNullOrEmpty(token) ? null : token;
    }

    /// <summary>
    /// 编码恢复命令报告；命令包含控制字符、相对路径、或报告超过上限时返回 null
    /// （调用方应发送 <see cref="FormatProgramResumeClear"/>，避免终端沿用旧命令）。
    /// </summary>
    public static string? FormatProgramResume(ProgramResumeCommand command, ProgramResumeSender sender)
    {
        if (!IsReportableCommand(command)) return null;
        var pairs = new List<string> { "argv=" + string.Join(",", command.Argv.Select(EncodeText)) };
        if (command.Cwd is not null) pairs.Add("cwd=" + EncodeText(command.Cwd));
        var sequence = FormatReport(pairs, sender);
        return Encoding.UTF8.GetByteCount(sequence) <= MaxSequenceBytes ? sequence : null;
    }

    /// <summary>编码一条清除报告（用户退出程序时终端不应再恢复旧命令）。</summary>
    public static string FormatProgramResumeClear(ProgramResumeSender sender)
        => FormatReport(["clear=1"], sender);

    private static string FormatReport(IReadOnlyList<string> pairs, ProgramResumeSender sender)
    {
        var body = string.Join(":", new[] { $"pid={sender.Pid}", $"time={sender.Time}" }.Concat(pairs));
        // 规范选择 plain SHA-256（token 在末尾），而非 HMAC，便于 shell 脚本用 sha256sum 生成报告。
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes($"{body}:{sender.Token}"));
        return $"\x1b]7577;{body}:mac={Convert.ToHexString(digest).ToLowerInvariant()}\x1b\\";
    }

    private static bool IsReportableCommand(ProgramResumeCommand command)
    {
        if (command.Argv.Count == 0 || command.Argv.Count > MaxArgvElements) return false;
        var program = command.Argv[0];
        var isBareName = program.Length > 0 && program[0] != '-'
            && !program.Contains('/') && !program.Contains('\\');
        if (!isBareName && !IsAbsolute(program)) return false;
        if (command.Cwd is not null && !(IsAbsolute(command.Cwd) && IsReportableText(command.Cwd)))
            return false;
        return command.Argv.All(IsReportableText);
    }

    private static bool IsReportableText(string text)
    {
        // 孤立代理项没有 UTF-8 编码，会被静默替换从而改变参数。
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is >= '\u0000' and <= '\u001f' or >= '\u007f' and <= '\u009f') return false;
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1])) return false;
                i++;
            }
            else if (char.IsLowSurrogate(c))
            {
                return false;
            }
        }
        return true;
    }

    // 上游是 POSIX isAbsolute；Windows 上 Path.IsPathFullyQualified 不接受 "/tmp/..."，故两者兼容。
    private static bool IsAbsolute(string path)
        => path.StartsWith('/') || path.StartsWith('\\') || Path.IsPathFullyQualified(path);

    private static string EncodeText(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
}
