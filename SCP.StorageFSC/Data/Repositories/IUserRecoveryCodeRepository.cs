// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Models;

namespace scp.filestorage.Data.Repositories
{
    /// <summary>
    /// Persists hashed recovery credentials and conditionally marks each code used.
    /// </summary>
    public interface IUserRecoveryCodeRepository
    {
        /// <summary>
        /// Registers a recovery code digest and its current usage state.
        /// </summary>
        /// <param name="code">Recovery code record carrying a digest and usage metadata.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if a recovery code row was inserted. Otherwise, false.</returns>
        Task<bool> InsertAsync(UserRecoveryCode code, CancellationToken cancellationToken = default);
        /// <summary>
        /// Registers a batch of recovery code records.
        /// </summary>
        /// <param name="codes">Recovery code records containing their stored digests.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The number of recovery rows inserted.</returns>
        Task<int> InsertManyAsync(IEnumerable<UserRecoveryCode> codes, CancellationToken cancellationToken = default);
        /// <summary>
        /// Lists an account's unconsumed recovery codes.
        /// </summary>
        /// <param name="userId">Internal identifier of the account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Unused codes in descending UTC creation order.</returns>
        Task<IReadOnlyList<UserRecoveryCode>> GetUnusedByUserIdAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Finds an unconsumed recovery code with the supplied digest for the account.
        /// </summary>
        /// <param name="userId">Internal identifier of the account.</param>
        /// <param name="codeHash">Digest of the recovery code supplied by the user.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching unused record, or null when absent.</returns>
        Task<UserRecoveryCode?> GetUnusedByHashAsync(Guid userId, string codeHash, CancellationToken cancellationToken = default);
        /// <summary>
        /// Records recovery code consumption only while the stored code is unused.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="usedUtc">UTC time of consumption.</param>
        /// <param name="ipAddress">Client IP associated with consumption, or null when unknown.</param>
        /// <param name="userAgent">Client user-agent value, or null when unavailable.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if an unused recovery code was consumed. Otherwise, false.</returns>
        Task<bool> MarkUsedAsync(Guid id, DateTime usedUtc, string? ipAddress, string? userAgent, CancellationToken cancellationToken = default);
        /// <summary>
        /// Removes all stored recovery codes for the account, including previously used codes.
        /// </summary>
        /// <param name="userId">Internal identifier of the account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Number of recovery code rows removed.</returns>
        Task<int> DeleteByUserIdAsync(Guid userId, CancellationToken cancellationToken = default);
    }
}
