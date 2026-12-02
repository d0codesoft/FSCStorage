// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Common;
using scp.filestorage.Data.Models;
using SCP.StorageFSC.Data.Dto;

namespace SCP.StorageFSC.InterfacesService;

// Verified artifacts can only be produced within the server, after complete staging/validation.
/// <summary>
/// Publishes server-produced staging artifacts after complete validation.
/// </summary>
internal interface IStagedFileStorageService
{
    /// <summary>
    /// Commits a verified multipart artifact into permanent storage and attaches it to the session tenant.
    /// </summary>
    /// <param name="session">Upload session describing the tenant and file to publish.</param>
    /// <param name="staged">Verified staged artifact containing the assembled bytes and their metadata.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>Committed content and tenant-file metadata, with its deduplication outcome.</returns>
    Task<StorageCommitResult> CommitMultipartAsync(MultipartUploadSession session, StagedFile staged, CancellationToken cancellationToken);
}
