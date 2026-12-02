// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.SecurityPermission;

namespace SCP.StorageFSC.Services;

// Resource filters authorize and cap HTTP bodies before any application reads.
/// <summary>Authorizes multipart requests and limits their body size before model binding or application reads.</summary>
/// <param name="options">Runtime options supplying the current multipart part-size ceiling.</param>
/// <param name="authorizationService">Tenant authorization service used before applying the request body limit.</param>
public sealed class MultipartUploadRequestLimitFilter(SystemSettingsRuntimeOptions options, ITenantAuthorizationService authorizationService) : IAsyncResourceFilter
{
    /// <summary>Rejects unauthorized or oversized requests and sets the server body size limit when it is writable.</summary>
    /// <param name="context">Resource filter context carrying the upload request.</param>
    /// <param name="next">Delegate that continues the authorized request.</param>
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
