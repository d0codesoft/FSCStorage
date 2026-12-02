// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Models;
using scp.filestorage.Data.Repositories;
using scp.filestorage.Services;

namespace SCP.StorageFSC.Services;

/// <summary>Heals the durable session-to-task handoff if a process stops between the two commits.</summary>
/// <param name="scopeFactory">Factory for scopes resolving the multipart session repository.</param>
/// <param name="queue">Durable queue accepting recovered merge tasks.</param>
/// <param name="logger">Logger for failures that will be retried.</param>
public sealed class CompletingMultipartReconciliationService(
    IServiceScopeFactory scopeFactory,
    IFileStorageBackgroundTaskQueue queue,
    ILogger<CompletingMultipartReconciliationService> logger) : BackgroundService
{
    /// <summary>Reconciles completing sessions immediately and then retries every ten seconds while the application runs.</summary>
    /// <param name="stoppingToken">Token that signals application shutdown.</param>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        try
        {
            do
            {
                try { await ReconcileOnceAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception error)
                {
                    logger.LogWarning(error, "Completing multipart sessions could not be reconciled; another pass will run in ten seconds.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    /// <summary>Restores missing merge tasks for sessions that remain in Completing after acquiring the session lock.</summary>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    internal async Task ReconcileOnceAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var scope = scopeFactory.CreateAsyncScope();
        var sessions = scope.ServiceProvider.GetRequiredService<IMultipartUploadSessionRepository>();
        var completing = await sessions.GetByStatusAsync(MultipartUploadStatus.Completing, cancellationToken);
        foreach (var session in completing)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var sessionLock = await MultipartUploadSynchronization.AcquireAsync(session.UploadId, cancellationToken);
                var current = await sessions.GetByUploadIdAsync(session.UploadId, cancellationToken);
                if (current?.Status != MultipartUploadStatus.Completing) continue;
                await queue.QueueAsync(FileStorageBackgroundTask.MergeMultipartUpload(current.TenantId, current.UploadId), cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                logger.LogWarning(error, "Multipart completion task could not be restored. UploadId={UploadId}; a later pass will retry.", session.UploadId);
            }
        }
    }
}
