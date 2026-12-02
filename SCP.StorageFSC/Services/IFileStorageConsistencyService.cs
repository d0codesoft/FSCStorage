// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.Services
{
    /// <summary>Checks physical storage and recorded tenant references against persisted file metadata.</summary>
    public interface IFileStorageConsistencyService
    {
        /// <summary>Runs a consistency check against storage records and their backing files.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>A report of the observations and detected inconsistencies.</returns>
        Task<FileStorageConsistencyCheckResult> CheckAsync(
            CancellationToken cancellationToken = default);
    }

    /// <summary>Reports file storage consistency findings from one check.</summary>
    /// <param name="CheckedAtUtc">UTC timestamp of the check.</param>
    /// <param name="CheckedFiles">Number of file records checked.</param>
    /// <param name="MissingFiles">Number of file records with missing backing files.</param>
    /// <param name="SizeMismatches">Number of file records with a size mismatch.</param>
    /// <param name="HashMismatches">Number of file records with a checksum mismatch.</param>
    /// <param name="ReferenceCountMismatches">Number of file records with a reference count mismatch.</param>
    /// <param name="OrphanFiles">Number of file records without tenant references.</param>
    /// <param name="Issues">Individual findings recorded during the check.</param>
    public sealed record FileStorageConsistencyCheckResult(
        DateTime CheckedAtUtc,
        int CheckedFiles,
        int MissingFiles,
        int SizeMismatches,
        int HashMismatches,
        int ReferenceCountMismatches,
        int OrphanFiles,
        IReadOnlyList<FileStorageConsistencyIssue> Issues)
    {
        /// <summary>Gets whether the consistency check produced zero findings.</summary>
        public bool IsConsistent => Issues.Count == 0;
    }

    /// <summary>Identifies an observed inconsistency in a stored file record.</summary>
    /// <param name="StoredFileId">Identifier of the affected stored file.</param>
    /// <param name="Code">Stable code identifying the issue category.</param>
    /// <param name="Message">Description of the observed mismatch.</param>
    /// <param name="PhysicalPath">Associated physical path when available.</param>
    public sealed record FileStorageConsistencyIssue(
        Guid StoredFileId,
        string Code,
        string Message,
        string? PhysicalPath);
}
