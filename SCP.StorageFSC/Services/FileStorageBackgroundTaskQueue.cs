using System.Threading.Channels;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;

namespace scp.filestorage.Services
{
    public sealed class FileStorageBackgroundTaskQueue : IFileStorageBackgroundTaskQueue
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly SemaphoreSlim _dispatchGate = new(1, 1);
        private bool _restored;

        private readonly Channel<FileStorageBackgroundTask> _queue =
            Channel.CreateUnbounded<FileStorageBackgroundTask>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });

        public FileStorageBackgroundTaskQueue(IServiceScopeFactory scopeFactory)
        {
            _scopeFactory = scopeFactory;
        }

        public ValueTask QueueAsync(
            FileStorageBackgroundTask task,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(task);
            return QueueCoreAsync(task, cancellationToken);
        }

        public async ValueTask RestoreActiveAsync(CancellationToken cancellationToken = default)
        {
            await _dispatchGate.WaitAsync(cancellationToken);
            try { await RestoreCoreAsync(cancellationToken); }
            finally { _dispatchGate.Release(); }
        }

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

        public ValueTask<FileStorageBackgroundTask> DequeueAsync(
            CancellationToken cancellationToken)
        {
            return _queue.Reader.ReadAsync(cancellationToken);
        }

        public ValueTask<bool> ExistTaskAsync(
            FileStorageBackgroundTaskType type,
            Guid? tenantId,
            Guid? valueId,
            CancellationToken cancellationToken = default)
        {
            return ExistTaskInRepositoryAsync(type, tenantId, valueId, cancellationToken);
        }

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