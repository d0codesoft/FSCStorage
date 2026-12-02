// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Common;
using scp.filestorage.Data.Models;
using scp.filestorage.Data.Repositories;
using SCP.StorageFSC;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Services;

namespace scp.filestorage.Services
{
    /// <summary>Verifies and assembles staged multipart data before handing it to the storage commit path.</summary>
    public sealed class MultipartUploadBackgroundTaskProcessor : IMultipartUploadBackgroundTaskProcessor
    {
        /// <summary>Repository supplying multipart state for completion and recovery.</summary>
        private readonly IMultipartUploadSessionRepository _sessionRepository;
        /// <summary>Repository supplying staged part metadata and cleanup operations.</summary>
        private readonly IMultipartUploadPartRepository _partRepository;
        /// <summary>Configured filesystem roots used to resolve staging and output paths.</summary>
        private readonly ApplicationPaths _applicationPaths;
        /// <summary>Logger for deferred cleanup and completion failures.</summary>
        private readonly ILogger<MultipartUploadBackgroundTaskProcessor> _logger;
        /// <summary>Storage service used to commit verified staged content.</summary>
        private readonly IFileStorageService _fileStorageService;

        /// <summary>Initializes the background processor with its multipart repositories and storage dependencies.</summary>
        /// <param name="sessionRepository">Repository holding multipart sessions.</param>
        /// <param name="partRepository">Repository holding staged part metadata.</param>
        /// <param name="fileStorageService">Storage service for publication of assembled content.</param>
        /// <param name="applicationPaths">Configured storage roots used during assembly.</param>
        /// <param name="logger">Logger for completion and cleanup outcomes.</param>
        public MultipartUploadBackgroundTaskProcessor(
            IMultipartUploadSessionRepository sessionRepository,
            IMultipartUploadPartRepository partRepository,
            IFileStorageService fileStorageService,
            ApplicationPaths applicationPaths,
            ILogger<MultipartUploadBackgroundTaskProcessor> logger)
        {
            _sessionRepository = sessionRepository;
            _partRepository = partRepository;
            _applicationPaths = applicationPaths;
            _fileStorageService = fileStorageService;
            _logger = logger;
        }

        /// <summary>Verifies the current session and staged parts, streams the assembled content, and commits completion.</summary>
        /// <param name="uploadId">Public identifier of the upload session to complete.</param>
        /// <param name="cancellationToken">Token used to cancel verification, assembly, and storage work.</param>
        public async Task MergePartsAsync(Guid uploadId, CancellationToken cancellationToken = default)
        {
            long measuredStarted = 0;
            VerifiedMultipartReadStream? measuredSource = null;
            var measuredResult = StorageMetricResult.Failed;
            try
            {
            using var sessionLock = await MultipartUploadSynchronization.AcquireAsync(uploadId, cancellationToken);
            var session = await _sessionRepository.GetByUploadIdAsync(uploadId, cancellationToken)
                ?? throw new FileNotFoundException("The multipart session is unavailable.");
            if (session.Status == MultipartUploadStatus.Completed) return;
            if (session.Status != MultipartUploadStatus.Completing)
                throw new InvalidOperationException("The multipart session is not completing.");
            measuredStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            var parts = await _partRepository.GetBySessionIdAsync(session.Id, cancellationToken);
            try
            {
                if (MultipartUploadExpirationService.GetExpirationUtc(session) <= DateTime.UtcNow)
                {
                    session.Status = MultipartUploadStatus.Expired;
                    await _sessionRepository.UpdateStatusAsync(session.Id, MultipartUploadStatus.Expired,
                        failedAtUtc: DateTime.UtcNow, cancellationToken: cancellationToken);
                    await CleanupTempPartsAsync(session, cancellationToken);
                    throw new InvalidOperationException("The multipart session expired before assembly.");
                }
                ValidatePartsBeforeComplete(session, parts);
                await using var source = new VerifiedMultipartReadStream(parts.OrderBy(part => part.PartNumber).ToArray(), GetUploadDirectory(session));
                measuredSource = source;
                await using var staged = await StagedFile.CreateAsync(source, Path.Combine(GetTempRootPath(), "staging"),
                    session.TotalFileSize, session.TotalFileSize, cancellationToken);
                if (!string.IsNullOrWhiteSpace(session.ExpectedChecksumSha256) &&
                    !staged.Sha256.Equals(session.ExpectedChecksumSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The assembled multipart digest does not match.");
                var storage = _fileStorageService as IStagedFileStorageService
                    ?? throw new InvalidOperationException("Verified staged storage is required for multipart completion.");
                var committed = await storage.CommitMultipartAsync(session, staged, cancellationToken);
                _logger.LogInformation("Multipart assembly and commit completed. PayloadBytes={PayloadBytes}, Deduplicated={Deduplicated}",
                    staged.Size, committed.Deduplicated);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                if (session.Status != MultipartUploadStatus.Expired)
                {
                    var retryable = ex is SCP.StorageFSC.Data.RepositoryException ||
                        ex is UnauthorizedAccessException and not SCP.StorageFSC.Data.StorageTenantUnavailableException ||
                        ex is IOException and not FileNotFoundException;
                    await _sessionRepository.UpdateStatusAsync(session.Id, MultipartUploadStatus.Failed,
                        errorCode: retryable ? "complete.retryable_storage_failed" : "complete.integrity_failed",
                        errorMessage: retryable ? "Storage is temporarily unavailable. Completion can be retried before session expiry." : "Multipart completion failed its validation or integrity check.",
                        failedAtUtc: DateTime.UtcNow, cancellationToken: CancellationToken.None);
                }
                _logger.LogError(ex, "Multipart assembly or commit failed.");
                // The worker must mark this task failed rather than report a successful merge.
                throw;
            }
            // Failure to reclaim parts after a committed session must never turn completion
            // into failure. Expiration/startup cleanup retries physical reclamation safely.
            try { await CleanupTempPartsAsync(session, CancellationToken.None); }
            catch (Exception ex) { _logger.LogWarning(ex, "Committed multipart parts await cleanup."); }
            measuredResult = StorageMetricResult.Completed;
            }
            catch (OperationCanceledException) { measuredResult = StorageMetricResult.Cancelled; throw; }
            finally
            {
                if (measuredStarted != 0)
                    StorageTransferMetrics.RecordMerge(measuredSource?.BytesRead ?? 0, System.Diagnostics.Stopwatch.GetTimestamp() - measuredStarted, measuredResult);
            }
        }

        /// <summary>Checks that parts cover the session exactly once with the expected sizes.</summary>
        /// <param name="session">Multipart session declaring count and size constraints.</param>
        /// <param name="parts">Stored parts to validate before assembly.</param>
        private static void ValidatePartsBeforeComplete(
            MultipartUploadSession session,
            IReadOnlyList<MultipartUploadPart> parts)
        {
            if (parts.Count != session.TotalParts)
            {
                throw new InvalidOperationException(
                    $"Upload is incomplete. Uploaded {parts.Count} of {session.TotalParts} parts.");
            }

            var expectedNumbers = Enumerable.Range(1, session.TotalParts).ToHashSet();
            var actualNumbers = parts.Select(x => x.PartNumber).ToHashSet();

            if (!expectedNumbers.SetEquals(actualNumbers))
                throw new InvalidOperationException("Upload parts set is incomplete or contains duplicates.");

            foreach (var part in parts)
            {
                if (part.Status != MultipartUploadPartStatus.Uploaded &&
                    part.Status != MultipartUploadPartStatus.Verified)
                {
                    throw new InvalidOperationException(
                        $"Part {part.PartNumber} is not ready for completion. Status={part.Status}.");
                }

                var expectedSize = GetExpectedPartSize(session, part.PartNumber);
                if (part.SizeInBytes != expectedSize)
                {
                    throw new InvalidOperationException(
                        $"Invalid size for part {part.PartNumber}. Expected {expectedSize}, actual {part.SizeInBytes}.");
                }
            }
        }

        /// <summary>Removes the session staging directory and its part records after publication.</summary>
        /// <param name="session">Completed session whose staged parts can be removed.</param>
        /// <param name="cancellationToken">Token used to cancel deletion of the persisted part records.</param>
        private async Task CleanupTempPartsAsync(MultipartUploadSession session, CancellationToken cancellationToken)
        {
            var uploadDirectory = GetUploadDirectory(session);
            if (Directory.Exists(uploadDirectory)) Directory.Delete(uploadDirectory, recursive: true);
            await _partRepository.DeleteBySessionIdAsync(session.Id, cancellationToken);
        }

        /// <summary>Computes the byte length expected for a part, including the final remainder.</summary>
        /// <param name="session">Multipart session declaring the total file size and part size.</param>
        /// <param name="partNumber">One-based number of the part.</param>
        /// <returns>Expected size of the specified part in bytes.</returns>
        private static long GetExpectedPartSize(MultipartUploadSession session, int partNumber)
        {
            if (partNumber < session.TotalParts)
                return session.PartSize;

            var alreadyCovered = (long)(session.TotalParts - 1) * session.PartSize;
            return session.TotalFileSize - alreadyCovered;
        }

        /// <summary>Gets the configured application storage base path.</summary>
        /// <returns>The base path used by storage path resolution.</returns>
        private string GetRootPath() => _applicationPaths.BasePath;

        /// <summary>Gets the configured multipart staging root.</summary>
        /// <returns>Absolute directory for staged multipart artifacts.</returns>
        private string GetTempRootPath() => _applicationPaths.TempPath;

        /// <summary>Gets the configured durable data root.</summary>
        /// <returns>Absolute directory for committed file content.</returns>
        private string GetFilesRootPath() => _applicationPaths.DataPath;

        /// <summary>Resolves the staging directory for one tenant and upload.</summary>
        /// <param name="session">Session providing the tenant and upload identifiers.</param>
        /// <returns>Validated staging directory for the upload.</returns>
        private string GetUploadDirectory(MultipartUploadSession session) =>
            FileStoragePathBuilder.ResolveUnderRoot(GetTempRootPath(), Path.Combine(session.TenantId.ToString("N"), session.UploadId.ToString("N")));

        /// <summary>Resolves a stored part key to its filesystem path.</summary>
        /// <param name="storageKey">Persisted key identifying the staged part.</param>
        /// <returns>Full path represented by the storage key.</returns>
        private string GetFullPathFromStorageKey(string storageKey) =>
            FileStoragePathBuilder.ResolveUnderRoot(GetTempRootPath(), storageKey, allowRooted: true);

        /// <summary>Attempts to remove a temporary file during cleanup without masking the preceding operation.</summary>
        /// <param name="path">Temporary file path to remove if present.</param>
        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // intentionally ignored
            }
        }
    }
}
