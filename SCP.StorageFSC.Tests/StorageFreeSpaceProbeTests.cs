// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Services;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises storage free-space reporting on both supported operating systems and handling of unavailable directories.
/// </summary>
public sealed class StorageFreeSpaceProbeTests
{
    /// <summary>
    /// Gets whether Windows-specific assertions should run on the current host.
    /// </summary>
    public static bool IsWindows => OperatingSystem.IsWindows();
    /// <summary>
    /// Gets whether Linux-specific assertions should run on the current host.
    /// </summary>
    public static bool IsLinux => OperatingSystem.IsLinux();

    /// <summary>
    /// Verifies that Windows can report free space for an existing nested storage directory.
    /// </summary>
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

    /// <summary>
    /// Verifies that Linux can report free space for an existing nested storage directory.
    /// </summary>
    [Fact(SkipUnless = nameof(IsLinux), Skip = "Requires Linux statfs/statvfs execution.")]
    public void LinuxProbe_QueriesExistingNestedDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "fsc-free-space-" + Guid.NewGuid().ToString("N"), "nested");
        Directory.CreateDirectory(path);
        try { Assert.NotNull(new StorageFreeSpaceProbe().GetAvailableBytes(path)); }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); }
    }

    /// <summary>
    /// Verifies that a missing configured path yields unknown free space instead of reporting its parent's volume capacity.
    /// </summary>
    [Fact]
    public void MissingConfiguredDirectory_DoesNotReportItsParentVolumesFreeSpace()
    {
        var path = Path.Combine(Path.GetTempPath(), "fsc-free-space-missing-" + Guid.NewGuid().ToString("N"), "nested");
        Assert.Null(new StorageFreeSpaceProbe().GetAvailableBytes(path));
    }

    /// <summary>
    /// Verifies that an invalid storage path yields an unknown capacity reading.
    /// </summary>
    /// <param name="path">Path supplied to the free-space probe.</param>
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("invalid\0path")]
    public void InvalidPath_ReturnsUnknown(string path) => Assert.Null(new StorageFreeSpaceProbe().GetAvailableBytes(path));
}
