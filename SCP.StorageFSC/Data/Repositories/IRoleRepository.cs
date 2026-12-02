// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Models;

namespace scp.filestorage.Data.Repositories
{
    /// <summary>
    /// Persists role definitions and distinguishes built-in roles from removable roles.
    /// </summary>
    public interface IRoleRepository
    {
        /// <summary>
        /// Persists a role definition and its normalized lookup name.
        /// </summary>
        /// <param name="role">Role definition containing the values to persist.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the role row was inserted. Otherwise, false.</returns>
        Task<bool> InsertAsync(Role role, CancellationToken cancellationToken = default);

        /// <summary>
        /// Finds a role definition by internal identifier.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching role, or null when absent.</returns>
        Task<Role?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

        /// <summary>
        /// Finds a role definition by its normalized name.
        /// </summary>
        /// <param name="normalizedName">Normalized role name stored as its lookup key.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching role, or null when absent.</returns>
        Task<Role?> GetByNormalizedNameAsync(
            string normalizedName,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Lists all role definitions.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The roles ordered by normalized name.</returns>
        Task<IReadOnlyList<Role>> GetAllAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Lists role definitions marked as built in.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Built-in roles ordered by normalized name.</returns>
        Task<IReadOnlyList<Role>> GetSystemRolesAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Tests whether a role identifier has a persisted definition.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the role ID exists. Otherwise, false.</returns>
        Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken = default);

        /// <summary>
        /// Updates the persisted metadata of an existing role definition.
        /// </summary>
        /// <param name="role">Role definition containing the values to persist.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the role row was updated. Otherwise, false.</returns>
        Task<bool> UpdateAsync(Role role, CancellationToken cancellationToken = default);

        /// <summary>
        /// Deletes a role as long as it is not marked as a system role.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if a removable role row was deleted. Otherwise, false.</returns>
        Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
    }
}
