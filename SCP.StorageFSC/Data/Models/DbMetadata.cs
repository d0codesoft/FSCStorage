// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Data.Models
{
    /// <summary>
    /// Records the version and name of an installed database schema.
    /// </summary>
    public sealed class DbMetadata : EntityBase
    {
        /// <summary>
        /// Gets or sets the numeric schema migration version.
        /// </summary>
        public int SchemaVersion { get; set; }
        /// <summary>
        /// Gets or sets the schema migration name.
        /// </summary>
        public string SchemaName { get; set; } = string.Empty;
    }
}
