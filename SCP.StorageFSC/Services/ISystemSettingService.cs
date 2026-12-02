// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Dto;

namespace scp.filestorage.Services
{
    /// <summary>Provides administrative access to individual persisted system settings.</summary>
    public interface ISystemSettingService
    {
        /// <summary>Lists persisted system settings.</summary>
        /// <param name="ct">Token used to cancel the operation.</param>
        /// <returns>The exposed system setting records.</returns>
        Task<IReadOnlyList<SystemSettingDto>> GetAllAsync(CancellationToken ct = default);

        /// <summary>Looks up an individual system setting.</summary>
        /// <param name="name">Name of the system setting.</param>
        /// <param name="ct">Token used to cancel the operation.</param>
        /// <returns>The matching setting or null when absent.</returns>
        Task<SystemSettingDto?> GetByNameAsync(
            string name,
            CancellationToken ct = default);

        /// <summary>Persists an update to an individual system setting.</summary>
        /// <param name="request">Requested individual setting change.</param>
        /// <param name="ct">Token used to cancel the operation.</param>
        /// <returns>The updated system setting.</returns>
        Task<SystemSettingDto> UpdateAsync(
            UpdateSystemSettingRequest request,
            CancellationToken ct = default);
    }
}
