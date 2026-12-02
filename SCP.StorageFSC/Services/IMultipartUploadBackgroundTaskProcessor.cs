// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.Services
{
    /// <summary>Processes completion of a staged multipart upload in the background.</summary>
    public interface IMultipartUploadBackgroundTaskProcessor
    {
        /// <summary>Assembles the staged parts and commits the completed multipart upload.</summary>
        /// <param name="uploadId">Public identifier of the upload to complete.</param>
        /// <param name="cancellationToken">Token used to cancel assembly before durable completion.</param>
        Task MergePartsAsync(
            Guid uploadId,
            CancellationToken cancellationToken = default);
    }
}
