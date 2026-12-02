// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.Data.Dto
{
    /// <summary>
    /// Describes a setting and exposes metadata for clients that present it.
    /// </summary>
    public sealed class SystemSettingDto
    {
        /// <summary>
        /// Gets or initializes the persisted setting key.
        /// </summary>
        public string Name { get; init; } = string.Empty;
        /// <summary>
        /// Gets or initializes the setting's optional textual value.
        /// </summary>
        public string? Value { get; init; }
        /// <summary>
        /// Gets or initializes the expected type name for interpreting the value.
        /// </summary>
        public string ValueType { get; init; } = "string";
        /// <summary>
        /// Gets or initializes the optional explanation of the setting's purpose.
        /// </summary>
        public string? Description { get; init; }
        /// <summary>
        /// Gets or initializes whether the setting is marked as sensitive.
        /// </summary>
        public bool IsSecret { get; init; }
        /// <summary>
        /// Gets or initializes whether a restart is required to apply changes.
        /// </summary>
        public bool RequiresRestart { get; init; }
        /// <summary>
        /// Gets or initializes the UTC time when the setting was created.
        /// </summary>
        public DateTime CreatedUtc { get; init; }
        /// <summary>
        /// Gets or initializes the most recent UTC update when available.
        /// </summary>
        public DateTime? UpdatedUtc { get; init; }
    }
}
