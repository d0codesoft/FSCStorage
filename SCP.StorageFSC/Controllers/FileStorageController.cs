// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using scp.filestorage.Common;
using scp.filestorage.Services;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Security;
using SCP.StorageFSC.SecurityPermission;
using SCP.StorageFSC.Services;

namespace SCP.StorageFSC.Controllers
{
    /// <summary>Exposes tenant-authorized file upload, list, metadata, download and deletion operations.</summary>
    [ApiController]
    [Route("api/files")]
    [Authorize(Policy = ApiTokenAuthenticationExtensions.ApiTokenOnlyPolicy)]
    [TenantAccess(TenantAccessMode.Authenticated)]
    public sealed class FileStorageController : Controller
    {
        /// <summary>Tenant file service used to authorize and carry out storage operations.</summary>
        private readonly IFileStorageService _fileStorageService;
        /// <summary>Logger used for request-level operation diagnostics.</summary>
        private readonly ILogger<FileStorageController> _logger;
        /// <summary>Streaming ingress service that parses request content after authorization and admission.</summary>
        private readonly StreamingFileUploadService _uploads;
        /// <summary>Process-wide transfer budget used to admit and throttle content operations.</summary>
        private readonly FileTransferLimiter _limiter;
        

        /// <summary>Initializes a new instance of the FileStorageController class.</summary>
        /// <param name="fileStorageService">Authorized file operations used by the endpoints.</param>
        /// <param name="logger">Logger used for diagnostics while reading the authenticated user context.</param>
        /// <param name="uploads">Storage ingress service that parses and stages uploaded content.</param>
        /// <param name="limiter">Process-wide admission and bandwidth scheduler.</param>
        public FileStorageController(
            IFileStorageService fileStorageService,
            ILogger<FileStorageController> logger,
            StreamingFileUploadService uploads,
            FileTransferLimiter limiter)
        {
            _fileStorageService = fileStorageService;
            _logger = logger;
            _uploads = uploads;
            _limiter = limiter;
        }

        /// <summary>
        /// Upload file for current tenant
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The save result or an authorization, validation or admission error.</returns>
        [HttpPost]
        [TypeFilter(typeof(FileUploadAuthorizationFilter))]
        [TenantAccess(TenantAccessMode.Authenticated, TenantPermission.Write)]
        [RequestSizeLimit(FileUploadLimits.FormRequestBytes)]
        [DisableFormValueModelBinding]
        public async Task<IActionResult> Upload(CancellationToken cancellationToken)
        {
            var result = await _uploads.UploadAsync(Request, cancellationToken);

            if (result.Success)
            {
                return Ok(result);
            }

            return result.Status switch
            {
                SaveFileStatus.ValidationError => BadRequest(Error("ValidationError", result.ErrorMessage ?? "File upload validation failed.")),
                SaveFileStatus.AccessDenied => StatusCode(StatusCodes.Status403Forbidden, Error("AccessDenied", result.ErrorMessage ?? "Access denied.")),
                SaveFileStatus.DuplicateFile => Conflict(Error("DuplicateFile", result.ErrorMessage ?? "A file with the same key already exists.")),
                _ => StatusCode(StatusCodes.Status500InternalServerError, Error("StorageFailed", result.ErrorMessage ?? "File upload failed."))
            };
        }

        /// <summary>
        /// Get all tenant files
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The logical files visible to the current tenant credential.</returns>
        [HttpGet]
        [TenantAccess(TenantAccessMode.Authenticated, TenantPermission.Read)]
        public async Task<ActionResult<IReadOnlyList<StoredTenantFileDto>>> GetFiles(
            CancellationToken cancellationToken)
        {
            var files = await _fileStorageService.GetFilesAsync(cancellationToken);
            return Ok(files);
        }

        /// <summary>
        /// Get file info by guid
        /// </summary>
        /// <param name="fileGuid">Public identifier of the file within the authorized tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The selected file's metadata or the applicable lookup error.</returns>
        [HttpGet("{fileGuid:guid}/metadata")]
        [TenantAccess(TenantAccessMode.Authenticated, TenantPermission.Read)]
        public async Task<ActionResult<StoredTenantFileDto>> GetFileInfo(
            Guid fileGuid,
            CancellationToken cancellationToken)
        {
            var file = await _fileStorageService.GetFileInfoAsync(
                fileGuid,
                cancellationToken);

            if (file == null)
                return NotFound(Error("FileNotFound", "File was not found."));

            return Ok(file);
        }

        /// <summary>
        /// Download file content
        /// </summary>
        /// <param name="fileGuid">Public identifier of the file within the authorized tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>A streamed response when the file is available and admitted, or the applicable HTTP error.</returns>
        [HttpGet("{fileGuid:guid}")]
        [TenantAccess(TenantAccessMode.Authenticated, TenantPermission.Read)]
        public async Task<IActionResult> Download(
            Guid fileGuid,
            CancellationToken cancellationToken)
        {
            var result = await _fileStorageService.OpenReadForHttpAsync(
                fileGuid,
                cancellationToken);

            if (result == null)
                return NotFound(Error("FileNotFound", "File was not found."));

            return new TransferDownloadResult(result, _limiter);
        }

        /// <summary>
        /// Delete tenant file
        /// </summary>
        /// <param name="fileGuid">Public identifier of the file within the authorized tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>An empty success response or the applicable file error.</returns>
        [HttpDelete("{fileGuid:guid}")]
        [TenantAccess(TenantAccessMode.Authenticated, TenantPermission.Delete)]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<IActionResult> Delete(
            Guid fileGuid,
            CancellationToken cancellationToken)
        {
            var deleted = await _fileStorageService.DeleteFileAsync(
                fileGuid,
                cancellationToken);

            if (!deleted)
                return NotFound(Error("FileNotFound", "File was not found."));

            return NoContent();
        }

        /// <summary>Creates an API error associated with the current request trace.</summary>
        /// <param name="errorCode">Stable client-visible error code stored in the response envelope.</param>
        /// <param name="message">Operation context included in an error message.</param>
        /// <returns>Error payload with the request trace identifier.</returns>
        private ApiErrorResponse Error(string errorCode, string message) =>
            ApiErrorResponse.Create(HttpContext, errorCode, message);
    }
}
