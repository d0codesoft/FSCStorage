using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.SecurityPermission;

namespace SCP.StorageFSC.Services;

// Resource filters run before model binding, so IFormFile buffering is bounded too.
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

        context.HttpContext.Features.Set<IFormFeature>(new FormFeature(request, new FormOptions
        {
            MultipartBodyLengthLimit = maxPartSize,
            ValueLengthLimit = 4096,
            ValueCountLimit = 8,
            MultipartHeadersLengthLimit = 16 * 1024,
            MemoryBufferThreshold = 64 * 1024
        }));
        await next();
    }
}
