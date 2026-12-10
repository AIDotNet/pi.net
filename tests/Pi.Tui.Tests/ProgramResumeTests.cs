using System.Security.Cryptography;
using System.Text;
using Pi.Tui;
using Xunit;

namespace Pi.Tui.Tests;

/// <summary>上游 1.7.0：Program Resume Protocol（OSC 7577）的编码/token 处理。</summary>
public class ProgramResumeTests
{
    private static readonly ProgramResumeSender Sender = new("secret", 42, 1_700_000_000);

    [Fact]
    public void TakeTokenRemovesItFromEnvironment()
    {
        var env = new Dictionary<string, string?> { [ProgramResume.TokenEnvironmentVariable] = "abc" };
        Assert.Equal("abc", ProgramResume.TakeProgramResumeToken(env));
        Assert.False(env.ContainsKey(ProgramResume.TokenEnvironmentVariable));
        Assert.Null(ProgramResume.TakeProgramResumeToken(env));
    }

    [Fact]
    public void FormatsAuthenticatedReport()
    {
        var report = ProgramResume.FormatProgramResume(
            new ProgramResumeCommand(["pi", "--session", "abc"], "/tmp/work"), Sender);
        Assert.NotNull(report);

        var argv = Convert.ToBase64String(Encoding.UTF8.GetBytes("pi"));
        var body = $"pid=42:time=1700000000:argv={argv},{Convert.ToBase64String(Encoding.UTF8.GetBytes("--session"))},{Convert.ToBase64String(Encoding.UTF8.GetBytes("abc"))}:cwd={Convert.ToBase64String(Encoding.UTF8.GetBytes("/tmp/work"))}";
        var mac = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{body}:secret"))).ToLowerInvariant();
        Assert.Equal($"\x1b]7577;{body}:mac={mac}\x1b\\", report);
    }

    [Fact]
    public void RejectsRelativeProgramsAndControlCharacters()
    {
        Assert.Null(ProgramResume.FormatProgramResume(new ProgramResumeCommand(["./pi"]), Sender));
        Assert.Null(ProgramResume.FormatProgramResume(new ProgramResumeCommand(["pi", "bad\narg"]), Sender));
        Assert.Null(ProgramResume.FormatProgramResume(new ProgramResumeCommand([]), Sender));
    }

    [Fact]
    public void FormatsClearReport()
    {
        var clear = ProgramResume.FormatProgramResumeClear(Sender);
        var body = "pid=42:time=1700000000:clear=1";
        var mac = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{body}:secret"))).ToLowerInvariant();
        Assert.Equal($"\x1b]7577;{body}:mac={mac}\x1b\\", clear);
    }
}
