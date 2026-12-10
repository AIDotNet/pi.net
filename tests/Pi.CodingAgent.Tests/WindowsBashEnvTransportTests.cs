using Pi.CodingAgent.Utils;
using Xunit;

namespace Pi.CodingAgent.Tests;

/// <summary>上游 1.8.0：Windows Git Bash 等把命令放进 PI_BASH_COMMAND 环境变量，避免 8KB 命令行截断。</summary>
public class WindowsBashEnvTransportTests
{
    [Theory]
    [InlineData(@"C:\Program Files\Git\bin\bash.exe", true)]
    [InlineData(@"C:\msys64\usr\bin\bash.exe", true)]
    [InlineData(@"C:\Users\me\AppData\Local\Microsoft\WindowsApps\bash.exe", false)]
    // win32.normalize 在 Windows 上把正斜杠也折成反斜杠，/usr/bin/bash 的 basename 仍是 bash。
    [InlineData("/usr/bin/bash", true)]
    public void ClassifiesWindowsBash(string path, bool expected)
    {
        Assert.Equal(expected, Shell.IsWindowsBashPath(path));
    }

    [Fact]
    public void RunnerUsesEnvVariable()
    {
        Assert.Equal("PI_BASH_COMMAND", Shell.ShellCommandEnvVar);
        Assert.Contains("PI_BASH_COMMAND", Shell.WindowsEnvCommandRunner);
        Assert.Contains("eval", Shell.WindowsEnvCommandRunner);
    }
}
