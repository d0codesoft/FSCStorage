// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Models;

namespace scp.filestorage.Data.Dto
{
    /// <summary>
    /// Shows a multipart session's progress, deadlines, and completion outcome.
    /// </summary>
    public sealed class MultipartUploadStatusDto
    {
        /// <summary>
        /// Gets or sets the public identifier of the multipart session.
        /// </summary>
        public Guid UploadId { get; set; }
        /// <summary>
        /// Gets or sets the internal identifier of the tenant that owns the upload.
        /// </summary>
        public Guid TenantId { get; set; }
        /// <summary>
        /// Gets or sets the original name supplied for the uploaded file.
        /// </summary>
        public string FileName { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the filename normalized for storage operations.
        /// </summary>
        public string NormalizedFileName { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the recorded extension of the upload filename.
        /// </summary>
        public string Extension { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the optional media type recorded for the upload.
        /// </summary>
        public string? ContentType { get; set; }
        /// <summary>
        /// Gets or sets the expected size of the assembled file in bytes.
        /// </summary>
        public long TotalFileSize { get; set; }
        /// <summary>
        /// Gets or sets the nominal size in bytes of the nonfinal parts.
        /// </summary>
        public long PartSize { get; set; }
        /// <summary>
        /// Gets or sets the number of parts required to assemble the file.
        /// </summary>
        public int TotalParts { get; set; }
        /// <summary>
        /// Gets or sets the number of parts with uploaded or verified status.
        /// </summary>
        public int UploadedPartCount { get; set; }
        /// <summary>
        /// Gets or sets the one-based numbers of uploaded or verified parts in ascending order.
        /// </summary>
        public IReadOnlyList<int> UploadedParts { get; set; } = Array.Empty<int>();
        /// <summary>
        /// Gets or sets the recorded lifecycle state of the upload.
        /// </summary>
        public MultipartUploadStatus Status { get; set; }
        /// <summary>
        /// Gets or sets the SHA-256 digest of the assembled content, when available.
        /// </summary>
        public string? FinalChecksumSha256 { get; set; }
        /// <summary>
        /// Gets or sets the path of the finalized object relative to permanent storage, or an empty string before it is available.
        /// </summary>
        public string RelativePath { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the server path of the stored object, omitted from JSON responses.
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public string PhysicalPath { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the recorded failure code, or null when no error is recorded.
        /// </summary>
        public string? ErrorCode { get; set; }
        /// <summary>
        /// Gets or sets the recorded failure explanation, or null when no error is recorded.
        /// </summary>
        public string? ErrorMessage { get; set; }
        /// <summary>
        /// Gets or sets the internal staging directory prefix, omitted from JSON responses.
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public string TempStoragePrefix { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the UTC time at which the session was created.
        /// </summary>
        public DateTime CreatedAtUtc { get; set; }
        /// <summary>
        /// Gets or sets the most recent UTC session update time, or null if it has no recorded update.
        /// </summary>
        public DateTime? UpdatedAtUtc { get; set; }
        /// <summary>
        /// Gets or sets the UTC time at which the session completed, or null before completion.
        /// </summary>
        public DateTime? CompletedAtUtc { get; set; }
        /// <summary>
        /// Gets or sets the explicitly recorded UTC expiration, or null when the default applies.
        /// </summary>
        public DateTime? ExpiresAtUtc { get; set; }
        /// <summary>
        /// Gets or sets the internal identifier of the committed object, or null before it is available.
        /// </summary>
        public Guid? StoredFileId { get; set; }
        /// <summary>
        /// Gets or sets the public tenant file identifier, or null until the upload is complete.
        /// </summary>
        public Guid? FileGuid { get; set; }
        /// <summary>
        /// Gets whether completion failed for a retryable storage reason and the session has yet to expire.
        /// </summary>
        public bool CanRetryCompletion => Status == MultipartUploadStatus.Failed && ErrorCode == "complete.retryable_storage_failed" &&
            (ExpiresAtUtc ?? CreatedAtUtc.AddHours(24)) > DateTime.UtcNow;
    }
}
