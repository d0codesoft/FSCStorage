// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Data.Dto
{
    /// <summary>
    /// Summarizes physical storage objects, logical tenant links, and tenant usage.
    /// </summary>
    public sealed class StorageStatisticsDto
    {
        /// <summary>
        /// Gets or sets the total registered bytes for undeleted physical objects.
        /// </summary>
        public long UsedBytes { get; set; }
        /// <summary>
        /// Gets or sets the number of undeleted backing storage objects.
        /// </summary>
        public int StoredFileCount { get; set; }
        /// <summary>
        /// Gets or sets the number of active file links backed by undeleted objects.
        /// </summary>
        public int TenantFileCount { get; set; }
        /// <summary>
        /// Gets or sets the number of active tenants.
        /// </summary>
        public int TenantCount { get; set; }
        /// <summary>
        /// Gets or sets the largest active tenant links, ranked by backing object size and then creation time, both descending.
        /// </summary>
        public IReadOnlyList<LargestFileDto> LargestFiles { get; set; } = [];
        /// <summary>
        /// Gets or sets per-tenant usage ordered by used bytes, file count, and tenant name.
        /// </summary>
        public IReadOnlyList<TenantStorageStatisticsDto> Tenants { get; set; } = [];
    }

    /// <summary>
    /// Describes an active tenant file included in the largest-files ranking.
    /// </summary>
    public sealed class LargestFileDto
    {
        /// <summary>
        /// Gets or sets the public identifier of the tenant file.
        /// </summary>
        public Guid FileGuid { get; set; }
        /// <summary>
        /// Gets or sets the name associated with the tenant file.
        /// </summary>
        public string FileName { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the optional category assigned to the tenant file.
        /// </summary>
        public string? Category { get; set; }
        /// <summary>
        /// Gets or sets the optional identifier from the owning tenant's external system.
        /// </summary>
        public string? ExternalKey { get; set; }
        /// <summary>
        /// Gets or sets the internal identifier of the tenant.
        /// </summary>
        public Guid TenantId { get; set; }
        /// <summary>
        /// Gets or sets the public identifier of the owning tenant.
        /// </summary>
        public Guid TenantGuid { get; set; }
        /// <summary>
        /// Gets or sets the tenant's display name.
        /// </summary>
        public string TenantName { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the size of the backing file in bytes.
        /// </summary>
        public long FileSize { get; set; }
        /// <summary>
        /// Gets or sets the UTC time when the tenant file association was created.
        /// </summary>
        public DateTime CreatedUtc { get; set; }
    }

    /// <summary>
    /// Summarizes active file links and their registered bytes for one tenant.
    /// </summary>
    public sealed class TenantStorageStatisticsDto
    {
        /// <summary>
        /// Gets or sets the internal identifier of the tenant.
        /// </summary>
        public Guid TenantId { get; set; }
        /// <summary>
        /// Gets or sets the public identifier of the owning tenant.
        /// </summary>
        public Guid TenantGuid { get; set; }
        /// <summary>
        /// Gets or sets the tenant's display name.
        /// </summary>
        public string TenantName { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets whether the tenant is active.
        /// </summary>
        public bool IsActive { get; set; }
        /// <summary>
        /// Gets or sets the number of active tenant links backed by undeleted content.
        /// </summary>
        public int FileCount { get; set; }
        /// <summary>
        /// Gets or sets the sum of backing content bytes counted once for each active link.
        /// </summary>
        public long UsedBytes { get; set; }
    }
}
