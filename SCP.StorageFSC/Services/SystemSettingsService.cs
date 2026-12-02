using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Security;
using scp.filestorage.Security;

namespace SCP.StorageFSC.Services;

public sealed class SystemSettingsService(ISystemSettingRepository repository, ICurrentTenantAccessor currentTenantAccessor,
    FileTransferSettingsCoordinator coordinator, IHttpContextAccessor? httpContextAccessor = null) : ISystemSettingsService
{
    public const string MaxConcurrentUploadsName = "FileTransferLimiter.MaxConcurrentUploads";
    public const string MaxConcurrentDownloadsName = "FileTransferLimiter.MaxConcurrentDownloads";
    public const string UploadBytesPerSecondName = "FileTransferLimiter.UploadBytesPerSecond";
    public const string DownloadBytesPerSecondName = "FileTransferLimiter.DownloadBytesPerSecond";
    public const string MultipartMinPartSizeBytesName = "MultipartSetting.MinPartSizeBytes";
    public const string MultipartMaxPartSizeBytesName = "MultipartSetting.MaxPartSizeBytes";
    public const string CleanupEnabledName = "FileStorageCleanup.Enabled";
    public const string CleanupCompletedTaskRetentionDaysName = "FileStorageCleanup.CompletedTaskRetentionDays";
    public const string CleanupMultipartUploadSessionRetentionDaysName = "FileStorageCleanup.MultipartUploadSessionRetentionDays";
    public const string CleanupInitialDelayName = "FileStorageCleanup.InitialDelay";
    public const string CleanupIntervalName = "FileStorageCleanup.Interval";
    public const string LoggingLogLevelDefaultName = "Logging.LogLevel.Default";

    public async Task<IReadOnlyList<SystemSettingDto>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        DemandAdministrator();
        var snapshot = await repository.GetSnapshotAsync(cancellationToken);
        await coordinator.ApplyAsync(snapshot, cancellationToken);
        return snapshot.Settings.Where(setting => FileTransferSettingsPolicy.IsManaged(setting.Name)).Select(Map).ToArray();
    }

    public async Task<SystemSettingDto?> GetByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        DemandAdministrator();
        if (!FileTransferSettingsPolicy.IsManaged(name)) return null;
        return (await GetAllAsync(cancellationToken)).FirstOrDefault(setting => setting.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    public Task<SystemSettingDto> UpdateAsync(string name, UpdateSystemSettingRequest request, CancellationToken cancellationToken = default)
    {
        DemandAdministrator();
        ArgumentNullException.ThrowIfNull(request);
        if (!FileTransferSettingsPolicy.IsManaged(name)) throw new ArgumentException($"Unknown system setting '{name}'.", nameof(name));
        throw new ArgumentException("Managed settings must be saved together through /ui-api/settings/file-transfer with an expected revision.");
    }

    public async Task<FileTransferSettingsResponse> GetFileTransferSettingsAsync(CancellationToken cancellationToken = default)
    {
        DemandAdministrator();
        return await ReconcileRuntimeSettingsAsync(cancellationToken);
    }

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

    public async Task<FileTransferSettingsResponse> ReconcileRuntimeSettingsAsync(CancellationToken cancellationToken = default) =>
        await coordinator.ApplyAsync(await repository.GetSnapshotAsync(cancellationToken), cancellationToken);

    public async Task LoadFileTransferLimiterSettingsAsync(CancellationToken cancellationToken = default)
    {
        var response = await ReconcileRuntimeSettingsAsync(cancellationToken);
        if (response.Status != "Applied") throw new SettingsPublicationException(response);
    }

    private void DemandAdministrator()
    {
        if (currentTenantAccessor.Current?.IsAdmin == true) return;
        var principal = httpContextAccessor?.HttpContext?.User;
        if (principal?.Identity?.IsAuthenticated == true && principal.FindFirst("auth_type")?.Value == AuthType.WebApp && principal.IsInRole("Admin")) return;
        throw new UnauthorizedAccessException("Administrator access is required.");
    }

    private static SystemSettingDto Map(SystemSetting setting) => new()
    {
        Name = setting.Name, Value = setting.Value, Description = setting.Description,
        CreatedUtc = setting.CreatedUtc, UpdatedUtc = setting.UpdatedUtc
    };
}
