// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Security;
using SCP.StorageFSC.SecurityPermission;

namespace SCP.StorageFSC.Controllers
{
    /// <summary>Exposes file listing, metadata and deletion to authenticated browser accounts.</summary>
    [ApiController]
    [Route("ui-api/files")]
    [Authorize(Policy = ApiTokenAuthenticationExtensions.WebUserOnlyPolicy)]
    public sealed class UiFilesController : ControllerBase
    {
        /// <summary>Tenant file service used to authorize and carry out storage operations.</summary>
        private readonly IFileStorageService _fileStorageService;

        /// <summary>Initializes a new instance of the UiFilesController class.</summary>
        /// <param name="fileStorageService">Authorized file operations used by the endpoints.</param>
        public UiFilesController(IFileStorageService fileStorageService)
        {
            _fileStorageService = fileStorageService;
        }

        /// <summary>Lists logical file records visible to the current web session.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Matching logical file records or the applicable access error.</returns>
        [HttpGet]
        [TenantAccess(TenantAccessMode.Authenticated, TenantPermission.Read)]
        public async Task<ActionResult<IReadOnlyList<StoredTenantFileDto>>> GetFiles(
            CancellationToken cancellationToken)
        {
            var files = await _fileStorageService.GetFilesAsync(cancellationToken);
            return Ok(files);
        }

        /// <summary>Retrieves metadata for the selected file under the web session's tenant permissions.</summary>
        /// <param name="fileGuid">Public identifier of the file within the authorized tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>File metadata or the applicable access or lookup error.</returns>
        [HttpGet("{fileGuid:guid}/metadata")]
        [TenantAccess(TenantAccessMode.Authenticated, TenantPermission.Read)]
        public async Task<ActionResult<StoredTenantFileDto>> GetFileInfo(
            Guid fileGuid,
            CancellationToken cancellationToken)
        {
            var file = await _fileStorageService.GetFileInfoAsync(fileGuid, cancellationToken);
            return file is null
                ? NotFound(ApiErrorResponse.Create(HttpContext, "FileNotFound", "File was not found."))
                : Ok(file);
        }

        /// <summary>Deletes the selected file when the current web identity has permission.</summary>
        /// <param name="fileGuid">Public identifier of the file within the authorized tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>An empty success response or the applicable deletion error.</returns>
        [HttpDelete("{fileGuid:guid}")]
        [TenantAccess(TenantAccessMode.Authenticated, TenantPermission.Delete)]
        public async Task<IActionResult> Delete(
            Guid fileGuid,
            CancellationToken cancellationToken)
        {
            var deleted = await _fileStorageService.DeleteFileAsync(fileGuid, cancellationToken);
            return deleted
                ? NoContent()
                : NotFound(ApiErrorResponse.Create(HttpContext, "FileNotFound", "File was not found."));
        }
    }
}
