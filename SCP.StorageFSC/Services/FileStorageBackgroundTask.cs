// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.Services
{
    /// <summary>Identifies the storage operation persisted in the background task queue.</summary>
    public enum FileStorageBackgroundTaskType
    {
        /// <summary>Merge uploaded parts into the final stored file.</summary>
        MergeMultipartUpload = 0,
        /// <summary>Check recorded file metadata against storage and tenant references.</summary>
        CheckDatabaseConsistency = 1,
        /// <summary>Reclaim files retained by deleted tenants.</summary>
        CleanupDeletedTenantFiles = 2,
        /// <summary>Recalculate persisted storage usage for one tenant or all tenants.</summary>
        UpdateSizeTenantStorageUsage = 3
    }

    /// <summary>Carries the durable identity, operation, and target of a storage work item.</summary>
    /// <param name="TaskId">Unique identifier of the task.</param>
    /// <param name="Type">Storage operation to dispatch.</param>
    /// <param name="TenantId">Optional tenant limiting the scope of the task.</param>
    /// <param name="ValueId">Operation-specific identifier, or the empty GUID when unused.</param>
    /// <param name="CreatedAtUtc">UTC timestamp at which the task was created.</param>
    public sealed record FileStorageBackgroundTask(
        Guid TaskId,
        FileStorageBackgroundTaskType Type,
        Guid? TenantId,
        Guid ValueId,
        DateTime CreatedAtUtc)
    {
        /// <summary>Gets a human-readable task description that includes its target when applicable.</summary>
        public string Descr => Type switch
        {
            FileStorageBackgroundTaskType.MergeMultipartUpload => BuildMergeMultipartUploadDescr(ValueId),
            FileStorageBackgroundTaskType.CheckDatabaseConsistency => "Check file storage database consistency",
            FileStorageBackgroundTaskType.CleanupDeletedTenantFiles => "Cleanup deleted tenant files",
            FileStorageBackgroundTaskType.UpdateSizeTenantStorageUsage => BuildUpdateTenantStorageUsageDescr(TenantId),
            _ => $"Background task {Type}"
        };

        /// <summary>Creates a merge work item for one multipart upload.</summary>
        /// <param name="tenantId">Tenant that owns the upload.</param>
        /// <param name="uploadId">Multipart upload to merge.</param>
        /// <returns>A new merge task with the current UTC creation time.</returns>
        public static FileStorageBackgroundTask MergeMultipartUpload(Guid tenantId, Guid uploadId) =>
            new(Guid.CreateVersion7(), FileStorageBackgroundTaskType.MergeMultipartUpload, tenantId, uploadId, DateTime.UtcNow);

        /// <summary>Creates a global storage consistency work item.</summary>
        /// <returns>A new consistency check task.</returns>
        public static FileStorageBackgroundTask CheckDatabaseConsistency() =>
            new(Guid.CreateVersion7(), FileStorageBackgroundTaskType.CheckDatabaseConsistency, null, Guid.Empty, DateTime.UtcNow);

        /// <summary>Creates work to reclaim files from deleted tenants.</summary>
        /// <returns>A new deleted-tenant cleanup task.</returns>
        public static FileStorageBackgroundTask CleanupDeletedTenantFiles() =>
            new(Guid.CreateVersion7(), FileStorageBackgroundTaskType.CleanupDeletedTenantFiles, null, Guid.Empty, DateTime.UtcNow);

        /// <summary>Creates work to recalculate tenant storage usage.</summary>
        /// <param name="tenantId">Tenant to recalculate, or null to process all tenants.</param>
        /// <returns>A new storage usage recalculation task.</returns>
        public static FileStorageBackgroundTask UpdateSizeTenantStorageUsage(Guid? tenantId = null) =>
            new(Guid.CreateVersion7(), FileStorageBackgroundTaskType.UpdateSizeTenantStorageUsage, tenantId, Guid.Empty, DateTime.UtcNow);

        /// <summary>Formats the merge task description for display.</summary>
        /// <param name="uploadId">Multipart upload identifier, or the empty GUID for a generic description.</param>
        /// <returns>Description of the merge task.</returns>
        private static string BuildMergeMultipartUploadDescr(Guid uploadId)
        {
            return uploadId == Guid.Empty
                ? "Merge multipart upload"
                : $"Merge multipart upload {uploadId}";
        }

        /// <summary>Formats the tenant usage task description for display.</summary>
        /// <param name="tenantId">Tenant identifier, or null for the global operation.</param>
        /// <returns>Description of the usage recalculation task.</returns>
        private static string BuildUpdateTenantStorageUsageDescr(Guid? tenantId)
        {
            return tenantId.HasValue
                ? $"Update tenant storage usage for {tenantId.Value}"
                : "Update tenant storage usage";
        }
    }
}
