// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Data.Models
{
    /// <summary>
    /// Preserves tenant identity after deletion and tracks deferred storage reclamation.
    /// </summary>
    public sealed class DeletedTenant : EntityBase
    {
        /// <summary>
        /// Gets or sets the deleted tenant's internal identifier.
        /// </summary>
        public Guid TenantId { get; set; }
        /// <summary>
        /// Gets or sets the deleted tenant owner's user identifier.
        /// </summary>
        public Guid UserId { get; set; }
        /// <summary>
        /// Gets or sets the deleted tenant's public identifier.
        /// </summary>
        public Guid TenantGuid { get; set; }
        /// <summary>
        /// Gets or sets the display name captured before tenant deletion.
        /// </summary>
        public string TenantName { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the UTC time at which the tenant was deleted.
        /// </summary>
        public DateTime DeletedUtc { get; set; }
        /// <summary>
        /// Gets or sets the UTC time at which reclamation completed, or null while cleanup is pending.
        /// </summary>
        public DateTime? CleanupCompletedUtc { get; set; }
    }
}
