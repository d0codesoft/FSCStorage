// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.Services
{
    /// <summary>Provides durable dispatch of storage maintenance tasks to a background worker.</summary>
    public interface IFileStorageBackgroundTaskQueue
    {
        /// <summary>Makes active tasks from durable storage available to the worker.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        ValueTask RestoreActiveAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        /// <summary>Persists and dispatches a storage task unless matching active work already exists.</summary>
        /// <param name="task">Storage task to schedule.</param>
        /// <param name="cancellationToken">Token used to cancel scheduling before durable handoff.</param>
        ValueTask QueueAsync(
            FileStorageBackgroundTask task,
            CancellationToken cancellationToken = default);

        /// <summary>Waits for the next task ready for the background worker.</summary>
        /// <param name="cancellationToken">Token used to stop waiting for a task.</param>
        /// <returns>The next task available for execution.</returns>
        ValueTask<FileStorageBackgroundTask> DequeueAsync(
            CancellationToken cancellationToken);

        /// <summary>
        /// Returns <c>true</c> if an active (not Completed, Failed, or Canceled) task
        /// with the specified <paramref name="type"/>, <paramref name="tenantId"/>,
        /// and <paramref name="valueId"/> already exists in the queue.
        /// </summary>
        /// <param name="type">Operation kind used to identify matching tasks.</param>
        /// <param name="tenantId">Optional tenant associated with the task.</param>
        /// <param name="valueId">Optional operation-specific target identifier.</param>
        /// <param name="cancellationToken">Token used to cancel the active task lookup.</param>
        /// <returns>True if a matching active task exists.</returns>
        ValueTask<bool> ExistTaskAsync(
            FileStorageBackgroundTaskType type,
            Guid? tenantId,
            Guid? valueId,
            CancellationToken cancellationToken = default);
    }
}
