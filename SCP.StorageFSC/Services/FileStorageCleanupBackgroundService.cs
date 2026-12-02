using scp.filestorage.Data.Repositories;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.Services;

namespace scp.filestorage.Services
{
    public sealed class FileStorageCleanupBackgroundService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly SystemSettingsRuntimeOptions _runtimeOptions;
        private readonly ILogger<FileStorageCleanupBackgroundService> _logger;
        private readonly TimeProvider _timeProvider;

        public FileStorageCleanupBackgroundService(
            IServiceScopeFactory scopeFactory,
            SystemSettingsRuntimeOptions runtimeOptions,
            ILogger<FileStorageCleanupBackgroundService> logger,
            TimeProvider? timeProvider = null)
        {
            _scopeFactory = scopeFactory;
            _runtimeOptions = runtimeOptions;
            _logger = logger;
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                var initialDelay = NormalizeDelay(_runtimeOptions.Cleanup.InitialDelay, TimeSpan.Zero);
                if (initialDelay > TimeSpan.Zero)
                    await Task.Delay(initialDelay, _timeProvider, stoppingToken);

                while (!stoppingToken.IsCancellationRequested)
                {
                    try
                    {
                        if (_runtimeOptions.Cleanup.Enabled) await RunCleanupAsync(stoppingToken);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "File storage cleanup failed.");
                    }

                    var options = _runtimeOptions.Cleanup;
                    var interval = !options.Enabled ? TimeSpan.FromSeconds(1) : NormalizeDelay(options.Interval, TimeSpan.FromDays(1));
                    if (interval < TimeSpan.FromMilliseconds(FileTransferSettingsPolicy.Constraints.MinCleanupIntervalMilliseconds))
                        interval = TimeSpan.FromMilliseconds(FileTransferSettingsPolicy.Constraints.MinCleanupIntervalMilliseconds);
                    await Task.Delay(interval, _timeProvider, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }
        }

        private async Task RunCleanupAsync(CancellationToken cancellationToken)
        {
            var options = _runtimeOptions.Cleanup;
            if (!options.Enabled)
            {
                _logger.LogDebug("File storage cleanup is disabled.");
                return;
            }

            var nowUtc = DateTime.UtcNow;
            var completedTaskRetentionDays = Math.Max(1, options.CompletedTaskRetentionDays);
            var multipartSessionRetentionDays = Math.Max(1, options.MultipartUploadSessionRetentionDays);

            var completedTaskCutoffUtc = nowUtc.AddDays(-completedTaskRetentionDays);
            var multipartSessionCutoffUtc = nowUtc.AddDays(-multipartSessionRetentionDays);

            await using var scope = _scopeFactory.CreateAsyncScope();
            var backgroundTaskRepository = scope.ServiceProvider.GetRequiredService<IBackgroundTaskRepository>();
            var multipartUploadSessionRepository = scope.ServiceProvider.GetRequiredService<IMultipartUploadSessionRepository>();

            var expirationService = scope.ServiceProvider.GetRequiredService<MultipartUploadExpirationService>();
            var allTemporaryFilesReclaimed = await expirationService.ExpireAsync(nowUtc, cancellationToken);

            var deletedTasks = await backgroundTaskRepository.DeleteCompletedOlderThanAsync(
                completedTaskCutoffUtc,
                cancellationToken);

            // Retain rows for another pass if a locked file or an unsafe path prevented cleanup.
            var deletedMultipartSessions = allTemporaryFilesReclaimed
                ? await multipartUploadSessionRepository.DeleteTerminalOlderThanAsync(multipartSessionCutoffUtc, cancellationToken)
                : 0;

            _logger.LogInformation(
                "File storage cleanup completed. DeletedTasks={DeletedTasks}, DeletedMultipartSessions={DeletedMultipartSessions}, CompletedTaskCutoffUtc={CompletedTaskCutoffUtc:O}, MultipartSessionCutoffUtc={MultipartSessionCutoffUtc:O}",
                deletedTasks,
                deletedMultipartSessions,
                completedTaskCutoffUtc,
                multipartSessionCutoffUtc);
        }

        private static TimeSpan NormalizeDelay(TimeSpan value, TimeSpan fallback)
        {
            return value < TimeSpan.Zero ? fallback : value;
        }
    }
}
