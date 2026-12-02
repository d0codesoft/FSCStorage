// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using SCP.StorageFSC.Data.Dto;

namespace SCP.StorageFSC.Security;

/// <summary>
/// Rejects cross-origin authentication actions with a JSON authorization error.
/// </summary>
public sealed class SameOriginRequestAttribute : ActionFilterAttribute
{
    /// <summary>
    /// Sets a JSON 403 response when an authentication request fails the origin checks.
    /// </summary>
    /// <param name="context">Action context for the incoming request.</param>
    public override void OnActionExecuting(ActionExecutingContext context)
    {
        if (!IsAllowed(context.HttpContext.Request))
            context.Result = new ObjectResult(ApiErrorResponse.Create(context.HttpContext, "CrossOriginRequest", "Cross-origin authentication requests are not allowed.")) { StatusCode = StatusCodes.Status403Forbidden };
    }

    /// <summary>
    /// Accepts safe methods and checks fetch-site metadata and any origin supplied with other requests.
    /// </summary>
    /// <param name="request">Incoming HTTP request whose method, origin, and target host are checked.</param>
    /// <returns>True if the request satisfies the origin checks. Otherwise, false.</returns>
    internal static bool IsAllowed(HttpRequest request)
    {
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method))
            return true;

        var fetchSite = request.Headers["Sec-Fetch-Site"].ToString();
        if (string.Equals(fetchSite, "cross-site", StringComparison.OrdinalIgnoreCase))
            return false;

        var origins = request.Headers.Origin;
        if (origins.Count == 0)
            return !string.Equals(fetchSite, "same-site", StringComparison.OrdinalIgnoreCase);

        if (origins.Count != 1 || !Uri.TryCreate(origins[0], UriKind.Absolute, out var origin) ||
            !Uri.TryCreate($"{request.Scheme}://{request.Host}", UriKind.Absolute, out var target))
            return false;

        return string.Equals(origin.Scheme, target.Scheme, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(origin.Host, target.Host, StringComparison.OrdinalIgnoreCase) &&
               origin.Port == target.Port && string.IsNullOrEmpty(origin.UserInfo) &&
               origin.AbsolutePath == "/" && string.IsNullOrEmpty(origin.Query) && string.IsNullOrEmpty(origin.Fragment);
    }
}
