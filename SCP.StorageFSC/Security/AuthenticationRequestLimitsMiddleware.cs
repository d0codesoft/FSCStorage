using Microsoft.AspNetCore.Http.Features;
using SCP.StorageFSC.Data.Dto;
using System.Threading.RateLimiting;

namespace SCP.StorageFSC.Security;

internal sealed class AuthenticationRequestLimiter : IDisposable
{
    public PartitionedRateLimiter<HttpContext> Requests { get; } = PartitionedRateLimiter.Create<HttpContext, string>(
        context => RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true
            }));

    public void Dispose() => Requests.Dispose();
}

internal sealed class AuthenticationRequestLimitsMiddleware(RequestDelegate next, AuthenticationRequestLimiter limiter)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/auth", StringComparison.OrdinalIgnoreCase) ||
            !HttpMethods.IsPost(context.Request.Method))
        {
            await next(context);
            return;
        }

        using var lease = await limiter.Requests.AcquireAsync(context, 1, context.RequestAborted);
        if (!lease.IsAcquired)
        {
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.RetryAfter = "60";
            await context.Response.WriteAsJsonAsync(ApiErrorResponse.Create(context, "TooManyRequests", "Too many authentication requests."), context.RequestAborted);
            return;
        }

        const long maxBodyBytes = 64 * 1024;
        if (context.Request.ContentLength > maxBodyBytes)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            await context.Response.WriteAsJsonAsync(ApiErrorResponse.Create(context, "RequestTooLarge", "Authentication request is too large."), context.RequestAborted);
            return;
        }

        var bodyLimit = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (bodyLimit is { IsReadOnly: false })
            bodyLimit.MaxRequestBodySize = maxBodyBytes;
        await next(context);
    }
}
