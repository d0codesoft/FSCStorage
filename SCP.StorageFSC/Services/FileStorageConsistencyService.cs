// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC;
using scp.filestorage.Common;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using System.Security.Cryptography;
using SCP.StorageFSC.Services;

namespace scp.filestorage.Services
{
    /// <summary>Checks content integrity and references against stored file records.</summary>
    public sealed class FileStorageConsistencyService : IFileStorageConsistencyService
    {
        /// <summary>Repository supplying the registered storage objects.</summary>
        private readonly IStoredFileRepository _storedFileRepository;
        /// <summary>Repository supplying actual references to stored objects.</summary>
        private readonly ITenantFileRepository _tenantFileRepository;
        /// <summary>Configured data directory used to resolve physical storage paths.</summary>
        private readonly ApplicationPaths _applicationPaths;
        /// <summary>Logger reporting consistency check results and warnings.</summary>
        private readonly ILogger<FileStorageConsistencyService> _logger;
        /// <summary>Optional process cache for the most recent completed integrity check.</summary>
        private readonly StorageIntegrityState? _integrityState;

        /// <summary>Initializes a checker for registered storage objects, tenant references, and on-disk data.</summary>
        /// <param name="storedFileRepository">Repository supplying stored object metadata.</param>
        /// <param name="tenantFileRepository">Repository supplying tenant references.</param>
        /// <param name="applicationPaths">Configured storage path roots.</param>
        /// <param name="logger">Logger for the check results.</param>
        /// <param name="integrityState">Optional cache to receive completed check results.</param>
        public FileStorageConsistencyService(
            IStoredFileRepository storedFileRepository,
            ITenantFileRepository tenantFileRepository,
            ApplicationPaths applicationPaths,
            ILogger<FileStorageConsistencyService> logger,
            StorageIntegrityState? integrityState = null)
        {
            _storedFileRepository = storedFileRepository;
            _tenantFileRepository = tenantFileRepository;
            _applicationPaths = applicationPaths;
            _logger = logger;
            _integrityState = integrityState;
        }

        /// <summary>Checks registered files for existence, size, hashes, and tenant reference counts.</summary>
        /// <param name="cancellationToken">Token used to cancel repository reads and hashing.</param>
        /// <returns>Consistency counts and individual findings from the completed scan.</returns>
        public async Task<FileStorageConsistencyCheckResult> CheckAsync(
            CancellationToken cancellationToken = default)
        {
            var checkedAtUtc = DateTime.UtcNow;
            var storedFiles = await _storedFileRepository.GetActiveAsync(cancellationToken);
            var issues = new List<FileStorageConsistencyIssue>();
            var checkedFiles = 0;

            foreach (var candidate in storedFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var contentGate = await StorageContentSynchronization.AcquireAsync(candidate.Sha256, cancellationToken);
                var storedFile = await _storedFileRepository.GetByIdAsync(candidate.Id, cancellationToken);
                if (storedFile is null || storedFile.IsDeleted) continue;
                checkedFiles++;

                var physicalPath = GetFullPhysicalPath(storedFile.PhysicalPath);
                if (!File.Exists(physicalPath))
                {
                    AddIssue(
                        issues,
                        storedFile,
                        "file.missing",
                        $"Physical file is missing. StoredFileId={storedFile.Id}",
                        physicalPath);
                    continue;
                }

                var fileInfo = new FileInfo(physicalPath);
                if (fileInfo.Length != storedFile.FileSize)
                {
                    AddIssue(
                        issues,
                        storedFile,
                        "file.size_mismatch",
                        $"File size mismatch. Expected={storedFile.FileSize}, Actual={fileInfo.Length}",
                        physicalPath);
                }

                var hashes = await CalculateHashesAsync(physicalPath, cancellationToken);
                if (!string.Equals(hashes.Sha256, storedFile.Sha256, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(hashes.Crc32, storedFile.Crc32, StringComparison.OrdinalIgnoreCase))
                {
                    AddIssue(
                        issues,
                        storedFile,
                        "file.hash_mismatch",
                        "File hash mismatch.",
                        physicalPath);
                }

                var tenantFiles = await _tenantFileRepository.GetByStoredFileIdAsync(
                    storedFile.Id,
                    cancellationToken);
                var activeReferenceCount = tenantFiles.Count(file => file.IsActive);

                if (activeReferenceCount == 0)
                {
                    AddIssue(
                        issues,
                        storedFile,
                        "db.orphan_stored_file",
                        "Stored file has no active tenant references.",
                        physicalPath);
                }

                if (storedFile.ReferenceCount != activeReferenceCount)
                {
                    AddIssue(
                        issues,
                        storedFile,
                        "db.reference_count_mismatch",
                        $"Reference count mismatch. Stored={storedFile.ReferenceCount}, ActiveTenantFiles={activeReferenceCount}",
                        physicalPath);
                }
            }

            var result = new FileStorageConsistencyCheckResult(
                checkedAtUtc,
                checkedFiles,
                CountIssues(issues, "file.missing"),
                CountIssues(issues, "file.size_mismatch"),
                CountIssues(issues, "file.hash_mismatch"),
                CountIssues(issues, "db.reference_count_mismatch"),
                CountIssues(issues, "db.orphan_stored_file"),
                issues);
            // All content gates have been released before publishing health/metric state.
            _integrityState?.Update(result);

            if (result.IsConsistent)
            {
                _logger.LogInformation(
                    "File storage consistency check completed successfully. CheckedFiles={CheckedFiles}",
                    result.CheckedFiles);
            }
            else
            {
                _logger.LogWarning(
                    "File storage consistency check completed with issues. CheckedFiles={CheckedFiles}, Issues={IssueCount}, MissingFiles={MissingFiles}, SizeMismatches={SizeMismatches}, HashMismatches={HashMismatches}, ReferenceCountMismatches={ReferenceCountMismatches}, OrphanFiles={OrphanFiles}",
                    result.CheckedFiles,
                    result.Issues.Count,
                    result.MissingFiles,
                    result.SizeMismatches,
                    result.HashMismatches,
                    result.ReferenceCountMismatches,
                    result.OrphanFiles);
            }

            return result;
        }

        /// <summary>Appends an observed consistency finding for one stored file.</summary>
        /// <param name="issues">Collection receiving the finding.</param>
        /// <param name="storedFile">Registered file record associated with the issue.</param>
        /// <param name="code">Machine-readable issue category.</param>
        /// <param name="message">Description of the observed discrepancy.</param>
        /// <param name="physicalPath">Physical path associated with the finding, when available.</param>
        private static void AddIssue(
            List<FileStorageConsistencyIssue> issues,
            StoredFile storedFile,
            string code,
            string message,
            string? physicalPath)
        {
            issues.Add(new FileStorageConsistencyIssue(
                storedFile.Id,
                code,
                message,
                physicalPath));
        }

        /// <summary>Resolves a registered relative path within the configured data root.</summary>
        /// <param name="relativePath">Physical path recorded in the stored file metadata.</param>
        /// <returns>Validated full filesystem path to the object.</returns>
        private string GetFullPhysicalPath(string relativePath)
        {
            return FileStoragePathBuilder.ResolveUnderRoot(_applicationPaths.DataPath, relativePath);
        }

        /// <summary>Counts findings with the specified issue code.</summary>
        /// <param name="issues">Observed consistency findings.</param>
        /// <param name="code">Issue code compared using ordinal equality.</param>
        /// <returns>Number of findings with exactly that code.</returns>
        private static int CountIssues(
            IReadOnlyList<FileStorageConsistencyIssue> issues,
            string code)
        {
            return issues.Count(issue => string.Equals(issue.Code, code, StringComparison.Ordinal));
        }

        /// <summary>Streams a stored file and computes SHA-256 and CRC-32 in one pass.</summary>
        /// <param name="filePath">Path of the file to read.</param>
        /// <param name="cancellationToken">Token used to cancel file reads.</param>
        /// <returns>Hexadecimal SHA-256 and CRC-32 digests.</returns>
        private static async Task<(string Sha256, string Crc32)> CalculateHashesAsync(
            string filePath,
            CancellationToken cancellationToken)
        {
            using var sha256 = SHA256.Create();
            var crc32 = new System.IO.Hashing.Crc32();
            var buffer = new byte[1024 * 1024];

            await using var input = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: buffer.Length,
                useAsync: true);

            while (true)
            {
                var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
                if (read == 0)
                    break;

                var chunk = buffer.AsMemory(0, read);
                sha256.TransformBlock(buffer, 0, read, null, 0);
                crc32.Append(chunk.Span);
            }

            sha256.TransformFinalBlock(Array.Empty<byte>(), 0, 0);

            return (
                Convert.ToHexString(sha256.Hash!),
                Convert.ToHexString(crc32.GetCurrentHash()));
        }
    }
}
