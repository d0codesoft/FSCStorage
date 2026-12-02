// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Common;
using scp.filestorage.Data.Models;
using scp.filestorage.Services;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.SecurityPermission;

namespace SCP.StorageFSC.Services;

public sealed partial class FileStorageService : IStagedFileStorageService
{
    /// <inheritdoc />
    public async Task<SaveFileResult> SaveFileAsync(SaveFileRequest request, CancellationToken cancellationToken = default)
    {
        _tenantAuthorizationService.DemandPermission(TenantPermission.Write);
        var current = _currentTenantAccessor.GetRequired();
        var tenantId = GetRequiredTenantId(current);
        if (!(current.CanWrite || current.IsAdmin))
            return SaveFileResult.Fail(SaveFileStatus.AccessDenied, "auth.write_denied", "Write permission is required.");
        if (request.TrustedStagedFile is null && (request.Content is null || request.Content == Stream.Null))
            return SaveFileResult.Fail(SaveFileStatus.ValidationError, "validation.content_required", "File content is required.");
        string fileName;
        try { fileName = FileStoragePathBuilder.NormalizeFileName(request.FileName); }
        catch (ArgumentException) { return SaveFileResult.Fail(SaveFileStatus.ValidationError, "validation.file_name_invalid", "File name is invalid."); }

        StagedFile? ownedStage = null;
        Guid? previousStoredId = string.IsNullOrEmpty(request.ExternalKey) ? null :
            (await _tenantFileRepository.GetByExternalKeyAsync(tenantId, request.ExternalKey, cancellationToken))?.StoredFileId;
        await using var slot = request.IsHttpTransferControlled ? null : await _transferLimiter.AcquireUploadSlotAsync(cancellationToken);
        try
        {
            var staged = request.TrustedStagedFile;
            if (staged is null)
            {
                var source = request.IsHttpTransferControlled ? request.Content : new TransferRequestBodyStream(request.Content, _transferLimiter,
                    request.Content.CanSeek ? request.Content.Length - request.Content.Position : null);
                ownedStage = staged = await StagedFile.CreateAsync(source, StagingRoot, FileUploadLimits.SingleFileBytes, null, cancellationToken);
            }
            if (staged.Size == 0 || staged.Size > FileUploadLimits.SingleFileBytes)
                throw new InvalidDataException("The file is empty or exceeds 128 MiB.");
            var result = await CommitStagedAsync(staged, fileName, request.ContentType, new TenantFile
            {
                TenantId = tenantId, FileGuid = Guid.CreateVersion7(), FileName = fileName,
                Category = request.Category, ExternalKey = request.ExternalKey, IsActive = true
            }, null, cancellationToken);
            if (previousStoredId.HasValue && previousStoredId.Value != result.StoredFile.Id)
            {
                try { await TryDeleteSingleOrphanFileAsync(previousStoredId.Value, CancellationToken.None); }
                catch (Exception ex) { _logger.LogWarning(ex, "Replaced content awaits orphan cleanup after a successful commit."); }
            }
            return SaveFileResult.Ok(Map(result.TenantFile!, result.StoredFile));
        }
        catch (InvalidDataException)
        {
            SetLeaseOutcome(slot, TransferOutcome.Failed);
            return SaveFileResult.Fail(SaveFileStatus.ValidationError, "validation.file_invalid", "The file is empty, incomplete, or exceeds 128 MiB.");
        }
        catch (OperationCanceledException) { SetLeaseOutcome(slot, TransferOutcome.Cancelled); throw; }
        catch (TransferLimitExceededException) { SetLeaseOutcome(slot, TransferOutcome.Failed); throw; }
        catch (SCP.StorageFSC.Data.StorageTenantUnavailableException)
        {
            SetLeaseOutcome(slot, TransferOutcome.Failed);
            return SaveFileResult.Fail(SaveFileStatus.AccessDenied, "auth.tenant_unavailable", "The tenant is unavailable.");
        }
        catch (Exception ex)
        {
            SetLeaseOutcome(slot, TransferOutcome.Failed);
            _logger.LogError(ex, "File storage commit failed.");
            return SaveFileResult.Fail(SaveFileStatus.StorageFailed, "storage.failed", "Failed to store the file.");
        }
        finally { if (ownedStage is not null) await ownedStage.DisposeAsync(); }
    }

    // Compatibility path for trusted server callers with an unverified file path. It copies and
    // verifies once into owned staging; no caller can supply digests or publish mutable content.
    // Unlinked registrations have zero tenant references and are eligible for orphan cleanup.
    /// <inheritdoc />
    public async Task<StoredFile> StoreTemporaryFileAsync(string tempFilePath, string originalFileName, string? contentType,
        CancellationToken cancellationToken = default)
    {
        var fileName = FileStoragePathBuilder.NormalizeFileName(originalFileName);
        await using var source = new FileStream(tempFilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            256 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var staged = await StagedFile.CreateAsync(source, StagingRoot, long.MaxValue, source.Length, cancellationToken);
        var result = await CommitStagedAsync(staged, fileName, contentType, null, null, cancellationToken);
        File.Delete(tempFilePath);
        return result.StoredFile;
    }

    /// <inheritdoc />
    async Task<StorageCommitResult> IStagedFileStorageService.CommitMultipartAsync(MultipartUploadSession session,
        StagedFile staged, CancellationToken cancellationToken)
    {
        if (staged.Size != session.TotalFileSize || !string.IsNullOrWhiteSpace(session.ExpectedChecksumSha256) &&
            !staged.Sha256.Equals(session.ExpectedChecksumSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Multipart content does not match the declared size or digest.");
        var result = await CommitStagedAsync(staged, session.OriginalFileName, session.ContentType, new TenantFile
        {
            TenantId = session.TenantId, FileGuid = session.UploadId,
            FileName = session.OriginalFileName, IsActive = true
        }, session.UploadId, cancellationToken);
        return result;
    }

    /// <summary>
    /// Gets the directory for validated upload artifacts under temporary storage.
    /// </summary>
    private string StagingRoot => Path.Combine(_options.TempPath, "staging");

    /// <summary>
    /// Commits staged content and records outcome, byte count, duration, and deduplication metrics.
    /// </summary>
    /// <param name="staged">Verified artifact with the staged bytes, size, and content fingerprints.</param>
    /// <param name="originalFileName">Name associated with the uploaded content.</param>
    /// <param name="contentType">Supplied media type, or null to use content detection.</param>
    /// <param name="link">Tenant-file association to persist, or null when storing an unlinked object.</param>
    /// <param name="multipartUploadId">Multipart session to finalize atomically with the storage commit, or null for other uploads.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>The committed physical object and any tenant-file link.</returns>
    private async Task<StorageCommitResult> CommitStagedAsync(StagedFile staged, string originalFileName, string? contentType,
        TenantFile? link, Guid? multipartUploadId, CancellationToken cancellationToken)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var result = StorageMetricResult.Failed;
        var deduplicated = false;
        try
        {
            var committed = await CommitStagedCoreAsync(staged, originalFileName, contentType, link, multipartUploadId, cancellationToken);
            deduplicated = committed.Deduplicated;
            result = StorageMetricResult.Completed;
            return committed;
        }
        catch (OperationCanceledException) { result = StorageMetricResult.Cancelled; throw; }
        finally
        {
            StorageTransferMetrics.RecordCommit(staged.Size, System.Diagnostics.Stopwatch.GetTimestamp() - started, deduplicated, result);
        }
    }

    /// <summary>
    /// Serializes publication by SHA-256, validates any matching stored object, and publishes bytes before recording references.
    /// </summary>
    /// <param name="staged">Verified artifact with the staged bytes, size, and content fingerprints.</param>
    /// <param name="originalFileName">Name associated with the uploaded content.</param>
    /// <param name="contentType">Supplied media type, or null to use content detection.</param>
    /// <param name="link">Tenant-file association to persist, or null when storing an unlinked object.</param>
    /// <param name="multipartUploadId">Multipart session to finalize atomically with the storage commit, or null for other uploads.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>The committed storage object, any tenant-file link, and whether the object was deduplicated.</returns>
    /// <exception cref="IOException">Stored fingerprint metadata disagrees with the staged artifact or missing compressed content cannot be repaired from raw bytes.</exception>
    private async Task<StorageCommitResult> CommitStagedCoreAsync(StagedFile staged, string originalFileName, string? contentType,
        TenantFile? link, Guid? multipartUploadId, CancellationToken cancellationToken)
    {
        var fileName = FileStoragePathBuilder.NormalizeFileName(originalFileName);
        using var contentGate = await StorageContentSynchronization.AcquireAsync(staged.Sha256, cancellationToken);
        var existing = await _commitRepository.FindBySha256Async(staged.Sha256, cancellationToken);
        if (existing is not null && (existing.FileSize != staged.Size || !existing.Crc32.Equals(staged.Crc32, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Stored content fingerprint metadata is inconsistent.");
        var relativePath = existing?.PhysicalPath ?? FileStoragePathBuilder.BuildStorageRelativePath(staged.Sha256, fileName).Replace('\\', '/');
        var destination = FileStoragePathBuilder.ResolveUnderRoot(_options.DataPath, relativePath);
        var detected = FileContentTypeDetector.Detect(fileName, staged.Sample.Span);
        var compression = FileCompressionDetector.Detect(fileName, staged.Sample.Span);
        var physicalExists = File.Exists(destination);
        var needsPublication = existing is null || existing.IsDeleted || !physicalExists ||
            existing.StateCompress != FilestoreStateCompress.Compressed && new FileInfo(destination).Length != staged.Size;
        if (needsPublication)
        {
            if (existing?.StateCompress == FilestoreStateCompress.Compressed)
                throw new IOException("A missing legacy compressed object cannot be repaired using raw content.");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            // Publish the verified complete file first. An interrupted/failed database commit
            // can leave an unreferenced physical object, never a new link to a missing object.
            await StorageFilePublisher.PublishAsync(staged, destination, cancellationToken);
        }
        var candidate = new StoredFile
        {
            Id = existing?.Id ?? Guid.CreateVersion7(), CreatedUtc = existing?.CreatedUtc ?? DateTime.UtcNow,
            Sha256 = staged.Sha256, Crc32 = staged.Crc32, FileSize = staged.Size, PhysicalPath = relativePath,
            OriginalFileName = existing?.OriginalFileName ?? fileName,
            ContentType = existing?.ContentType ?? ResolveContentType(contentType, detected),
            StateCompress = existing?.StateCompress ?? (compression.Decision == FileCompressionDecision.Compress
                ? FilestoreStateCompress.CanBeCompressed : FilestoreStateCompress.NoCompressionNeeded),
            ReferenceCount = 0, IsDeleted = false
        };
        var committed = await _commitRepository.CommitAsync(candidate, link, multipartUploadId, cancellationToken);
        _logger.LogInformation("File commit completed. Deduplicated={Deduplicated}, PayloadBytes={PayloadBytes}, Multipart={Multipart}",
            committed.Deduplicated, staged.Size, multipartUploadId.HasValue);
        return committed;
    }

    /// <summary>
    /// Sets the measured transfer outcome when an operation holds a transfer lease.
    /// </summary>
    /// <param name="slot">The active transfer slot, or null when another component controls transfer metrics.</param>
    /// <param name="outcome">Outcome to record before releasing the lease.</param>
    private static void SetLeaseOutcome(IAsyncDisposable? slot, TransferOutcome outcome)
    {
        if (slot is TransferLease lease) lease.SetOutcome(outcome);
    }
}
