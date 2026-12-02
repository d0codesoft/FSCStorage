// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.InterfacesService
{
    /// <summary>
    /// Reports progress from one pass over pending tenant cleanup work.
    /// </summary>
    public sealed class DeletedTenantCleanupResult
    {
        /// <summary>
        /// Gets or sets the number of tenant deletion records awaiting cleanup at the start of the pass.
        /// </summary>
        public int PendingTenantCount { get; set; }
        /// <summary>
        /// Gets or sets the number of tenant deletion records marked as cleaned in this pass.
        /// </summary>
        public int CleanedTenantCount { get; set; }
        /// <summary>
        /// Gets or sets the number of unreferenced physical objects removed in this pass.
        /// </summary>
        public int DeletedFileCount { get; set; }
    }

    /// <summary>
    /// Reclaims unreferenced storage after tenant deletion.
    /// </summary>
    public interface IDeletedTenantCleanupService
    {
        /// <summary>
        /// Removes unreferenced objects and marks pending tenant deletions as cleaned when reclamation can finish.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Counts of pending tenants, completed tenant cleanups, and deleted objects.</returns>
        Task<DeletedTenantCleanupResult> CleanupAsync(CancellationToken cancellationToken = default);
    }
}
