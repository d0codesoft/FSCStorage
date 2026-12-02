// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Dto;

namespace SCP.StorageFSC.InterfacesService
{
    /// <summary>
    /// Manages revisions of the file-transfer settings and reconciles them with the running server.
    /// </summary>
    public interface ISystemSettingsService
    {
        /// <summary>
        /// Reads the current transfer settings for an administrator after reconciling the runtime configuration.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Settings, defaults, validation constraints, and current publication state.</returns>
        Task<FileTransferSettingsResponse> GetFileTransferSettingsAsync(CancellationToken cancellationToken = default);
        /// <summary>
        /// Validates and saves a complete settings snapshot, then publishes it independently of request cancellation after the commit.
        /// </summary>
        /// <param name="request">Replacement settings and the expected persisted revision.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The settings response for the applied revision.</returns>
        Task<FileTransferSettingsResponse> UpdateFileTransferSettingsAsync(FileTransferSettingsUpdateRequest request, CancellationToken cancellationToken = default);
        /// <summary>
        /// Attempts to apply the currently persisted transfer settings to the running server.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Persisted and applied revisions together with their publication status.</returns>
        Task<FileTransferSettingsResponse> ReconcileRuntimeSettingsAsync(CancellationToken cancellationToken = default);
        /// <summary>
        /// Reads all managed settings for an administrator and attempts to apply their persisted revision.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The managed settings in the current snapshot.</returns>
        Task<IReadOnlyList<SystemSettingDto>> GetAllAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Looks up a managed setting by its case-insensitive name for an administrator.
        /// </summary>
        /// <param name="name">Managed setting name to look up.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching managed setting, or null if the name is unknown or unmanaged.</returns>
        Task<SystemSettingDto?> GetByNameAsync(string name, CancellationToken cancellationToken = default);

        /// <summary>
        /// Handles a legacy request to update one setting and rejects it because managed settings require a complete revision.
        /// </summary>
        /// <param name="name">Name supplied for the individual setting.</param>
        /// <param name="request">Individual setting value supplied by the caller.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>No result. This operation always throws.</returns>
        /// <exception cref="ArgumentException">The setting is unknown or must be updated through a complete revision.</exception>
        Task<SystemSettingDto> UpdateAsync(
            string name,
            UpdateSystemSettingRequest request,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Loads persisted transfer settings and requires the runtime to apply them successfully.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        Task LoadFileTransferLimiterSettingsAsync(CancellationToken cancellationToken = default);
    }
}
