// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Security;
using scp.filestorage.Security;

namespace SCP.StorageFSC.Services;

/// <summary>
/// Validates and persists revisions of transfer settings and coordinates their application to the running server.
/// </summary>
/// <param name="repository">Repository that reads and atomically saves revisioned setting snapshots.</param>
/// <param name="currentTenantAccessor">Accessor for administrator access through a resolved tenant token.</param>
/// <param name="coordinator">Coordinator that validates and publishes snapshots to runtime components.</param>
/// <param name="httpContextAccessor">Optional accessor for checking administrative web sessions.</param>
public sealed class SystemSettingsService(ISystemSettingRepository repository, ICurrentTenantAccessor currentTenantAccessor,
    FileTransferSettingsCoordinator coordinator, IHttpContextAccessor? httpContextAccessor = null) : ISystemSettingsService
{
    /// <summary>
    /// Persisted settings key for the concurrent upload ceiling.
    /// </summary>
    public const string MaxConcurrentUploadsName = "FileTransferLimiter.MaxConcurrentUploads";
    /// <summary>
    /// Persisted settings key for the concurrent download ceiling.
    /// </summary>
    public const string MaxConcurrentDownloadsName = "FileTransferLimiter.MaxConcurrentDownloads";
    /// <summary>
    /// Persisted settings key for the upload throughput limit in bytes per second.
    /// </summary>
    public const string UploadBytesPerSecondName = "FileTransferLimiter.UploadBytesPerSecond";
    /// <summary>
    /// Persisted settings key for the download throughput limit in bytes per second.
    /// </summary>
    public const string DownloadBytesPerSecondName = "FileTransferLimiter.DownloadBytesPerSecond";
    /// <summary>
    /// Persisted settings key for the minimum nominal multipart part size in bytes.
    /// </summary>
    public const string MultipartMinPartSizeBytesName = "MultipartSetting.MinPartSizeBytes";
    /// <summary>
    /// Persisted settings key for the maximum nominal multipart part size in bytes.
    /// </summary>
    public const string MultipartMaxPartSizeBytesName = "MultipartSetting.MaxPartSizeBytes";
    /// <summary>
    /// Persisted settings key for whether scheduled storage cleanup runs.
    /// </summary>
    public const string CleanupEnabledName = "FileStorageCleanup.Enabled";
    /// <summary>
    /// Persisted settings key for completed-task retention in days.
    /// </summary>
    public const string CleanupCompletedTaskRetentionDaysName = "FileStorageCleanup.CompletedTaskRetentionDays";
    /// <summary>
    /// Persisted settings key for multipart session retention in days.
    /// </summary>
    public const string CleanupMultipartUploadSessionRetentionDaysName = "FileStorageCleanup.MultipartUploadSessionRetentionDays";
    /// <summary>
    /// Persisted settings key for the delay before scheduled cleanup first runs.
    /// </summary>
    public const string CleanupInitialDelayName = "FileStorageCleanup.InitialDelay";
    /// <summary>
    /// Persisted settings key for the delay between scheduled cleanup runs.
    /// </summary>
    public const string CleanupIntervalName = "FileStorageCleanup.Interval";
    /// <summary>
    /// Persisted settings key for the default runtime minimum log level.
    /// </summary>
    public const string LoggingLogLevelDefaultName = "Logging.LogLevel.Default";

    /// <inheritdoc />
    public async Task<IReadOnlyList<SystemSettingDto>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        DemandAdministrator();
        var snapshot = await repository.GetSnapshotAsync(cancellationToken);
        await coordinator.ApplyAsync(snapshot, cancellationToken);
        return snapshot.Settings.Where(setting => FileTransferSettingsPolicy.IsManaged(setting.Name)).Select(Map).ToArray();
    }

    /// <inheritdoc />
    public async Task<SystemSettingDto?> GetByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        DemandAdministrator();
        if (!FileTransferSettingsPolicy.IsManaged(name)) return null;
        return (await GetAllAsync(cancellationToken)).FirstOrDefault(setting => setting.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <inheritdoc />
    public Task<SystemSettingDto> UpdateAsync(string name, UpdateSystemSettingRequest request, CancellationToken cancellationToken = default)
    {
        DemandAdministrator();
        ArgumentNullException.ThrowIfNull(request);
        if (!FileTransferSettingsPolicy.IsManaged(name)) throw new ArgumentException($"Unknown system setting '{name}'.", nameof(name));
        throw new ArgumentException("Managed settings must be saved together through /ui-api/settings/file-transfer with an expected revision.");
    }

    /// <inheritdoc />
    public async Task<FileTransferSettingsResponse> GetFileTransferSettingsAsync(CancellationToken cancellationToken = default)
    {
        DemandAdministrator();
        return await ReconcileRuntimeSettingsAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<FileTransferSettingsResponse> UpdateFileTransferSettingsAsync(FileTransferSettingsUpdateRequest request, CancellationToken cancellationToken = default)
    {
        DemandAdministrator();
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegative(request.ExpectedRevision);
        var settings = FileTransferSettingsPolicy.Validate(request.Settings);
        var snapshot = await repository.SaveSnapshotAsync(request.ExpectedRevision, FileTransferSettingsPolicy.ToSettings(settings), cancellationToken);
        // After commit, publication must survive cancellation of the submitting HTTP request.
        var response = await coordinator.ApplyAsync(snapshot, CancellationToken.None);
        if (response.Status != "Applied") throw new SettingsPublicationException(response);
        return response;
    }

    /// <inheritdoc />
    public async Task<FileTransferSettingsResponse> ReconcileRuntimeSettingsAsync(CancellationToken cancellationToken = default) =>
        await coordinator.ApplyAsync(await repository.GetSnapshotAsync(cancellationToken), cancellationToken);

    /// <inheritdoc />
    public async Task LoadFileTransferLimiterSettingsAsync(CancellationToken cancellationToken = default)
    {
        var response = await ReconcileRuntimeSettingsAsync(cancellationToken);
        if (response.Status != "Applied") throw new SettingsPublicationException(response);
    }

    /// <summary>
    /// Allows an administrative token or an authenticated web session in the Admin role.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">Neither administrator authentication path applies to the request.</exception>
    private void DemandAdministrator()
    {
        if (currentTenantAccessor.Current?.IsAdmin == true) return;
        var principal = httpContextAccessor?.HttpContext?.User;
        if (principal?.Identity?.IsAuthenticated == true && principal.FindFirst("auth_type")?.Value == AuthType.WebApp && principal.IsInRole("Admin")) return;
        throw new UnauthorizedAccessException("Administrator access is required.");
    }

    /// <summary>
    /// Maps persisted setting metadata into the settings API response.
    /// </summary>
    /// <param name="setting">Persisted setting to project.</param>
    /// <returns>The setting's name, value, description, and timestamps.</returns>
    private static SystemSettingDto Map(SystemSetting setting) => new()
    {
        Name = setting.Name, Value = setting.Value, Description = setting.Description,
        CreatedUtc = setting.CreatedUtc, UpdatedUtc = setting.UpdatedUtc
    };
}
