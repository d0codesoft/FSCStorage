// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Models;

namespace scp.filestorage.Data.Dto
{
    /// <summary>
    /// Reports the completion state of an upload and identifies its published file when available.
    /// </summary>
    public sealed class CompleteMultipartUploadResultDto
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
        /// Gets or sets the declared total file size in bytes.
        /// </summary>
        public long FileSize { get; set; }
        /// <summary>
        /// Gets or sets the optional media type recorded for the upload.
        /// </summary>
        public string? ContentType { get; set; }
        /// <summary>
        /// Gets or sets the SHA-256 digest of the assembled content, when available.
        /// </summary>
        public string? FinalChecksumSha256 { get; set; }
        /// <summary>
        /// Gets or sets the server path of the stored object, omitted from JSON responses.
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public string PhysicalPath { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the path of the finalized object relative to permanent storage, or an empty string before it is available.
        /// </summary>
        public string RelativePath { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the UTC timestamp reported for a completed session, or the default timestamp if completion is pending.
        /// </summary>
        public DateTime CompletedAtUtc { get; set; }
        /// <summary>
        /// Gets or sets the recorded lifecycle state of the upload.
        /// </summary>
        public MultipartUploadStatus Status { get; set; }
        /// <summary>
        /// Gets or sets the internal identifier of the committed object, or null before it is available.
        /// </summary>
        public Guid? StoredFileId { get; set; }
        /// <summary>
        /// Gets or sets the public tenant file identifier, or null until the upload is complete.
        /// </summary>
        public Guid? FileGuid { get; set; }
    }
}
