using Microsoft.Extensions.Options;
using scp.filestorage.Common;
using scp.filestorage.Services;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Security;
using SCP.StorageFSC.SecurityPermission;
using System.Security.Cryptography;
using System.Buffers;

namespace SCP.StorageFSC.Services
{
    public sealed class FileStorageService : IFileStorageService
    {
        private readonly ITenantFileRepository _tenantFileRepository;
        private readonly IStoredFileRepository _storedFileRepository;
        private readonly ICurrentTenantAccessor _currentTenantAccessor;
        private readonly ITenantAuthorizationService _tenantAuthorizationService;
        private readonly IFileStorageBackgroundTaskQueue _backgroundTaskQueue;
        private readonly FileTransferLimiter _transferLimiter;
        private readonly ApplicationPaths _options;
        private readonly ILogger<FileStorageService> _logger;

        public FileStorageService(
            ITenantFileRepository tenantFileRepository,
            IStoredFileRepository storedFileRepository,
            ICurrentTenantAccessor currentTenantAccessor,
            ITenantAuthorizationService tenantAuthorizationService,
            IFileStorageBackgroundTaskQueue backgroundTaskQueue,
            FileTransferLimiter transferLimiter,
            ApplicationPaths options,
            ILogger<FileStorageService> logger)
        {
            _tenantFileRepository = tenantFileRepository;
            _storedFileRepository = storedFileRepository;
            _currentTenantAccessor = currentTenantAccessor;
            _tenantAuthorizationService = tenantAuthorizationService;
            _backgroundTaskQueue = backgroundTaskQueue;
            _transferLimiter = transferLimiter;
            _options = options;
            _logger = logger;
        }

        public async Task<SaveFileResult> SaveFileAsync(
            SaveFileRequest request,
            CancellationToken cancellationToken = default)
        {
            _tenantAuthorizationService.DemandPermission(TenantPermission.Write);

            var current = _currentTenantAccessor.GetRequired();
            var tenantId = GetRequiredTenantId(current);

            if (request.Content is null || request.Content == Stream.Null)
            {
                _logger.LogWarning(
                    "File content is null or empty. TenantId={TenantId}, FileName={FileName}",
                    current.TenantId,
                    request.FileName);
                return SaveFileResult.Fail(
                        SaveFileStatus.ValidationError,
                        "validation.content_required",
                        "File content is required.");
            }

            if (!(current.CanWrite || current.IsAdmin))
            {
                return SaveFileResult.Fail(
                    SaveFileStatus.AccessDenied,
                    "auth.write_denied",
                    "Write permission is required.");
            }

            if (string.IsNullOrWhiteSpace(request.FileName))
            {
                _logger.LogWarning(
                    "File name is null or empty. TenantId={TenantId}, FileName={FileName}",
                    current.TenantId,
                    request.FileName);
                return SaveFileResult.Fail(
                    SaveFileStatus.ValidationError,
                    "validation.file_name_required",
                    "File name is required.");
            }

            try
            {
                request.FileName = FileStoragePathBuilder.NormalizeFileName(request.FileName);
            }
            catch (ArgumentException)
            {
                return SaveFileResult.Fail(SaveFileStatus.ValidationError, "validation.file_name_invalid", "File name is invalid.");
            }

            TenantFile? tenantFile = null;
            if (!string.IsNullOrEmpty(request.ExternalKey))
            {
                tenantFile = await _tenantFileRepository.GetByExternalKeyAsync(tenantId, request.ExternalKey, cancellationToken)
                    .ConfigureAwait(false);
            }

            var tempPath = Path.Combine(_options.DataPath, $".tmp_{Guid.NewGuid():N}");

            try
            {
                await SaveToTempAsync(
                    request.Content,
                    tempPath,
                    request.IsHttpTransferControlled,
                    cancellationToken);

                var storedFile = await StoreTemporaryFileAsync(
                    tempPath,
                    request.FileName,
                    request.ContentType,
                    cancellationToken);

                if (tenantFile == null)
                {
                    tenantFile = new TenantFile
                    {
                        TenantId = tenantId,
                        StoredFileId = storedFile.Id,
                        FileGuid = Guid.NewGuid(),
                        FileName = request.FileName,
                        Category = request.Category,
                        ExternalKey = request.ExternalKey,
                        IsActive = true,
                        CreatedUtc = DateTime.UtcNow
                    };

                    _ = await _tenantFileRepository.InsertAsync(
                        tenantFile,
                        cancellationToken);
                }
                else
                {
                    if (tenantFile.StoredFileId != storedFile.Id)
                    {
                        await _storedFileRepository.DecrementReferenceCountAsync(
                            tenantFile.StoredFileId,
                            cancellationToken);
                    }
                    tenantFile.StoredFileId = storedFile.Id;
                    tenantFile.FileName = request.FileName;
                    tenantFile.Category = request.Category;
                    tenantFile.IsActive = true;
                    tenantFile.DeletedUtc = null;

                    _ = await _tenantFileRepository.UpdateAsync(
                        tenantFile,
                        cancellationToken);
                }

                _logger.LogInformation(
                    "Tenant file link created. TenantFileId={TenantFileId}, TenantId={TenantId}, StoredFileId={StoredFileId}, FileGuid={FileGuid}",
                    tenantFile.Id,
                    tenantFile.TenantId,
                    tenantFile.StoredFileId,
                    tenantFile.FileGuid);
                
                var task = FileStorageBackgroundTask.UpdateSizeTenantStorageUsage(tenantId);
                await _backgroundTaskQueue.QueueAsync(task, cancellationToken);
                
                return SaveFileResult.Ok(Map(tenantFile, storedFile));
            }
            catch (InvalidDataException)
            {
                TryDeleteFile(tempPath);
                return SaveFileResult.Fail(SaveFileStatus.ValidationError, "validation.file_too_large", "Use multipart upload for files larger than 128 MiB.");
            }
            catch (OperationCanceledException)
            {
                TryDeleteFile(tempPath);
                throw;
            }
            catch (TransferLimitExceededException)
            {
                TryDeleteFile(tempPath);
                throw;
            }
            catch
            {
                TryDeleteFile(tempPath);
                return SaveFileResult.Fail(
                    SaveFileStatus.StorageFailed,
                    "storage.failed",
                    "Failed to store the file.");
            }
        }

        public async Task<StoredFile> StoreTemporaryFileAsync(
            string tempFilePath,
            string originalFileName,
            string? contentType,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(tempFilePath);
            ArgumentException.ThrowIfNullOrWhiteSpace(originalFileName);

            if (!File.Exists(tempFilePath))
                throw new FileNotFoundException($"Temporary file not found: {tempFilePath}", tempFilePath);

            var safeFileName = FileStoragePathBuilder.NormalizeFileName(originalFileName);
            var (sha256, crc32, fileSize) = await CalculateFileHashesAsync(
                tempFilePath,
                cancellationToken);
            var detectedContentType = await FileContentTypeDetector.DetectAsync(
                tempFilePath,
                safeFileName,
                cancellationToken: cancellationToken);
            var effectiveContentType = ResolveContentType(contentType, detectedContentType);

            var existingStoredFile = await _storedFileRepository.GetByHashesAsync(
                sha256,
                crc32,
                cancellationToken);

            if (existingStoredFile is not null)
            {
                await _storedFileRepository.IncrementReferenceCountAsync(
                    existingStoredFile.Id,
                    cancellationToken);

                TryDeleteFile(tempFilePath);

                _logger.LogInformation(
                    "Deduplicated file detected. StoredFileId={StoredFileId}, Sha256={Sha256}, Crc32={Crc32}",
                    existingStoredFile.Id,
                    existingStoredFile.Sha256,
                    existingStoredFile.Crc32);

                return existingStoredFile;
            }

            var canBeCompressed = false;

            await using (var file = new FileStream(
                             tempFilePath,
                             FileMode.Open,
                             FileAccess.Read,
                             FileShare.Read,
                             bufferSize: 64 * 1024,
                             useAsync: true))
            {
                var compressionDetection = await FileCompressionDetector.DetectAsync(
                    stream: file,
                    fileName: safeFileName,
                    cancellationToken: cancellationToken);

                canBeCompressed = compressionDetection.Decision == FileCompressionDecision.Compress;
            }

            var finalRelativePath = FileStoragePathBuilder.BuildStorageRelativePath(sha256, safeFileName);
            var finalFullPath = FileStoragePathBuilder.ResolveUnderRoot(_options.DataPath, finalRelativePath);

            var finalDirectory = Path.GetDirectoryName(finalFullPath);
            if (!string.IsNullOrWhiteSpace(finalDirectory))
                Directory.CreateDirectory(finalDirectory);

            if (File.Exists(finalFullPath))
            {
                TryDeleteFile(tempFilePath);
            }
            else if (!TryMoveFile(tempFilePath, finalFullPath))
            {
                throw new IOException($"Failed to move file from '{tempFilePath}' to '{finalFullPath}'.");
            }

            var storedFile = new StoredFile
            {
                Sha256 = sha256,
                Crc32 = crc32,
                FileSize = fileSize,
                PhysicalPath = finalRelativePath.Replace('\\', '/'),
                OriginalFileName = safeFileName,
                ContentType = effectiveContentType,
                StateCompress = canBeCompressed
                    ? FilestoreStateCompress.CanBeCompressed
                    : FilestoreStateCompress.NoCompressionNeeded,
                ReferenceCount = 1,
                CreatedUtc = DateTime.UtcNow,
                IsDeleted = false
            };

            _ = await _storedFileRepository.InsertAsync(
                storedFile,
                cancellationToken);

            _logger.LogInformation(
                "Physical file stored. StoredFileId={StoredFileId}, Path={PhysicalPath}, Size={FileSize}, ContentType={ContentType}, DetectionSource={DetectionSource}",
                storedFile.Id,
                storedFile.PhysicalPath,
                storedFile.FileSize,
                storedFile.ContentType,
                detectedContentType.Source);

            return storedFile;
        }

        public async Task<StoredTenantFileDto?> GetFileInfoAsync(
            Guid fileGuid,
            CancellationToken cancellationToken = default)
        {
            _tenantAuthorizationService.DemandPermission(TenantPermission.Read);

            var current = _currentTenantAccessor.GetRequired();
            var tenantId = GetRequiredTenantId(current);

            var tenantFile = await _tenantFileRepository.GetByTenantAndFileGuidAsync(
                tenantId,
                fileGuid,
                cancellationToken);

            if (tenantFile is null)
                return null;

            var storedFile = await _storedFileRepository.GetByIdAsync(
                tenantFile.StoredFileId,
                cancellationToken);

            if (storedFile is null || storedFile.IsDeleted)
                return null;

            return Map(tenantFile, storedFile);
        }

        public async Task<IReadOnlyList<StoredTenantFileDto>> GetFilesAsync(
            CancellationToken cancellationToken = default)
        {
            _tenantAuthorizationService.DemandPermission(TenantPermission.Read);

            var current = _currentTenantAccessor.GetRequired();
            var tenantId = GetRequiredTenantId(current);

            var tenantFiles = await _tenantFileRepository.GetByTenantIdAsync(
                tenantId,
                cancellationToken);

            var result = new List<StoredTenantFileDto>(tenantFiles.Count);

            foreach (var tenantFile in tenantFiles)
            {
                var storedFile = await _storedFileRepository.GetByIdAsync(
                    tenantFile.StoredFileId,
                    cancellationToken);

                if (storedFile is null || storedFile.IsDeleted)
                    continue;

                result.Add(Map(tenantFile, storedFile));
            }

            return result;
        }

        public Task<FileContentResult?> OpenReadAsync(Guid fileGuid, CancellationToken cancellationToken = default) =>
            OpenReadCoreAsync(fileGuid, true, cancellationToken);

        public Task<FileContentResult?> OpenReadForHttpAsync(Guid fileGuid, CancellationToken cancellationToken = default) =>
            OpenReadCoreAsync(fileGuid, false, cancellationToken);

        private async Task<FileContentResult?> OpenReadCoreAsync(
            Guid fileGuid,
            bool controlTransfer,
            CancellationToken cancellationToken)
        {
            _tenantAuthorizationService.DemandPermission(TenantPermission.Read);

            var current = _currentTenantAccessor.GetRequired();
            var tenantId = GetRequiredTenantId(current);

            var tenantFile = await _tenantFileRepository.GetByTenantAndFileGuidAsync(
                tenantId,
                fileGuid,
                cancellationToken);

            if (tenantFile is null)
                return null;

            var storedFile = await _storedFileRepository.GetByIdAsync(
                tenantFile.StoredFileId,
                cancellationToken);

            if (storedFile is null || storedFile.IsDeleted)
                return null;

            var fullPath = GetFullPhysicalPath(storedFile.PhysicalPath);
            if (!File.Exists(fullPath))
            {
                _logger.LogWarning(
                    "Physical file missing. StoredFileId={StoredFileId}, Path={PhysicalPath}",
                    storedFile.Id,
                    fullPath);

                return null;
            }

            var slot = controlTransfer ? await _transferLimiter.AcquireDownloadSlotAsync(cancellationToken) : null;
            Stream stream;

            try
            {
                stream = new FileStream(
                    fullPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    bufferSize: 64 * 1024,
                    useAsync: true);
            }
            catch
            {
                if (slot is not null) await slot.DisposeAsync();
                throw;
            }

            return new FileContentResult
            {
                File = Map(tenantFile, storedFile),
                Content = slot is null ? stream : new RateLimitedReadStream(stream, _transferLimiter, slot)
            };
        }

        public async Task<bool> DeleteFileAsync(
            Guid fileGuid,
            CancellationToken cancellationToken = default)
        {
            _tenantAuthorizationService.DemandPermission(TenantPermission.Delete);

            var current = _currentTenantAccessor.GetRequired();
            var tenantId = GetRequiredTenantId(current);

            var tenantFile = await _tenantFileRepository.GetByTenantAndFileGuidAsync(
                tenantId,
                fileGuid,
                cancellationToken);

            if (tenantFile is null)
                return false;

            var softDeleted = await _tenantFileRepository.SoftDeleteAsync(
                tenantFile.Id,
                DateTime.UtcNow,
                cancellationToken);

            if (!softDeleted)
                return false;

            await _storedFileRepository.DecrementReferenceCountAsync(
                tenantFile.StoredFileId,
                cancellationToken);

            _logger.LogInformation(
                "Tenant file deleted. TenantFileId={TenantFileId}, TenantId={TenantId}, StoredFileId={StoredFileId}, FileGuid={FileGuid}",
                tenantFile.Id,
                tenantFile.TenantId,
                tenantFile.StoredFileId,
                tenantFile.FileGuid);

            await TryDeleteSingleOrphanFileAsync(
                tenantFile.StoredFileId,
                cancellationToken);

            var task = FileStorageBackgroundTask.UpdateSizeTenantStorageUsage(tenantId);
            await _backgroundTaskQueue.QueueAsync(task, cancellationToken);

            return true;
        }

        public async Task<int> DeleteOrphanFilesAsync(
            CancellationToken cancellationToken = default)
        {
            var current = _currentTenantAccessor.GetRequired();

            if (!current.IsAdmin)
                throw new UnauthorizedAccessException("Administrative token is required.");

            var orphanFiles = await _storedFileRepository.GetOrphanFilesAsync(cancellationToken);
            var deletedCount = 0;

            foreach (var orphan in orphanFiles)
            {
                if (await TryDeleteSingleOrphanFileAsync(orphan.Id, cancellationToken))
                {
                    deletedCount++;
                }
            }

            _logger.LogInformation(
                "Orphan cleanup completed. DeletedCount={DeletedCount}",
                deletedCount);

            return deletedCount;
        }

        private async Task<bool> TryDeleteSingleOrphanFileAsync(
            Guid storedFileId,
            CancellationToken cancellationToken)
        {
            var storedFile = await _storedFileRepository.GetByIdAsync(
                storedFileId,
                cancellationToken);

            if (storedFile is null)
                return false;

            if (storedFile.IsDeleted)
                return false;

            if (storedFile.ReferenceCount > 0)
                return false;

            var fullPath = GetFullPhysicalPath(storedFile.PhysicalPath);

            if (File.Exists(fullPath))
            {
                TryDeleteFile(fullPath);
            }

            await _storedFileRepository.MarkDeletedAsync(
                storedFile.Id,
                DateTime.UtcNow,
                cancellationToken);

            await _storedFileRepository.DeleteAsync(
                storedFile.Id,
                cancellationToken);

            _logger.LogInformation(
                "Orphan physical file removed. StoredFileId={StoredFileId}, Path={PhysicalPath}",
                storedFile.Id,
                storedFile.PhysicalPath);

            return true;
        }

        private string GetFullPhysicalPath(string relativePath)
        {
            return FileStoragePathBuilder.ResolveUnderRoot(_options.DataPath, relativePath);
        }

        private bool TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);

                return true;
            }
            catch
            {
                _logger.LogWarning("Failed to delete file at path: {Path}", path);
            }
            return false;
        }

        private bool TryMoveFile(string path, string destination)
        {
            try
            {
                if (File.Exists(path))
                    File.Move(path, destination);
                return true;
            }
            catch
            {
                _logger.LogWarning("Failed to move file from {Path} to {Destination}", path, destination);
            }
            return false;
        }

        private static StoredTenantFileDto Map(TenantFile tenantFile, StoredFile storedFile)
        {
            return new StoredTenantFileDto
            {
                TenantFileId = tenantFile.Id,
                FileGuid = tenantFile.FileGuid,
                TenantId = tenantFile.TenantId,
                StoredFileId = tenantFile.StoredFileId,
                FileName = tenantFile.FileName,
                Category = tenantFile.Category,
                ExternalKey = tenantFile.ExternalKey,
                ContentType = storedFile.ContentType,
                StateCompress = storedFile.StateCompress,
                FileSize = storedFile.FileSize,
                Sha256 = storedFile.Sha256,
                Crc32 = storedFile.Crc32,
                CreatedUtc = tenantFile.CreatedUtc
            };
        }

        private static Guid GetRequiredTenantId(CurrentTenantContext current)
        {
            if (!current.TenantId.HasValue)
                throw new InvalidOperationException("Tenant context is required for this operation.");

            return current.TenantId.Value;
        }

        private static string ResolveContentType(
            string? providedContentType,
            FileContentTypeDetectionResult detectedContentType)
        {
            if (detectedContentType.Source != FileContentTypeDetectionSource.Fallback)
                return detectedContentType.ContentType;

            if (!string.IsNullOrWhiteSpace(providedContentType))
                return providedContentType;

            return detectedContentType.ContentType;
        }

        private async Task SaveToTempAsync(
                Stream input,
                string tempPath,
                bool isHttpTransferControlled,
                CancellationToken cancellationToken)
        {
            await using var slot = isHttpTransferControlled ? null : await _transferLimiter.AcquireUploadSlotAsync(cancellationToken);
            var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            var controlledInput = isHttpTransferControlled ? input : new TransferRequestBodyStream(input, _transferLimiter);
            try
            {
            await using var output = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 64 * 1024,
                useAsync: true);
                long written = 0;
                while (true)
                {
                    var read = await controlledInput.ReadAsync(buffer.AsMemory(0, 64 * 1024), cancellationToken);
                    if (read == 0)
                        break;

                    if (read > FileUploadLimits.SingleFileBytes - written)
                        throw new InvalidDataException("Single file upload size limit exceeded.");
                    written += read;

                    var chunk = buffer.AsMemory(0, read);

                    await output.WriteAsync(chunk, cancellationToken);
                }

                await output.FlushAsync(cancellationToken);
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
            finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
        }

        private static async Task<(string Sha256, string Crc32, long FileSize)> CalculateFileHashesAsync(
                string filePath,
                CancellationToken cancellationToken)
        {
            using var sha256 = SHA256.Create();
            var crc32 = new System.IO.Hashing.Crc32();

            long fileSize = 0;
            var buffer = new byte[1024 * 1024];

            await using (var input = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: buffer.Length,
                useAsync: true))
            {
                while (true)
                {
                    var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
                    if (read == 0)
                        break;

                    var chunk = buffer.AsMemory(0, read);

                    sha256.TransformBlock(buffer, 0, read, null, 0);
                    crc32.Append(chunk.Span);

                    fileSize += read;
                }
            }

            sha256.TransformFinalBlock(Array.Empty<byte>(), 0, 0);

            var sha256Hex = Convert.ToHexString(sha256.Hash!);
            var crc32Hex = Convert.ToHexString(crc32.GetCurrentHash());

            return (sha256Hex, crc32Hex, fileSize);
        }
    }
}
