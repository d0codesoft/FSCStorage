// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Models;

namespace SCP.StorageFSC.Data.Repositories
{
    /// <summary>
    /// Persists tenant file links and provides tenant-scoped lookups for active associations.
    /// </summary>
    public interface ITenantFileRepository
    {
        /// <summary>
        /// Creates an association between a tenant file identifier and its backing storage object.
        /// </summary>
        /// <param name="tenantFile">Tenant file association carrying the values to persist.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Internal database identifier of the inserted link.</returns>
        Task<Guid> InsertAsync(TenantFile tenantFile, CancellationToken cancellationToken = default);
        /// <summary>
        /// Updates mutable metadata for an existing active tenant file link.
        /// </summary>
        /// <param name="tenantFile">Tenant file association carrying the values to persist.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if an active row was updated. Otherwise, false.</returns>
        Task<bool> UpdateAsync(TenantFile tenantFile, CancellationToken cancellationToken = default);
        /// <summary>
        /// Finds a file link by internal identifier regardless of its active state.
        /// </summary>
        /// <param name="id">Internal database identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching link, or null when absent.</returns>
        Task<TenantFile?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
        /// <summary>
        /// Finds an active file link by its public identifier across tenant records.
        /// </summary>
        /// <param name="fileGuid">Public identifier of the tenant file.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching active link, or null when absent.</returns>
        Task<TenantFile?> GetByFileGuidAsync(Guid fileGuid, CancellationToken cancellationToken = default);
        /// <summary>
        /// Finds an active link using the application key scoped to one tenant.
        /// </summary>
        /// <param name="tenantId">Internal identifier of the tenant that owns the file links.</param>
        /// <param name="externalKey">Application key scoped to files of the specified tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>One matching active link, or null when absent.</returns>
        Task<TenantFile?> GetByExternalKeyAsync(Guid tenantId, string externalKey, CancellationToken cancellationToken = default);
        /// <summary>
        /// Finds the active file link matching both the tenant and public file identifier.
        /// </summary>
        /// <param name="tenantId">Internal identifier of the tenant that owns the file links.</param>
        /// <param name="fileGuid">Public identifier of the tenant file.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching active link, or null when absent.</returns>
        Task<TenantFile?> GetByTenantAndFileGuidAsync(Guid tenantId, Guid fileGuid, CancellationToken cancellationToken = default);
        /// <summary>
        /// Finds an active tenant link by its stored file name.
        /// </summary>
        /// <param name="name">Stored display name of the file.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>One matching active link, or null when absent.</returns>
        Task<TenantFile?> GetByNameAsync(string name, CancellationToken cancellationToken = default);
        /// <summary>
        /// Lists active file links for one tenant.
        /// </summary>
        /// <param name="tenantId">Internal identifier of the tenant that owns the file links.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Matching active links ordered by internal identifier.</returns>
        Task<IReadOnlyList<TenantFile>> GetByTenantIdAsync(Guid tenantId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Lists active links to a shared backing storage object.
        /// </summary>
        /// <param name="storedFileId">Internal identifier of the backing object.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Matching active links ordered by internal identifier.</returns>
        Task<IReadOnlyList<TenantFile>> GetByStoredFileIdAsync(Guid storedFileId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Marks an existing active link inactive and records its UTC deletion time.
        /// </summary>
        /// <param name="id">Internal database identifier of the target record.</param>
        /// <param name="deletedUtc">UTC time to record for the deletion.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if an active link was updated. Otherwise, false.</returns>
        Task<bool> SoftDeleteAsync(Guid id, DateTime deletedUtc, CancellationToken cancellationToken = default);
        /// <summary>
        /// Physically deletes the link's database row by internal identifier.
        /// </summary>
        /// <param name="id">Internal database identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if a row was removed. Otherwise, false.</returns>
        Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
        /// <summary>
        /// Looks up a tenant's active file link by its external application key.
        /// </summary>
        /// <param name="tenantId">Internal identifier of the tenant that owns the file links.</param>
        /// <param name="externalKey">Application key scoped to files of the specified tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>One matching active link, or null when absent.</returns>
        Task<TenantFile?> GetByTenantAndExternalKeyAsync(Guid tenantId, string externalKey, CancellationToken cancellationToken = default);
        /// <summary>
        /// Lists active file links for a collection of tenants.
        /// </summary>
        /// <param name="tenantIds">Internal identifiers of tenants whose links are included.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Matching active links ordered by tenant and link identifiers.</returns>
        Task<IReadOnlyList<TenantFile>> GetByTenantIdsAsync(IReadOnlyCollection<Guid> tenantIds, CancellationToken cancellationToken = default);
    }
}
