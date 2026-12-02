// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Models;

namespace SCP.StorageFSC.Data.Repositories
{
    /// <summary>
    /// Persists and queries API token connection audit records.
    /// </summary>
    public interface IApiTokenConnectionLogRepository
    {
        /// <summary>
        /// Records an API token connection and its request metadata.
        /// </summary>
        /// <param name="log">Audit event to persist.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Internal identifier of the inserted event.</returns>
        Task<Guid> InsertAsync(ApiTokenConnectionLog log, CancellationToken cancellationToken = default);
        /// <summary>
        /// Reads a connection audit event by its internal identifier.
        /// </summary>
        /// <param name="id">Internal database identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching event, or null if no record has that identifier.</returns>
        Task<ApiTokenConnectionLog?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
        /// <summary>
        /// Reads the most recent audit events linked to a particular API token.
        /// </summary>
        /// <param name="apiTokenId">Internal identifier of the audited token.</param>
        /// <param name="take">Maximum number of audit events to read. A negative value removes the SQLite row limit.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Matching events in descending UTC creation order.</returns>
        Task<IReadOnlyList<ApiTokenConnectionLog>> GetByApiTokenIdAsync(Guid apiTokenId, int take = 100, CancellationToken cancellationToken = default);
        /// <summary>
        /// Reads the most recent connection audit events linked to a tenant.
        /// </summary>
        /// <param name="tenantId">Internal identifier of the target tenant.</param>
        /// <param name="take">Maximum number of audit events to read. A negative value removes the SQLite row limit.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Matching events in descending UTC creation order.</returns>
        Task<IReadOnlyList<ApiTokenConnectionLog>> GetByTenantIdAsync(Guid tenantId, int take = 100, CancellationToken cancellationToken = default);
        /// <summary>
        /// Reads recent connection audit events across tenants and outcomes.
        /// </summary>
        /// <param name="take">Maximum number of audit events to read. A negative value removes the SQLite row limit.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Events in descending UTC creation order.</returns>
        Task<IReadOnlyList<ApiTokenConnectionLog>> GetRecentAsync(int take = 100, CancellationToken cancellationToken = default);
        /// <summary>
        /// Reads connection audit events whose recorded outcome did not succeed.
        /// </summary>
        /// <param name="take">Maximum number of audit events to read. A negative value removes the SQLite row limit.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Failed events in descending UTC creation order.</returns>
        Task<IReadOnlyList<ApiTokenConnectionLog>> GetFailedAsync(int take = 100, CancellationToken cancellationToken = default);
        /// <summary>
        /// Deletes a connection audit event by its internal identifier.
        /// </summary>
        /// <param name="id">Internal database identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if an event row was deleted. Otherwise, false.</returns>
        Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
    }
}
