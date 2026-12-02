// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.Services
{
    /// <summary>Configures cleanup scheduling and retention for storage maintenance records.</summary>
    public sealed class FileStorageCleanupOptions
    {
        /// <summary>Gets or sets whether the periodic cleanup worker runs cleanup passes. Defaults to true.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>Gets or sets the number of days to retain completed storage tasks. Defaults to thirty days.</summary>
        public int CompletedTaskRetentionDays { get; set; } = 30;

        /// <summary>Gets or sets the number of days to retain terminal multipart sessions. Defaults to thirty days.</summary>
        public int MultipartUploadSessionRetentionDays { get; set; } = 30;

        /// <summary>Gets or sets the delay before the first cleanup pass. Defaults to five minutes.</summary>
        public TimeSpan InitialDelay { get; set; } = TimeSpan.FromMinutes(5);

        /// <summary>Gets or sets the interval between cleanup passes. Defaults to one day.</summary>
        public TimeSpan Interval { get; set; } = TimeSpan.FromDays(1);
    }
}
