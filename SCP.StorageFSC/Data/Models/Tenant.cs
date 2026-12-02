// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Data.Models
{
    /// <summary>
    /// System tenant.
    /// </summary>
    public sealed class Tenant : EntityBase
    {
        /// <summary>
        /// Id owner user of the tenant. This is the user who created the tenant and has full control over it.
        /// </summary>
        public Guid UserId { get; set; }

        /// <summary>
        /// External tenant GUID identifier passed through the API.
        /// </summary>
        public Guid ExternalTenantId { get; set; }

        /// <summary>
        /// Tenant code/name.
        /// </summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Tenant active flag.
        /// </summary>
        public bool IsActive { get; set; }

        /// <summary>
        /// Total size of the tenant's storage usage in bytes.
        /// </summary>
        public long TotalSizeBytes { get; set; }
    }
}
