using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SCP.StorageFSC.Security;
using SCP.StorageFSC.SecurityPermission;
using SCP.StorageFSC.Services;
using SCP.StorageFSC.Data.Dto;

namespace SCP.StorageFSC.Controllers;

[ApiController]
[Route("ui-api/transfers")]
[Authorize(Policy = ApiTokenAuthenticationExtensions.WebUserOnlyPolicy)]
[TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
public sealed class TransferMonitoringController(TransferMonitoringService monitoring) : ControllerBase
{
    [HttpGet]
    public IActionResult Get([FromQuery] int windowSeconds = 60)
    {
        if (windowSeconds is not (60 or 300 or 900))
            return BadRequest(ApiErrorResponse.Create(HttpContext, "ValidationError", "History must be 60, 300, or 900 seconds."));
        Response.Headers.CacheControl = "no-store";
        return Ok(monitoring.GetSnapshot(windowSeconds));
    }
}
