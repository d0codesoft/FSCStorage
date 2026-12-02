// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SCP.StorageFSC.Security;
using SCP.StorageFSC.SecurityPermission;
using SCP.StorageFSC.Services;
using SCP.StorageFSC.Data.Dto;

namespace SCP.StorageFSC.Controllers;

/// <summary>Exposes administrator-only process transfer counters and historical rate samples.</summary>
/// <param name="monitoring">Process monitoring service supplying counters and history windows.</param>
[ApiController]
[Route("ui-api/transfers")]
[Authorize(Policy = ApiTokenAuthenticationExtensions.WebUserOnlyPolicy)]
[TenantAccess(TenantAccessMode.AdminOnly, TenantPermission.Admin)]
public sealed class TransferMonitoringController(TransferMonitoringService monitoring) : ControllerBase
{
    /// <summary>Returns a non-cacheable monitoring snapshot for an accepted history window.</summary>
    /// <param name="windowSeconds">Requested history length in seconds, one of 60, 300 or 900.</param>
    /// <returns>The current aggregate snapshot, or HTTP 400 when the window is unsupported.</returns>
    [HttpGet]
    public IActionResult Get([FromQuery] int windowSeconds = 60)
    {
        if (windowSeconds is not (60 or 300 or 900))
            return BadRequest(ApiErrorResponse.Create(HttpContext, "ValidationError", "History must be 60, 300, or 900 seconds."));
        Response.Headers.CacheControl = "no-store";
        return Ok(monitoring.GetSnapshot(windowSeconds));
    }
}
