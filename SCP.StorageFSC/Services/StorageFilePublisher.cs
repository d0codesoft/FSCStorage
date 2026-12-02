// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using FscStorage.Security;
using scp.filestorage.Common;
using System.Buffers;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace SCP.StorageFSC.Services;

/// <summary>
/// Defines the same-filesystem move primitive used to publish verified storage bytes.
/// </summary>
internal interface IAtomicFileMover
{
    // False means EXDEV/ERROR_NOT_SAME_DEVICE only; never silently copy to the final name.
    /// <summary>
    /// Attempts to publish the source by an atomic filesystem rename.
    /// </summary>
    /// <param name="source">Fully qualified path of the staged source.</param>
    /// <param name="destination">Final path that receives the staged data.</param>
    /// <returns>True when the move succeeds. False when the paths are on different filesystems.</returns>
    /// <exception cref="IOException">A filesystem error other than a cross-device rename prevents publication.</exception>
    /// <exception cref="UnauthorizedAccessException">The filesystem denies access.</exception>
    bool TryMove(string source, string destination);
}

/// <summary>Fast atomic rename on one volume, private destination-volume staging across volumes.</summary>
internal static class StorageFilePublisher
{
    /// <summary>
    /// Operating-system implementation used when no mover is supplied.
    /// </summary>
    private static readonly IAtomicFileMover PlatformMover = new NativeAtomicFileMover();

    /// <summary>
    /// Publishes a verified stage with a same-volume rename or a validated copy into destination-volume staging followed by a rename.
    /// </summary>
    /// <param name="staged">Verified artifact whose source bytes are published.</param>
    /// <param name="destination">Final path with an existing parent directory.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <param name="mover">Optional atomic mover to use in place of the operating-system implementation.</param>
    /// <param name="sourceFactory">Optional stream factory for cross-volume copies. An opened source stream is disposed after copying.</param>
    /// <exception cref="InvalidDataException">The cross-volume source length differs from the verified size.</exception>
    /// <exception cref="IOException">The destination volume changes during atomic publication.</exception>
    internal static async Task PublishAsync(StagedFile staged, string destination, CancellationToken cancellationToken,
        IAtomicFileMover? mover = null, Func<string, Stream>? sourceFactory = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        mover ??= PlatformMover;
        if (mover.TryMove(staged.TemporaryPath, destination))
        {
            staged.DetachPath();
            return;
        }
        var parent = Path.GetDirectoryName(destination)!;
        var sibling = FileStoragePathBuilder.ResolveUnderRoot(parent, $".publish-{Guid.CreateVersion7():N}.tmp");
        var buffer = ArrayPool<byte>.Shared.Rent(256 * 1024);
        StorageTransferMetrics.TemporaryFileMeasurement? measurement = null;
        var published = false;
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                BufferSize = 1, Options = FileOptions.Asynchronous | FileOptions.SequentialScan
            };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var output = new FileStream(sibling, options))
            {
                measurement = StorageTransferMetrics.TemporaryCreated();
                if (OperatingSystem.IsWindows()) SecretFilePermissions.ProtectFile(sibling);
                await using var source = sourceFactory?.Invoke(staged.TemporaryPath) ?? new FileStream(staged.TemporaryPath,
                    FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
                long copied = 0;
                while (true)
                {
                    var remaining = staged.Size - copied;
                    var maximum = remaining >= buffer.Length ? buffer.Length : (int)remaining + 1;
                    var read = await source.ReadAsync(buffer.AsMemory(0, maximum), cancellationToken);
                    if (read == 0) break;
                    if (read > remaining) throw new InvalidDataException("Verified staging changed before destination publication.");
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    measurement.Written(read);
                    copied += read;
                }
                if (copied != staged.Size) throw new InvalidDataException("Verified staging is incomplete during destination publication.");
                await output.FlushAsync(cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (!mover.TryMove(sibling, destination)) throw new IOException("The destination filesystem changed during atomic publication.");
            published = true;
            // The original stage stays owned until its caller disposes it, including DB failure.
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            var deleted = false;
            if (!published)
            {
                try { deleted = File.Exists(sibling); File.Delete(sibling); }
                catch (IOException) { deleted = false; }
                catch (UnauthorizedAccessException) { deleted = false; }
            }
            measurement?.Close(deleted);
        }
    }
}

/// <summary>
/// Uses the native Windows or Linux rename primitive without enabling cross-device copying.
/// </summary>
internal sealed class NativeAtomicFileMover : IAtomicFileMover
{
    /// <inheritdoc />
    public bool TryMove(string source, string destination)
    {
        int error;
        if (OperatingSystem.IsWindows())
        {
            // Deliberately omit MOVEFILE_COPY_ALLOWED: cross-volume fallback must remain private.
            if (MoveFileEx(Extended(source), Extended(destination), 0x1)) return true;
            error = Marshal.GetLastPInvokeError();
            if (error == 17) return false;
            if (error == 5) throw new UnauthorizedAccessException("Storage publication access was denied.", new Win32Exception(error));
        }
        else
        {
            if (Rename(source, destination) == 0) return true;
            error = Marshal.GetLastPInvokeError();
            if (error == 18) return false; // POSIX EXDEV on supported Linux targets
            if (error is 1 or 13) throw new UnauthorizedAccessException("Storage publication access was denied.", new Win32Exception(error));
        }
        throw new IOException("Atomic storage publication failed.", new Win32Exception(error));
    }

    /// <summary>
    /// Converts a Windows local or UNC path to its fully qualified extended-length form.
    /// </summary>
    /// <param name="path">Path to qualify for the Windows filesystem call.</param>
    /// <returns>The absolute path with the local or UNC extended-length prefix.</returns>
    private static string Extended(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\?\", StringComparison.Ordinal)) return full;
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    /// <summary>
    /// Invokes the Windows wide-character move operation and captures the native error.
    /// </summary>
    /// <param name="existing">Fully qualified extended-length path to the current file.</param>
    /// <param name="destination">Fully qualified extended-length target path.</param>
    /// <param name="flags">Windows move options supplied for the operation.</param>
    /// <returns>True on success. Otherwise, false and the native error is available to the caller.</returns>
    [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileEx(string existing, string destination, uint flags);

    /// <summary>
    /// Invokes the POSIX rename operation using UTF-8 paths and captures the native error.
    /// </summary>
    /// <param name="existing">Path to the staged file.</param>
    /// <param name="destination">Path where the staged file should be published.</param>
    /// <returns>Zero on success, or a nonzero result with the native error available to the caller.</returns>
    [DllImport("libc", EntryPoint = "rename", SetLastError = true)]
    private static extern int Rename([MarshalAs(UnmanagedType.LPUTF8Str)] string existing, [MarshalAs(UnmanagedType.LPUTF8Str)] string destination);
}
