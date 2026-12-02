using scp.filestorage.Common;
using scp.filestorage.Services;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Security;
using SCP.StorageFSC.SecurityPermission;

namespace SCP.StorageFSC.Services
{
    public sealed partial class FileStorageService : IFileStorageService
    {
        private readonly ITenantFileRepository _tenantFileRepository;
        private readonly IStoredFileRepository _storedFileRepository;
        private readonly ICurrentTenantAccessor _currentTenantAccessor;
        private readonly ITenantAuthorizationService _tenantAuthorizationService;
        private readonly IFileStorageBackgroundTaskQueue _backgroundTaskQueue;
        private readonly FileTransferLimiter _transferLimiter;
        private readonly ApplicationPaths _options;
        private readonly ILogger<FileStorageService> _logger;
        private readonly IStorageCommitRepository _commitRepository;

        public FileStorageService(
            ITenantFileRepository tenantFileRepository,
            IStoredFileRepository storedFileRepository,
            ICurrentTenantAccessor currentTenantAccessor,
            ITenantAuthorizationService tenantAuthorizationService,
            IFileStorageBackgroundTaskQueue backgroundTaskQueue,
            FileTransferLimiter transferLimiter,
            ApplicationPaths options,
            ILogger<FileStorageService> logger,
            IStorageCommitRepository commitRepository)
        {
            _tenantFileRepository = tenantFileRepository;
            _storedFileRepository = storedFileRepository;
            _currentTenantAccessor = currentTenantAccessor;
            _tenantAuthorizationService = tenantAuthorizationService;
            _backgroundTaskQueue = backgroundTaskQueue;
            _transferLimiter = transferLimiter;
            _options = options;
            _logger = logger;
            _commitRepository = commitRepository;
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

            var deleted = await _commitRepository.DeleteTenantFileAsync(tenantId, fileGuid, cancellationToken);
            if (deleted is null) return false;
            await TryDeleteSingleOrphanFileAsync(deleted.Id, cancellationToken);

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

            var orphanFiles = (await _commitRepository.GetAllStoredAsync(cancellationToken)).Where(file => file.ReferenceCount <= 0);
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

            return await StorageObjectRemoval.TryRemoveAsync(storedFile, _commitRepository, _options, _logger, cancellationToken);
        }

        private string GetFullPhysicalPath(string relativePath)
        {
            return FileStoragePathBuilder.ResolveUnderRoot(_options.DataPath, relativePath);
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

    }
}
