using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Data.Models;

namespace SCP.StorageFSC.Data.Repositories;

public interface IStorageCommitRepository
{
    Task<StoredFile?> FindBySha256Async(string sha256, CancellationToken cancellationToken = default);
    Task<StorageCommitResult> CommitAsync(StoredFile candidate, TenantFile? link, Guid? multipartUploadId, CancellationToken cancellationToken = default);
    Task<StoredFile?> DeleteTenantFileAsync(Guid tenantId, Guid fileGuid, CancellationToken cancellationToken = default);
    Task<StoredFile?> MarkOrphanDeletedAsync(Guid storedId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StoredFile>> GetAllStoredAsync(CancellationToken cancellationToken = default);
}
