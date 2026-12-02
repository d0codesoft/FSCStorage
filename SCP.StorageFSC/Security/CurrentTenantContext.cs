// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Security
{
    /// <summary>
    /// Represents the tenant and effective permissions resolved for an authenticated API token request.
    /// </summary>
    public sealed class CurrentTenantContext
    {
        /// <summary>
        /// Gets or sets the internal tenant identifier when a tenant has been resolved.
        /// </summary>
        public Guid? TenantId { get; set; }
        /// <summary>
        /// Gets or sets the public tenant identifier when a tenant has been resolved.
        /// </summary>
        public Guid? TenantGuid { get; set; }
        /// <summary>
        /// Gets or sets the resolved tenant's display name.
        /// </summary>
        public string TenantName { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the internal identifier of the authenticated token record.
        /// </summary>
        public Guid TokenId { get; set; }
        /// <summary>
        /// Gets or sets the display name of the authenticated API token.
        /// </summary>
        public string TokenName { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets whether the authenticated token has administrative privileges.
        /// </summary>
        public bool IsAdmin { get; set; }
        /// <summary>
        /// Gets or sets whether the request can read tenant files.
        /// </summary>
        public bool CanRead { get; set; }
        /// <summary>
        /// Gets or sets whether the request can write tenant files.
        /// </summary>
        public bool CanWrite { get; set; }
        /// <summary>
        /// Gets or sets whether the request can delete tenant files.
        /// </summary>
        public bool CanDelete { get; set; }
    }
}
