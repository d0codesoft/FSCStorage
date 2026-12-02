// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.Data.Dto
{
    /// <summary>
    /// Supplies the bytes and validation inputs for one part in an existing upload.
    /// </summary>
    public sealed class UploadMultipartPartRequestDto
    {
        /// <summary>
        /// Gets or sets the public identifier of the multipart session.
        /// </summary>
        public Guid UploadId { get; set; }
        /// <summary>
        /// Gets or sets the one-based slot for the part in the assembled file.
        /// </summary>
        public int PartNumber { get; set; }
        /// <summary>
        /// Gets or sets the stream of part bytes when no trusted staging artifact is supplied.
        /// </summary>
        public Stream Content { get; set; } = Stream.Null;
        /// <summary>
        /// Gets or sets whether HTTP middleware already controls the upload transfer.
        /// </summary>
        internal bool IsHttpTransferControlled { get; set; }
        /// <summary>
        /// Gets or sets the verified staging artifact supplied by an internal upload adapter, or null when the service must perform staging.
        /// </summary>
        internal scp.filestorage.Common.StagedFile? TrustedStagedFile { get; set; }
        /// <summary>
        /// Gets or sets the declared byte count, which must match the reserved part size.
        /// </summary>
        public long ContentLength { get; set; }
        /// <summary>
        /// Gets or sets the optional SHA-256 digest to verify against the staged bytes.
        /// </summary>
        public string? PartChecksumSha256 { get; set; }
        /// <summary>
        /// Gets or sets the optional media type supplied for the part.
        /// </summary>
        public string? ContentType { get; set; }
    }
}
