// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Services;

namespace SCP.StorageFSC.SecurityPermission;

// File form bodies must be authorized before MVC buffers them during model binding.
/// <summary>
/// Checks write access before MVC binds or buffers the request's upload body.
/// </summary>
/// <param name="authorizationService">Service used to validate the current tenant's write permission.</param>
public sealed class FileUploadAuthorizationFilter(ITenantAuthorizationService authorizationService) : IAsyncResourceFilter
{
    /// <summary>
    /// Invokes the remaining resource pipeline only when the current tenant can upload files.
    /// </summary>
    /// <param name="context">Resource context used to retrieve the request and set an authorization error.</param>
    /// <param name="next">Remaining resource pipeline including model binding.</param>
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        if (!RejectUnauthorized(context, authorizationService))
            await next();
    }

    /// <summary>
    /// Writes a JSON 403 response when the current request lacks tenant write permission.
    /// </summary>
    /// <param name="context">Resource context on which to set the rejection response.</param>
    /// <param name="authorizationService">Service that checks tenant write permission.</param>
    /// <returns>True if the request was rejected. Otherwise, false.</returns>
    internal static bool RejectUnauthorized(ResourceExecutingContext context, ITenantAuthorizationService authorizationService)
    {
        try
        {
            authorizationService.DemandPermission(TenantPermission.Write);
            return false;
        }
        catch (TenantAccessDeniedException ex)
        {
            context.Result = new ObjectResult(ApiErrorResponse.Create(context.HttpContext, "AccessDenied", ex.Message))
            {
                StatusCode = StatusCodes.Status403Forbidden
            };
            return true;
        }
    }
}
