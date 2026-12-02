// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.Data.Models
{
    /// <summary>
    /// Identifies the recorded lifecycle stage of a multipart upload session.
    /// </summary>
    public enum MultipartUploadStatus : short
    {
        /// <summary>
        /// The session is reserved and is ready to receive its first part.
        /// </summary>
        Created = 0,
        /// <summary>
        /// The session has started receiving parts and can accept more.
        /// </summary>
        Uploading = 1,
        /// <summary>
        /// Completion has been requested and assembly or publication is pending.
        /// </summary>
        Completing = 2,
        /// <summary>
        /// The verified content has been committed to permanent storage.
        /// </summary>
        Completed = 3,
        /// <summary>
        /// The session was stopped by an abort request.
        /// </summary>
        Aborted = 4,
        /// <summary>
        /// Completion failed. The recorded error determines whether completion is retryable.
        /// </summary>
        Failed = 5,
        /// <summary>
        /// The session is past its retention deadline and has expired.
        /// </summary>
        Expired = 6
    }

    /// <summary>
    /// Identifies the recorded availability and verification state of a multipart upload part.
    /// </summary>
    public enum MultipartUploadPartStatus : short
    {
        /// <summary>
        /// The part is awaiting upload.
        /// </summary>
        Pending = 0,
        /// <summary>
        /// The part bytes have been staged and can be checked during completion.
        /// </summary>
        Uploaded = 1,
        /// <summary>
        /// The staged part has been verified and is eligible for assembly.
        /// </summary>
        Verified = 2,
        /// <summary>
        /// The part failed and is ineligible for assembly.
        /// </summary>
        Failed = 3
    }

    /// <summary>
    /// Defines the modeled availability states of stored files.
    /// </summary>
    public enum FileStatus : short
    {
        /// <summary>
        /// Represents an available file.
        /// </summary>
        Active = 0,
        /// <summary>
        /// Represents a file marked for removal.
        /// </summary>
        Deleted = 1,
        /// <summary>
        /// Represents a file isolated from ordinary use.
        /// </summary>
        Quarantined = 2
    }

    /// <summary>
    /// Defines the modeled visibility levels of a stored file.
    /// </summary>
    public enum FileVisibility : short
    {
        /// <summary>
        /// Represents restricted visibility.
        /// </summary>
        Private = 0,
        /// <summary>
        /// Represents visibility within the owning tenant.
        /// </summary>
        Tenant = 1,
        /// <summary>
        /// Represents public visibility.
        /// </summary>
        Public = 2
    }
}