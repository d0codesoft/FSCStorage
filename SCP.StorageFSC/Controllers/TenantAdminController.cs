// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Extensions;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using scp.filestorage.Services;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Security;
using SCP.StorageFSC.SecurityPermission;

namespace scp.filestorage.Controllers
{
    /// <summary>Exposes tenant, token and storage administration operations for authenticated web users.</summary>
    [ApiController]
    [Route("ui-api")]
    [Authorize(Policy = ApiTokenAuthenticationExtensions.WebUserOnlyPolicy)]
    public class TenantAdminController : Controller
    {
        /// <summary>Service that applies tenant and token administration rules.</summary>
        private readonly ITenantStorageService _tenantStorageService;
        /// <summary>Tenant file service used to authorize and carry out storage operations.</summary>
        private readonly IFileStorageService _fileStorageService;
        /// <summary>Durable background queue used to submit pending storage work.</summary>
        private readonly IFileStorageBackgroundTaskQueue _backgroundTaskQueue;
        /// <summary>Repository used to look up persisted background tasks.</summary>
        private readonly IBackgroundTaskRepository _backgroundTaskRepository;
        /// <summary>Repository used to read aggregate storage usage and file counts.</summary>
        private readonly IStorageStatisticsRepository _storageStatisticsRepository;
        /// <summary>Logger used for request-level operation diagnostics.</summary>
        private readonly ILogger<TenantAdminController> _logger;
        /// <summary>Accessor for the tenant context resolved for the incoming request.</summary>
        private readonly ICurrentTenantAccessor _currentTenantAccessor;

        /// <summary>Initializes a new instance of the TenantAdminController class.</summary>
        /// <param name="tenantStorageService">Business service responsible for tenant and token administration.</param>
        /// <param name="fileStorageService">Authorized file operations used by the endpoints.</param>
        /// <param name="backgroundTaskQueue">Persistent queue that accepts storage jobs.</param>
        /// <param name="backgroundTaskRepository">Repository that reads persisted worker state and results.</param>
        /// <param name="storageStatisticsRepository">Repository that reads aggregate files and usage statistics.</param>
        /// <param name="currentTenantAccessor">Accessor for the caller's resolved tenant context.</param>
        /// <param name="logger">Logger used for diagnostics while reading the authenticated user context.</param>
        public TenantAdminController(
            ITenantStorageService tenantStorageService,
            IFileStorageService fileStorageService,
            IFileStorageBackgroundTaskQueue backgroundTaskQueue,
            IBackgroundTaskRepository backgroundTaskRepository,
            IStorageStatisticsRepository storageStatisticsRepository,
            ICurrentTenantAccessor currentTenantAccessor,
            ILogger<TenantAdminController> logger)
        {
            _tenantStorageService = tenantStorageService;
            _fileStorageService = fileStorageService;
            _backgroundTaskQueue = backgroundTaskQueue;
            _backgroundTaskRepository = backgroundTaskRepository;
            _storageStatisticsRepository = storageStatisticsRepository;
            _logger = logger;
            _currentTenantAccessor = currentTenantAccessor;
        }

        /// <summary>Lists tenants the current web identity is permitted to see.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The list of accessible tenants, or a forbidden response.</returns>
        [HttpGet("tenants")]
        [ProducesResponseType(typeof(IReadOnlyList<TenantDto>), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetTenants(CancellationToken cancellationToken)
        {
            try
            {
                var result = await _tenantStorageService.GetTenantsAsync(cancellationToken);
                return Ok(result);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Access denied while getting tenants.");
                return Forbid();
            }
        }
        
        /// <summary>Returns the first tenant accessible to the current web identity.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The first accessible tenant or HTTP 404 when none is available.</returns>
        [HttpGet("tenant/me")]
        [HttpGet("tenants/me")]
        [Authorize(Policy = ApiTokenAuthenticationExtensions.WebUserOnlyPolicy)]
        public async Task<IActionResult> GetMyTenant(CancellationToken cancellationToken)
        {
            var tenants = await _tenantStorageService.GetTenantsAsync(cancellationToken);
            var tenant = tenants.FirstOrDefault();
            if (tenant is null)
                return NotFound();

            return Ok(tenant);
        }

        /// <summary>Retrieves a tenant record within the current caller's administrative access.</summary>
        /// <param name="tenantId">Internal identifier of the tenant involved in the operation.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The tenant's metadata or the applicable access or lookup error.</returns>
        [HttpGet("tenants/{tenantId:guid}")]
        [ProducesResponseType(typeof(TenantDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<IActionResult> GetTenantById(Guid tenantId, CancellationToken cancellationToken)
        {
            try
            {
                var result = await _tenantStorageService.GetTenantByIdAsync(tenantId, cancellationToken);
                if (result is null)
                    return NotFound();

                return Ok(result);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Access denied while getting tenant {TenantId}.", tenantId);
                return Forbid();
            }
        }

        /// <summary>Registers a tenant associated with its selected user owner.</summary>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>An HTTP creation response containing the tenant or a request rejection.</returns>
        [HttpPost("tenants")]
        [Authorize(Policy = ApiTokenAuthenticationExtensions.AdminOnlyPolicy)]
        [ProducesResponseType(typeof(TenantDto), StatusCodes.Status201Created)]
        [TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
        public async Task<IActionResult> CreateTenant(
            [FromBody] CreateTenantRequest request,
            CancellationToken cancellationToken)
        {
            try
            {
                var result = await _tenantStorageService.CreateTenantAsync(request, cancellationToken);

                return CreatedAtAction(
                    nameof(GetTenantById),
                    new { tenantId = result.Id },
                    result);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Access denied while creating tenant.");
                return Forbid();
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(new { error = ex.Message });
            }
        }

        /// <summary>Updates a tenant's name, ownership and activity fields.</summary>
        /// <param name="tenantId">Internal identifier of the tenant involved in the operation.</param>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Updated tenant data or the applicable validation, access or lookup error.</returns>
        [HttpPut("tenants/{tenantId:guid}")]
        [Authorize(Policy = ApiTokenAuthenticationExtensions.AdminOnlyPolicy)]
        [ProducesResponseType(typeof(TenantDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
        public async Task<IActionResult> UpdateTenant(
            Guid tenantId,
            [FromBody] UpdateTenantRequest request,
            CancellationToken cancellationToken)
        {
            try
            {
                var result = await _tenantStorageService.UpdateTenantAsync(tenantId, request, cancellationToken);
                return result is null ? NotFound() : Ok(result);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Access denied while updating tenant {TenantId}.", tenantId);
                return Forbid();
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(new { error = ex.Message });
            }
        }

        /// <summary>Marks a tenant for deletion and schedules downstream cleanup.</summary>
        /// <param name="tenantId">Internal identifier of the tenant involved in the operation.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The deletion result or the applicable access or lookup error.</returns>
        [HttpDelete("tenants/{tenantId:guid}")]
        [Authorize(Policy = ApiTokenAuthenticationExtensions.AdminOnlyPolicy)]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
        public async Task<IActionResult> DeleteTenant(Guid tenantId, CancellationToken cancellationToken)
        {
            try
            {
                var result = await _tenantStorageService.DeleteTenantAsync(tenantId, cancellationToken);
                if (!result)
                    return NotFound();

                await QueueDeletedTenantCleanupTaskAsync(cancellationToken);
                return NoContent();
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Access denied while deleting tenant {TenantId}.", tenantId);
                return Forbid();
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(new { error = ex.Message });
            }
        }

        /// <summary>Disables access to the specified tenant.</summary>
        /// <param name="tenantId">Internal identifier of the tenant involved in the operation.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The disable outcome or the applicable tenant error.</returns>
        [HttpPost("tenants/{tenantId:guid}/disable")]
        [Authorize(Policy = ApiTokenAuthenticationExtensions.AdminOnlyPolicy)]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
        public async Task<IActionResult> DisableTenant(Guid tenantId, CancellationToken cancellationToken)
        {
            try
            {
                var result = await _tenantStorageService.DisableTenantAsync(tenantId, cancellationToken);
                if (!result)
                    return NotFound();

                return NoContent();
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Access denied while disabling tenant {TenantId}.", tenantId);
                return Forbid();
            }
        }

        /// <summary>Lists credential metadata for an authorized tenant.</summary>
        /// <param name="tenantId">Internal identifier of the tenant involved in the operation.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Token metadata without the plaintext credentials, or the applicable access error.</returns>
        [HttpGet("api-tokens")]
        [ProducesResponseType(typeof(IReadOnlyList<ApiTokenDto>), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetTenantTokens(
            [FromQuery] Guid tenantId,
            CancellationToken cancellationToken)
        {
            try
            {
                var result = await _tenantStorageService.GetTenantTokensAsync(tenantId, cancellationToken);
                return Ok(result);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Access denied while getting tokens for tenant {TenantId}.", tenantId);
                return Forbid();
            }
        }

        /// <summary>Serves the compatibility token-list route using the current tenant-token query.</summary>
        /// <param name="tenantId">Internal identifier of the tenant involved in the operation.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The result of the current token-list operation.</returns>
        [HttpGet("tenants/{tenantId:guid}/api-tokens")]
        [ApiExplorerSettings(IgnoreApi = true)]
        public Task<IActionResult> GetTenantTokensLegacy(Guid tenantId, CancellationToken cancellationToken)
        {
            return GetTenantTokens(tenantId, cancellationToken);
        }

        /// <summary>Downloads a client configuration for a verified secret using the current HTTPS service address.</summary>
        /// <param name="tenantId">Tenant that owns the token.</param>
        /// <param name="tokenId">Identifier of the selected token.</param>
        /// <param name="request">Secret submitted in the request body.</param>
        /// <param name="configuration">Deployment settings for the public client endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>A non-cacheable JSON attachment or an access error.</returns>
        [HttpPost("tenants/{tenantId:guid}/api-tokens/{tokenId:guid}/client-config")]
        [SameOriginRequest]
        [RequestSizeLimit(8192)]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        [ApiExplorerSettings(IgnoreApi = true)]
        public async Task<IActionResult> DownloadClientConfiguration(Guid tenantId, Guid tokenId,
            [FromBody] ClientConfigurationRequest request, [FromServices] IConfiguration configuration,
            CancellationToken cancellationToken)
        {
            if (!Request.IsHttps)
                return Forbid();

            Guid? tenantGuid;
            try
            {
                tenantGuid = await _tenantStorageService.GetClientConfigurationTenantGuidAsync(tenantId, tokenId, request.ApiToken, cancellationToken);
            }
            catch (UnauthorizedAccessException)
            {
                return Forbid();
            }

            if (tenantGuid is null)
                return BadRequest(ApiErrorResponse.Create(HttpContext, "ClientConfigurationUnavailable", "The token is unavailable for this tenant or the supplied secret does not match."));

            var serviceUrl = UriHelper.BuildAbsolute(Request.Scheme, Request.Host, Request.PathBase, new PathString("/"));
            var fingerprint = string.Equals(configuration["ClientConfiguration:ServiceUrl"]?.TrimEnd('/'), serviceUrl.TrimEnd('/'), StringComparison.Ordinal)
                ? configuration["ClientConfiguration:ServerCertificateSha256"]
                : null;
            var clientConfig = new { serviceUrl, apiToken = request.ApiToken, tenantId, tenantGuid, serverCertificateSha256 = fingerprint };
            return File(JsonSerializer.SerializeToUtf8Bytes(clientConfig, new JsonSerializerOptions
            {
                WriteIndented = true,
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
            }), "application/json", "client.conf");
        }

        /// <summary>Contains the full API token supplied to authorize an export.</summary>
        public sealed class ClientConfigurationRequest
        {
            /// <summary>Gets the full token secret known by the caller.</summary>
            [Required, StringLength(512)]
            public string ApiToken { get; init; } = string.Empty;
        }

        /// <summary>Issues an API token with the requested scopes for a tenant selected by the route.</summary>
        /// <param name="tenantId">Internal identifier of the tenant involved in the operation.</param>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The issued token details and its plaintext value or an operation error.</returns>
        [HttpPost("tenants/{tenantId:guid}/api-tokens")]
        [Authorize(Policy = ApiTokenAuthenticationExtensions.AdminOnlyPolicy)]
        [ProducesResponseType(typeof(CreatedApiTokenResponse), StatusCodes.Status201Created)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
        public async Task<IActionResult> CreateTenantToken(
            Guid tenantId,
            [FromBody] CreateTenantApiTokenRequest request,
            CancellationToken cancellationToken)
        {
            try
            {
                var result = await _tenantStorageService.CreateTenantApiTokenAsync(
                    tenantId,
                    request,
                    cancellationToken);

                return result is null
                    ? NotFound(ApiErrorResponse.Create(HttpContext, "TenantNotFound", "Tenant was not found."))
                    : StatusCode(StatusCodes.Status201Created, CreatedApiTokenResponse.FromResult(result));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiErrorResponse.Create(HttpContext, "ValidationError", ex.Message));
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(ApiErrorResponse.Create(HttpContext, "Conflict", ex.Message));
            }
        }

        /// <summary>Removes a credential under the selected tenant's administrative route.</summary>
        /// <param name="tenantId">Internal identifier of the tenant involved in the operation.</param>
        /// <param name="tokenId">Identifier of the administrative API-token record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The token removal result or an access or lookup error.</returns>
        [HttpDelete("tenants/{tenantId:guid}/api-tokens/{tokenId:guid}")]
        [Authorize(Policy = ApiTokenAuthenticationExtensions.AdminOnlyPolicy)]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
        public async Task<IActionResult> DeleteTenantToken(
            Guid tenantId,
            Guid tokenId,
            CancellationToken cancellationToken)
        {
            var result = await _tenantStorageService.DeleteTenantApiTokenAsync(
                tenantId,
                tokenId,
                cancellationToken);

            return result
                ? NoContent()
                : NotFound(ApiErrorResponse.Create(HttpContext, "FileNotFound", "API token was not found for this tenant."));
        }

        /// <summary>Lists tenant files after evaluating the caller's access to the tenant.</summary>
        /// <param name="tenantId">Internal identifier of the tenant involved in the operation.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The authorized tenant's logical file records or the applicable access error.</returns>
        [HttpGet("tenants/{tenantId:guid}/files")]
        [ProducesResponseType(typeof(IReadOnlyList<StoredTenantFileDto>), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetTenantFiles(Guid tenantId, CancellationToken cancellationToken)
        {
            try
            {
                var tenant = await _tenantStorageService.GetTenantByIdAsync(tenantId, cancellationToken);
                if (tenant is null)
                    return NotFound();

                var result = await _tenantStorageService.GetTenantFilesAsync(tenantId, cancellationToken);
                return Ok(result);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Access denied while getting files for tenant {TenantId}.", tenantId);
                return Forbid();
            }
        }

        /// <summary>Issues an API credential for the tenant selected in the request.</summary>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The new credential and token metadata, or the applicable request error.</returns>
        [HttpPost("api-tokens")]
        [Authorize(Policy = ApiTokenAuthenticationExtensions.AdminOnlyPolicy)]
        [ProducesResponseType(typeof(CreatedApiTokenResponse), StatusCodes.Status201Created)]
        [TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
        public async Task<IActionResult> CreateToken(
            [FromBody] CreateApiTokenRequest request,
            CancellationToken cancellationToken)
        {
            try
            {
                var result = await _tenantStorageService.CreateApiTokenAsync(request, cancellationToken);
                return StatusCode(StatusCodes.Status201Created, CreatedApiTokenResponse.FromResult(result));
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Access denied while creating API token.");
                return Forbid();
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiErrorResponse.Create(HttpContext, "ValidationError", ex.Message));
            }
            catch (InvalidOperationException ex)
            {
                return NotFound(ApiErrorResponse.Create(HttpContext, "TenantNotFound", ex.Message));
            }
        }

        /// <summary>Removes the specified token record.</summary>
        /// <param name="tokenId">Identifier of the administrative API-token record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>An empty successful response when removal succeeds, or the applicable token error.</returns>
        [HttpDelete("api-tokens/{tokenId:guid}")]
        [Authorize(Policy = ApiTokenAuthenticationExtensions.AdminOnlyPolicy)]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
        public async Task<IActionResult> DeleteToken(Guid tokenId, CancellationToken cancellationToken)
        {
            try
            {
                var result = await _tenantStorageService.DeleteApiTokenAsync(tokenId, cancellationToken);
                if (!result)
                    return NotFound(ApiErrorResponse.Create(HttpContext, "FileNotFound", "API token was not found."));

                return NoContent();
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Access denied while revoking token {TokenId}.", tokenId);
                return Forbid();
            }
        }

        /// <summary>Updates the name, permissions and lifecycle settings of a token.</summary>
        /// <param name="tokenId">Identifier of the administrative API-token record.</param>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The updated token metadata, or the applicable request error.</returns>
        [HttpPut("api-tokens/{tokenId:guid}")]
        [Authorize(Policy = ApiTokenAuthenticationExtensions.AdminOnlyPolicy)]
        [ProducesResponseType(typeof(ApiTokenDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
        public async Task<IActionResult> UpdateToken(
            Guid tokenId,
            [FromBody] UpdateApiTokenRequest request,
            CancellationToken cancellationToken)
        {
            try
            {
                var result = await _tenantStorageService.UpdateApiTokenAsync(tokenId, request, cancellationToken);
                return result is null
                    ? NotFound(ApiErrorResponse.Create(HttpContext, "FileNotFound", "API token was not found."))
                    : Ok(result);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Access denied while updating API token {TokenId}.", tokenId);
                return Forbid();
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiErrorResponse.Create(HttpContext, "ValidationError", ex.Message));
            }
        }

        /// <summary>Revokes the credential's ability to authenticate future requests.</summary>
        /// <param name="tokenId">Identifier of the administrative API-token record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The disable result or the applicable token error.</returns>
        [HttpPost("api-tokens/{tokenId:guid}/disable")]
        [Authorize(Policy = ApiTokenAuthenticationExtensions.AdminOnlyPolicy)]
        [TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
        public async Task<IActionResult> DisableToken(Guid tokenId, CancellationToken cancellationToken)
        {
            var result = await _tenantStorageService.RevokeApiTokenAsync(tokenId, cancellationToken);
            return result
                ? NoContent()
                : NotFound(ApiErrorResponse.Create(HttpContext, "FileNotFound", "API token was not found."));
        }

        /// <summary>Replaces the credential and returns the new token material.</summary>
        /// <param name="tokenId">Identifier of the administrative API-token record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>New token material and metadata, or the applicable token error.</returns>
        [HttpPost("api-tokens/{tokenId:guid}/rotate")]
        [Authorize(Policy = ApiTokenAuthenticationExtensions.AdminOnlyPolicy)]
        [ProducesResponseType(typeof(CreatedApiTokenResponse), StatusCodes.Status201Created)]
        [TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
        public async Task<IActionResult> RotateToken(Guid tokenId, CancellationToken cancellationToken)
        {
            try
            {
                var result = await _tenantStorageService.RotateApiTokenAsync(tokenId, cancellationToken);
                return result is null
                    ? NotFound(ApiErrorResponse.Create(HttpContext, "FileNotFound", "API token was not found."))
                    : StatusCode(StatusCodes.Status201Created, CreatedApiTokenResponse.FromResult(result));
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(ApiErrorResponse.Create(HttpContext, "Conflict", ex.Message));
            }
        }

        /// <summary>Adapts the compatibility revoke route to the token disable operation.</summary>
        /// <param name="tokenId">Identifier of the administrative API-token record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The result of the current disable operation.</returns>
        [HttpPost("tokens/{tokenId:guid}/revoke")]
        [ApiExplorerSettings(IgnoreApi = true)]
        [TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
        public Task<IActionResult> RevokeTokenLegacy(Guid tokenId, CancellationToken cancellationToken)
        {
            return DisableToken(tokenId, cancellationToken);
        }

        /// <summary>Queues a durable storage consistency check and describes the queued task.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Metadata for the accepted background task.</returns>
        [HttpPost("storage/check-consistency")]
        [TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
        public async Task<IActionResult> QueueFileStorageConsistencyCheck(CancellationToken cancellationToken)
        {
            var task = FileStorageBackgroundTask.CheckDatabaseConsistency();

            await _backgroundTaskQueue.QueueAsync(task, cancellationToken);

            _logger.LogInformation(
                "File storage consistency check queued by admin request. TaskId={TaskId}",
                task.TaskId);

            return Accepted(new
            {
                task.TaskId,
                task.Type,
                task.CreatedAtUtc,
                Status = BackgroundTaskStatus.Queued,
                StatusName = BackgroundTaskStatus.Queued.ToString()
            });
        }

        /// <summary>Queues removal of records and storage associated with previously deleted tenants.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Metadata for the accepted cleanup task.</returns>
        [HttpPost("storage/cleanup-deleted-tenants")]
        [TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
        public async Task<IActionResult> QueueDeletedTenantCleanup(CancellationToken cancellationToken)
        {
            var task = await QueueDeletedTenantCleanupTaskAsync(cancellationToken);

            return Accepted(new
            {
                task.TaskId,
                task.Type,
                task.CreatedAtUtc,
                Status = BackgroundTaskStatus.Queued,
                StatusName = BackgroundTaskStatus.Queued.ToString()
            });
        }

        /// <summary>Requests removal of orphaned physical content from file storage.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The number of orphan objects removed.</returns>
        [HttpPost("system/cleanup-orphans")]
        [TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
        public async Task<ActionResult<int>> CleanupOrphans(
            CancellationToken cancellationToken)
        {
            var deletedCount = await _fileStorageService.DeleteOrphanFilesAsync(cancellationToken);

            return Ok(new
            {
                DeletedCount = deletedCount
            });
        }

        /// <summary>Reads aggregate and tenant storage counts along with a limited largest-file list.</summary>
        /// <param name="largestFilesLimit">Requested upper bound for the largest-file list.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Storage counts, usage and largest-file records for the dashboard.</returns>
        [HttpGet("storage/statistics")]
        [ProducesResponseType(typeof(StorageStatisticsDto), StatusCodes.Status200OK)]
        [TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
        public async Task<IActionResult> GetStorageStatistics(
            [FromQuery] int largestFilesLimit = 25,
            CancellationToken cancellationToken = default)
        {
            var result = await _storageStatisticsRepository.GetAsync(largestFilesLimit, cancellationToken);
            return Ok(result);
        }

        /// <summary>Lists stored background tasks that are still active.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The active background task list.</returns>
        [HttpGet("storage/tasks/active")]
        [ProducesResponseType(typeof(IReadOnlyList<BackgroundTaskDto>), StatusCodes.Status200OK)]
        [TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
        public async Task<IActionResult> GetActiveBackgroundTasks(CancellationToken cancellationToken)
        {
            var tasks = await _backgroundTaskRepository.GetActiveAsync(cancellationToken);
            return Ok(tasks.Select(ToDto).ToArray());
        }

        /// <summary>Lists completed background tasks up to the requested limit.</summary>
        /// <param name="limit">Requested maximum number of completed task records.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The bounded completed background task list.</returns>
        [HttpGet("storage/tasks/completed")]
        [ProducesResponseType(typeof(IReadOnlyList<BackgroundTaskDto>), StatusCodes.Status200OK)]
        [TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
        public async Task<IActionResult> GetCompletedBackgroundTasks(
            [FromQuery] int limit = 100,
            CancellationToken cancellationToken = default)
        {
            var tasks = await _backgroundTaskRepository.GetCompletedAsync(limit, cancellationToken);
            return Ok(tasks.Select(ToDto).ToArray());
        }

        /// <summary>Retrieves the stored status and result of one background task.</summary>
        /// <param name="taskId">Identifier of the background task to inspect.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Task details or HTTP 404 if the identifier is absent.</returns>
        [HttpGet("storage/tasks/{taskId:guid}")]
        [ProducesResponseType(typeof(BackgroundTaskDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
        public async Task<IActionResult> GetBackgroundTask(Guid taskId, CancellationToken cancellationToken)
        {
            var task = await _backgroundTaskRepository.GetByTaskIdAsync(taskId, cancellationToken);
            return task is null ? NotFound() : Ok(ToDto(task));
        }

        /// <summary>Maps a durable background task into the administration response model.</summary>
        /// <param name="task">Durable task record to map to the web response.</param>
        /// <returns>Web response model containing persisted task state and identifiers.</returns>
        private static BackgroundTaskDto ToDto(BackgroundTask task)
        {
            var typeName = Enum.IsDefined(typeof(FileStorageBackgroundTaskType), (int)task.Type)
                ? ((FileStorageBackgroundTaskType)task.Type).ToString()
                : $"Unknown({task.Type})";

            return new BackgroundTaskDto(
                task.TaskId,
                task.Type,
                typeName,
                task.Status,
                task.Status.ToString(),
                task.TenantId,
                task.Descr,
                task.ValueId,
                task.QueuedAtUtc,
                task.StartedAtUtc,
                task.CompletedAtUtc,
                task.FailedAtUtc,
                task.ErrorMessage,
                task.ResultSummary);
        }

        /// <summary>Creates and submits a durable deleted-tenant cleanup task for the current administrative context.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Task descriptor for the cleanup work submitted to the queue.</returns>
        private async Task<FileStorageBackgroundTask> QueueDeletedTenantCleanupTaskAsync(CancellationToken cancellationToken)
        {
            var task = FileStorageBackgroundTask.CleanupDeletedTenantFiles();
            await _backgroundTaskQueue.QueueAsync(task, cancellationToken);

            _logger.LogInformation(
                "Deleted tenant cleanup queued. TaskId={TaskId}",
                task.TaskId);

            return task;
        }
    }
}
