// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Models;

namespace scp.filestorage.Data.Models
{
    /// <summary>
    /// Associates a key-value metadata entry with a physical storage object.
    /// </summary>
    public sealed class StoredFileMetadata : EntityBase
    {
        /// <summary>
        /// Gets or sets the identifier of the stored object this entry describes.
        /// </summary>
        public Guid StoredFileId { get; set; }
        /// <summary>
        /// Gets or sets the metadata key within the stored object.
        /// </summary>
        public string Key { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the value stored under the metadata key.
        /// </summary>
        public string Value { get; set; } = string.Empty;
    }
}