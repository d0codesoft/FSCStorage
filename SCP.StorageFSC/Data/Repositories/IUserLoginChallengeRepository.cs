// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Models;

namespace scp.filestorage.Data.Repositories
{
    /// <summary>
    /// Persists password-verified login challenges and tracks their attempts and completion.
    /// </summary>
    public interface IUserLoginChallengeRepository
    {
        /// <summary>
        /// Registers a login challenge with its token hash, current security stamp, and expiration.
        /// </summary>
        /// <param name="challenge">Login challenge containing the state to persist.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the challenge row was inserted. Otherwise, false.</returns>
        Task<bool> InsertAsync(UserLoginChallenge challenge, CancellationToken cancellationToken = default);
        /// <summary>
        /// Finds a login challenge by internal identifier.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching challenge, or null when absent.</returns>
        Task<UserLoginChallenge?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
        /// <summary>
        /// Finds a login challenge through its persisted token hash.
        /// </summary>
        /// <param name="challengeTokenHash">Digest of the challenge token presented by the caller.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching challenge, or null when absent.</returns>
        Task<UserLoginChallenge?> GetByTokenHashAsync(string challengeTokenHash, CancellationToken cancellationToken = default);
        /// <summary>
        /// Lists unexpired, incomplete challenges that remain in the pending state for the account.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Matching challenges ordered by descending UTC creation time.</returns>
        Task<IReadOnlyList<UserLoginChallenge>> GetPendingByUserIdAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Updates a pending challenge while guarding against stale state and expired completion attempts.
        /// </summary>
        /// <param name="challenge">Login challenge containing the state to persist.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the current challenge accepted the mutation. Otherwise, false.</returns>
        Task<bool> UpdateAsync(UserLoginChallenge challenge, CancellationToken cancellationToken = default);
        /// <summary>
        /// Records a failed attempt only while the challenge remains pending and unexpired and blocks it at the attempt limit.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if an eligible challenge was updated. Otherwise, false.</returns>
        Task<bool> RecordFailedAttemptAsync(Guid id, CancellationToken cancellationToken = default);
        /// <summary>
        /// Deletes login challenges that reach the supplied expiration cutoff.
        /// </summary>
        /// <param name="utcNow">UTC cutoff at which a challenge is considered expired.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if at least one expired challenge was removed. Otherwise, false.</returns>
        Task<bool> DeleteExpiredAsync(DateTime utcNow, CancellationToken cancellationToken = default);
    }
}
