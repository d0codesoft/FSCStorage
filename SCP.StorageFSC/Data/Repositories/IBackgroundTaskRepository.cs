// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Models;

namespace SCP.StorageFSC.Data.Repositories
{
    /// <summary>
    /// Persists the durable queue and tracks execution and retention of background work.
    /// </summary>
    public interface IBackgroundTaskRepository
    {
        /// <summary>
        /// Inserts a durable task or resolves an existing task with the same identity or active deduplication key.
        /// </summary>
        /// <param name="task">Task record to enqueue, including its type and optional tenant and subject identifiers.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Internal database identifier of the inserted or matching task.</returns>
        Task<Guid> InsertIfNotExistsAsync(
            BackgroundTask task,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Finds a queued or historical task by its task identifier.
        /// </summary>
        /// <param name="taskId">Task identifier used by queue callers.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The task record, or null when the identifier is unknown.</returns>
        Task<BackgroundTask?> GetByTaskIdAsync(
            Guid taskId,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Reads queued and running tasks for dispatch or recovery.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Active tasks ordered by increasing queue time.</returns>
        Task<IReadOnlyList<BackgroundTask>> GetActiveAsync(
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Reads terminal tasks, including completed, failed, and canceled work.
        /// </summary>
        /// <param name="limit">Maximum number of rows requested. Clamped to a range from 1 through 500.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Terminal tasks with the most recent recorded terminal event or fallback update first.</returns>
        Task<IReadOnlyList<BackgroundTask>> GetCompletedAsync(
            int limit = 100,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Sets the task status to running and records its start time.
        /// </summary>
        /// <param name="taskId">Task identifier used by queue callers.</param>
        /// <param name="startedAtUtc">UTC time at which execution began.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the task row was updated. Otherwise, false.</returns>
        Task<bool> MarkRunningAsync(
            Guid taskId,
            DateTime startedAtUtc,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Marks a task complete and records its terminal result.
        /// </summary>
        /// <param name="taskId">Task identifier used by queue callers.</param>
        /// <param name="completedAtUtc">UTC time at which execution completed.</param>
        /// <param name="resultSummary">Optional text describing the terminal outcome, or null when no summary is available.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the task row was updated. Otherwise, false.</returns>
        Task<bool> MarkCompletedAsync(
            Guid taskId,
            DateTime completedAtUtc,
            string? resultSummary = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Marks a task failed and records its failure details.
        /// </summary>
        /// <param name="taskId">Task identifier used by queue callers.</param>
        /// <param name="failedAtUtc">UTC time at which execution failed.</param>
        /// <param name="errorMessage">Failure explanation persisted for diagnostics.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the task row was updated. Otherwise, false.</returns>
        Task<bool> MarkFailedAsync(
            Guid taskId,
            DateTime failedAtUtc,
            string errorMessage,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Marks a task canceled and clears its previous error message.
        /// </summary>
        /// <param name="taskId">Task identifier used by queue callers.</param>
        /// <param name="canceledAtUtc">UTC time of the cancellation, stored in the terminal failure timestamp column.</param>
        /// <param name="resultSummary">Optional text describing the terminal outcome, or null when no summary is available.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the task row was updated. Otherwise, false.</returns>
        Task<bool> MarkCanceledAsync(
            Guid taskId,
            DateTime canceledAtUtc,
            string? resultSummary = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Deletes terminal task records older than the supplied retention cutoff.
        /// </summary>
        /// <param name="cutoffUtc">UTC cutoff compared with completion, failure, update, or queue time in that order.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The number of terminal task rows deleted.</returns>
        Task<int> DeleteCompletedOlderThanAsync(
            DateTime cutoffUtc,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Checks for a queued or running task of the specified type with optional tenant and subject filters.
        /// </summary>
        /// <param name="type">Persisted discriminator of the task type.</param>
        /// <param name="tenantId">Tenant identifier to match, or null to search across tenants.</param>
        /// <param name="valueId">Task subject identifier to match, or null to omit the subject filter.</param>
        /// <param name="cancellationToken">Token used to cancel the lookup.</param>
        /// <returns><see langword="true"/> if matching active work exists. Otherwise, <see langword="false"/>.</returns>
        Task<bool> ExistsActiveAsync(
            short type,
            Guid? tenantId,
            Guid? valueId,
            CancellationToken cancellationToken = default);
    }
}
