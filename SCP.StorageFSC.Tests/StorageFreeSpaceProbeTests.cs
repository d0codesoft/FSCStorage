using SCP.StorageFSC.Services;

namespace SCP.StorageFSC.Tests;

public sealed class StorageFreeSpaceProbeTests
{
    public static bool IsWindows => OperatingSystem.IsWindows();
    public static bool IsLinux => OperatingSystem.IsLinux();

    [Fact(SkipUnless = nameof(IsWindows), Skip = "Requires the Windows native free-space API.")]
    public void WindowsNativeProbe_QueriesExistingNestedDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "fsc-free-space-" + Guid.NewGuid().ToString("N"), "nested staging folder");
        Directory.CreateDirectory(path);
        try
        {
            var available = new StorageFreeSpaceProbe().GetAvailableBytes(path);
            Assert.NotNull(available);
            Assert.InRange(available.Value, 0, long.MaxValue);
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); }
    }

    [Fact(SkipUnless = nameof(IsLinux), Skip = "Requires Linux statfs/statvfs execution.")]
    public void LinuxProbe_QueriesExistingNestedDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "fsc-free-space-" + Guid.NewGuid().ToString("N"), "nested");
        Directory.CreateDirectory(path);
        try { Assert.NotNull(new StorageFreeSpaceProbe().GetAvailableBytes(path)); }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); }
    }

    [Fact]
    public void MissingConfiguredDirectory_DoesNotReportItsParentVolumesFreeSpace()
    {
        var path = Path.Combine(Path.GetTempPath(), "fsc-free-space-missing-" + Guid.NewGuid().ToString("N"), "nested");
        Assert.Null(new StorageFreeSpaceProbe().GetAvailableBytes(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("invalid\0path")]
    public void InvalidPath_ReturnsUnknown(string path) => Assert.Null(new StorageFreeSpaceProbe().GetAvailableBytes(path));
}
