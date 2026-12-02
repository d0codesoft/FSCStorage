// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Models;

namespace scp.filestorage.Data.Repositories
{
    /// <summary>
    /// Persists account identity, profile details, password hashes, and sign-in state.
    /// </summary>
    public interface IUserRepository
    {
        /// <summary>
        /// Persists a new account with its profile and authentication state.
        /// </summary>
        /// <param name="user">Account containing the state to persist.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the user row was inserted. Otherwise, false.</returns>
        Task<bool> InsertAsync(User user, CancellationToken cancellationToken = default);
        /// <summary>
        /// Finds an account by its internal identifier.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching account, or null when absent.</returns>
        Task<User?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
        /// <summary>
        /// Looks up an account by its persisted normalized user name.
        /// </summary>
        /// <param name="normalizedName">Normalized name to match against the stored lookup key.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching account, or null when absent.</returns>
        Task<User?> GetByNormalizedNameAsync(string normalizedName, CancellationToken cancellationToken = default);
        /// <summary>
        /// Looks up an account by its persisted normalized email address.
        /// </summary>
        /// <param name="normalizedEmail">Normalized email address to match against the stored lookup key.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching account, or null when absent.</returns>
        Task<User?> GetByNormalizedEmailAsync(string normalizedEmail, CancellationToken cancellationToken = default);
        /// <summary>
        /// Reads persisted accounts for user administration.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The persisted user records.</returns>
        Task<IReadOnlyList<User>> GetAllAsync(CancellationToken cancellationToken = default);
        /// <summary>
        /// Persists the profile and authentication state for an existing account.
        /// </summary>
        /// <param name="user">Account containing the state to persist.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the user row was updated. Otherwise, false.</returns>
        Task<bool> UpdateAsync(User user, CancellationToken cancellationToken = default);
        /// <summary>
        /// Atomically increments password failures and applies a timed lock at the configured threshold for an eligible account.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="securityStamp">Expected security stamp read before attempting the update.</param>
        /// <param name="maxFailedAttempts">Failure threshold at which to set the account lock.</param>
        /// <param name="lockedUntilUtc">UTC deadline to apply when the threshold is reached.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account was eligible and still had the expected security stamp. Otherwise, false.</returns>
        Task<bool> RecordPasswordFailureAsync(Guid id, string securityStamp, int maxFailedAttempts, DateTime lockedUntilUtc, CancellationToken cancellationToken = default);
        /// <summary>
        /// Clears failed-login and lock state while recording completed sign-in or second-factor activity as requested.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="securityStamp">Expected security stamp read before attempting the update.</param>
        /// <param name="completeLogin">Whether to record a full sign-in after validating the password expiration state.</param>
        /// <param name="twoFactorUsed">Whether to update the last successful second-factor usage time.</param>
        /// <param name="ipAddress">IP address to store for a completed sign-in, or null when unavailable.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the authentication state update met the current account guards. Otherwise, false.</returns>
        Task<bool> RecordAuthenticationSuccessAsync(Guid id, string securityStamp, bool completeLogin, bool twoFactorUsed, string? ipAddress, CancellationToken cancellationToken = default);
        /// <summary>
        /// Replaces the stored password hash, clears the required-change flag, and rotates the security stamp for an eligible account.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="securityStamp">Expected security stamp read before attempting the update.</param>
        /// <param name="passwordHash">Encoded replacement password hash.</param>
        /// <param name="newSecurityStamp">Replacement stamp used to invalidate previously issued authentication state.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account remains eligible with the expected security stamp. Otherwise, false.</returns>
        Task<bool> TryChangePasswordAsync(Guid id, string securityStamp, string passwordHash, string newSecurityStamp, CancellationToken cancellationToken = default);
        /// <summary>
        /// Changes the lock and security stamp on an active account and clears failed-login state when unlocking.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="securityStamp">Expected security stamp read before attempting the update.</param>
        /// <param name="locked">Whether to set or clear the account lock.</param>
        /// <param name="lockedUntilUtc">UTC lock deadline, or null to store no deadline.</param>
        /// <param name="newSecurityStamp">Replacement stamp used to invalidate previously issued authentication state.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account has the expected security stamp and remains active. Otherwise, false.</returns>
        Task<bool> TrySetLockStateAsync(Guid id, string securityStamp, bool locked, DateTime? lockedUntilUtc, string newSecurityStamp, CancellationToken cancellationToken = default);
        /// <summary>
        /// Deletes the account row by internal identifier.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if a user row was deleted. Otherwise, false.</returns>
        Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
    }
}
