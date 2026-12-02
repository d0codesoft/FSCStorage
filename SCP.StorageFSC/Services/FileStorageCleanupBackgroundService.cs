// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Repositories;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.Services;

namespace scp.filestorage.Services
{
    /// <summary>Periodically expires multipart staging data and prunes retained storage task records according to runtime settings.</summary>
    public sealed class FileStorageCleanupBackgroundService : BackgroundService
    {
        /// <summary>Factory for scopes used during cleanup passes.</summary>
        private readonly IServiceScopeFactory _scopeFactory;
        /// <summary>Source of the current cleanup scheduling and retention settings.</summary>
        private readonly SystemSettingsRuntimeOptions _runtimeOptions;
        /// <summary>Logger for cleanup results and scheduling failures.</summary>
        private readonly ILogger<FileStorageCleanupBackgroundService> _logger;
        /// <summary>Time provider used for cleanup schedule delays.</summary>
        private readonly TimeProvider _timeProvider;

        /// <summary>Initializes a scheduled storage cleanup worker.</summary>
        /// <param name="scopeFactory">Factory for cleanup dependency scopes.</param>
        /// <param name="runtimeOptions">Runtime source for cleanup settings.</param>
        /// <param name="logger">Logger for cleanup outcomes.</param>
        /// <param name="timeProvider">Time provider used for delays, or null to use the system provider.</param>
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

        /// <summary>Waits for the initial delay and repeats cleanup according to the latest runtime settings.</summary>
        /// <param name="stoppingToken">Token that signals application shutdown.</param>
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

        /// <summary>Expires staged multipart data and prunes old completed tasks. Retains terminal session rows when temporary file cleanup is incomplete.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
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

        /// <summary>Substitutes a fallback for a negative delay.</summary>
        /// <param name="value">Configured delay.</param>
        /// <param name="fallback">Delay to use when the configured delay is negative.</param>
        /// <returns>The configured delay when nonnegative, or the fallback otherwise.</returns>
        private static TimeSpan NormalizeDelay(TimeSpan value, TimeSpan fallback)
        {
            return value < TimeSpan.Zero ? fallback : value;
        }
    }
}
