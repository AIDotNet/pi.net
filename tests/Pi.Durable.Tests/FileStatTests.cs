using System.Runtime.InteropServices;
using Pi.Durable.Env;
using Xunit;

namespace Pi.Durable.Tests;

public class FileStatTests
{
    [Fact]
    public void FromUnixBuf_ReadsDarwin64BitInodeOffsets()
    {
        var buf = new byte[256];
        // mode@4 = S_IFREG (0x8000) | 0644, uid@16 = 501 (must NOT be misread as mode),
        // mtimSec@48, mtimNsec@56, size@96.
        BitConverter.GetBytes((ushort)0x81A4).CopyTo(buf, 4);
        BitConverter.GetBytes(501u).CopyTo(buf, 16);
        BitConverter.GetBytes(1_700_000_000L).CopyTo(buf, 48);
        BitConverter.GetBytes(250_000_000L).CopyTo(buf, 56);
        BitConverter.GetBytes(12345L).CopyTo(buf, 96);

        var entry = FileStat.FromUnixBuf(buf, macOs: true, Architecture.Arm64);

        Assert.Equal(FileStat.EntryKind.File, entry.Kind);
        Assert.Equal(12345L, entry.Size);
        Assert.Equal(1_700_000_000_250.0, entry.MtimeMs);
    }

    [Fact]
    public void FromUnixBuf_ReadsLinuxArm64AndX64Offsets()
    {
        var armBuf = new byte[256];
        BitConverter.GetBytes(0x41ED).CopyTo(armBuf, 16); // S_IFDIR | 0755 at offset 16 on arm64
        BitConverter.GetBytes(0x81A4).CopyTo(armBuf, 24); // uid@24 decoy
        BitConverter.GetBytes(4096L).CopyTo(armBuf, 48);
        BitConverter.GetBytes(1_700_000_001L).CopyTo(armBuf, 88);
        BitConverter.GetBytes(500_000_000L).CopyTo(armBuf, 96);

        var armEntry = FileStat.FromUnixBuf(armBuf, macOs: false, Architecture.Arm64);
        Assert.Equal(FileStat.EntryKind.Directory, armEntry.Kind);
        Assert.Equal(4096L, armEntry.Size);
        Assert.Equal(1_700_000_001_500.0, armEntry.MtimeMs);

        var x64Buf = new byte[256];
        BitConverter.GetBytes(0xA1FF).CopyTo(x64Buf, 24); // S_IFLNK | 0777 at offset 24 on x64
        BitConverter.GetBytes(42L).CopyTo(x64Buf, 48);
        BitConverter.GetBytes(1_700_000_002L).CopyTo(x64Buf, 88);
        BitConverter.GetBytes(0L).CopyTo(x64Buf, 96);

        var x64Entry = FileStat.FromUnixBuf(x64Buf, macOs: false, Architecture.X64);
        Assert.Equal(FileStat.EntryKind.Symlink, x64Entry.Kind);
        Assert.Equal(42L, x64Entry.Size);
        Assert.Equal(1_700_000_002_000.0, x64Entry.MtimeMs);
    }

    [Fact]
    public void LstatAndFollow_IdentifyFileDirectoryAndSymlink()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"pi-filestat-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "sample.txt");
            File.WriteAllText(file, "hello");

            var dirEntry = FileStat.Lstat(dir);
            Assert.NotNull(dirEntry);
            Assert.Equal(FileStat.EntryKind.Directory, dirEntry.Value.Kind);

            var fileEntry = FileStat.Lstat(file);
            Assert.NotNull(fileEntry);
            Assert.Equal(FileStat.EntryKind.File, fileEntry.Value.Kind);
            Assert.Equal(5L, fileEntry.Value.Size);

            if (!OperatingSystem.IsWindows())
            {
                var link = Path.Combine(dir, "sample.link");
                File.CreateSymbolicLink(link, file);

                var linkEntry = FileStat.Lstat(link);
                Assert.NotNull(linkEntry);
                Assert.Equal(FileStat.EntryKind.Symlink, linkEntry.Value.Kind);

                var targetEntry = FileStat.Follow(link);
                Assert.NotNull(targetEntry);
                Assert.Equal(FileStat.EntryKind.File, targetEntry.Value.Kind);
                Assert.Equal(5L, targetEntry.Value.Size);
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
