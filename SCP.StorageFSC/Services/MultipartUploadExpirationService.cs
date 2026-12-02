using scp.filestorage.Common;
using scp.filestorage.Data.Models;
using scp.filestorage.Data.Repositories;

namespace SCP.StorageFSC.Services;

public sealed class MultipartUploadExpirationService(
    IMultipartUploadSessionRepository sessions,
    IMultipartUploadPartRepository parts,
    ApplicationPaths paths,
    ILogger<MultipartUploadExpirationService> logger)
{
    internal static DateTime GetExpirationUtc(MultipartUploadSession session) =>
        session.ExpiresAtUtc ?? session.CreatedUtc.AddHours(24);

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
