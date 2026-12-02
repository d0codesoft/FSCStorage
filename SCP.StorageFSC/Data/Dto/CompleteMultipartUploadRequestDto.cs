// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.Data.Dto
{
    /// <summary>
    /// Identifies the multipart session to assemble and publish.
    /// </summary>
    public sealed class CompleteMultipartUploadRequestDto
    {
        /// <summary>
        /// Gets or sets the public identifier of the session whose completion is requested.
        /// </summary>
        public Guid UploadId { get; set; }
    }
}
