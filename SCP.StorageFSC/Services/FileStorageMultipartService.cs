using scp.filestorage.Common;
using scp.filestorage.Data.Dto;
using scp.filestorage.Data.Models;
using scp.filestorage.Data.Repositories;
using scp.filestorage.InterfacesService;
using SCP.StorageFSC;
using SCP.StorageFSC.Services;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.SecurityPermission;

namespace scp.filestorage.Services
{
    public sealed class FileStorageMultipartService : IFileStorageMultipartService
    {
        private readonly ITenantAuthorizationService _authorizationService;
        private readonly IMultipartUploadSessionRepository _sessionRepository;
        private readonly IMultipartUploadPartRepository _partRepository;
        private readonly IFileStorageBackgroundTaskQueue _backgroundTaskQueue;
        private readonly FileTransferLimiter _transferLimiter;
        private readonly ApplicationPaths _applicationPaths;
        private readonly SystemSettingsRuntimeOptions _runtimeOptions;
        private readonly ILogger<FileStorageMultipartService> _logger;

        public FileStorageMultipartService(
            IMultipartUploadSessionRepository sessionRepository,
            IMultipartUploadPartRepository partRepository,
            IFileStorageBackgroundTaskQueue backgroundTaskQueue,
            FileTransferLimiter transferLimiter,
            SystemSettingsRuntimeOptions runtimeOptions,
            ApplicationPaths applicationPaths,
            ILogger<FileStorageMultipartService> logger,
            ITenantAuthorizationService authorizationService)
        {
            _authorizationService = authorizationService;
            _sessionRepository = sessionRepository;
            _partRepository = partRepository;
            _backgroundTaskQueue = backgroundTaskQueue;
            _transferLimiter = transferLimiter;
            _runtimeOptions = runtimeOptions;
            _applicationPaths = applicationPaths;
            _logger = logger;
        }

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
                    }
                    catch (Exception ex) { _logger.LogWarning(ex, "Part publication state is uncertain; startup recovery will reconcile the retained temporary file."); }
                }
            }
        }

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
            var finalRelativePath = string.Empty;
            var finalPhysicalPath = string.Empty;

            if (!string.IsNullOrWhiteSpace(session.FinalChecksumSha256))
            {
                finalRelativePath = FileStoragePathBuilder
                    .BuildStorageRelativePath(session.FinalChecksumSha256, session.OriginalFileName)
                    .Replace('\\', '/');
                finalPhysicalPath = FileStoragePathBuilder.ResolveUnderRoot(GetFilesRootPath(), finalRelativePath);
            }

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
                var completedAt = session.CompletedAtUtc ?? session.UpdatedUtc ?? session.CreatedUtc;
                var relativePath = FileStoragePathBuilder.BuildStorageRelativePath(
                    GetCompletedSessionChecksum(session),
                    session.OriginalFileName);
                var physicalPath = FileStoragePathBuilder.ResolveUnderRoot(GetFilesRootPath(), relativePath);

                return new CompleteMultipartUploadResultDto
                {
                    UploadId = session.UploadId,
                    TenantId = session.TenantId,
                    FileName = session.OriginalFileName,
                    FileSize = session.TotalFileSize,
                    ContentType = session.ContentType,
                    FinalChecksumSha256 = session.FinalChecksumSha256,
                    RelativePath = relativePath.Replace('\\', '/'),
                    PhysicalPath = physicalPath,
                    CompletedAtUtc = completedAt,
                    Status = session.Status,
                    StoredFileId = session.StoredFileId,
                FileGuid = session.Status == MultipartUploadStatus.Completed ? session.UploadId : null
                };
            }

            if (session.Status == MultipartUploadStatus.Completing)
            {
                // A failed/interrupted queue publication must be recoverable without restart.
                await _backgroundTaskQueue.QueueAsync(
                    FileStorageBackgroundTask.MergeMultipartUpload(session.TenantId, session.UploadId), CancellationToken.None);
                return CreateCompleteResult(session, MultipartUploadStatus.Completing);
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
            return CreateCompleteResult(session, MultipartUploadStatus.Completing);
        }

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

        private static void EnsureSessionCanAcceptParts(MultipartUploadSession session)
        {
            if (session.Status is not (MultipartUploadStatus.Created or MultipartUploadStatus.Uploading))
                throw new InvalidOperationException($"Upload is {session.Status}.");

            if (MultipartUploadExpirationService.GetExpirationUtc(session) <= DateTime.UtcNow)
                throw new InvalidOperationException("Upload session is expired.");
        }

        private static void EnsureSessionCanComplete(MultipartUploadSession session)
        {
            if (session.Status is MultipartUploadStatus.Aborted or MultipartUploadStatus.Expired ||
                session.Status == MultipartUploadStatus.Failed && session.ErrorCode != "complete.retryable_storage_failed")
                throw new InvalidOperationException($"Upload is {session.Status}.");

            if (MultipartUploadExpirationService.GetExpirationUtc(session) <= DateTime.UtcNow)
                throw new InvalidOperationException("Upload session is expired.");
        }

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

        private static long GetExpectedPartSize(MultipartUploadSession session, int partNumber)
        {
            if (partNumber < session.TotalParts)
                return session.PartSize;

            var alreadyCovered = (long)(session.TotalParts - 1) * session.PartSize;
            return session.TotalFileSize - alreadyCovered;
        }

        private string BuildTempStoragePrefix(Guid tenantId, Guid uploadId) =>
            Path.Combine(_applicationPaths.TempPath, tenantId.ToString("N"), uploadId.ToString("N"));

        private CompleteMultipartUploadResultDto CreateCompleteResult(
            MultipartUploadSession session,
            MultipartUploadStatus status)
        {
            var relativePath = string.Empty;
            var physicalPath = string.Empty;

            if (!string.IsNullOrWhiteSpace(session.FinalChecksumSha256))
            {
                relativePath = FileStoragePathBuilder
                    .BuildStorageRelativePath(session.FinalChecksumSha256, session.OriginalFileName)
                    .Replace('\\', '/');
                physicalPath = FileStoragePathBuilder.ResolveUnderRoot(GetFilesRootPath(), relativePath);
            }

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
                CompletedAtUtc = session.CompletedAtUtc ?? default,
                Status = status,
                StoredFileId = session.StoredFileId,
                FileGuid = session.Status == MultipartUploadStatus.Completed ? session.UploadId : null
            };
        }

        private static string GetCompletedSessionChecksum(MultipartUploadSession session)
        {
            if (!string.IsNullOrWhiteSpace(session.FinalChecksumSha256))
                return session.FinalChecksumSha256;

            if (!string.IsNullOrWhiteSpace(session.ExpectedChecksumSha256))
                return session.ExpectedChecksumSha256;

            throw new InvalidOperationException(
                $"Completed multipart session '{session.UploadId}' does not have a final checksum.");
        }

        private string GetRootPath() => _applicationPaths.BasePath;

        private string GetTempRootPath() => _applicationPaths.TempPath;

        private string GetFilesRootPath() => _applicationPaths.DataPath;

        private string GetUploadDirectory(MultipartUploadSession session) =>
            FileStoragePathBuilder.ResolveUnderRoot(GetTempRootPath(), Path.Combine(session.TenantId.ToString("N"), session.UploadId.ToString("N")));

        private string GetFullPathFromStorageKey(string storageKey) =>
            FileStoragePathBuilder.ResolveUnderRoot(GetTempRootPath(), storageKey, allowRooted: true);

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
