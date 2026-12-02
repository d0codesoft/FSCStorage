using SCP.StorageFSC.Data.Dto;

namespace SCP.StorageFSC.InterfacesService
{
    public interface ISystemSettingsService
    {
        Task<FileTransferSettingsResponse> GetFileTransferSettingsAsync(CancellationToken cancellationToken = default);
        Task<FileTransferSettingsResponse> UpdateFileTransferSettingsAsync(FileTransferSettingsUpdateRequest request, CancellationToken cancellationToken = default);
        Task<FileTransferSettingsResponse> ReconcileRuntimeSettingsAsync(CancellationToken cancellationToken = default);
        Task<IReadOnlyList<SystemSettingDto>> GetAllAsync(CancellationToken cancellationToken = default);

        Task<SystemSettingDto?> GetByNameAsync(string name, CancellationToken cancellationToken = default);

        Task<SystemSettingDto> UpdateAsync(
            string name,
            UpdateSystemSettingRequest request,
            CancellationToken cancellationToken = default);

        Task LoadFileTransferLimiterSettingsAsync(CancellationToken cancellationToken = default);
    }
}
