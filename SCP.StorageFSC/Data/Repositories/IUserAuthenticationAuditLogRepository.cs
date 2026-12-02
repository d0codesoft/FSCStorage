// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Models;

namespace SCP.StorageFSC.Data.Repositories
{
    /// <summary>
    /// Persists and queries user sign-in and second-factor audit events.
    /// </summary>
    public interface IUserAuthenticationAuditLogRepository
    {
        /// <summary>
        /// Persists an authentication audit event and its request context.
        /// </summary>
        /// <param name="log">Audit event to persist.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Internal identifier of the inserted event.</returns>
        Task<Guid> InsertAsync(UserAuthenticationAuditLog log, CancellationToken cancellationToken = default);
        /// <summary>
        /// Reads a user authentication event by its internal identifier.
        /// </summary>
        /// <param name="id">Internal database identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching event, or null when the identifier is unknown.</returns>
        Task<UserAuthenticationAuditLog?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
        /// <summary>
        /// Counts authentication events that match an optional account filter.
        /// </summary>
        /// <param name="userId">Account to filter by, or null to count events for all users.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The number of matching audit events.</returns>
        Task<int> CountAsync(Guid? userId = null, CancellationToken cancellationToken = default);
        /// <summary>
        /// Reads recent audit events associated with an account.
        /// </summary>
        /// <param name="userId">Internal identifier of the owning account.</param>
        /// <param name="take">Maximum number of audit events to read. A negative value removes the SQLite row limit.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Matching account events in descending UTC creation order.</returns>
        Task<IReadOnlyList<UserAuthenticationAuditLog>> GetByUserIdAsync(Guid userId, int take = 100, CancellationToken cancellationToken = default);
        /// <summary>
        /// Reads a page of audit events and optionally filters by account.
        /// </summary>
        /// <param name="userId">Account to filter by, or null to include all accounts.</param>
        /// <param name="skip">Number of ordered rows to skip.</param>
        /// <param name="take">Maximum number of audit events to read. A negative value removes the SQLite row limit.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Matching events in descending UTC creation order.</returns>
        Task<IReadOnlyList<UserAuthenticationAuditLog>> GetPagedAsync(Guid? userId, int skip, int take, CancellationToken cancellationToken = default);
        /// <summary>
        /// Reads the most recent unsuccessful user authentication events.
        /// </summary>
        /// <param name="take">Maximum number of audit events to read. A negative value removes the SQLite row limit.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Failed events in descending UTC creation order.</returns>
        Task<IReadOnlyList<UserAuthenticationAuditLog>> GetFailedAsync(int take = 100, CancellationToken cancellationToken = default);
        /// <summary>
        /// Reads recent user authentication events across accounts and outcomes.
        /// </summary>
        /// <param name="take">Maximum number of audit events to read. A negative value removes the SQLite row limit.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Events in descending UTC creation order.</returns>
        Task<IReadOnlyList<UserAuthenticationAuditLog>> GetRecentAsync(int take = 100, CancellationToken cancellationToken = default);
    }
}
