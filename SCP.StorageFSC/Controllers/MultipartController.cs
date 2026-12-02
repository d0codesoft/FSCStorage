// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using scp.filestorage.Data.Dto;
using scp.filestorage.InterfacesService;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Security;
using SCP.StorageFSC.SecurityPermission;
using SCP.StorageFSC.Services;
using scp.filestorage.Common;

namespace scp.filestorage.Controllers
{
    /// <summary>Exposes tenant-scoped multipart capability, initialization, part ingestion, completion and cancellation routes.</summary>
    [ApiController]
    [Route("api/multipart")]
    [Authorize(Policy = ApiTokenAuthenticationExtensions.ApiTokenOnlyPolicy)]
    [TenantAccess(TenantAccessMode.Authenticated)]
    public sealed class MultipartController : ControllerBase
    {
        /// <summary>Service that manages session metadata, parts and multipart completion.</summary>
        private readonly IFileStorageMultipartService _multipartService;
        /// <summary>Logger used for request-level operation diagnostics.</summary>
        private readonly ILogger<MultipartController> _logger;
        /// <summary>Streaming ingress service that parses request content after authorization and admission.</summary>
        private readonly StreamingFileUploadService? _uploads;
        /// <summary>Runtime settings supplying current multipart policy values.</summary>
        private readonly SystemSettingsRuntimeOptions? _options;

        /// <summary>Initializes a new instance of the MultipartController class.</summary>
        /// <param name="multipartService">Session service used to manage parts and transfer state.</param>
        /// <param name="logger">Logger used for diagnostics while reading the authenticated user context.</param>
        /// <param name="uploads">Storage ingress service that parses and stages uploaded content.</param>
        /// <param name="options">Runtime settings providing current multipart policy.</param>
        public MultipartController(
            IFileStorageMultipartService multipartService,
            ILogger<MultipartController> logger,
            StreamingFileUploadService? uploads = null,
            SystemSettingsRuntimeOptions? options = null)
        {
            _multipartService = multipartService;
            _logger = logger;
            _uploads = uploads;
            _options = options;
        }

        /// <summary>Advertises current part and standard-upload limits to file clients.</summary>
        /// <returns>The configured standard-upload size limit and supported part bounds.</returns>
        [HttpGet("capabilities")]
        [TenantAccess(TenantAccessMode.Authenticated, TenantPermission.Write)]
        public ActionResult<MultipartCapabilitiesDto> GetCapabilities()
        {
            var settings = (_options ?? throw new InvalidOperationException("Multipart settings are unavailable.")).Multipart;
            return Ok(new MultipartCapabilitiesDto(settings.MinPartSizeBytes, settings.MaxPartSizeBytes,
                FileUploadLimits.MaximumMultipartParts, FileUploadLimits.SingleFileBytes));
        }

        /// <summary>
        /// Initializes a multipart upload.
        /// </summary>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The created session metadata or a request failure.</returns>
        [HttpPost("init")]
        [TenantAccess(TenantAccessMode.Authenticated, TenantPermission.Write)]
        [ProducesResponseType(typeof(InitMultipartUploadResultDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        public async Task<IActionResult> Init(
            [FromBody] InitMultipartUploadRequestDto request,
            CancellationToken cancellationToken)
        {
            try
            {
                var result = await _multipartService.InitAsync(request, cancellationToken);
                return Ok(result);
            }
            catch (ArgumentException ex)
            {
                _logger.LogWarning(ex, "Multipart init validation failed.");
                return BadRequest(Error("ValidationError", ex.Message));
            }
            catch (TenantAccessDeniedException ex)
            {
                return StatusCode(StatusCodes.Status403Forbidden, Error("AccessDenied", ex.Message));
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not TransferLimitExceededException and not scp.filestorage.Common.StreamingMultipartException and not BadHttpRequestException)
            {
                _logger.LogError(ex, "Multipart init failed.");
                return StatusCode(StatusCodes.Status500InternalServerError, Error("StorageFailed", "Multipart initialization failed."));
            }
        }

        /// <summary>Uses the part identity supplied in the current upload route to process a request body.</summary>
        /// <param name="uploadId">Identifier of the resumable upload session.</param>
        /// <param name="partNumber">One-based index of the part within its multipart session.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The registered part metadata or the HTTP rejection of the part request.</returns>
        [HttpPut("{uploadId:guid}/parts/{partNumber:int}")]
        [TenantAccess(TenantAccessMode.Authenticated, TenantPermission.Write)]
        [TypeFilter(typeof(MultipartUploadRequestLimitFilter))]
        [DisableFormValueModelBinding]
        [ProducesResponseType(typeof(UploadMultipartPartResultDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<IActionResult> UploadPartByRoute(
            Guid uploadId,
            int partNumber,
            CancellationToken cancellationToken)
        {
            return await UploadPartCoreAsync(uploadId, partNumber, cancellationToken);
        }

        /// <summary>
        /// Uploads a single part.
        /// multipart/form-data:
        /// - uploadId
        /// - partNumber
        /// - partChecksumSha256 (optional)
        /// - file
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The registered part metadata or the HTTP rejection of the part request.</returns>
        [HttpPost("part")]
        [ApiExplorerSettings(IgnoreApi = true)]
        [TenantAccess(TenantAccessMode.Authenticated, TenantPermission.Write)]
        [TypeFilter(typeof(MultipartUploadRequestLimitFilter))]
        [DisableFormValueModelBinding]
        [ProducesResponseType(typeof(UploadMultipartPartResultDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public Task<IActionResult> UploadPart(CancellationToken cancellationToken) =>
            UploadPartCoreAsync(null, null, cancellationToken);

        /// <summary>Delegates bounded multipart form processing to the streaming upload service.</summary>
        /// <param name="uploadId">Identifier of the resumable upload session.</param>
        /// <param name="partNumber">One-based index of the part within its multipart session.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The registration outcome or applicable streaming request error.</returns>
        private async Task<IActionResult> UploadPartCoreAsync(Guid? uploadId, int? partNumber, CancellationToken cancellationToken)
        {
            try
            {
                var result = await (_uploads ?? throw new InvalidOperationException("Streaming upload service is unavailable."))
                    .UploadPartAsync(Request, uploadId, partNumber, cancellationToken);
                return Ok(result);
            }
            catch (FileNotFoundException ex)
            {
                _logger.LogWarning(ex, "Multipart session not found. UploadId={UploadId}", uploadId);
                return NotFound(Error("FileNotFound", ex.Message));
            }
            catch (ArgumentException ex)
            {
                _logger.LogWarning(ex, "Multipart part validation failed. UploadId={UploadId}, PartNumber={PartNumber}", uploadId, partNumber);
                return BadRequest(Error("ValidationError", ex.Message));
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogWarning(ex, "Multipart part upload rejected. UploadId={UploadId}, PartNumber={PartNumber}", uploadId, partNumber);
                return Conflict(Error("Conflict", ex.Message));
            }
            catch (TenantAccessDeniedException ex)
            {
                return StatusCode(StatusCodes.Status403Forbidden, Error("AccessDenied", ex.Message));
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not TransferLimitExceededException and not scp.filestorage.Common.StreamingMultipartException and not BadHttpRequestException)
            {
                _logger.LogError(ex, "Multipart part upload failed. UploadId={UploadId}, PartNumber={PartNumber}", uploadId, partNumber);
                return StatusCode(StatusCodes.Status500InternalServerError, Error("StorageFailed", "Multipart part upload failed."));
            }
        }

        /// <summary>
        /// Gets multipart upload status.
        /// </summary>
        /// <param name="uploadId">Identifier of the resumable upload session.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The requested session snapshot or the relevant lookup error.</returns>
        [HttpGet("{uploadId:guid}/status")]
        [TenantAccess(TenantAccessMode.Authenticated, TenantPermission.Read)]
        [ProducesResponseType(typeof(MultipartUploadStatusDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<IActionResult> GetStatus(
            Guid uploadId,
            CancellationToken cancellationToken)
        {
            try
            {
                var result = await _multipartService.GetStatusAsync(uploadId, cancellationToken);
                if (result is null)
                    return NotFound(Error("FileNotFound", "Multipart upload was not found."));

                return Ok(result);
            }
            catch (TenantAccessDeniedException ex)
            {
                return StatusCode(StatusCodes.Status403Forbidden, Error("AccessDenied", ex.Message));
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not TransferLimitExceededException and not scp.filestorage.Common.StreamingMultipartException and not BadHttpRequestException)
            {
                _logger.LogError(ex, "Failed to get multipart status. UploadId={UploadId}", uploadId);
                return StatusCode(StatusCodes.Status500InternalServerError, Error("DatabaseFailed", "Failed to get multipart upload status."));
            }
        }

        /// <summary>
        /// Completes the multipart upload and assembles the file.
        /// </summary>
        /// <param name="uploadId">Identifier of the resumable upload session.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The completion status or applicable request error.</returns>
        [HttpPost("{uploadId:guid}/complete")]
        [TenantAccess(TenantAccessMode.Authenticated, TenantPermission.Write)]
        [ProducesResponseType(typeof(CompleteMultipartUploadResultDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<IActionResult> Complete(
            Guid uploadId,
            CancellationToken cancellationToken)
        {
            var request = new CompleteMultipartUploadRequestDto { UploadId = uploadId };

            try
            {
                var result = await _multipartService.CompleteAsync(request, cancellationToken);
                return Ok(result);
            }
            catch (FileNotFoundException ex)
            {
                _logger.LogWarning(ex, "Multipart session not found during complete. UploadId={UploadId}", request.UploadId);
                return NotFound(Error("FileNotFound", ex.Message));
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogWarning(ex, "Multipart complete rejected. UploadId={UploadId}", request.UploadId);
                return Conflict(Error("Conflict", ex.Message));
            }
            catch (TenantAccessDeniedException ex)
            {
                return StatusCode(StatusCodes.Status403Forbidden, Error("AccessDenied", ex.Message));
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not TransferLimitExceededException and not scp.filestorage.Common.StreamingMultipartException and not BadHttpRequestException)
            {
                _logger.LogError(ex, "Multipart complete failed. UploadId={UploadId}", request.UploadId);
                return StatusCode(StatusCodes.Status500InternalServerError, Error("StorageFailed", "Multipart complete failed."));
            }
        }

        /// <summary>Adapts the older completion body shape to the current completion operation.</summary>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The result of submitting the same completion through the legacy route.</returns>
        [HttpPost("complete")]
        [ApiExplorerSettings(IgnoreApi = true)]
        [TenantAccess(TenantAccessMode.Authenticated, TenantPermission.Write)]
        public Task<IActionResult> CompleteLegacy(
            [FromBody] CompleteMultipartUploadRequestDto request,
            CancellationToken cancellationToken)
        {
            return Complete(request.UploadId, cancellationToken);
        }

        /// <summary>
        /// Aborts the multipart upload.
        /// </summary>
        /// <param name="uploadId">Identifier of the resumable upload session.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The resulting session state or applicable abort error.</returns>
        [HttpDelete("{uploadId:guid}/abort")]
        [TenantAccess(TenantAccessMode.Authenticated, TenantPermission.Write)]
        [ProducesResponseType(typeof(AbortMultipartUploadResultDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<IActionResult> Abort(
            Guid uploadId,
            CancellationToken cancellationToken)
        {
            try
            {
                var result = await _multipartService.AbortAsync(uploadId, cancellationToken);
                return Ok(result);
            }
            catch (FileNotFoundException ex)
            {
                _logger.LogWarning(ex, "Multipart session not found during abort. UploadId={UploadId}", uploadId);
                return NotFound(Error("FileNotFound", ex.Message));
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogWarning(ex, "Multipart abort rejected. UploadId={UploadId}", uploadId);
                return Conflict(Error("Conflict", ex.Message));
            }
            catch (TenantAccessDeniedException ex)
            {
                return StatusCode(StatusCodes.Status403Forbidden, Error("AccessDenied", ex.Message));
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not TransferLimitExceededException and not scp.filestorage.Common.StreamingMultipartException and not BadHttpRequestException)
            {
                _logger.LogError(ex, "Multipart abort failed. UploadId={UploadId}", uploadId);
                return StatusCode(StatusCodes.Status500InternalServerError, Error("StorageFailed", "Multipart abort failed."));
            }
        }

        /// <summary>Adapts the older abort endpoint to the current cancellation operation.</summary>
        /// <param name="uploadId">Identifier of the resumable upload session.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The result of aborting the session through the compatibility route.</returns>
        [HttpPost("{uploadId:guid}/abort")]
        [ApiExplorerSettings(IgnoreApi = true)]
        [TenantAccess(TenantAccessMode.Authenticated, TenantPermission.Write)]
        public Task<IActionResult> AbortLegacy(
            Guid uploadId,
            CancellationToken cancellationToken)
        {
            return Abort(uploadId, cancellationToken);
        }

        /// <summary>Creates a structured multipart error associated with the current request.</summary>
        /// <param name="errorCode">Stable client-visible error code stored in the response envelope.</param>
        /// <param name="message">Operation context included in an error message.</param>
        /// <returns>The structured error body for the current request.</returns>
        private ApiErrorResponse Error(string errorCode, string message) =>
            ApiErrorResponse.Create(HttpContext, errorCode, message);
    }
}
