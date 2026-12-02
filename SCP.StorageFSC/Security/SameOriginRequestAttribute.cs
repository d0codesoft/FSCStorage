using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using SCP.StorageFSC.Data.Dto;

namespace SCP.StorageFSC.Security;

public sealed class SameOriginRequestAttribute : ActionFilterAttribute
{
    public override void OnActionExecuting(ActionExecutingContext context)
    {
        if (!IsAllowed(context.HttpContext.Request))
            context.Result = new ObjectResult(ApiErrorResponse.Create(context.HttpContext, "CrossOriginRequest", "Cross-origin authentication requests are not allowed.")) { StatusCode = StatusCodes.Status403Forbidden };
    }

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
