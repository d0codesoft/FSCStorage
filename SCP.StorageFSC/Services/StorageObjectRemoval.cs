// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Common;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;

namespace SCP.StorageFSC.Services;

/// <summary>The shared exclusion and tombstone protocol for every physical content deletion.</summary>
internal static class StorageObjectRemoval
{
    /// <summary>
    /// Serializes removal against publication, tombstones the orphan, and attempts to remove its physical bytes.
    /// </summary>
    /// <param name="candidate">Stored object selected for orphan cleanup.</param>
    /// <param name="repository">Repository that checks references and marks the object deleted.</param>
    /// <param name="paths">Configuration providing the permanent storage root.</param>
    /// <param name="logger">Logger used for reclamation and retry outcomes.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>True when physical content was removed. False when the object was still referenced, already absent, or could not be removed.</returns>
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
