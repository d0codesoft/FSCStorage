using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Security;
using SCP.StorageFSC.SecurityPermission;
using SCP.StorageFSC.Services;

namespace SCP.StorageFSC.Controllers;

[ApiController]
[Route("ui-api/settings/file-transfer")]
[Authorize(Policy = ApiTokenAuthenticationExtensions.WebUserOnlyPolicy)]
[TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
public sealed class FileTransferSettingsController(ISystemSettingsService settings) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        try { return Ok(await settings.GetFileTransferSettingsAsync(cancellationToken)); }
        catch (UnauthorizedAccessException) { return Forbid(); }
    }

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
