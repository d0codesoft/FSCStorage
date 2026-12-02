// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.Data.Dto
{
    /// <summary>
    /// Identifies a setting and supplies its optional replacement value.
    /// </summary>
    public sealed class UpdateSystemSettingRequest
    {
        /// <summary>
        /// Gets or initializes the key of the setting to replace.
        /// </summary>
        public string Name { get; init; } = string.Empty;
        /// <summary>
        /// Gets or initializes the proposed textual value, when provided.
        /// </summary>
        public string? Value { get; init; }
    }
}
