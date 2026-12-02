// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Data.Dto
{
    using SCP.StorageFSC.Data.Models;

    

    /// <summary>
    /// Supplies the content and tenant file metadata for a single upload.
    /// </summary>
    public sealed class SaveFileRequest
    {
        /// <summary>
        /// Gets or sets the name supplied for the tenant file.
        /// </summary>
        public string FileName { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the caller-supplied media type, or null to use detection.
        /// </summary>
        public string? ContentType { get; set; }
        /// <summary>
        /// Gets or sets the optional category associated with the tenant file.
        /// </summary>
        public string? Category { get; set; }
        /// <summary>
        /// Gets or sets the optional tenant-scoped key used to resolve an existing file association.
        /// </summary>
        public string? ExternalKey { get; set; }
        /// <summary>
        /// Gets or sets the stream of bytes to stage when the request has no trusted artifact.
        /// </summary>
        public Stream Content { get; set; } = Stream.Null;
        // Set only by the server's admitted HTTP streaming adapter; never bind from a client.
        /// <summary>
        /// Gets or sets whether HTTP middleware already controls the transfer.
        /// </summary>
        internal bool IsHttpTransferControlled { get; set; }
        /// <summary>
        /// Gets or sets the verified staging artifact supplied by an internal upload adapter, or null when the service must perform staging.
        /// </summary>
        internal scp.filestorage.Common.StagedFile? TrustedStagedFile { get; set; }
    }

    /// <summary>
    /// Combines a tenant file association with metadata for its backing storage object.
    /// </summary>
    public sealed class StoredTenantFileDto
    {
        /// <summary>
        /// Gets or sets the internal identifier of the tenant's file association.
        /// </summary>
        public Guid TenantFileId { get; set; }
        /// <summary>
        /// Gets or sets the public identifier used to read or delete the tenant file.
        /// </summary>
        public Guid FileGuid { get; set; }
        /// <summary>
        /// Gets or sets the internal identifier of the owning tenant.
        /// </summary>
        public Guid TenantId { get; set; }
        /// <summary>
        /// Gets or sets the identifier of the backing storage object, which may be shared.
        /// </summary>
        public Guid StoredFileId { get; set; }
        /// <summary>
        /// Gets or sets the name associated with the tenant's file.
        /// </summary>
        public string FileName { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the optional business category assigned to the file.
        /// </summary>
        public string? Category { get; set; }
        /// <summary>
        /// Gets or sets the optional external identifier scoped to the owning tenant.
        /// </summary>
        public string? ExternalKey { get; set; }
        /// <summary>
        /// Gets or sets the media type recorded for the underlying content.
        /// </summary>
        public string? ContentType { get; set; }
        /// <summary>
        /// Gets or sets the compression status recorded for the backing storage object.
        /// </summary>
        public FilestoreStateCompress StateCompress { get; set; }
        /// <summary>
        /// Gets or sets the recorded size of the file in bytes.
        /// </summary>
        public long FileSize { get; set; }
        /// <summary>
        /// Gets or sets the SHA-256 digest of the stored content.
        /// </summary>
        public string Sha256 { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the CRC-32 checksum of the stored content.
        /// </summary>
        public string Crc32 { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the UTC time at which the tenant association was created.
        /// </summary>
        public DateTime CreatedUtc { get; set; }
    }

    /// <summary>
    /// Pairs tenant file metadata with an owned stream and disposes the stream when released.
    /// </summary>
    public sealed class FileContentResult : IAsyncDisposable
    {
        /// <summary>
        /// Gets or sets the tenant-specific metadata used to describe the streamed content.
        /// </summary>
        public StoredTenantFileDto File { get; set; } = new();
        /// <summary>
        /// Gets or sets the readable stream owned by the result.
        /// </summary>
        public Stream Content { get; set; } = Stream.Null;

        /// <summary>
        /// Disposes the owned content stream asynchronously.
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            await Content.DisposeAsync();
        }
    }
}
