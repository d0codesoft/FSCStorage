// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Models;

namespace scp.filestorage.Data.Repositories
{
    /// <summary>
    /// Persists multipart upload session layout, state, and retention information.
    /// </summary>
    public interface IMultipartUploadSessionRepository
    {
        /// <summary>
        /// Inserts a new multipart session record.
        /// </summary>
        /// <param name="session">Multipart session carrying the state and layout to persist.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Internal identifier of the inserted session.</returns>
        Task<Guid> InsertAsync(
            MultipartUploadSession session,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Finds a session by the internal key used by part records.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Matching session, or null when the key is unknown.</returns>
        Task<MultipartUploadSession?> GetByIdAsync(
            Guid id,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Finds a session by the public upload identifier supplied by clients.
        /// </summary>
        /// <param name="uploadId">Public identifier of the upload session.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Matching session, or null when the identifier is unknown.</returns>
        Task<MultipartUploadSession?> GetByUploadIdAsync(
            Guid uploadId,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Lists sessions belonging to the specified tenant.
        /// </summary>
        /// <param name="tenantId">Internal identifier restricting the operation to the target tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching tenant sessions.</returns>
        Task<IReadOnlyList<MultipartUploadSession>> GetByTenantIdAsync(
            Guid tenantId,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Finds created, uploading, or completing sessions past their deadline, using a 24-hour lifetime when no deadline was recorded.
        /// </summary>
        /// <param name="utcNow">UTC instant used to test expiration.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching sessions ordered by the stored expiration column.</returns>
        Task<IReadOnlyList<MultipartUploadSession>> GetExpiredPendingAsync(
            DateTime utcNow,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Lists sessions by their persisted state.
        /// </summary>
        /// <param name="status">Lifecycle state to select.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The sessions matching the requested state.</returns>
        Task<IReadOnlyList<MultipartUploadSession>> GetByStatusAsync(
            MultipartUploadStatus status,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Updates the mutable fields of an existing multipart session.
        /// </summary>
        /// <param name="session">Multipart session carrying the state and layout to persist.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the session row was updated. Otherwise, false.</returns>
        Task<bool> UpdateAsync(
            MultipartUploadSession session,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Updates the recorded state and replaces the associated result or failure metadata.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="status">New lifecycle state.</param>
        /// <param name="errorCode">New failure code or null to clear the field.</param>
        /// <param name="errorMessage">New failure text or null to clear the field.</param>
        /// <param name="failedAtUtc">UTC failure time or null to clear the field.</param>
        /// <param name="completedAtUtc">UTC completion time or null to clear the field.</param>
        /// <param name="storedFileId">Completed object's identifier or null to clear the field.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the session row was updated. Otherwise, false.</returns>
        Task<bool> UpdateStatusAsync(
            Guid id,
            MultipartUploadStatus status,
            string? errorCode = null,
            string? errorMessage = null,
            DateTime? failedAtUtc = null,
            DateTime? completedAtUtc = null,
            Guid? storedFileId = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Records an update timestamp without replacing the rest of the session metadata.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="updatedUtc">New UTC update timestamp.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the session row was updated. Otherwise, false.</returns>
        Task<bool> TouchUpdatedAsync(
            Guid id,
            DateTime updatedUtc,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Deletes one session by its internal key.
        /// </summary>
        /// <param name="id">Internal identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if a session row was deleted. Otherwise, false.</returns>
        Task<bool> DeleteAsync(
            Guid id,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Deletes old terminal sessions while preserving retryable completion failures.
        /// </summary>
        /// <param name="cutoffUtc">UTC cutoff compared against the first available completion, failure, update, or creation timestamp.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The number of session records removed.</returns>
        Task<int> DeleteTerminalOlderThanAsync(
            DateTime cutoffUtc,
            CancellationToken cancellationToken = default);
    }

}
