// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Models;

namespace SCP.StorageFSC.Data.Repositories
{
    /// <summary>
    /// Persists backing object metadata and its reference counts and deletion state.
    /// </summary>
    public interface IStoredFileRepository
    {
        /// <summary>
        /// Registers metadata for a backing storage object.
        /// </summary>
        /// <param name="file">The file object containing its content fingerprints, size, and storage path.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Internal identifier of the inserted object.</returns>
        Task<Guid> InsertAsync(StoredFile file, CancellationToken cancellationToken = default);
        /// <summary>
        /// Reads a backing object by internal identifier, including an object marked deleted.
        /// </summary>
        /// <param name="id">Internal database identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching object, or null when absent.</returns>
        Task<StoredFile?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
        /// <summary>
        /// Finds an undeleted backing object using its SHA-256 digest.
        /// </summary>
        /// <param name="sha256">SHA-256 digest recorded for the content.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching object, or null when absent.</returns>
        Task<StoredFile?> GetBySha256Async(string sha256, CancellationToken cancellationToken = default);
        /// <summary>
        /// Finds an undeleted backing object using both its content fingerprints.
        /// </summary>
        /// <param name="sha256">SHA-256 digest recorded for the content.</param>
        /// <param name="crc32">Recorded CRC-32 checksum to match.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching object, or null when absent.</returns>
        Task<StoredFile?> GetByHashesAsync(string sha256, string crc32, CancellationToken cancellationToken = default);
        /// <summary>
        /// Lists backing storage objects that are not marked deleted.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Undeleted objects ordered by internal identifier.</returns>
        Task<IReadOnlyList<StoredFile>> GetActiveAsync(CancellationToken cancellationToken = default);
        /// <summary>
        /// Increments the recorded reference count on an undeleted backing object.
        /// </summary>
        /// <param name="id">Internal database identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if an undeleted object was updated. Otherwise, false.</returns>
        Task<bool> IncrementReferenceCountAsync(Guid id, CancellationToken cancellationToken = default);
        /// <summary>
        /// Decrements the recorded reference count by one, keeping it at or above zero.
        /// </summary>
        /// <param name="id">Internal database identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if an undeleted object was updated. Otherwise, false.</returns>
        Task<bool> DecrementReferenceCountAsync(Guid id, CancellationToken cancellationToken = default);
        /// <summary>
        /// Decrements the recorded reference count by the supplied amount, keeping it at or above zero.
        /// </summary>
        /// <param name="id">Internal database identifier of the target record.</param>
        /// <param name="amount">Positive number of references to subtract.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if an undeleted object was updated. Otherwise, false.</returns>
        /// <exception cref="ArgumentOutOfRangeException">The amount is zero or negative.</exception>
        Task<bool> DecrementReferenceCountAsync(Guid id, int amount, CancellationToken cancellationToken = default);
        /// <summary>
        /// Lists undeleted objects whose recorded reference count is zero or below.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Candidate orphans ordered by internal identifier.</returns>
        Task<IReadOnlyList<StoredFile>> GetOrphanFilesAsync(CancellationToken cancellationToken = default);
        /// <summary>
        /// Records the supplied deletion time and sets the object's deletion flag.
        /// </summary>
        /// <param name="id">Internal database identifier of the target record.</param>
        /// <param name="deletedUtc">UTC time to record for the deletion.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if an object row was updated. Otherwise, false.</returns>
        Task<bool> MarkDeletedAsync(Guid id, DateTime deletedUtc, CancellationToken cancellationToken = default);
        /// <summary>
        /// Physically deletes the backing object's database row by identifier.
        /// </summary>
        /// <param name="id">Internal database identifier of the target record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if an object row was deleted. Otherwise, false.</returns>
        Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
    }
}
