// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Models;

namespace scp.filestorage.Data.Repositories
{
    /// <summary>
    /// Persists links between accounts and their assigned roles.
    /// </summary>
    public interface IUserRoleRepository
    {
        /// <summary>
        /// Creates an assignment connecting a user to a role definition.
        /// </summary>
        /// <param name="userRole">Association between the user and role to persist.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the assignment row was inserted. Otherwise, false.</returns>
        Task<bool> InsertAsync(UserRole userRole, CancellationToken cancellationToken = default);

        /// <summary>
        /// Finds a user role assignment by internal identifier.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching assignment, or null when absent.</returns>
        Task<UserRole?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

        /// <summary>
        /// Finds the assignment connecting the specified account and role.
        /// </summary>
        /// <param name="userId">Internal identifier of the account.</param>
        /// <param name="roleId">Internal identifier of the role definition.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching assignment, or null when absent.</returns>
        Task<UserRole?> GetByUserIdAndRoleIdAsync(
            Guid userId,
            Guid roleId,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Lists assignments belonging to a user account.
        /// </summary>
        /// <param name="userId">Internal identifier of the account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The user's assignments ordered by creation time.</returns>
        Task<IReadOnlyList<UserRole>> GetByUserIdAsync(
            Guid userId,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Resolves the user's assignments to their role definitions.
        /// </summary>
        /// <param name="userId">Internal identifier of the account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Assigned roles ordered by normalized name.</returns>
        Task<IReadOnlyList<Role>> GetRolesByUserIdAsync(
            Guid userId,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Tests whether an account has the specified role assignment.
        /// </summary>
        /// <param name="userId">Internal identifier of the account.</param>
        /// <param name="roleId">Internal identifier of the role definition.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if a matching assignment exists. Otherwise, false.</returns>
        Task<bool> UserHasRoleAsync(
            Guid userId,
            Guid roleId,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Deletes one assignment by its internal identifier.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the assignment row was deleted. Otherwise, false.</returns>
        Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);

        /// <summary>
        /// Removes the specified role assignment from the user account.
        /// </summary>
        /// <param name="userId">Internal identifier of the account.</param>
        /// <param name="roleId">Internal identifier of the role definition.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the assignment row was deleted. Otherwise, false.</returns>
        Task<bool> DeleteByUserIdAndRoleIdAsync(
            Guid userId,
            Guid roleId,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Removes all persisted role assignments for the specified account.
        /// </summary>
        /// <param name="userId">Internal identifier of the account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The number of assignment rows removed.</returns>
        Task<int> DeleteByUserIdAsync(Guid userId, CancellationToken cancellationToken = default);
    }
}
