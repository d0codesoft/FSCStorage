// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Threading.Channels;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;

namespace scp.filestorage.Services
{
    /// <summary>Persists storage work and dispatches it through a single-reader channel.</summary>
    public sealed class FileStorageBackgroundTaskQueue : IFileStorageBackgroundTaskQueue
    {
        /// <summary>Factory for scopes that resolve the durable task repository.</summary>
        private readonly IServiceScopeFactory _scopeFactory;
        /// <summary>Serializes restoration and enqueue operations across producers.</summary>
        private readonly SemaphoreSlim _dispatchGate = new(1, 1);
        /// <summary>Records whether active tasks have already been restored into the current process.</summary>
        private bool _restored;

        /// <summary>Unbounded dispatch channel shared by producers and the single hosted worker.</summary>
        private readonly Channel<FileStorageBackgroundTask> _queue =
            Channel.CreateUnbounded<FileStorageBackgroundTask>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });

        /// <summary>Initializes the durable task queue and its dispatch channel.</summary>
        /// <param name="scopeFactory">Factory for scopes that resolve the task repository.</param>
        public FileStorageBackgroundTaskQueue(IServiceScopeFactory scopeFactory)
        {
            _scopeFactory = scopeFactory;
        }

        /// <summary>Validates the task and queues it through the durable handoff.</summary>
        /// <param name="task">Storage work item to accept.</param>
        /// <param name="cancellationToken">Token used to cancel scheduling before durable persistence completes.</param>
        public ValueTask QueueAsync(
            FileStorageBackgroundTask task,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(task);
            return QueueCoreAsync(task, cancellationToken);
        }

        /// <summary>Restores active repository records into the channel under the dispatch gate.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public async ValueTask RestoreActiveAsync(CancellationToken cancellationToken = default)
        {
            await _dispatchGate.WaitAsync(cancellationToken);
            try { await RestoreCoreAsync(cancellationToken); }
            finally { _dispatchGate.Release(); }
        }

        /// <summary>Loads active tasks into the channel once while the caller holds the dispatch gate.</summary>
        /// <param name="cancellationToken">Token used to cancel reading the durable active tasks.</param>
        private async ValueTask RestoreCoreAsync(CancellationToken cancellationToken)
        {
            if (_restored) return;
            await using var scope = _scopeFactory.CreateAsyncScope();
            var repository = scope.ServiceProvider.GetRequiredService<IBackgroundTaskRepository>();
            var active = await repository.GetActiveAsync(cancellationToken);
            foreach (var task in active)
                await _queue.Writer.WriteAsync(new FileStorageBackgroundTask(task.TaskId,
                    (FileStorageBackgroundTaskType)task.Type, task.TenantId, task.ValueId ?? Guid.Empty,
                    task.QueuedAtUtc), CancellationToken.None);
            _restored = true;
        }

        /// <summary>Restores the queue before persisting new work and dispatches the new row after its durable handoff.</summary>
        /// <param name="task">Storage task to persist and dispatch.</param>
        /// <param name="cancellationToken">Token used while acquiring the gate and accessing durable storage.</param>
        private async ValueTask QueueCoreAsync(FileStorageBackgroundTask task, CancellationToken cancellationToken)
        {
            await _dispatchGate.WaitAsync(cancellationToken);
            try
            {
                // Producers may start before the hosted worker. Restore before inserting a new
                // event so the startup scan cannot enqueue that same event a second time.
                await RestoreCoreAsync(cancellationToken);
                await using var scope = _scopeFactory.CreateAsyncScope();
                var repository = scope.ServiceProvider.GetRequiredService<IBackgroundTaskRepository>();
                var record = new BackgroundTask
                {
                    TaskId = task.TaskId, Type = (short)task.Type, Status = BackgroundTaskStatus.Queued,
                    TenantId = task.TenantId, Descr = task.Descr,
                    ValueId = task.ValueId == Guid.Empty ? null : task.ValueId, QueuedAtUtc = task.CreatedAtUtc
                };
                var persistedId = await repository.InsertIfNotExistsAsync(record, cancellationToken);
                if (persistedId == record.Id)
                    // Persistence is the handoff point. Request cancellation must not strand a
                    // committed row outside the live channel; shutdown recovery covers crashes.
                    await _queue.Writer.WriteAsync(task, CancellationToken.None);
            }
            finally { _dispatchGate.Release(); }
        }

        /// <summary>Reads the next scheduled storage task from the dispatch channel.</summary>
        /// <param name="cancellationToken">Token used to cancel the channel read.</param>
        /// <returns>The next task waiting for the worker.</returns>
        public ValueTask<FileStorageBackgroundTask> DequeueAsync(
            CancellationToken cancellationToken)
        {
            return _queue.Reader.ReadAsync(cancellationToken);
        }

        /// <summary>Checks whether the repository contains active work for the specified operation and target.</summary>
        /// <param name="type">Storage operation discriminator.</param>
        /// <param name="tenantId">Optional tenant associated with the task.</param>
        /// <param name="valueId">Optional operation-specific target identifier.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if a matching active task exists.</returns>
        public ValueTask<bool> ExistTaskAsync(
            FileStorageBackgroundTaskType type,
            Guid? tenantId,
            Guid? valueId,
            CancellationToken cancellationToken = default)
        {
            return ExistTaskInRepositoryAsync(type, tenantId, valueId, cancellationToken);
        }

        /// <summary>Checks matching active tasks using a scoped repository.</summary>
        /// <param name="type">Storage operation discriminator.</param>
        /// <param name="tenantId">Optional tenant associated with the task.</param>
        /// <param name="valueId">Optional operation-specific target identifier.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the durable queue contains matching active work.</returns>
        private async ValueTask<bool> ExistTaskInRepositoryAsync(
            FileStorageBackgroundTaskType type,
            Guid? tenantId,
            Guid? valueId,
            CancellationToken cancellationToken)
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var repository = scope.ServiceProvider.GetRequiredService<IBackgroundTaskRepository>();

            return await repository.ExistsActiveAsync(
                (short)type,
                tenantId,
                valueId,
                cancellationToken);
        }
    }
}