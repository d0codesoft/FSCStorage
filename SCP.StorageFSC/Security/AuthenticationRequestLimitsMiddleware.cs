// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Http.Features;
using SCP.StorageFSC.Data.Dto;
using System.Threading.RateLimiting;

namespace SCP.StorageFSC.Security;

/// <summary>
/// Owns the shared fixed-window limiter for authentication requests.
/// </summary>
internal sealed class AuthenticationRequestLimiter : IDisposable
{
    /// <summary>
    /// Gets the limiter allowing 20 requests per minute per remote address with no queuing.
    /// </summary>
    public PartitionedRateLimiter<HttpContext> Requests { get; } = PartitionedRateLimiter.Create<HttpContext, string>(
        context => RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true
            }));

    /// <summary>
    /// Releases the partitioned rate limiter.
    /// </summary>
    public void Dispose() => Requests.Dispose();
}

/// <summary>
/// Applies request rate and body-size limits to authentication POST requests.
/// </summary>
/// <param name="next">Next middleware to run when the request is accepted or exempt.</param>
/// <param name="limiter">Shared authentication rate limiter partitioned by remote address.</param>
internal sealed class AuthenticationRequestLimitsMiddleware(RequestDelegate next, AuthenticationRequestLimiter limiter)
{
    /// <summary>
    /// Enforces per-address quotas and a 64 KiB request body limit for POST requests under the authentication route.
    /// </summary>
    /// <param name="context">Request to check before invoking downstream middleware.</param>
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
