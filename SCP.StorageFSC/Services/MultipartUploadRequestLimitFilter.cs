using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.SecurityPermission;

namespace SCP.StorageFSC.Services;

// Resource filters authorize and cap HTTP bodies before any application reads.
public sealed class MultipartUploadRequestLimitFilter(SystemSettingsRuntimeOptions options, ITenantAuthorizationService authorizationService) : IAsyncResourceFilter
{
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        if (FileUploadAuthorizationFilter.RejectUnauthorized(context, authorizationService))
            return;
        var maxPartSize = options.Multipart.MaxPartSizeBytes;
        var maxRequestSize = maxPartSize > long.MaxValue - 1024 * 1024
            ? long.MaxValue
            : maxPartSize + 1024 * 1024;
        var request = context.HttpContext.Request;
        if (request.ContentLength > maxRequestSize)
        {
            context.Result = new StatusCodeResult(StatusCodes.Status413PayloadTooLarge);
            return;
        }

        var bodyLimit = context.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (bodyLimit is { IsReadOnly: false })
            bodyLimit.MaxRequestBodySize = maxRequestSize;

        await next();
    }
}
