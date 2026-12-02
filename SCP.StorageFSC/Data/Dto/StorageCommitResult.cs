using SCP.StorageFSC.Data.Models;

namespace SCP.StorageFSC.Data.Dto;

public sealed record StorageCommitResult(StoredFile StoredFile, TenantFile? TenantFile, bool Deduplicated);
