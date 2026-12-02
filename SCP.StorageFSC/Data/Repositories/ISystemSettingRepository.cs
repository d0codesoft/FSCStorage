// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Models;

namespace SCP.StorageFSC.Data.Repositories
{
    /// <summary>
    /// Persists individual server settings and revisioned file-transfer configuration snapshots.
    /// </summary>
    public interface ISystemSettingRepository
    {
        /// <summary>
        /// Loads the settings and their revision in one transaction, inserting missing managed defaults as needed.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The current revision and settings ordered by name.</returns>
        Task<SystemSettingsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Writes all managed settings atomically after checking the expected revision.
        /// </summary>
        /// <param name="expectedRevision">Nonnegative persisted revision that the caller expects to replace.</param>
        /// <param name="settings">Complete set of the 12 distinct managed settings.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The committed settings and incremented revision.</returns>
        /// <exception cref="SettingsRevisionConflictException">The persisted revision changed or cannot be incremented.</exception>
        Task<SystemSettingsSnapshot> SaveSnapshotAsync(long expectedRevision, IReadOnlyList<SystemSetting> settings, CancellationToken cancellationToken = default);

        /// <summary>
        /// Reads the stored settings without changing the managed revision.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Settings ordered by name.</returns>
        Task<IReadOnlyList<SystemSetting>> GetAllAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Finds a setting by its persisted key.
        /// </summary>
        /// <param name="name">Persisted name of the requested setting.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching setting, or null if the name is absent.</returns>
        Task<SystemSetting?> GetByNameAsync(string name, CancellationToken cancellationToken = default);

        /// <summary>
        /// Inserts an unmanaged setting or replaces its stored value and description.
        /// </summary>
        /// <param name="setting">The unmanaged setting to persist.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <exception cref="ArgumentException">The setting belongs to the managed revision.</exception>
        Task UpsertAsync(SystemSetting setting, CancellationToken cancellationToken = default);
    }
}
