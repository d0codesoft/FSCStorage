// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Data.Models;

namespace SCP.StorageFSC.Data.Repositories;

/// <summary>
/// Coordinates transactional changes to storage objects, tenant links, and multipart completion metadata.
/// </summary>
public interface IStorageCommitRepository
{
    /// <summary>
    /// Finds the stored object registered for a SHA-256 digest, including tombstoned objects.
    /// </summary>
    /// <param name="sha256">Hexadecimal digest used as the storage identity.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>The registered object, or null when the digest has no registration.</returns>
    Task<StoredFile?> FindBySha256Async(string sha256, CancellationToken cancellationToken = default);
    /// <summary>
    /// Commits verified object metadata, optional tenant link and usage changes, and optional session completion in one transaction.
    /// </summary>
    /// <param name="candidate">Verified object metadata describing the published bytes.</param>
    /// <param name="link">Tenant file association to create or update, or null for unlinked content.</param>
    /// <param name="multipartUploadId">Session to finalize, or null for nonmultipart commits.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>The stored object, any persisted tenant link, and whether existing content was reused.</returns>
    /// <exception cref="ArgumentException">The object's metadata, tenant link, or multipart link identifier is invalid.</exception>
    /// <exception cref="InvalidOperationException">Existing object metadata or the current multipart session conflicts with the requested commit.</exception>
    Task<StorageCommitResult> CommitAsync(StoredFile candidate, TenantFile? link, Guid? multipartUploadId, CancellationToken cancellationToken = default);
    /// <summary>
    /// Soft-deletes the specified active tenant link and recalculates reference count and tenant usage.
    /// </summary>
    /// <param name="tenantId">Internal identifier restricting the operation to the target tenant.</param>
    /// <param name="fileGuid">Public file identifier within the tenant.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>Backing object after recalculation, or null if there is no matching active link or object.</returns>
    Task<StoredFile?> DeleteTenantFileAsync(Guid tenantId, Guid fileGuid, CancellationToken cancellationToken = default);
    /// <summary>
    /// Tombstones an object only while it has no recorded or active tenant references.
    /// </summary>
    /// <param name="storedId">Internal identifier of the backing storage object.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>The tombstoned object, or null if no object is eligible for removal.</returns>
    Task<StoredFile?> MarkOrphanDeletedAsync(Guid storedId, CancellationToken cancellationToken = default);
    /// <summary>
    /// Reads registered storage objects, including tombstones, for inspection and recovery.
    /// </summary>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>Objects ordered by UTC creation time and then database identifier.</returns>
    Task<IReadOnlyList<StoredFile>> GetAllStoredAsync(CancellationToken cancellationToken = default);
}
