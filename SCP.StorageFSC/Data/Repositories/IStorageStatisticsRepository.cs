// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Dto;

namespace SCP.StorageFSC.Data.Repositories
{
    /// <summary>
    /// Aggregates usage and object counts for the server's storage administration view.
    /// </summary>
    public interface IStorageStatisticsRepository
    {
        /// <summary>
        /// Reads storage totals, tenant usage, and a bounded largest-files ranking.
        /// </summary>
        /// <param name="largestFilesLimit">Requested ranking size, clamped to a range from 1 through 100.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Global counts, ranked tenant files, and per-tenant usage.</returns>
        Task<StorageStatisticsDto> GetAsync(
            int largestFilesLimit = 25,
            CancellationToken cancellationToken = default);
    }
}
