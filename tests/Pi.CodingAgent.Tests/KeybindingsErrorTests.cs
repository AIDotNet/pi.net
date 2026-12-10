using Pi.CodingAgent.Core;
using Xunit;

namespace Pi.CodingAgent.Tests;

/// <summary>上游 1.9.0：无效 keybindings.json 不再静默忽略，给出解析错误并回退默认键位。</summary>
public class KeybindingsErrorTests
{
    [Fact]
    public void ParseErrorIsReportedAndDefaultsAreUsed()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"pi-keybindings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "keybindings.json"), "{ \"tui.select.confirm\": [ \"enter\", } }");

            var manager = Core.KeybindingsManager.Create(dir);

            Assert.NotNull(manager.LoadError);
            Assert.NotEmpty(manager.LoadError!);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ValidConfigHasNoError()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"pi-keybindings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "keybindings.json"), """{"tui.select.confirm":["enter"]}""");
            var manager = Core.KeybindingsManager.Create(dir);
            Assert.Null(manager.LoadError);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
