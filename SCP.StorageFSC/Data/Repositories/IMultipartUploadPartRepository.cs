// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Models;

namespace scp.filestorage.Data.Repositories
{
    /// <summary>
    /// Persists metadata and verification status for staged multipart parts.
    /// </summary>
    public interface IMultipartUploadPartRepository
    {
        /// <summary>
        /// Inserts metadata for a staged part.
        /// </summary>
        /// <param name="part">Part metadata to persist.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Internal identifier of the inserted part.</returns>
        Task<Guid> InsertAsync(
            MultipartUploadPart part,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Finds part metadata by its internal identifier.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching part, or null when absent.</returns>
        Task<MultipartUploadPart?> GetByIdAsync(
            Guid id,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Finds the record assigned to one position within a session.
        /// </summary>
        /// <param name="multipartUploadSessionId">Internal identifier of the owning multipart session.</param>
        /// <param name="partNumber">One-based part number to look up.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching part, or null when the position is unoccupied.</returns>
        Task<MultipartUploadPart?> GetBySessionAndPartNumberAsync(
            Guid multipartUploadSessionId,
            int partNumber,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Reads the stored part metadata for a session.
        /// </summary>
        /// <param name="multipartUploadSessionId">Internal identifier of the owning multipart session.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Parts ordered by ascending part number.</returns>
        Task<IReadOnlyList<MultipartUploadPart>> GetBySessionIdAsync(
            Guid multipartUploadSessionId,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Counts parts whose persisted state is uploaded or verified.
        /// </summary>
        /// <param name="multipartUploadSessionId">Internal identifier of the owning multipart session.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The number of parts available for completion checks.</returns>
        Task<int> CountUploadedPartsAsync(
            Guid multipartUploadSessionId,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Inserts part metadata or replaces the record for its session and part number.
        /// </summary>
        /// <param name="part">Part metadata to persist.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The internal identifier of the persisted part record.</returns>
        Task<Guid> UpsertAsync(
            MultipartUploadPart part,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Updates metadata of an existing part by its internal identifier.
        /// </summary>
        /// <param name="part">Part metadata to persist.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the part row was updated. Otherwise, false.</returns>
        Task<bool> UpdateAsync(
            MultipartUploadPart part,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Replaces the part state and selected upload or verification metadata.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="status">New state of the part.</param>
        /// <param name="uploadedAtUtc">UTC upload timestamp or null to clear the field.</param>
        /// <param name="errorMessage">New failure text or null to clear the field.</param>
        /// <param name="retryCount">Replacement retry count or null to retain the existing count.</param>
        /// <param name="lastFailedAtUtc">UTC time of the most recent failure or null to clear the field.</param>
        /// <param name="checksumSha256">Replacement part checksum or null to retain the existing checksum.</param>
        /// <param name="providerPartETag">Replacement provider ETag or null to retain the existing tag.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the part row was updated. Otherwise, false.</returns>
        Task<bool> UpdateStatusAsync(
            Guid id,
            MultipartUploadPartStatus status,
            DateTime? uploadedAtUtc = null,
            string? errorMessage = null,
            int? retryCount = null,
            DateTime? lastFailedAtUtc = null,
            string? checksumSha256 = null,
            string? providerPartETag = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Removes all recorded parts belonging to a session.
        /// </summary>
        /// <param name="multipartUploadSessionId">Internal identifier of the owning multipart session.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if at least one part was removed. Otherwise, false.</returns>
        Task<bool> DeleteBySessionIdAsync(
            Guid multipartUploadSessionId,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Removes the part record with the supplied internal identifier.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the record was removed. Otherwise, false.</returns>
        Task<bool> DeleteAsync(
            Guid id,
            CancellationToken cancellationToken = default);
    }
}
