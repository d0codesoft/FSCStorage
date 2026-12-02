using System.Runtime.InteropServices;

namespace SCP.StorageFSC.Services;

public interface IStorageFreeSpaceProbe
{
    long? GetAvailableBytes(string path);
}

/// <summary>Queries the filesystem containing the configured directory, including mounted subdirectories.</summary>
public sealed class StorageFreeSpaceProbe : IStorageFreeSpaceProbe
{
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

    [DllImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(string directory, out ulong availableToCaller, out ulong totalBytes, out ulong totalFreeBytes);
}
