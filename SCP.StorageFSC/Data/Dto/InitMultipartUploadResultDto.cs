// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Models;

namespace scp.filestorage.Data.Dto
{
    /// <summary>
    /// Reports the reserved upload identifier, accepted part layout, and session timing.
    /// </summary>
    public sealed class InitMultipartUploadResultDto
    {
        /// <summary>
        /// Gets or sets the public identifier used for subsequent session operations.
        /// </summary>
        public Guid UploadId { get; set; }
        /// <summary>
        /// Gets or sets the internal identifier of the tenant that owns the session.
        /// </summary>
        public Guid TenantId { get; set; }
        /// <summary>
        /// Gets or sets the supplied name of the file reserved by the session.
        /// </summary>
        public string FileName { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the total expected file size in bytes.
        /// </summary>
        public long FileSize { get; set; }
        /// <summary>
        /// Gets or sets the nominal size in bytes for all nonfinal parts.
        /// </summary>
        public long PartSize { get; set; }
        /// <summary>
        /// Gets or sets the number of parts required to complete the file.
        /// </summary>
        public int TotalParts { get; set; }
        /// <summary>
        /// Gets or sets the recorded state of the newly created session.
        /// </summary>
        public MultipartUploadStatus Status { get; set; }
        /// <summary>
        /// Gets or sets the UTC time at which the upload session was reserved.
        /// </summary>
        public DateTime CreatedAtUtc { get; set; }
        /// <summary>
        /// Gets or sets the UTC deadline for completing the upload session.
        /// </summary>
        public DateTime? ExpiresAtUtc { get; set; }
    }
}
