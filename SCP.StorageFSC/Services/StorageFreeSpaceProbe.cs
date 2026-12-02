// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Runtime.InteropServices;

namespace SCP.StorageFSC.Services;

/// <summary>Reports available bytes for the filesystem containing a configured directory.</summary>
public interface IStorageFreeSpaceProbe
{
    /// <summary>Queries available space for the filesystem serving the specified directory.</summary>
    /// <param name="path">Configured directory to probe.</param>
    /// <returns>Available bytes, or null if the result is unavailable.</returns>
    long? GetAvailableBytes(string path);
}

/// <summary>Queries the filesystem containing the configured directory, including mounted subdirectories.</summary>
public sealed class StorageFreeSpaceProbe : IStorageFreeSpaceProbe
{
    /// <summary>Resolves the filesystem for a directory without reducing nested mounts to their drive root.</summary>
    /// <param name="path">Directory whose filesystem should be queried.</param>
    /// <returns>Bytes available to the caller, or null when the directory or space information is unavailable.</returns>
    public long? GetAvailableBytes(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var fullPath = Path.GetFullPath(path);
            if (!Directory.Exists(fullPath)) return null;
            if (OperatingSystem.IsWindows())
            {
                // DriveInfo on Windows reduces a nested folder to its drive root. Query
                // the directory itself so mounted folders and per-user quotas are respected.
                if (!Path.EndsInDirectorySeparator(fullPath)) fullPath += Path.DirectorySeparatorChar;
                return GetDiskFreeSpaceEx(fullPath, out var available, out _, out _) && available <= long.MaxValue
                    ? (long)available : null;
            }
            // .NET's Unix DriveInfo preserves this full path and calls statfs/statvfs on it.
            // Using Path.GetPathRoot here would incorrectly query '/' for a separate mount.
            return new DriveInfo(fullPath).AvailableFreeSpace;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or OverflowException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Queries disk space for a directory through the Windows filesystem API.</summary>
    /// <param name="directory">Directory path with a trailing separator.</param>
    /// <param name="availableToCaller">Bytes available to the calling user, accounting for quotas.</param>
    /// <param name="totalBytes">Total bytes reported for the caller.</param>
    /// <param name="totalFreeBytes">Total free bytes on the volume.</param>
    /// <returns>True if the Windows query succeeds.</returns>
    [DllImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(string directory, out ulong availableToCaller, out ulong totalBytes, out ulong totalFreeBytes);
}
