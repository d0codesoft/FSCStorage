// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Models;

namespace scp.filestorage.Data.Dto
{
    /// <summary>
    /// Reports the resulting upload state following an abort request.
    /// </summary>
    public sealed class AbortMultipartUploadResultDto
    {
        /// <summary>
        /// Gets or sets the public identifier of the aborted upload session.
        /// </summary>
        public Guid UploadId { get; set; }
        /// <summary>
        /// Gets or sets the lifecycle state after the abort operation.
        /// </summary>
        public MultipartUploadStatus Status { get; set; }
        /// <summary>
        /// Gets or sets the UTC time reported for the abort update.
        /// </summary>
        public DateTime UpdatedAtUtc { get; set; }
    }
}