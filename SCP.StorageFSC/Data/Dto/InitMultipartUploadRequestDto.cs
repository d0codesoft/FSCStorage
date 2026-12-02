// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.Data.Dto
{
    /// <summary>
    /// Reserves a multipart upload using the declared file size, part size, and target tenant.
    /// </summary>
    public sealed class InitMultipartUploadRequestDto
    {
        /// <summary>
        /// Gets or sets the original name to assign to the completed file.
        /// </summary>
        public string FileName { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the total expected file size in bytes.
        /// </summary>
        public long FileSize { get; set; }
        /// <summary>
        /// Gets or sets the optional media type supplied with the file.
        /// </summary>
        public string? ContentType { get; set; }
        /// <summary>
        /// Gets or sets the nominal size in bytes for all parts except the final part.
        /// </summary>
        public long PartSize { get; set; }
        /// <summary>
        /// Gets or sets the optional SHA-256 digest to check when assembling the parts.
        /// </summary>
        public string? ExpectedChecksumSha256 { get; set; }
        /// <summary>
        /// Gets or sets the internal identifier of the tenant that will own the file.
        /// </summary>
        public Guid TenantId { get; set; }
        /// <summary>
        /// Gets or sets the optional application metadata supplied for this upload.
        /// </summary>
        public Dictionary<string, string>? Metadata { get; set; }
        /// <summary>
        /// Gets or sets the requested UTC deadline for the session, or null to use the default.
        /// </summary>
        public DateTime? ExpiresAtUtc { get; set; }
    }
}
