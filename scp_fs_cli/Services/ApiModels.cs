// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp_fs_cli.Infrastructure;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace scp_fs_cli.Services
{
    /// <summary>Reports the server limits required to choose an upload mode and part size.</summary>
    /// <param name="MinPartSizeBytes">The configured minimum multipart part size in bytes.</param>
    /// <param name="MaxPartSizeBytes">The configured maximum multipart part size in bytes.</param>
    /// <param name="MaxParts">Largest number of parts the server accepts for an upload session.</param>
    /// <param name="MaxSingleFileBytes">Largest file that may use the standard upload endpoint, in bytes.</param>
    public sealed record MultipartUploadCapabilities(
        [property: JsonPropertyName("minPartSizeBytes")] long MinPartSizeBytes,
        [property: JsonPropertyName("maxPartSizeBytes")] long MaxPartSizeBytes,
        [property: JsonPropertyName("maxParts")] int MaxParts,
        [property: JsonPropertyName("maxSingleFileBytes")] long MaxSingleFileBytes);

    /// <summary>Defines the expected content and part layout for a resumable upload.</summary>
    /// <param name="FileName">Original file name submitted with the file content.</param>
    /// <param name="FileSize">File content length in bytes.</param>
    /// <param name="ContentType">Media type associated with the file.</param>
    /// <param name="PartSize">Nominal part length in bytes, except for a potentially shorter final part.</param>
    /// <param name="ExpectedChecksumSha256">Optional SHA-256 digest the assembled content must match.</param>
    /// <param name="TenantId">Internal identifier of the tenant involved in the operation.</param>
    /// <param name="Metadata">Optional key-value data associated with the upload session.</param>
    /// <param name="ExpiresAtUtc">UTC time when the upload session stops accepting operations, if set.</param>
    public sealed record InitMultipartUploadRequest(
        [property: JsonPropertyName("fileName")] string FileName,
        [property: JsonPropertyName("fileSize")] long FileSize,
        [property: JsonPropertyName("contentType")] string ContentType,
        [property: JsonPropertyName("partSize")] long PartSize,
        [property: JsonPropertyName("expectedChecksumSha256")] string? ExpectedChecksumSha256,
        [property: JsonPropertyName("tenantId")] Guid TenantId,
        [property: JsonPropertyName("metadata")] Dictionary<string, string>? Metadata,
        [property: JsonPropertyName("expiresAtUtc")] DateTimeOffset? ExpiresAtUtc);

    /// <summary>Reports the server-assigned session, part count and expiration after initialization.</summary>
    /// <param name="UploadId">Identifier of the resumable upload session.</param>
    /// <param name="TenantId">Internal identifier of the tenant involved in the operation.</param>
    /// <param name="FileName">Original file name submitted with the file content.</param>
    /// <param name="FileSize">File content length in bytes.</param>
    /// <param name="PartSize">Nominal part length in bytes, except for a potentially shorter final part.</param>
    /// <param name="TotalParts">Number of numbered parts expected by the server.</param>
    /// <param name="Status">State or outcome assigned by the server to the operation.</param>
    /// <param name="CreatedAtUtc">UTC time when the server created the record.</param>
    /// <param name="ExpiresAtUtc">UTC time when the upload session stops accepting operations, if set.</param>
    public sealed record InitMultipartUploadResult(
        [property: JsonPropertyName("uploadId")] Guid UploadId,
        [property: JsonPropertyName("tenantId")] Guid TenantId,
        [property: JsonPropertyName("fileName")] string FileName,
        [property: JsonPropertyName("fileSize")] long FileSize,
        [property: JsonPropertyName("partSize")] long PartSize,
        [property: JsonPropertyName("totalParts")] int TotalParts,
        [property: JsonPropertyName("status")] MultipartUploadStatus Status,
        [property: JsonPropertyName("createdAtUtc")] DateTime CreatedAtUtc,
        [property: JsonPropertyName("expiresAtUtc")] DateTime? ExpiresAtUtc);

    /// <summary>Identifies the existing session to assemble.</summary>
    /// <param name="UploadId">Identifier of the resumable upload session.</param>
    public sealed record CompleteMultipartUploadRequest(
        [property: JsonPropertyName("uploadId")] Guid UploadId);

    /// <summary>Reports completion acceptance or the metadata of an already committed upload.</summary>
    /// <param name="UploadId">Identifier of the resumable upload session.</param>
    /// <param name="TenantId">Internal identifier of the tenant involved in the operation.</param>
    /// <param name="FileName">Original file name submitted with the file content.</param>
    /// <param name="FileSize">File content length in bytes.</param>
    /// <param name="ContentType">Media type associated with the file.</param>
    /// <param name="FinalChecksumSha256">SHA-256 digest of the assembled content, if already known.</param>
    /// <param name="PhysicalPath">Physical path field from the wire model, which may be omitted by the server.</param>
    /// <param name="RelativePath">Path relative to the server storage root when the API supplies one.</param>
    /// <param name="CompletedAtUtc">UTC completion time recorded by storage.</param>
    /// <param name="Status">State or outcome assigned by the server to the operation.</param>
    /// <param name="StoredFileId">Identifier of the physical content record after publication, if available.</param>
    public sealed record CompleteMultipartUploadResult(
        [property: JsonPropertyName("uploadId")] Guid UploadId,
        [property: JsonPropertyName("tenantId")] Guid TenantId,
        [property: JsonPropertyName("fileName")] string FileName,
        [property: JsonPropertyName("fileSize")] long FileSize,
        [property: JsonPropertyName("contentType")] string? ContentType,
        [property: JsonPropertyName("finalChecksumSha256")] string? FinalChecksumSha256,
        [property: JsonPropertyName("physicalPath")] string PhysicalPath,
        [property: JsonPropertyName("relativePath")] string RelativePath,
        [property: JsonPropertyName("completedAtUtc")] DateTime CompletedAtUtc,
        [property: JsonPropertyName("status")] MultipartUploadStatus Status,
        [property: JsonPropertyName("storedFileId")] Guid? StoredFileId)
    {
        /// <summary>Gets the public identifier used to access the file through the tenant API.</summary>
        [JsonPropertyName("fileGuid")]
        public Guid? FileGuid { get; init; }
    }

    /// <summary>Describes multipart progress, terminal state and completion recovery information.</summary>
    /// <param name="UploadId">Identifier of the resumable upload session.</param>
    /// <param name="TenantId">Internal identifier of the tenant involved in the operation.</param>
    /// <param name="FileName">Original file name submitted with the file content.</param>
    /// <param name="NormalizedFileName">File name normalized by the server for storage processing.</param>
    /// <param name="Extension">Extension retained for the file derived from the uploaded name.</param>
    /// <param name="ContentType">Media type associated with the file.</param>
    /// <param name="TotalFileSize">Expected byte length of the completed file.</param>
    /// <param name="PartSize">Nominal part length in bytes, except for a potentially shorter final part.</param>
    /// <param name="TotalParts">Number of numbered parts expected by the server.</param>
    /// <param name="UploadedPartCount">Number of multipart part records already registered.</param>
    /// <param name="UploadedParts">Part numbers already registered for the session.</param>
    /// <param name="Status">State or outcome assigned by the server to the operation.</param>
    /// <param name="FinalChecksumSha256">SHA-256 digest of the assembled content, if already known.</param>
    /// <param name="RelativePath">Path relative to the server storage root when the API supplies one.</param>
    /// <param name="PhysicalPath">Physical path field from the wire model, which may be omitted by the server.</param>
    /// <param name="ErrorCode">The machine-readable server error code, when present.</param>
    /// <param name="ErrorMessage">Server-supplied explanation of the operation failure, if present.</param>
    /// <param name="TempStoragePrefix">Temporary storage prefix from the wire contract, which may be omitted by the server.</param>
    /// <param name="CreatedAtUtc">UTC time when the server created the record.</param>
    /// <param name="UpdatedAtUtc">UTC time when the server last changed the session state, when supplied.</param>
    /// <param name="CompletedAtUtc">UTC completion time recorded by storage.</param>
    /// <param name="ExpiresAtUtc">UTC time when the upload session stops accepting operations, if set.</param>
    /// <param name="StoredFileId">Identifier of the physical content record after publication, if available.</param>
    public sealed record MultipartUploadStatusResult(
        [property: JsonPropertyName("uploadId")] Guid UploadId,
        [property: JsonPropertyName("tenantId")] Guid TenantId,
        [property: JsonPropertyName("fileName")] string FileName,
        [property: JsonPropertyName("normalizedFileName")] string NormalizedFileName,
        [property: JsonPropertyName("extension")] string Extension,
        [property: JsonPropertyName("contentType")] string? ContentType,
        [property: JsonPropertyName("totalFileSize")] long TotalFileSize,
        [property: JsonPropertyName("partSize")] long PartSize,
        [property: JsonPropertyName("totalParts")] int TotalParts,
        [property: JsonPropertyName("uploadedPartCount")] int UploadedPartCount,
        [property: JsonPropertyName("uploadedParts")] IReadOnlyList<int> UploadedParts,
        [property: JsonPropertyName("status")] MultipartUploadStatus Status,
        [property: JsonPropertyName("finalChecksumSha256")] string? FinalChecksumSha256,
        [property: JsonPropertyName("relativePath")] string RelativePath,
        [property: JsonPropertyName("physicalPath")] string PhysicalPath,
        [property: JsonPropertyName("errorCode")] string? ErrorCode,
        [property: JsonPropertyName("errorMessage")] string? ErrorMessage,
        [property: JsonPropertyName("tempStoragePrefix")] string TempStoragePrefix,
        [property: JsonPropertyName("createdAtUtc")] DateTime CreatedAtUtc,
        [property: JsonPropertyName("updatedAtUtc")] DateTime? UpdatedAtUtc,
        [property: JsonPropertyName("completedAtUtc")] DateTime? CompletedAtUtc,
        [property: JsonPropertyName("expiresAtUtc")] DateTime? ExpiresAtUtc,
        [property: JsonPropertyName("storedFileId")] Guid? StoredFileId)
    {
        /// <summary>Gets the public identifier used to access the file through the tenant API.</summary>
        [JsonPropertyName("fileGuid")]
        public Guid? FileGuid { get; init; }
        /// <summary>Gets whether the server reports that completion of this failed session can be requested again.</summary>
        [JsonPropertyName("canRetryCompletion")]
        public bool CanRetryCompletion { get; init; }
    }

    /// <summary>Confirms which part was stored and its verified metadata.</summary>
    /// <param name="UploadId">Identifier of the resumable upload session.</param>
    /// <param name="PartNumber">One-based index of the part within its multipart session.</param>
    /// <param name="OffsetBytes">Starting byte offset of the part within the logical file.</param>
    /// <param name="SizeInBytes">Actual content length associated with the part, in bytes.</param>
    /// <param name="StorageKey">Temporary storage key from the wire contract, if supplied.</param>
    /// <param name="ChecksumSha256">SHA-256 checksum associated with the uploaded part content.</param>
    /// <param name="Status">State or outcome assigned by the server to the operation.</param>
    /// <param name="UploadedAtUtc">UTC time when the server registered the uploaded part.</param>
    public sealed record UploadMultipartPartResult(
        [property: JsonPropertyName("uploadId")] Guid UploadId,
        [property: JsonPropertyName("partNumber")] int PartNumber,
        [property: JsonPropertyName("offsetBytes")] long OffsetBytes,
        [property: JsonPropertyName("sizeInBytes")] long SizeInBytes,
        [property: JsonPropertyName("storageKey")] string StorageKey,
        [property: JsonPropertyName("checksumSha256")] string? ChecksumSha256,
        [property: JsonPropertyName("status")] MultipartUploadPartStatus Status,
        [property: JsonPropertyName("uploadedAtUtc")] DateTime? UploadedAtUtc);

    /// <summary>Reports the result of requesting cancellation of a multipart session.</summary>
    /// <param name="UploadId">Identifier of the resumable upload session.</param>
    /// <param name="Status">State or outcome assigned by the server to the operation.</param>
    /// <param name="UpdatedAtUtc">UTC time when the server last changed the session state, when supplied.</param>
    public sealed record AbortMultipartUploadResult(
        [property: JsonPropertyName("uploadId")] Guid UploadId,
        [property: JsonPropertyName("status")] MultipartUploadStatus Status,
        [property: JsonPropertyName("updatedAtUtc")] DateTime UpdatedAtUtc);

    /// <summary>Defines the persisted lifecycle of a multipart session.</summary>
    public enum MultipartUploadStatus
    {
        /// <summary>The server has created the session and has not registered a part yet.</summary>
        Created = 0,
        /// <summary>The server is accepting parts for the session.</summary>
        Uploading = 1,
        /// <summary>The server has queued or started assembly and publication.</summary>
        Completing = 2,
        /// <summary>The assembled file has been committed.</summary>
        Completed = 3,
        /// <summary>The session has been cancelled and no longer accepts parts.</summary>
        Aborted = 4,
        /// <summary>The latest completion attempt failed.</summary>
        Failed = 5,
        /// <summary>The session reached its expiration time.</summary>
        Expired = 6
    }

    /// <summary>Identifies the verification state of an individual multipart part.</summary>
    public enum MultipartUploadPartStatus
    {
        /// <summary>Part content has not been registered as uploaded.</summary>
        Pending = 0,
        /// <summary>Part content has been uploaded to temporary storage.</summary>
        Uploaded = 1,
        /// <summary>Part content passed verification.</summary>
        Verified = 2,
        /// <summary>Part processing failed.</summary>
        Failed = 3
    }

    /// <summary>Reports whether a standard upload produced a stored tenant file.</summary>
    /// <param name="Success">Whether the server reports the operation succeeded.</param>
    /// <param name="Status">State or outcome assigned by the server to the operation.</param>
    /// <param name="ErrorCode">The machine-readable server error code, when present.</param>
    /// <param name="ErrorMessage">Server-supplied explanation of the operation failure, if present.</param>
    /// <param name="File">Returned logical file metadata when the save operation supplies it.</param>
    /// <param name="IsDeduplicated">Whether the save reused an existing physical content object.</param>
    /// <param name="AlreadyExistsForTenant">Whether a tenant record for the content was already present.</param>
    public sealed record SaveFileResult(
        [property: JsonPropertyName("success")] bool Success,
        [property: JsonPropertyName("status")] SaveFileStatus Status,
        [property: JsonPropertyName("errorCode")] string? ErrorCode,
        [property: JsonPropertyName("errorMessage")] string? ErrorMessage,
        [property: JsonPropertyName("file")] StoredTenantFileResult? File,
        [property: JsonPropertyName("isDeduplicated")] bool IsDeduplicated,
        [property: JsonPropertyName("alreadyExistsForTenant")] bool AlreadyExistsForTenant);

    /// <summary>Identifies the business outcome of a standard file save.</summary>
    public enum SaveFileStatus
    {
        /// <summary>The request produced a committed tenant file.</summary>
        Success = 0,
        /// <summary>The submitted upload did not pass validation.</summary>
        ValidationError = 1,
        /// <summary>The current identity lacks permission for the operation.</summary>
        AccessDenied = 2,
        /// <summary>File storage could not complete the operation.</summary>
        StorageFailed = 3,
        /// <summary>The metadata write could not complete.</summary>
        DatabaseFailed = 4,
        /// <summary>The operation reported a duplicate file for the current tenant.</summary>
        DuplicateFile = 5,
        /// <summary>The file is already represented by an existing tenant record.</summary>
        AlreadyExists = 6
    }

    /// <summary>Represents the logical tenant file and content metadata returned after publication.</summary>
    /// <param name="TenantFileId">The internal identifier of the logical file record.</param>
    /// <param name="FileGuid">Public file identifier used for reads and deletes after publication.</param>
    /// <param name="TenantId">Internal identifier of the tenant involved in the operation.</param>
    /// <param name="StoredFileId">Identifier of the physical content record after publication, if available.</param>
    /// <param name="FileName">Original file name submitted with the file content.</param>
    /// <param name="Category">The optional category associated with the logical file.</param>
    /// <param name="ExternalKey">The optional caller-defined key scoped to the tenant.</param>
    /// <param name="ContentType">Media type associated with the file.</param>
    /// <param name="FilestoreStateCompress">The compression state recorded for the stored content.</param>
    /// <param name="FileSize">File content length in bytes.</param>
    /// <param name="Sha256">The SHA-256 digest associated with the stored content.</param>
    /// <param name="Crc32">The CRC32 checksum recorded for the stored content.</param>
    /// <param name="CreatedUtc">The UTC creation time returned for the entity.</param>
    public sealed record StoredTenantFileResult(
        [property: JsonPropertyName("tenantFileId")] Guid TenantFileId,
        [property: JsonPropertyName("fileGuid")] Guid FileGuid,
        [property: JsonPropertyName("tenantId")] Guid TenantId,
        [property: JsonPropertyName("storedFileId")] Guid StoredFileId,
        [property: JsonPropertyName("fileName")] string FileName,
        [property: JsonPropertyName("category")] string? Category,
        [property: JsonPropertyName("externalKey")] string? ExternalKey,
        [property: JsonPropertyName("contentType")] string? ContentType,
        [property: JsonPropertyName("stateCompress")] FilestoreStateCompress FilestoreStateCompress,
        [property: JsonPropertyName("fileSize")] long FileSize,
        [property: JsonPropertyName("sha256")] string Sha256,
        [property: JsonPropertyName("crc32")] string Crc32,
        [property: JsonPropertyName("createdUtc")] DateTime CreatedUtc);

    /// <summary>Represents the server's compression metadata for a stored file.</summary>
    public enum FilestoreStateCompress
    {
        /// <summary>The storage record marks the content as not requiring compression.</summary>
        NoCompressionNeeded = 0,
        /// <summary>The storage record marks the content as eligible for compression.</summary>
        CanBeCompressed = 1,
        /// <summary>The storage record marks the content as compressed.</summary>
        Compressed = 2
    }

    /// <summary>Produces indented representations of the storage API wire models for diagnostic output.</summary>
    public static class ApiModelDisplayExtensions
    {
        /// <summary>Serializes the wire model using the CLI's indented display options.</summary>
        /// <param name="value">Storage API model to serialize for console output.</param>
        /// <typeparam name="T">Type of the JSON payload or response represented by the operation.</typeparam>
        /// <returns>Indented JSON representation of the wire model.</returns>
        public static string ToDisplayJson<T>(this T value)
        {
            return JsonSerializer.Serialize(value, JsonOptions.Pretty);
        }
    }
}
