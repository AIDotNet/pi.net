// ============================================================================
// Upstream 1.8.0 #12667/#12702/#11562: SessionManager.open(path) uses the cwd's
// default session directory for /new, /fork and /clone; a custom directory is
// tracked explicitly instead of being guessed from paths; opening a session
// does not create its directory (the first file write does).
// ============================================================================

using System.Text;
using Pi.CodingAgent.Core;
using Pi.CodingAgent.Utils;
using Xunit;

namespace Pi.CodingAgent.Tests;

public sealed class SessionManagerSessionDirTests : IDisposable
{
    private readonly string _root;
    private readonly string? _previousAgentDir;

    public SessionManagerSessionDirTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "pi-session-dir-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _previousAgentDir = Environment.GetEnvironmentVariable("PI_CODING_AGENT_DIR");
        Environment.SetEnvironmentVariable("PI_CODING_AGENT_DIR", Path.Combine(_root, "agent"));
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PI_CODING_AGENT_DIR", _previousAgentDir);
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void OpenWithoutSessionDirUsesTheCwdDefaultDirectory()
    {
        var cwd = Path.Combine(_root, "proj");
        Directory.CreateDirectory(cwd);
        var sessionFile = Path.Combine(_root, "outside", "resumed.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(sessionFile)!);
        File.WriteAllText(
            sessionFile,
            "{\"type\":\"session\",\"version\":3,\"id\":\"s1\",\"timestamp\":\"2026-01-01T00:00:00.000Z\",\"cwd\":\"" +
            cwd.Replace("\\", "/") + "\"}\n",
            new UTF8Encoding(false));

        var manager = SessionManager.Open(sessionFile);
        var expected = SessionEntries.GetDefaultSessionDirPath(cwd);

        Assert.Equal(sessionFile, manager.GetSessionFile());
        Assert.Equal(expected, Paths.NormalizePath(manager.GetSessionDir()));
        Assert.Equal(expected, Paths.NormalizePath(SessionEntries.GetDefaultSessionDirPath(cwd)));
        Assert.True(manager.UsesDefaultSessionDir());
        Assert.Null(manager.GetCustomSessionDir());
    }

    [Fact]
    public void OpenWithSessionDirKeepsTheExplicitDirectory()
    {
        var cwd = Path.Combine(_root, "proj");
        Directory.CreateDirectory(cwd);
        var custom = Path.Combine(_root, "custom");
        var sessionFile = Path.Combine(_root, "outside", "resumed.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(sessionFile)!);
        File.WriteAllText(
            sessionFile,
            "{\"type\":\"session\",\"version\":3,\"id\":\"s1\",\"timestamp\":\"2026-01-01T00:00:00.000Z\",\"cwd\":\"" +
            cwd.Replace("\\", "/") + "\"}\n",
            new UTF8Encoding(false));

        var manager = SessionManager.Open(sessionFile, custom);

        Assert.Equal(Paths.NormalizePath(custom), manager.GetSessionDir());
        Assert.False(manager.UsesDefaultSessionDir());
        Assert.Equal(Paths.NormalizePath(custom), manager.GetCustomSessionDir());
    }

    [Fact]
    public void ExplicitlyPassingTheCwdDefaultStillCountsAsDefault()
    {
        var cwd = Path.Combine(_root, "proj");
        Directory.CreateDirectory(cwd);
        var defaultDir = SessionEntries.GetDefaultSessionDirPath(cwd);

        var manager = SessionManager.Create(cwd, defaultDir);

        Assert.Equal(Paths.NormalizePath(defaultDir), manager.GetSessionDir());
        Assert.True(manager.UsesDefaultSessionDir());
        Assert.Null(manager.GetCustomSessionDir());
    }

    [Fact]
    public void OpeningDoesNotCreateTheSessionDirectoryButTheFirstWriteDoes()
    {
        var cwd = Path.Combine(_root, "proj");
        Directory.CreateDirectory(cwd);
        var defaultDir = SessionEntries.GetDefaultSessionDirPath(cwd);

        var manager = SessionManager.Create(cwd);
        Assert.False(Directory.Exists(defaultDir));

        manager.AppendMessage(new Pi.Ai.Types.UserMessage("hello", 0));
        Assert.True(Directory.Exists(defaultDir));
        Assert.True(File.Exists(manager.GetSessionFile()));
    }
}
