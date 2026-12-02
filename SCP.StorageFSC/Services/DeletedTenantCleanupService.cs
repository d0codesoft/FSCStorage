// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Common;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.InterfacesService;

namespace SCP.StorageFSC.Services;

/// <summary>
/// Reclaims orphaned physical objects before marking tenant deletion cleanup complete.
/// </summary>
/// <param name="deletedTenants">Repository that reads and completes pending tenant deletion records.</param>
/// <param name="storage">Repository used to inspect and remove unreferenced stored objects.</param>
/// <param name="paths">Configuration that locates the persistent storage root.</param>
/// <param name="logger">Logger that records retry failures and pass totals.</param>
public sealed class DeletedTenantCleanupService(IDeletedTenantRepository deletedTenants, IStorageCommitRepository storage,
    ApplicationPaths paths, ILogger<DeletedTenantCleanupService> logger) : IDeletedTenantCleanupService
{
    /// <inheritdoc />
    public async Task<DeletedTenantCleanupResult> CleanupAsync(CancellationToken cancellationToken = default)
    {
        var pendingTenants = await deletedTenants.GetPendingCleanupAsync(cancellationToken);
        if (pendingTenants.Count == 0) return new();
        var candidates = (await storage.GetAllStoredAsync(cancellationToken)).Where(file => file.ReferenceCount <= 0).ToArray();
        var deletedFiles = 0;
        var retryRequired = false;
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (await StorageObjectRemoval.TryRemoveAsync(candidate, storage, paths, logger, cancellationToken)) deletedFiles++;
                // Missing files are already reclaimed; an existing orphan (including a
                // tombstone from a previous failed delete) must retain the retry markers.
                var current = await storage.FindBySha256Async(candidate.Sha256, cancellationToken);
                if (current is not null && current.ReferenceCount <= 0)
                {
                    var physicalPath = FileStoragePathBuilder.ResolveUnderRoot(paths.DataPath, current.PhysicalPath);
                    try { _ = File.GetAttributes(physicalPath); retryRequired = true; }
                    catch (FileNotFoundException) { }
                    catch (DirectoryNotFoundException) { }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                retryRequired = true;
                logger.LogWarning(ex, "Deleted-tenant cleanup must retry an orphaned object. StoredFileId={StoredFileId}", candidate.Id);
            }
        }
        var cleanedTenants = retryRequired ? 0 : await deletedTenants.MarkCleanupCompletedAsync(
            pendingTenants.Select(tenant => tenant.Id).ToArray(), DateTime.UtcNow, cancellationToken);
        logger.LogInformation("Deleted tenant cleanup completed. PendingTenantCount={PendingTenantCount}, CleanedTenantCount={CleanedTenantCount}, DeletedFileCount={DeletedFileCount}, RetryRequired={RetryRequired}",
            pendingTenants.Count, cleanedTenants, deletedFiles, retryRequired);
        return new() { PendingTenantCount = pendingTenants.Count, CleanedTenantCount = cleanedTenants, DeletedFileCount = deletedFiles };
    }
}
