// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Data.Dto
{
    /// <summary>
    /// Describes the stored value of a managed server setting.
    /// </summary>
    public sealed class SystemSettingDto
    {
        /// <summary>
        /// Gets or sets the persisted setting key.
        /// </summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the persisted textual value of the setting.
        /// </summary>
        public string Value { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the optional explanation of the setting's purpose.
        /// </summary>
        public string? Description { get; set; }
        /// <summary>
        /// Gets or sets the UTC time when the setting was created.
        /// </summary>
        public DateTime CreatedUtc { get; set; }
        /// <summary>
        /// Gets or sets the most recent UTC update when available.
        /// </summary>
        public DateTime? UpdatedUtc { get; set; }
    }

    /// <summary>
    /// Carries the proposed value for a single setting update request.
    /// </summary>
    public sealed class UpdateSystemSettingRequest
    {
        /// <summary>
        /// Gets or sets the proposed textual value for the setting selected by the endpoint.
        /// </summary>
        public string Value { get; set; } = string.Empty;
    }
}
