using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Services;

namespace SCP.StorageFSC.SecurityPermission;

// File form bodies must be authorized before MVC buffers them during model binding.
public sealed class FileUploadAuthorizationFilter(ITenantAuthorizationService authorizationService) : IAsyncResourceFilter
{
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        if (!RejectUnauthorized(context, authorizationService))
            await next();
    }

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
