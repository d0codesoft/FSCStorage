// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Data.Dto
{
    using SCP.StorageFSC.Data.Models;

    /// <summary>
    /// Describes a file identified by its public tenant and file identifiers.
    /// </summary>
    public sealed class TenantFileInfo
    {
        /// <summary>
        /// Gets or sets the public identifier of the owning tenant.
        /// </summary>
        public Guid TenantGuid { get; set; }
        /// <summary>
        /// Gets or sets the public identifier of the tenant file.
        /// </summary>
        public Guid FileGuid { get; set; }
        /// <summary>
        /// Gets or sets the name associated with the tenant file.
        /// </summary>
        public string FileName { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the size of the backing file in bytes.
        /// </summary>
        public long FileSize { get; set; }
        /// <summary>
        /// Gets or sets the SHA-256 digest recorded for the backing content.
        /// </summary>
        public string Sha256 { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the CRC-32 checksum recorded for the backing content.
        /// </summary>
        public string Crc32 { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the recorded media type, when available.
        /// </summary>
        public string? ContentType { get; set; }
        /// <summary>
        /// Gets or sets the recorded compression state of the backing object.
        /// </summary>
        public FilestoreStateCompress FilestoreStateCompress { get; set; }
        /// <summary>
        /// Gets or sets the UTC time when the tenant file association was created.
        /// </summary>
        public DateTime CreatedUtc { get; set; }
    }
}
