using scp.filestorage.Common;
using scp.filestorage.Data.Models;
using scp.filestorage.Data.Repositories;
using SCP.StorageFSC;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Services;
using System.Security.Cryptography;

namespace scp.filestorage.Services
{
    public sealed class MultipartUploadBackgroundTaskProcessor : IMultipartUploadBackgroundTaskProcessor
    {
        private readonly IMultipartUploadSessionRepository _sessionRepository;
        private readonly IMultipartUploadPartRepository _partRepository;
        private readonly ApplicationPaths _applicationPaths;
        private readonly ILogger<MultipartUploadBackgroundTaskProcessor> _logger;
        private readonly IFileStorageService _fileStorageService;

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

        public async Task MergePartsAsync(
            Guid uploadId,
            CancellationToken cancellationToken = default)
        {
            using var sessionLock = await MultipartUploadSynchronization.AcquireAsync(uploadId, cancellationToken);
            var session = await _sessionRepository.GetByUploadIdAsync(uploadId, cancellationToken);
            if (session is null)
            {
                _logger.LogWarning("Multipart background merge skipped because session was not found. UploadId={UploadId}", uploadId);
                return;
            }

            if (session.Status == MultipartUploadStatus.Completed)
                return;

            if (session.Status != MultipartUploadStatus.Completing)
            {
                _logger.LogWarning(
                    "Multipart background merge skipped because session is not completing. UploadId={UploadId}, Status={Status}",
                    uploadId,
                    session.Status);
                return;
            }

            var parts = await _partRepository.GetBySessionIdAsync(session.Id, cancellationToken);
            var mergePath = FileStoragePathBuilder.ResolveUnderRoot(GetTempRootPath(), $"{session.UploadId:N}.merged");

            try
            {
                if (MultipartUploadExpirationService.GetExpirationUtc(session) <= DateTime.UtcNow)
                {
                    await _sessionRepository.UpdateStatusAsync(session.Id, MultipartUploadStatus.Expired,
                        failedAtUtc: DateTime.UtcNow, cancellationToken: cancellationToken);
                    CleanupTempParts(session, parts);
                    return;
                }
                ValidatePartsBeforeComplete(session, parts);

                Directory.CreateDirectory(Path.GetDirectoryName(mergePath)!);
                await MergePartsToFileAsync(session, parts, mergePath, cancellationToken);

                var fileInfo = new FileInfo(mergePath);
                if (fileInfo.Length != session.TotalFileSize)
                {
                    throw new InvalidOperationException(
                        $"Merged file size mismatch. Expected {session.TotalFileSize}, actual {fileInfo.Length}.");
                }

                var checksum = await ComputeSha256Async(mergePath, cancellationToken);
                if (!string.IsNullOrWhiteSpace(session.ExpectedChecksumSha256) &&
                    !string.Equals(checksum, session.ExpectedChecksumSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Multipart upload checksum mismatch.");

                var storedFile = await _fileStorageService.StoreTemporaryFileAsync(mergePath, session.OriginalFileName, session.ContentType, cancellationToken).ConfigureAwait(false);

                session.FinalChecksumSha256 = storedFile.Sha256;
                await _sessionRepository.UpdateAsync(session, cancellationToken);
                await _sessionRepository.UpdateStatusAsync(
                    session.Id,
                    MultipartUploadStatus.Completed,
                    completedAtUtc: DateTime.UtcNow,
                    storedFileId: storedFile.Id,
                    cancellationToken: cancellationToken);

                _logger.LogInformation(
                    "Multipart background merge completed. UploadId={UploadId}, FinalPath={FinalPath}",
                    session.UploadId,
                    storedFile.PhysicalPath);

                CleanupTempParts(session, parts);
            }
            catch (OperationCanceledException)
            {
                TryDelete(mergePath);
                throw;
            }
            catch (Exception ex)
            {
                TryDelete(mergePath);
                await _sessionRepository.UpdateStatusAsync(
                    session.Id,
                    MultipartUploadStatus.Failed,
                    errorCode: "complete.background_failed",
                    errorMessage: "Multipart completion failed.",
                    failedAtUtc: DateTime.UtcNow,
                    cancellationToken: cancellationToken);

                _logger.LogError(ex, "Multipart background merge failed. UploadId={UploadId}", uploadId);
            }
        }

        private async Task MergePartsToFileAsync(
            MultipartUploadSession session,
            IReadOnlyList<MultipartUploadPart> parts,
            string destinationPath,
            CancellationToken cancellationToken)
        {
            var orderedParts = parts.OrderBy(x => x.PartNumber).ToList();

            await using var destination = new FileStream(
                destinationPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 128 * 1024,
                useAsync: true);

            foreach (var part in orderedParts)
            {
                var sourcePath = FileStoragePathBuilder.ResolveUnderRoot(GetUploadDirectory(session), part.StorageKey, allowRooted: true);
                if (!File.Exists(sourcePath))
                    throw new FileNotFoundException($"Part file not found: {sourcePath}");

                await using var source = new FileStream(
                    sourcePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    bufferSize: 128 * 1024,
                    useAsync: true);

                if (source.Length != part.SizeInBytes)
                    throw new InvalidOperationException($"Part {part.PartNumber} size mismatch.");

                using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[128 * 1024];
                long copied = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken)) != 0)
                {
                    if (read > part.SizeInBytes - copied)
                        throw new InvalidOperationException($"Part {part.PartNumber} exceeds its expected size.");
                    copied += read;
                    sha256.AppendData(buffer, 0, read);
                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
                var checksum = Convert.ToHexString(sha256.GetHashAndReset());
                if (copied != part.SizeInBytes || string.IsNullOrWhiteSpace(part.ChecksumSha256) ||
                    !string.Equals(checksum, part.ChecksumSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Part {part.PartNumber} integrity check failed.");
            }

            await destination.FlushAsync(cancellationToken);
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

        private async Task<string> ComputeSha256Async(string filePath, CancellationToken cancellationToken)
        {
            await using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 128 * 1024,
                useAsync: true);

            using var sha = SHA256.Create();
            var hash = await sha.ComputeHashAsync(stream, cancellationToken);
            return Convert.ToHexString(hash);
        }

        private void CleanupTempParts(
            MultipartUploadSession session,
            IReadOnlyList<MultipartUploadPart> parts)
        {
            _partRepository.DeleteBySessionIdAsync(session.Id).GetAwaiter().GetResult();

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
