// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Common;
using scp.filestorage.Data.Dto;
using scp.filestorage.Data.Models;
using scp.filestorage.Data.Repositories;
using scp.filestorage.InterfacesService;
using SCP.StorageFSC;
using SCP.StorageFSC.Services;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.SecurityPermission;
using SCP.StorageFSC.Data.Repositories;

namespace scp.filestorage.Services
{
    /// <summary>
    /// Coordinates authorization, part staging, and background completion of tenant uploads.
    /// </summary>
    public sealed class FileStorageMultipartService : IFileStorageMultipartService
    {
        /// <summary>
        /// Service that verifies tenant membership and the required operation permissions.
        /// </summary>
        private readonly ITenantAuthorizationService _authorizationService;
        /// <summary>
        /// Repository that persists upload state and session metadata.
        /// </summary>
        private readonly IMultipartUploadSessionRepository _sessionRepository;
        /// <summary>
        /// Repository that persists staged part metadata.
        /// </summary>
        private readonly IMultipartUploadPartRepository _partRepository;
        /// <summary>
        /// Queue used to schedule storage work outside the request.
        /// </summary>
        private readonly IFileStorageBackgroundTaskQueue _backgroundTaskQueue;
        /// <summary>
        /// Limiter that controls concurrent transfers and throughput.
        /// </summary>
        private readonly FileTransferLimiter _transferLimiter;
        /// <summary>
        /// Configured filesystem roots for staging and permanent storage.
        /// </summary>
        private readonly ApplicationPaths _applicationPaths;
        /// <summary>
        /// Runtime settings that supply multipart limits.
        /// </summary>
        private readonly SystemSettingsRuntimeOptions _runtimeOptions;
        /// <summary>
        /// Logger that records storage operations and failures.
        /// </summary>
        private readonly ILogger<FileStorageMultipartService> _logger;
        /// <summary>
        /// Repository used to resolve committed storage object metadata.
        /// </summary>
        private readonly IStoredFileRepository _storedFileRepository;

        /// <summary>
        /// Initializes a new instance of the multipart upload service.
        /// </summary>
        /// <param name="sessionRepository">Repository that persists upload state and session metadata.</param>
        /// <param name="partRepository">Repository that persists staged part metadata.</param>
        /// <param name="backgroundTaskQueue">Queue used to schedule storage work outside the request.</param>
        /// <param name="transferLimiter">Limiter that controls concurrent transfers and throughput.</param>
        /// <param name="runtimeOptions">Runtime settings that supply multipart limits.</param>
        /// <param name="applicationPaths">Configured filesystem roots for staging and permanent storage.</param>
        /// <param name="logger">Logger that records storage operations and failures.</param>
        /// <param name="authorizationService">Service that verifies tenant membership and the required operation permissions.</param>
        /// <param name="storedFileRepository">Repository used to resolve committed storage object metadata.</param>
        public FileStorageMultipartService(
            IMultipartUploadSessionRepository sessionRepository,
            IMultipartUploadPartRepository partRepository,
            IFileStorageBackgroundTaskQueue backgroundTaskQueue,
            FileTransferLimiter transferLimiter,
            SystemSettingsRuntimeOptions runtimeOptions,
            ApplicationPaths applicationPaths,
            ILogger<FileStorageMultipartService> logger,
            ITenantAuthorizationService authorizationService,
            IStoredFileRepository storedFileRepository)
        {
            _authorizationService = authorizationService;
            _sessionRepository = sessionRepository;
            _partRepository = partRepository;
            _backgroundTaskQueue = backgroundTaskQueue;
            _transferLimiter = transferLimiter;
            _runtimeOptions = runtimeOptions;
            _applicationPaths = applicationPaths;
            _logger = logger;
            _storedFileRepository = storedFileRepository;
        }

        /// <inheritdoc />
        public async Task<InitMultipartUploadResultDto> InitAsync(
            InitMultipartUploadRequestDto request,
            CancellationToken cancellationToken = default)
        {
            _authorizationService.DemandPermission(TenantPermission.Write);
            await _authorizationService.DemandAdminOrSameTenantAsync(request.TenantId, cancellationToken);

            if (string.IsNullOrWhiteSpace(request.FileName))
                throw new ArgumentException("FileName is required.", nameof(request.FileName));

            if (request.FileSize <= 0)
                throw new ArgumentException("FileSize must be greater than 0.", nameof(request.FileSize));

            var options = _runtimeOptions.Multipart;

            if (request.PartSize < options.MinPartSizeBytes)
                throw new ArgumentException($"PartSize must be >= {options.MinPartSizeBytes} bytes.", nameof(request.PartSize));

            if (request.PartSize > options.MaxPartSizeBytes)
                throw new ArgumentException($"PartSize must be <= {options.MaxPartSizeBytes} bytes.", nameof(request.PartSize));

            if (request.TenantId == Guid.Empty)
                throw new ArgumentException("TenantId is required.", nameof(request.TenantId));

            var nowUtc = DateTime.UtcNow;
            var uploadId = Guid.CreateVersion7();
            if (request.ExpiresAtUtc.HasValue &&
                (request.ExpiresAtUtc.Value.Kind != DateTimeKind.Utc || request.ExpiresAtUtc.Value <= nowUtc ||
                 request.ExpiresAtUtc.Value > nowUtc.AddDays(7)))
                throw new ArgumentException("ExpiresAtUtc must be a future UTC timestamp within 7 days.", nameof(request.ExpiresAtUtc));
            if (!string.IsNullOrWhiteSpace(request.ExpectedChecksumSha256) &&
                (request.ExpectedChecksumSha256.Length != 64 || !request.ExpectedChecksumSha256.All(Uri.IsHexDigit)))
                throw new ArgumentException("ExpectedChecksumSha256 must contain 64 hexadecimal characters.", nameof(request.ExpectedChecksumSha256));
            var originalFileName = FileStoragePathBuilder.NormalizeFileName(request.FileName);
            var normalizedFileName = Path.GetFileNameWithoutExtension(originalFileName).Trim();
            var extension = Path.GetExtension(originalFileName);
            var partCount = 1 + (request.FileSize - 1) / request.PartSize;
            if (partCount > FileUploadLimits.MaximumMultipartParts)
                throw new ArgumentException("Multipart uploads are limited to 10000 parts.", nameof(request.FileSize));
            var totalParts = (int)partCount;
            var tempStoragePrefix = BuildTempStoragePrefix(request.TenantId, uploadId);

            var session = new MultipartUploadSession
            {
                CreatedUtc = nowUtc,
                UploadId = uploadId,
                TenantId = request.TenantId,
                OriginalFileName = originalFileName,
                NormalizedFileName = normalizedFileName,
                Extension = extension,
                ContentType = request.ContentType,
                TotalFileSize = request.FileSize,
                PartSize = request.PartSize,
                TotalParts = totalParts,
                ExpectedChecksumSha256 = request.ExpectedChecksumSha256,
                FinalChecksumSha256 = null,
                Status = MultipartUploadStatus.Created,
                ErrorCode = null,
                ErrorMessage = null,
                FailedAtUtc = null,
                StorageProvider = "Disk",
                TempStorageBucket = null,
                TempStoragePrefix = tempStoragePrefix,
                CompletedAtUtc = null,
                ExpiresAtUtc = request.ExpiresAtUtc ?? nowUtc.AddHours(24),
                StoredFileId = null
            };

            var resultId = await _sessionRepository.InsertAsync(session, cancellationToken);

            Directory.CreateDirectory(GetUploadDirectory(session));

            _logger.LogInformation(
                "Multipart upload initialized. UploadId={UploadId}, TenantId={TenantId}, TotalParts={TotalParts}",
                session.UploadId,
                session.TenantId,
                session.TotalParts);

            return new InitMultipartUploadResultDto
            {
                UploadId = session.UploadId,
                TenantId = session.TenantId,
                FileName = session.OriginalFileName,
                FileSize = session.TotalFileSize,
                PartSize = session.PartSize,
                TotalParts = session.TotalParts,
                Status = session.Status,
                CreatedAtUtc = session.CreatedUtc,
                ExpiresAtUtc = session.ExpiresAtUtc
            };
        }

        /// <inheritdoc />
        public async Task<long> ValidatePartUploadAsync(Guid uploadId, int partNumber, CancellationToken cancellationToken = default)
        {
            _authorizationService.DemandPermission(TenantPermission.Write);
            using var sessionLock = await MultipartUploadSynchronization.AcquireAsync(uploadId, cancellationToken);
            var session = await _sessionRepository.GetByUploadIdAsync(uploadId, cancellationToken)
                ?? throw new FileNotFoundException("Multipart session was not found.");
            await _authorizationService.DemandAdminOrSameTenantAsync(session.TenantId, cancellationToken);
            EnsureSessionCanAcceptParts(session);
            if (partNumber < 1 || partNumber > session.TotalParts) throw new ArgumentOutOfRangeException(nameof(partNumber));
            return GetExpectedPartSize(session, partNumber);
        }

        /// <inheritdoc />
        public async Task<UploadMultipartPartResultDto> UploadPartAsync(
            UploadMultipartPartRequestDto request,
            CancellationToken cancellationToken = default)
        {
            if (request.TrustedStagedFile is null && (request.Content is null || request.Content == Stream.Null))
                throw new ArgumentException("Content is required.", nameof(request.Content));
            if (request.ContentLength <= 0) throw new ArgumentException("ContentLength must be positive.", nameof(request.ContentLength));
            _authorizationService.DemandPermission(TenantPermission.Write);
            using var sessionLock = await MultipartUploadSynchronization.AcquireAsync(request.UploadId, cancellationToken);
            var session = await _sessionRepository.GetByUploadIdAsync(request.UploadId, cancellationToken)
                ?? throw new FileNotFoundException("Multipart session was not found.");
            await _authorizationService.DemandAdminOrSameTenantAsync(session.TenantId, cancellationToken);
            EnsureSessionCanAcceptParts(session);
            if (request.PartNumber < 1 || request.PartNumber > session.TotalParts) throw new ArgumentOutOfRangeException(nameof(request.PartNumber));
            var expectedSize = GetExpectedPartSize(session, request.PartNumber);
            if (request.ContentLength != expectedSize) throw new InvalidOperationException("The declared part size does not match this session.");
            var existing = await _partRepository.GetBySessionAndPartNumberAsync(session.Id, request.PartNumber, cancellationToken);
            var uploadDirectory = GetUploadDirectory(session);
            Directory.CreateDirectory(uploadDirectory);
            await using var slot = request.IsHttpTransferControlled ? null : await _transferLimiter.AcquireUploadSlotAsync(cancellationToken);
            StagedFile? ownedStage = null;
            string? publishedPath = null;
            var registered = false;
            long measuredPartBytes = 0;
            try
            {
                var staged = request.TrustedStagedFile;
                if (staged is null)
                {
                    var input = request.IsHttpTransferControlled ? request.Content : new TransferRequestBodyStream(request.Content, _transferLimiter);
                    try
                    {
                        ownedStage = staged = await StagedFile.CreateAsync(input, Path.Combine(_applicationPaths.TempPath, "staging"),
                            expectedSize, expectedSize, cancellationToken);
                    }
                    catch (InvalidDataException ex) { throw new InvalidOperationException("The actual part length is invalid.", ex); }
                }
                if (staged.Size != expectedSize) throw new InvalidOperationException("The actual part length is invalid.");
                if (!string.IsNullOrWhiteSpace(request.PartChecksumSha256) &&
                    !staged.Sha256.Equals(request.PartChecksumSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The part checksum does not match.");
                var nowUtc = DateTime.UtcNow;
                // A new immutable physical version protects the previous valid part when a
                // database write fails. Stable identity remains (UploadId, PartNumber).
                publishedPath = FileStoragePathBuilder.ResolveUnderRoot(uploadDirectory,
                    $"part-{request.PartNumber:D8}-{Guid.CreateVersion7():N}.bin");
                File.Move(staged.TemporaryPath, publishedPath);
                staged.DetachPath();
                var part = new MultipartUploadPart
                {
                    Id = existing?.Id ?? Guid.CreateVersion7(), CreatedUtc = existing?.CreatedUtc ?? nowUtc,
                    MultipartUploadSessionId = session.Id, PartNumber = request.PartNumber,
                    OffsetBytes = (long)(request.PartNumber - 1) * session.PartSize, SizeInBytes = staged.Size,
                    StorageKey = publishedPath.Replace('\\', '/'), ChecksumSha256 = staged.Sha256, ProviderPartETag = staged.Sha256,
                    Status = MultipartUploadPartStatus.Uploaded, UploadedAtUtc = nowUtc, RetryCount = existing?.RetryCount ?? 0
                };
                if (existing is null) await _partRepository.InsertAsync(part, cancellationToken);
                else await _partRepository.UpdateAsync(part, cancellationToken);
                registered = true;
                measuredPartBytes = part.SizeInBytes;
                if (existing is not null && !existing.StorageKey.Equals(part.StorageKey, StringComparison.Ordinal))
                    TryDelete(FileStoragePathBuilder.ResolveUnderRoot(uploadDirectory, existing.StorageKey, allowRooted: true));
                if (session.Status == MultipartUploadStatus.Created)
                    await _sessionRepository.UpdateStatusAsync(session.Id, MultipartUploadStatus.Uploading, cancellationToken: cancellationToken);
                else await _sessionRepository.TouchUpdatedAsync(session.Id, nowUtc, cancellationToken);
                _logger.LogInformation("Multipart part committed. PayloadBytes={PayloadBytes}", part.SizeInBytes);
                return new UploadMultipartPartResultDto
                {
                    UploadId = session.UploadId, PartNumber = part.PartNumber, OffsetBytes = part.OffsetBytes,
                    SizeInBytes = part.SizeInBytes, StorageKey = part.StorageKey, ChecksumSha256 = part.ChecksumSha256,
                    Status = part.Status, UploadedAtUtc = part.UploadedAtUtc
                };
            }
            catch (OperationCanceledException)
            {
                if (slot is TransferLease lease) lease.SetOutcome(TransferOutcome.Cancelled);
                throw;
            }
            catch
            {
                if (slot is TransferLease lease) lease.SetOutcome(TransferOutcome.Failed);
                throw;
            }
            finally
            {
                if (ownedStage is not null) await ownedStage.DisposeAsync();
                if (!registered && publishedPath is not null)
                {
                    try
                    {
                        // Cancellation/IO failure can be ambiguous after an autocommitted
                        // statement. Never remove a path the database might reference.
                        var persisted = await _partRepository.GetBySessionAndPartNumberAsync(session.Id, request.PartNumber, CancellationToken.None);
                        if (persisted is null || !Path.GetFullPath(persisted.StorageKey).Equals(Path.GetFullPath(publishedPath),
                            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                            TryDelete(publishedPath);
                        else measuredPartBytes = persisted.SizeInBytes;
                    }
                    catch (Exception ex) { _logger.LogWarning(ex, "Part publication state is uncertain; startup recovery will reconcile the retained temporary file."); }
                }
                if (measuredPartBytes > 0) StorageTransferMetrics.RecordPart(measuredPartBytes);
            }
        }

        /// <inheritdoc />
        public async Task<MultipartUploadStatusDto?> GetStatusAsync(
            Guid uploadId,
            CancellationToken cancellationToken = default)
        {
            _authorizationService.DemandPermission(TenantPermission.Read);
            using var sessionLock = await MultipartUploadSynchronization.AcquireAsync(uploadId, cancellationToken);
            var session = await _sessionRepository.GetByUploadIdAsync(uploadId, cancellationToken);
            if (session is null)
                return null;

            await _authorizationService.DemandAdminOrSameTenantAsync(session.TenantId, cancellationToken);
            var parts = await _partRepository.GetBySessionIdAsync(session.Id, cancellationToken);
            var uploadedParts = parts
                .Where(x => x.Status is MultipartUploadPartStatus.Uploaded or MultipartUploadPartStatus.Verified)
                .OrderBy(x => x.PartNumber)
                .Select(x => x.PartNumber)
                .ToArray();
            var (finalRelativePath, finalPhysicalPath) = await GetStoredPathsAsync(session, cancellationToken);

            return new MultipartUploadStatusDto
            {
                UploadId = session.UploadId,
                TenantId = session.TenantId,
                FileName = session.OriginalFileName,
                NormalizedFileName = session.NormalizedFileName,
                Extension = session.Extension,
                ContentType = session.ContentType,
                TotalFileSize = session.TotalFileSize,
                PartSize = session.PartSize,
                TotalParts = session.TotalParts,
                UploadedPartCount = uploadedParts.Length,
                UploadedParts = uploadedParts,
                Status = session.Status,
                FinalChecksumSha256 = session.FinalChecksumSha256,
                RelativePath = finalRelativePath,
                PhysicalPath = finalPhysicalPath,
                ErrorCode = session.ErrorCode,
                ErrorMessage = session.ErrorMessage,
                TempStoragePrefix = session.TempStoragePrefix,
                CreatedAtUtc = session.CreatedUtc,
                UpdatedAtUtc = session.UpdatedUtc,
                CompletedAtUtc = session.CompletedAtUtc,
                ExpiresAtUtc = session.ExpiresAtUtc,
                StoredFileId = session.StoredFileId,
                FileGuid = session.Status == MultipartUploadStatus.Completed ? session.UploadId : null
            };
        }

        /// <inheritdoc />
        public async Task<CompleteMultipartUploadResultDto> CompleteAsync(
            CompleteMultipartUploadRequestDto request,
            CancellationToken cancellationToken = default)
        {
            _authorizationService.DemandPermission(TenantPermission.Write);
            using var sessionLock = await MultipartUploadSynchronization.AcquireAsync(request.UploadId, cancellationToken);
            var session = await _sessionRepository.GetByUploadIdAsync(request.UploadId, cancellationToken)
                          ?? throw new FileNotFoundException($"Multipart session not found for UploadId={request.UploadId}");

            await _authorizationService.DemandAdminOrSameTenantAsync(session.TenantId, cancellationToken);
            if (session.Status == MultipartUploadStatus.Completed)
            {
                return await CreateCompleteResultAsync(session, MultipartUploadStatus.Completed, cancellationToken);
            }

            if (session.Status == MultipartUploadStatus.Completing)
            {
                // A failed/interrupted queue publication must be recoverable without restart.
                await _backgroundTaskQueue.QueueAsync(
                    FileStorageBackgroundTask.MergeMultipartUpload(session.TenantId, session.UploadId), CancellationToken.None);
                return await CreateCompleteResultAsync(session, MultipartUploadStatus.Completing, cancellationToken);
            }

            EnsureSessionCanComplete(session);

            var parts = await _partRepository.GetBySessionIdAsync(session.Id, cancellationToken);
            ValidatePartsBeforeComplete(session, parts);

            cancellationToken.ThrowIfCancellationRequested();
            await _sessionRepository.UpdateStatusAsync(
                session.Id,
                MultipartUploadStatus.Completing,
                cancellationToken: CancellationToken.None);

            await _backgroundTaskQueue.QueueAsync(
                FileStorageBackgroundTask.MergeMultipartUpload(session.TenantId, session.UploadId),
                CancellationToken.None);

            _logger.LogInformation(
                "Multipart upload queued for background completion. UploadId={UploadId}",
                session.UploadId);

            session.Status = MultipartUploadStatus.Completing;
            return await CreateCompleteResultAsync(session, MultipartUploadStatus.Completing, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<AbortMultipartUploadResultDto> AbortAsync(
            Guid uploadId,
            CancellationToken cancellationToken = default)
        {
            _authorizationService.DemandPermission(TenantPermission.Write);
            using var sessionLock = await MultipartUploadSynchronization.AcquireAsync(uploadId, cancellationToken);
            var session = await _sessionRepository.GetByUploadIdAsync(uploadId, cancellationToken)
                          ?? throw new FileNotFoundException($"Multipart session not found for UploadId={uploadId}");

            await _authorizationService.DemandAdminOrSameTenantAsync(session.TenantId, cancellationToken);
            if (session.Status is MultipartUploadStatus.Completed or MultipartUploadStatus.Completing)
                throw new InvalidOperationException($"{session.Status} upload cannot be aborted.");

            var parts = await _partRepository.GetBySessionIdAsync(session.Id, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            await _sessionRepository.UpdateStatusAsync(
                session.Id, MultipartUploadStatus.Aborted, cancellationToken: CancellationToken.None);
            CleanupTempParts(session, parts);

            await _partRepository.DeleteBySessionIdAsync(session.Id, CancellationToken.None);

            var updatedUtc = DateTime.UtcNow;

            _logger.LogInformation("Multipart upload aborted. UploadId={UploadId}", uploadId);

            return new AbortMultipartUploadResultDto
            {
                UploadId = uploadId,
                Status = MultipartUploadStatus.Aborted,
                UpdatedAtUtc = updatedUtc
            };
        }

        /// <summary>
        /// Requires an active and unexpired session that still accepts parts.
        /// </summary>
        /// <param name="session">Persisted upload session and its declared part layout.</param>
        /// <exception cref="InvalidOperationException">The session is expired or its state prevents accepting parts.</exception>
        private static void EnsureSessionCanAcceptParts(MultipartUploadSession session)
        {
            if (session.Status is not (MultipartUploadStatus.Created or MultipartUploadStatus.Uploading))
                throw new InvalidOperationException($"Upload is {session.Status}.");

            if (MultipartUploadExpirationService.GetExpirationUtc(session) <= DateTime.UtcNow)
                throw new InvalidOperationException("Upload session is expired.");
        }

        /// <summary>
        /// Requires an unexpired session whose state permits completion, including retryable storage failures.
        /// </summary>
        /// <param name="session">Persisted upload session and its declared part layout.</param>
        /// <exception cref="InvalidOperationException">The session is expired, aborted, or failed permanently.</exception>
        private static void EnsureSessionCanComplete(MultipartUploadSession session)
        {
            if (session.Status is MultipartUploadStatus.Aborted or MultipartUploadStatus.Expired ||
                session.Status == MultipartUploadStatus.Failed && session.ErrorCode != "complete.retryable_storage_failed")
                throw new InvalidOperationException($"Upload is {session.Status}.");

            if (MultipartUploadExpirationService.GetExpirationUtc(session) <= DateTime.UtcNow)
                throw new InvalidOperationException("Upload session is expired.");
        }

        /// <summary>
        /// Checks that all reserved part numbers have uploaded or verified entries with the expected byte counts.
        /// </summary>
        /// <param name="session">Persisted upload session and its declared part layout.</param>
        /// <param name="parts">Persisted part metadata for this session.</param>
        /// <exception cref="InvalidOperationException">The metadata has a missing or duplicate part, an unfinished part, or a size mismatch.</exception>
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

        /// <summary>
        /// Attempts to delete the session staging directory and its files.
        /// </summary>
        /// <param name="session">Persisted upload session and its declared part layout.</param>
        /// <param name="parts">Part metadata supplied by the caller. The cleanup uses the session directory.</param>
        private void CleanupTempParts(
            MultipartUploadSession session,
            IReadOnlyList<MultipartUploadPart> parts)
        {
            var uploadDir = GetUploadDirectory(session);
            if (Directory.Exists(uploadDir))
            {
                try
                {
                    Directory.Delete(uploadDir, recursive: true);
                }
                catch
                {
                    // intentionally ignored
                }
            }
        }

        /// <summary>
        /// Calculates the exact expected byte count for one valid part number.
        /// </summary>
        /// <param name="session">Persisted upload session and its declared part layout.</param>
        /// <param name="partNumber">One-based part number already validated against the session.</param>
        /// <returns>The nominal part size or the remaining bytes for the final part.</returns>
        private static long GetExpectedPartSize(MultipartUploadSession session, int partNumber)
        {
            if (partNumber < session.TotalParts)
                return session.PartSize;

            var alreadyCovered = (long)(session.TotalParts - 1) * session.PartSize;
            return session.TotalFileSize - alreadyCovered;
        }

        /// <summary>
        /// Builds a staging path partitioned by tenant and upload.
        /// </summary>
        /// <param name="tenantId">Internal identifier of the tenant that owns the upload.</param>
        /// <param name="uploadId">Client-facing identifier of the upload session.</param>
        /// <returns>The session staging path using compact GUID components.</returns>
        private string BuildTempStoragePrefix(Guid tenantId, Guid uploadId) =>
            Path.Combine(_applicationPaths.TempPath, tenantId.ToString("N"), uploadId.ToString("N"));

        /// <summary>
        /// Builds a completion response from the session and any finalized storage object.
        /// </summary>
        /// <param name="session">Persisted upload session and its declared part layout.</param>
        /// <param name="status">Session state to report in the response.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The completion response with storage paths and file identifiers where available.</returns>
        private async Task<CompleteMultipartUploadResultDto> CreateCompleteResultAsync(
            MultipartUploadSession session,
            MultipartUploadStatus status,
            CancellationToken cancellationToken)
        {
            var (relativePath, physicalPath) = await GetStoredPathsAsync(session, cancellationToken);

            return new CompleteMultipartUploadResultDto
            {
                UploadId = session.UploadId,
                TenantId = session.TenantId,
                FileName = session.OriginalFileName,
                FileSize = session.TotalFileSize,
                ContentType = session.ContentType,
                FinalChecksumSha256 = session.FinalChecksumSha256,
                RelativePath = relativePath,
                PhysicalPath = physicalPath,
                CompletedAtUtc = session.CompletedAtUtc ?? (status == MultipartUploadStatus.Completed ? session.UpdatedUtc ?? session.CreatedUtc : default),
                Status = status,
                StoredFileId = session.StoredFileId,
                FileGuid = session.Status == MultipartUploadStatus.Completed ? session.UploadId : null
            };
        }

        /// <summary>
        /// Resolves storage paths for the session's registered object.
        /// </summary>
        /// <param name="session">Persisted upload session and its declared part layout.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The storage-relative and physical paths, or two empty strings if the session has no resolvable stored object.</returns>
        private async Task<(string RelativePath, string PhysicalPath)> GetStoredPathsAsync(MultipartUploadSession session, CancellationToken cancellationToken)
        {
            if (!session.StoredFileId.HasValue) return (string.Empty, string.Empty);
            var stored = await _storedFileRepository.GetByIdAsync(session.StoredFileId.Value, cancellationToken);
            if (stored is null) return (string.Empty, string.Empty);
            var relative = stored.PhysicalPath.Replace('\\', '/');
            return (relative, FileStoragePathBuilder.ResolveUnderRoot(GetFilesRootPath(), relative));
        }

        /// <summary>
        /// Reads the base directory configured for the application.
        /// </summary>
        /// <returns>The configured application root path.</returns>
        private string GetRootPath() => _applicationPaths.BasePath;

        /// <summary>
        /// Reads the configured staging root for session parts.
        /// </summary>
        /// <returns>The configured temporary storage root path.</returns>
        private string GetTempRootPath() => _applicationPaths.TempPath;

        /// <summary>
        /// Reads the root under which completed objects are stored.
        /// </summary>
        /// <returns>The configured persistent data root path.</returns>
        private string GetFilesRootPath() => _applicationPaths.DataPath;

        /// <summary>
        /// Resolves the tenant and upload path under the temporary storage root.
        /// </summary>
        /// <param name="session">Persisted upload session and its declared part layout.</param>
        /// <returns>The confined physical path to the session's staging directory.</returns>
        private string GetUploadDirectory(MultipartUploadSession session) =>
            FileStoragePathBuilder.ResolveUnderRoot(GetTempRootPath(), Path.Combine(session.TenantId.ToString("N"), session.UploadId.ToString("N")));

        /// <summary>
        /// Resolves a staged part's storage key while enforcing the temporary root boundary.
        /// </summary>
        /// <param name="storageKey">Relative or rooted key recorded for the staged part.</param>
        /// <returns>The path to the staged part under the temporary storage root.</returns>
        private string GetFullPathFromStorageKey(string storageKey) =>
            FileStoragePathBuilder.ResolveUnderRoot(GetTempRootPath(), storageKey, allowRooted: true);

        /// <summary>
        /// Attempts to delete a staged file during cleanup and suppresses filesystem failures.
        /// </summary>
        /// <param name="path">Path of the temporary file to remove if present.</param>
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
