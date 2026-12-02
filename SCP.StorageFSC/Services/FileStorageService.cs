// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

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
    /// <summary>
    /// Manages tenant-scoped file metadata and streams content from the underlying filesystem.
    /// </summary>
    public sealed partial class FileStorageService : IFileStorageService
    {
        /// <summary>
        /// Repository that resolves file links within tenant boundaries.
        /// </summary>
        private readonly ITenantFileRepository _tenantFileRepository;
        /// <summary>
        /// Repository used to resolve committed storage object metadata.
        /// </summary>
        private readonly IStoredFileRepository _storedFileRepository;
        /// <summary>
        /// Source of the authenticated request tenant and its permissions.
        /// </summary>
        private readonly ICurrentTenantAccessor _currentTenantAccessor;
        /// <summary>
        /// Service that verifies tenant membership and the required operation permissions.
        /// </summary>
        private readonly ITenantAuthorizationService _tenantAuthorizationService;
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
        private readonly ApplicationPaths _options;
        /// <summary>
        /// Logger that records storage operations and failures.
        /// </summary>
        private readonly ILogger<FileStorageService> _logger;
        /// <summary>
        /// Repository that commits object metadata and tenant references together.
        /// </summary>
        private readonly IStorageCommitRepository _commitRepository;

        /// <summary>
        /// Initializes a new instance of the tenant file storage service.
        /// </summary>
        /// <param name="tenantFileRepository">Repository for tenant-owned file links.</param>
        /// <param name="storedFileRepository">Repository used to resolve committed storage object metadata.</param>
        /// <param name="currentTenantAccessor">Accessor for the authenticated request tenant.</param>
        /// <param name="tenantAuthorizationService">Service that guards storage operations by tenant and permission.</param>
        /// <param name="backgroundTaskQueue">Queue used to schedule storage work outside the request.</param>
        /// <param name="transferLimiter">Limiter that controls concurrent transfers and throughput.</param>
        /// <param name="options">Filesystem roots for staging and permanent storage.</param>
        /// <param name="logger">Logger that records storage operations and failures.</param>
        /// <param name="commitRepository">Repository that persists reference changes and storage commits.</param>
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

        /// <inheritdoc />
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

        /// <inheritdoc />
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

        /// <inheritdoc />
        public Task<FileContentResult?> OpenReadAsync(Guid fileGuid, CancellationToken cancellationToken = default) =>
            OpenReadCoreAsync(fileGuid, true, cancellationToken);

        /// <inheritdoc />
        public Task<FileContentResult?> OpenReadForHttpAsync(Guid fileGuid, CancellationToken cancellationToken = default) =>
            OpenReadCoreAsync(fileGuid, false, cancellationToken);

        /// <summary>
        /// Resolves the current tenant's file and opens its physical content for reading.
        /// </summary>
        /// <param name="fileGuid">Public identifier of the tenant file to open.</param>
        /// <param name="controlTransfer">Whether this method should acquire and attach the download lease to the stream.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>File metadata and an owned readable stream, or null if the association or physical content is missing.</returns>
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

        /// <inheritdoc />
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

            return true;
        }

        /// <inheritdoc />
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

        /// <summary>
        /// Attempts to remove a stored object after checking that it is unreferenced.
        /// </summary>
        /// <param name="storedFileId">Internal identifier of the backing object to consider for removal.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the object was removed. Otherwise, false.</returns>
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

        /// <summary>
        /// Resolves a stored object's relative location under the configured data root.
        /// </summary>
        /// <param name="relativePath">Path recorded for the stored object, relative to the data root.</param>
        /// <returns>The confined physical path to the object.</returns>
        private string GetFullPhysicalPath(string relativePath)
        {
            return FileStoragePathBuilder.ResolveUnderRoot(_options.DataPath, relativePath);
        }

        /// <summary>
        /// Combines the tenant-specific association with its backing object's content metadata.
        /// </summary>
        /// <param name="tenantFile">Tenant file association providing ownership, name, and classification.</param>
        /// <param name="storedFile">Backing object providing byte count, content type, and checksums.</param>
        /// <returns>The tenant file metadata exposed to callers.</returns>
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

        /// <summary>
        /// Reads the tenant identifier required for operations scoped to one tenant.
        /// </summary>
        /// <param name="current">Authenticated request context.</param>
        /// <returns>The internal tenant identifier.</returns>
        /// <exception cref="InvalidOperationException">The request context has no tenant identifier.</exception>
        private static Guid GetRequiredTenantId(CurrentTenantContext current)
        {
            if (!current.TenantId.HasValue)
                throw new InvalidOperationException("Tenant context is required for this operation.");

            return current.TenantId.Value;
        }

        /// <summary>
        /// Prefers a detected media type and uses the supplied media type when detection fell back.
        /// </summary>
        /// <param name="providedContentType">Optional media type supplied by the caller.</param>
        /// <param name="detectedContentType">Detected media type and the source of the detection result.</param>
        /// <returns>The effective media type to record with the object.</returns>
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
