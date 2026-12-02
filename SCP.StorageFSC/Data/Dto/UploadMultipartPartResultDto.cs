// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Models;

namespace scp.filestorage.Data.Dto
{
    /// <summary>
    /// Reports where a staged part fits in the final file and its recorded validation state.
    /// </summary>
    public sealed class UploadMultipartPartResultDto
    {
        /// <summary>
        /// Gets or sets the public identifier of the multipart session.
        /// </summary>
        public Guid UploadId { get; set; }
        /// <summary>
        /// Gets or sets the one-based number of the staged part.
        /// </summary>
        public int PartNumber { get; set; }
        /// <summary>
        /// Gets or sets the zero-based byte offset at which the part starts in the assembled file.
        /// </summary>
        public long OffsetBytes { get; set; }
        /// <summary>
        /// Gets or sets the recorded byte count for the staged part.
        /// </summary>
        public long SizeInBytes { get; set; }
        /// <summary>
        /// Gets or sets the internal key of the staged part, omitted from JSON responses.
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public string StorageKey { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the recorded SHA-256 digest of the staged bytes, when available.
        /// </summary>
        public string? ChecksumSha256 { get; set; }
        /// <summary>
        /// Gets or sets the recorded lifecycle state for this part.
        /// </summary>
        public MultipartUploadPartStatus Status { get; set; }
        /// <summary>
        /// Gets or sets the UTC time at which the part was staged, when available.
        /// </summary>
        public DateTime? UploadedAtUtc { get; set; }
    }
}
