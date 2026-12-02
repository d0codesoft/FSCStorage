using scp.filestorage.Common;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;

namespace SCP.StorageFSC.Services;

/// <summary>The shared exclusion and tombstone protocol for every physical content deletion.</summary>
internal static class StorageObjectRemoval
{
    internal static async Task<bool> TryRemoveAsync(StoredFile candidate, IStorageCommitRepository repository,
        ApplicationPaths paths, ILogger logger, CancellationToken cancellationToken)
    {
        using var gate = await StorageContentSynchronization.AcquireAsync(candidate.Sha256, cancellationToken);
        try
        {
            // Validate the candidate before making even a metadata change. Resolve the
            // authoritative row again below in case this candidate came from an older scan.
            _ = FileStoragePathBuilder.ResolveUnderRoot(paths.DataPath, candidate.PhysicalPath);
            var orphan = await repository.MarkOrphanDeletedAsync(candidate.Id, cancellationToken);
            if (orphan is null) return false;
            var physicalPath = FileStoragePathBuilder.ResolveUnderRoot(paths.DataPath, orphan.PhysicalPath);
            try { _ = File.GetAttributes(physicalPath); }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
            var bytes = new FileInfo(physicalPath).Length;
            cancellationToken.ThrowIfCancellationRequested();
            File.Delete(physicalPath);
            StorageTransferMetrics.RecordReclaimed(bytes);
            logger.LogInformation("Orphaned physical content removed. StoredFileId={StoredFileId}", orphan.Id);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Orphaned physical content could not be removed; its tombstone remains available for retry. StoredFileId={StoredFileId}", candidate.Id);
            return false;
        }
    }
}
