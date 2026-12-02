// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Models;

namespace SCP.StorageFSC.Data.Repositories
{
    /// <summary>
    /// Persists API token digests, ownership, permissions, and lifecycle metadata.
    /// </summary>
    public interface IApiTokenRepository
    {
        /// <summary>
        /// Registers the token and its digest, permissions, and ownership metadata.
        /// </summary>
        /// <param name="token">Token record containing the metadata for this operation.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Internal identifier of the inserted token.</returns>
        Task<Guid> InsertAsync(ApiToken token, CancellationToken cancellationToken = default);
        /// <summary>
        /// Reads token metadata by its internal identifier.
        /// </summary>
        /// <param name="id">Internal database identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching token, or null when the identifier is unknown.</returns>
        Task<ApiToken?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
        /// <summary>
        /// Finds the token corresponding to the persisted credential digest.
        /// </summary>
        /// <param name="tokenHash">SHA-256 digest of the presented credential.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Stored token metadata, or null when the digest is unrecognized.</returns>
        Task<ApiToken?> GetByHashAsync(string tokenHash, CancellationToken cancellationToken = default);
        /// <summary>
        /// Finds the earliest token issued to an account, ordering ties by record identifier.
        /// </summary>
        /// <param name="userId">Internal identifier of the owning account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The first token, or null if the account has no tokens.</returns>
        Task<ApiToken?> GetFirstByUserIdAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Lists credentials owned by the specified user.
        /// </summary>
        /// <param name="userId">Internal identifier of the owning account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching tokens ordered by creation time, then identifier.</returns>
        Task<IReadOnlyList<ApiToken>> GetByUserIdAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Lists credentials bound to the specified tenant.
        /// </summary>
        /// <param name="tenantId">Internal identifier of the target tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching tokens ordered by internal identifier.</returns>
        Task<IReadOnlyList<ApiToken>> GetByTenantIdAsync(Guid tenantId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Restricts the token query to both the specified tenant and account.
        /// </summary>
        /// <param name="tenantId">Internal identifier of the target tenant.</param>
        /// <param name="userId">Internal identifier of the owning account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The tokens matching both owners, ordered by internal identifier.</returns>
        Task<IReadOnlyList<ApiToken>> GetByTenantIdAndUserIdAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Updates mutable token metadata and permissions by the token's internal identifier.
        /// </summary>
        /// <param name="token">Token record containing the metadata for this operation.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the token row was updated. Otherwise, false.</returns>
        Task<bool> UpdateAsync(ApiToken token, CancellationToken cancellationToken = default);
        /// <summary>
        /// Records the latest use timestamp and refreshes the token's change metadata.
        /// </summary>
        /// <param name="id">Internal database identifier of the target record.</param>
        /// <param name="lastUsedUtc">UTC timestamp to record as the last use.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the token row was updated. Otherwise, false.</returns>
        Task<bool> UpdateLastUsedAsync(Guid id, DateTime lastUsedUtc, CancellationToken cancellationToken = default);
        /// <summary>
        /// Persists the last-use timestamp and change metadata provided on the token.
        /// </summary>
        /// <param name="token">Token record containing the metadata for this operation.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the token row was updated. Otherwise, false.</returns>
        Task<bool> UpdateLastUsedAsync(ApiToken token, CancellationToken cancellationToken = default);
        /// <summary>
        /// Marks the stored token inactive and records its revocation time.
        /// </summary>
        /// <param name="id">Internal database identifier of the target record.</param>
        /// <param name="revokedUtc">UTC timestamp to record for the revocation.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the token row was updated. Otherwise, false.</returns>
        Task<bool> RevokeAsync(Guid id, DateTime revokedUtc, CancellationToken cancellationToken = default);
        /// <summary>
        /// Persists the revocation state and associated change metadata supplied by the token.
        /// </summary>
        /// <param name="token">Token record containing the metadata for this operation.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the token row was updated. Otherwise, false.</returns>
        Task<bool> RevokeAsync(ApiToken token, CancellationToken cancellationToken = default);
        /// <summary>
        /// Deletes the token record and its database relationships according to the schema.
        /// </summary>
        /// <param name="id">Internal database identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the token row was removed. Otherwise, false.</returns>
        Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
        /// <summary>
        /// Checks whether the database contains an active, unrevoked administrative token.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if at least one administrative token meets the stored-state criteria. Otherwise, false.</returns>
        Task<bool> HasAnyAdminTokenAsync(CancellationToken cancellationToken = default);
        /// <summary>
        /// Finds a token by its stored display name.
        /// </summary>
        /// <param name="name">Persisted token name to match.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>One matching token, or null if there is no match.</returns>
        Task<ApiToken?> GetByNameAsync(string name, CancellationToken cancellationToken = default);
    }
}
