using Pi.Chord.Context;
using Pi.Durable.Env;
using Pi.Durable.Tools;
using Xunit;

namespace Pi.Durable.Tests;

/// <summary>上游 v1.11.0：Durable 的 read/edit/write 工具保留前导 @ 与 Unicode 空格。</summary>
public class V1110ToolPathsTests
{
    [Fact]
    public void NormalizeToolPath_KeepsAtPrefixAndUnicodeSpaces()
    {
        Assert.Equal("@types/global.d.ts", ToolPaths.NormalizeToolPath("@types/global.d.ts"));
        Assert.Equal("会議\u3000メモ.md", ToolPaths.NormalizeToolPath("会議\u3000メモ.md"));
    }

    [Fact]
    public async Task ResolveReadToolPath_PrefersAsWrittenThenPlainSpaceVariant()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pi-v1110-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var env = new LocalExecutionEnv(new LocalExecutionEnv.LocalEnvOptions { Cwd = dir });
            var withUnicodeSpace = Path.Combine(dir, "会議\u3000メモ.md");
            await File.WriteAllTextAsync(withUnicodeSpace, "content");

            // 名称真的含 U+3000 时按原样命中。
            Assert.Equal(withUnicodeSpace,
                await ToolPaths.ResolveReadToolPathAsync(env, "会議\u3000メモ.md", Context.Background));

            // 模型输入 U+3000、磁盘上是普通空格：回退到普通空格变体（上游 forms 的方向）。
            var plain = Path.Combine(dir, "plain space.md");
            await File.WriteAllTextAsync(plain, "content2");
            Assert.Equal(plain, await ToolPaths.ResolveReadToolPathAsync(env, "plain\u3000space.md", Context.Background));

            // macOS 截图文件名在 AM/PM 前是 U+202F（无多余 ASCII 空格）：回归测试拼写正则修复。
            var screenshot = Path.Combine(dir, "Screenshot 10.30.00\u202FAM.png");
            await File.WriteAllTextAsync(screenshot, "png");
            Assert.Equal(screenshot,
                await ToolPaths.ResolveReadToolPathAsync(env, "Screenshot 10.30.00 AM.png", Context.Background));

            // file:// URL 变体回写：磁盘是 U+202F，传入带普通空格的 file:// URL 也能命中。
            var fileUrlWithSpace = new Uri(Path.Combine(dir, "Screenshot 10.30.00 AM.png")).AbsoluteUri;
            Assert.Equal(screenshot,
                await ToolPaths.ResolveReadToolPathAsync(env, fileUrlWithSpace, Context.Background));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
