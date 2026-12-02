// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Models;

namespace scp.filestorage.Data.Repositories
{
    /// <summary>
    /// Persists second-factor code challenges, verification outcomes, and expiry times.
    /// </summary>
    public interface IUserTwoFactorChallengeRepository
    {
        /// <summary>
        /// Persists a second-factor challenge with its destination, code digest, and expiration.
        /// </summary>
        /// <param name="challenge">Second-factor challenge record carrying the values to persist.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if a challenge row was inserted. Otherwise, false.</returns>
        Task<bool> InsertAsync(UserTwoFactorChallenge challenge, CancellationToken cancellationToken = default);
        /// <summary>
        /// Reads a challenge by its internal identifier.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching challenge, or null when absent.</returns>
        Task<UserTwoFactorChallenge?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
        /// <summary>
        /// Lists an account's challenges that are still unverified and unexpired.
        /// </summary>
        /// <param name="userId">Internal identifier of the account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Matching challenges in descending UTC creation order.</returns>
        Task<IReadOnlyList<UserTwoFactorChallenge>> GetPendingByUserIdAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Updates the status, verification, and retry metadata for a challenge record.
        /// </summary>
        /// <param name="challenge">Second-factor challenge record carrying the values to persist.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the challenge row was updated. Otherwise, false.</returns>
        Task<bool> UpdateAsync(UserTwoFactorChallenge challenge, CancellationToken cancellationToken = default);
        /// <summary>
        /// Deletes second-factor challenges at or before the expiration cutoff.
        /// </summary>
        /// <param name="utcNow">UTC cutoff time for deleting expired challenges.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if at least one challenge was deleted. Otherwise, false.</returns>
        Task<bool> DeleteExpiredAsync(DateTime utcNow, CancellationToken cancellationToken = default);
    }
}
