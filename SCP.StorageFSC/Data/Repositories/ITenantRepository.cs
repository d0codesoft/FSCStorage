// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Models;

namespace SCP.StorageFSC.Data.Repositories
{
    /// <summary>
    /// Persists tenant ownership, state, and aggregate storage usage.
    /// </summary>
    public interface ITenantRepository
    {
        /// <summary>
        /// Creates a tenant using the supplied public identifier, owner, name, and starting state.
        /// </summary>
        /// <param name="tenant">Tenant record carrying the values to persist.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the tenant row was inserted. Otherwise, false.</returns>
        Task<bool> InsertAsync(Tenant tenant, CancellationToken cancellationToken = default);
        /// <summary>
        /// Finds a tenant by its internal database identifier.
        /// </summary>
        /// <param name="id">Internal database identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching tenant, or null when absent.</returns>
        Task<Tenant?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
        /// <summary>
        /// Finds a tenant by its public identifier used in requests.
        /// </summary>
        /// <param name="tenantGuid">Public identifier of the tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching tenant, or null when absent.</returns>
        Task<Tenant?> GetByGuidAsync(Guid tenantGuid, CancellationToken cancellationToken = default);
        /// <summary>
        /// Finds the earliest tenant owned by the account, ordering ties by internal identifier.
        /// </summary>
        /// <param name="userId">Internal identifier of the account that owns the tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The first tenant, or null when the account owns none.</returns>
        Task<Tenant?> GetFirstByUserIdAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Lists tenants owned by an account.
        /// </summary>
        /// <param name="userId">Internal identifier of the account that owns the tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Owned tenants ordered by creation time and identifier.</returns>
        Task<IReadOnlyList<Tenant>> GetByUserIdAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Looks up the tenant using its persisted name.
        /// </summary>
        /// <param name="name">Tenant name to match.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching tenant, or null when absent.</returns>
        Task<Tenant?> GetByNameAsync(string name, CancellationToken cancellationToken = default);
        /// <summary>
        /// Lists tenant records regardless of active state.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Tenant records ordered by internal identifier.</returns>
        Task<IReadOnlyList<Tenant>> GetAllAsync(CancellationToken cancellationToken = default);
        /// <summary>
        /// Persists mutable tenant fields for the existing record.
        /// </summary>
        /// <param name="tenant">Tenant record carrying the values to persist.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the tenant row was updated. Otherwise, false.</returns>
        Task<bool> UpdateAsync(Tenant tenant, CancellationToken cancellationToken = default);
        /// <summary>
        /// Recounts the bytes used by active links to undeleted objects for one tenant.
        /// </summary>
        /// <param name="tenantId">Internal identifier of the tenant that owns the file links.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the tenant usage row was updated. Otherwise, false.</returns>
        Task<bool> RecalculateTotalSizeBytesAsync(Guid tenantId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Recounts the bytes used by active links to undeleted objects for every tenant.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Number of tenant rows updated.</returns>
        Task<int> RecalculateAllTotalSizeBytesAsync(CancellationToken cancellationToken = default);
        /// <summary>
        /// Deletes the tenant metadata row by identifier.
        /// </summary>
        /// <param name="id">Internal database identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the row was deleted. Otherwise, false.</returns>
        Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
    }
}
