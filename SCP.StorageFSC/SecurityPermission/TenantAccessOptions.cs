// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.SecurityPermission
{
    /// <summary>
    /// Carries the authorization mode, required permission, and tenant route parameter names for an action.
    /// </summary>
    public sealed class TenantAccessOptions
    {
        /// <summary>
        /// Gets or sets the authorization mode applied to the action.
        /// </summary>
        public TenantAccessMode AccessMode { get; set; }
        /// <summary>
        /// Gets or sets the additional operation permission required by the action.
        /// </summary>
        public TenantPermission RequiredPermission { get; set; } = TenantPermission.None;
        /// <summary>
        /// Gets or sets the parameter supplying the internal tenant identifier, or null when omitted.
        /// </summary>
        public string? RouteParameterName { get; set; }
        /// <summary>
        /// Gets or sets the parameter supplying the public tenant identifier when no internal identifier parameter is configured.
        /// </summary>
        public string? RouteParameterGuidName { get; set; }
    }
}
