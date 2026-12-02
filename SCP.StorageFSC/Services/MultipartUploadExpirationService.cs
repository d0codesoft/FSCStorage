// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Common;
using scp.filestorage.Data.Models;
using scp.filestorage.Data.Repositories;

namespace SCP.StorageFSC.Services;

/// <summary>Expires overdue upload sessions and reclaims staged artifacts left behind by terminal sessions.</summary>
/// <param name="sessions">Repository supplying candidates and persisting expiration.</param>
/// <param name="parts">Repository holding part metadata to remove after staging cleanup.</param>
/// <param name="paths">Configured storage roots used to resolve deletion targets.</param>
/// <param name="logger">Logger for deferred cleanup.</param>
public sealed class MultipartUploadExpirationService(
    IMultipartUploadSessionRepository sessions,
    IMultipartUploadPartRepository parts,
    ApplicationPaths paths,
    ILogger<MultipartUploadExpirationService> logger)
{
    /// <summary>Determines the effective deadline, including a fallback for sessions without an explicit expiration.</summary>
    /// <param name="session">Session whose expiration is needed.</param>
    /// <returns>Explicit UTC deadline or twenty-four hours after UTC creation.</returns>
    internal static DateTime GetExpirationUtc(MultipartUploadSession session) =>
        session.ExpiresAtUtc ?? session.CreatedUtc.AddHours(24);

    /// <summary>Reclaims expired or terminal multipart data under a session lock. Pending sessions become expired after cleanup succeeds.</summary>
    /// <param name="nowUtc">UTC cutoff used to identify overdue sessions and mark expiration.</param>
    /// <param name="cancellationToken">Token used to cancel candidate reads, lock waits, and metadata updates.</param>
    /// <returns>True when every attempted cleanup succeeds.</returns>
    public async Task<bool> ExpireAsync(DateTime nowUtc, CancellationToken cancellationToken)
    {
        var allReclaimed = true;
        var candidates = (await sessions.GetExpiredPendingAsync(nowUtc, cancellationToken)).ToList();
        // Also reclaim files left by a failed merge or an interrupted terminal cleanup.
        foreach (var status in new[] { MultipartUploadStatus.Failed, MultipartUploadStatus.Expired, MultipartUploadStatus.Aborted, MultipartUploadStatus.Completed })
            candidates.AddRange(await sessions.GetByStatusAsync(status, cancellationToken));

        foreach (var candidate in candidates.DistinctBy(session => session.UploadId))
        {
            using var sessionLock = await MultipartUploadSynchronization.AcquireAsync(candidate.UploadId, cancellationToken);
            var session = await sessions.GetByUploadIdAsync(candidate.UploadId, cancellationToken);
            if (session is null)
                continue;
            var pending = session.Status is MultipartUploadStatus.Created or MultipartUploadStatus.Uploading or MultipartUploadStatus.Completing ||
                session.Status == MultipartUploadStatus.Failed && session.ErrorCode == "complete.retryable_storage_failed";
            if (pending && GetExpirationUtc(session) > nowUtc)
                continue;

            try
            {
                // Never use persisted prefixes or part storage keys as deletion targets.
                var uploadDirectory = FileStoragePathBuilder.ResolveUnderRoot(paths.TempPath,
                    Path.Combine(session.TenantId.ToString("N"), session.UploadId.ToString("N")));
                if (Directory.Exists(uploadDirectory))
                    Directory.Delete(uploadDirectory, recursive: true);
                var mergePath = FileStoragePathBuilder.ResolveUnderRoot(paths.TempPath, $"{session.UploadId:N}.merged");
                if (File.Exists(mergePath))
                    File.Delete(mergePath);
                await parts.DeleteBySessionIdAsync(session.Id, cancellationToken);
                if (pending)
                    await sessions.UpdateStatusAsync(session.Id, MultipartUploadStatus.Expired,
                        failedAtUtc: nowUtc, cancellationToken: cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                allReclaimed = false;
                logger.LogWarning(ex, "Multipart temporary files could not be reclaimed. UploadId={UploadId}", session.UploadId);
            }
        }
        return allReclaimed;
    }
}
