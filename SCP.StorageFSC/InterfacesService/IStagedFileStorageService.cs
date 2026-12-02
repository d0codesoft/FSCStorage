using scp.filestorage.Common;
using scp.filestorage.Data.Models;
using SCP.StorageFSC.Data.Dto;

namespace SCP.StorageFSC.InterfacesService;

// Verified artifacts can only be produced within the server, after complete staging/validation.
internal interface IStagedFileStorageService
{
    Task<StorageCommitResult> CommitMultipartAsync(MultipartUploadSession session, StagedFile staged, CancellationToken cancellationToken);
}
