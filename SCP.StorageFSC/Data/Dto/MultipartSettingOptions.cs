// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.Data.Dto
{
    /// <summary>
    /// Holds the nominal part-size limits applied during multipart initialization.
    /// </summary>
    public sealed class MultipartSettingOptions
    {
        /// <summary>
        /// Gets or sets the configured minimum nominal part size in bytes.
        /// </summary>
        public long MinPartSizeBytes { get; set; } = 5 * 1024 * 1024;
        /// <summary>
        /// Gets or sets the configured maximum nominal part size in bytes.
        /// </summary>
        public long MaxPartSizeBytes { get; set; } = 100 * 1024 * 1024;
    }
}
