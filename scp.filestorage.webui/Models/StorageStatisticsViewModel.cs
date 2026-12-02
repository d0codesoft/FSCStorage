// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.webui.Models
{
    /// <summary>Aggregates server-wide file counts, space use and tenant storage details for the dashboard.</summary>
    public sealed class StorageStatisticsViewModel
    {
        /// <summary>Gets or sets the byte total used by the associated storage statistics scope.</summary>
        public long UsedBytes { get; set; }
        /// <summary>Gets or sets the count of physical content objects recorded by storage.</summary>
        public int StoredFileCount { get; set; }
        /// <summary>Gets or sets the count of logical file records across tenants.</summary>
        public int TenantFileCount { get; set; }
        /// <summary>Gets or sets the number of tenants included in the summary.</summary>
        public int TenantCount { get; set; }
        /// <summary>Gets or sets the largest file rows returned for dashboard display.</summary>
        public IReadOnlyList<LargestFileViewModel> LargestFiles { get; set; } = [];
        /// <summary>Gets or sets the tenant records associated with the current result.</summary>
        public IReadOnlyList<TenantStorageStatisticsViewModel> Tenants { get; set; } = [];
    }

    /// <summary>Describes a file in the dashboard's largest-file list.</summary>
    public sealed class LargestFileViewModel
    {
        /// <summary>Gets or sets the public identifier used to access the file through the tenant API.</summary>
        public Guid FileGuid { get; set; }
        /// <summary>Gets or sets the original file name displayed to the user.</summary>
        public string FileName { get; set; } = string.Empty;
        /// <summary>Gets or sets the optional category associated with the logical file.</summary>
        public string? Category { get; set; }
        /// <summary>Gets or sets the optional caller-defined key scoped to the tenant.</summary>
        public string? ExternalKey { get; set; }
        /// <summary>Gets or sets the internal tenant identifier used for administration.</summary>
        public Guid TenantId { get; set; }
        /// <summary>Gets or sets the externally visible tenant identifier used by file clients.</summary>
        public Guid TenantGuid { get; set; }
        /// <summary>Gets or sets the tenant name shown in the dashboard and forms.</summary>
        public string TenantName { get; set; } = string.Empty;
        /// <summary>Gets or sets the logical content length in bytes.</summary>
        public long FileSize { get; set; }
        /// <summary>Gets or sets the UTC creation time returned for the entity.</summary>
        public DateTime CreatedUtc { get; set; }
    }

    /// <summary>Summarizes file counts and logical storage use for one tenant.</summary>
    public sealed class TenantStorageStatisticsViewModel
    {
        /// <summary>Gets or sets the internal tenant identifier used for administration.</summary>
        public Guid TenantId { get; set; }
        /// <summary>Gets or sets the externally visible tenant identifier used by file clients.</summary>
        public Guid TenantGuid { get; set; }
        /// <summary>Gets or sets the tenant name shown in the dashboard and forms.</summary>
        public string TenantName { get; set; } = string.Empty;
        /// <summary>Gets or sets whether the represented account, tenant or credential is active.</summary>
        public bool IsActive { get; set; }
        /// <summary>Gets or sets the number of logical files in the corresponding tenant.</summary>
        public int FileCount { get; set; }
        /// <summary>Gets or sets the byte total used by the associated storage statistics scope.</summary>
        public long UsedBytes { get; set; }
    }
}
