// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Security;
using SCP.StorageFSC.SecurityPermission;
using SCP.StorageFSC.Services;

namespace SCP.StorageFSC.Controllers;

/// <summary>Exposes the administrator-only settings snapshot and optimistic update endpoint.</summary>
/// <param name="settings">System settings service that serves snapshots and performs optimistic updates.</param>
[ApiController]
[Route("ui-api/settings/file-transfer")]
[Authorize(Policy = ApiTokenAuthenticationExtensions.WebUserOnlyPolicy)]
[TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
public sealed class FileTransferSettingsController(ISystemSettingsService settings) : ControllerBase
{
    /// <summary>Returns the persisted configuration and its current publication state.</summary>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>The current settings snapshot or a forbidden response.</returns>
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        try { return Ok(await settings.GetFileTransferSettingsAsync(cancellationToken)); }
        catch (UnauthorizedAccessException) { return Forbid(); }
    }

    /// <summary>Applies a complete transfer configuration using the expected revision from the request.</summary>
    /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>An updated snapshot, a version conflict with the current snapshot, or a validation, publication or authorization error.</returns>
    [HttpPut]
    public async Task<IActionResult> Put([FromBody] FileTransferSettingsUpdateRequest request, CancellationToken cancellationToken)
    {
        try { return Ok(await settings.UpdateFileTransferSettingsAsync(request, cancellationToken)); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (SettingsRevisionConflictException) { return Conflict(await settings.GetFileTransferSettingsAsync(cancellationToken)); }
        catch (SettingsPublicationException ex) { return StatusCode(StatusCodes.Status503ServiceUnavailable, ex.Response); }
        catch (ArgumentException ex) { return BadRequest(ApiErrorResponse.Create(HttpContext, "ValidationError", ex.Message)); }
    }
}
