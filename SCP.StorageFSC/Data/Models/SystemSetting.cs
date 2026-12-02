// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Data.Models
{
    /// <summary>
    /// Stores one named setting and its descriptive metadata.
    /// </summary>
    public sealed class SystemSetting : EntityBase
    {
        /// <summary>
        /// Gets or sets the setting key used for lookup.
        /// </summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the persisted textual representation of the setting.
        /// </summary>
        public string Value { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the description of how the setting affects the application.
        /// </summary>
        public string? Description { get; set; }
    }
}
