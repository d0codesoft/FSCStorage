// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Models;

namespace SCP.StorageFSC.Data.Repositories
{
    /// <summary>
    /// Stores tenant deletion records and tracks whether deferred reclamation has completed.
    /// </summary>
    public interface IDeletedTenantRepository
    {
        /// <summary>
        /// Persists the identity and deletion metadata for a deleted tenant.
        /// </summary>
        /// <param name="deletedTenant">Tenant deletion record to insert.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if a record was inserted. Otherwise, false.</returns>
        Task<bool> InsertAsync(DeletedTenant deletedTenant, CancellationToken cancellationToken = default);
        /// <summary>
        /// Reads tenant deletion records that have no cleanup completion timestamp.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Pending records ordered by UTC deletion time and then record identifier.</returns>
        Task<IReadOnlyList<DeletedTenant>> GetPendingCleanupAsync(CancellationToken cancellationToken = default);
        /// <summary>
        /// Records completion for the specified pending tenant deletion records.
        /// </summary>
        /// <param name="ids">Internal identifiers of deletion records to complete.</param>
        /// <param name="completedUtc">UTC time to record as cleanup completion.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The number of cleanup records marked complete.</returns>
        Task<int> MarkCleanupCompletedAsync(
            IReadOnlyCollection<Guid> ids,
            DateTime completedUtc,
            CancellationToken cancellationToken = default);
    }
}
