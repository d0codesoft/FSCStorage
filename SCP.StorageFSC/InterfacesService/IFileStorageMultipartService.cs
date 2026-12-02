// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Dto;

namespace scp.filestorage.InterfacesService
{
    /// <summary>
    /// Manages tenant-scoped uploads whose parts are staged and verified before publication.
    /// </summary>
    public interface IFileStorageMultipartService
    {
        /// <summary>
        /// Verifies that the caller and session can accept a part before the request body is read.
        /// </summary>
        /// <param name="uploadId">Client-facing identifier of the multipart upload session.</param>
        /// <param name="partNumber">One-based part number within the upload session.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Exact size in bytes expected for the requested part.</returns>
        /// <exception cref="FileNotFoundException">The upload session does not exist.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The part number falls outside the range reserved by the session.</exception>
        Task<long> ValidatePartUploadAsync(Guid uploadId, int partNumber, CancellationToken cancellationToken = default);

        /// <summary>
        /// Creates a session for an authorized tenant and validates the part sizing against current transfer limits.
        /// </summary>
        /// <param name="request">File characteristics, target tenant, and optional expected checksum and expiration.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Upload identifier, accepted part sizing, and expiration for the new session.</returns>
        /// <exception cref="ArgumentException">The name, file size, or part sizing is invalid.</exception>
        Task<InitMultipartUploadResultDto> InitAsync(
            InitMultipartUploadRequestDto request,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Verifies and stages the bytes for one part in an authorized upload session.
        /// </summary>
        /// <param name="request">Upload and part identifiers, declared byte length, and source of the part bytes.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Recorded part metadata after validation and staging.</returns>
        /// <exception cref="FileNotFoundException">The upload session does not exist.</exception>
        Task<UploadMultipartPartResultDto> UploadPartAsync(
            UploadMultipartPartRequestDto request,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Reads session progress and the ascending sequence of part numbers already uploaded or verified.
        /// </summary>
        /// <param name="uploadId">Client-facing identifier of the multipart upload session.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Current upload status, or null when the session does not exist.</returns>
        Task<MultipartUploadStatusDto?> GetStatusAsync(
            Guid uploadId,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Requests assembly of the verified parts and publication of the completed file.
        /// </summary>
        /// <param name="request">Identifier of the session to complete.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Completion state and file metadata where available.</returns>
        /// <exception cref="FileNotFoundException">The upload session does not exist.</exception>
        Task<CompleteMultipartUploadResultDto> CompleteAsync(
            CompleteMultipartUploadRequestDto request,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Aborts a session and clears its staged parts.
        /// </summary>
        /// <param name="uploadId">Client-facing identifier of the multipart upload session.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The session identifier, resulting state, and UTC update time.</returns>
        /// <exception cref="FileNotFoundException">The upload session does not exist.</exception>
        /// <exception cref="InvalidOperationException">The upload is already completing or completed.</exception>
        Task<AbortMultipartUploadResultDto> AbortAsync(
            Guid uploadId,
            CancellationToken cancellationToken = default);
    }
}
