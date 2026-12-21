using System.Runtime.InteropServices;
using Xunit;

namespace Pi.Tui.Tests;

public class NativeModifiersTests
{
    [Fact]
    public void MacOsCoreGraphicsEntryPointResolves()
    {
        Assert.SkipWhen(!OperatingSystem.IsMacOS(), "macOS-only CoreGraphics P/Invoke check.");
        // 直接解析并调用符号，确保没有漏写 EntryPoint 导致 EntryPointNotFoundException 被静默吞掉。
        var loaded = NativeLibrary.TryLoad(
            "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics", out var handle);
        Assert.True(loaded, "Failed to load CoreGraphics framework.");
        try
        {
            Assert.True(NativeLibrary.TryGetExport(handle, "CGEventSourceFlagsState", out _));
        }
        finally
        {
            NativeLibrary.Free(handle);
        }

        _ = NativeModifiers.IsShiftPressed();
    }
}
