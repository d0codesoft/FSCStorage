using Microsoft.AspNetCore.Http;
using SCP.StorageFSC.Security;
using System.Net;

namespace SCP.StorageFSC.Tests;

public sealed class AuthenticationRequestLimitsTests
{
    [Fact]
    public async Task LoginFlood_IsRejectedPerConnectionIpDespiteSpoofedForwardingHeaders()
    {
        using var limiter = new AuthenticationRequestLimiter();
        var calls = 0;
        var pipeline = new AuthenticationRequestLimitsMiddleware(context => { calls++; return Task.CompletedTask; }, limiter);
        for (var number = 0; number < 20; number++)
        {
            var request = Context();
            request.Request.Headers["X-Forwarded-For"] = $"198.51.100.{number}";
            await pipeline.InvokeAsync(request);
            Assert.Equal(200, request.Response.StatusCode);
        }

        var excess = Context();
        await pipeline.InvokeAsync(excess);
        Assert.Equal(429, excess.Response.StatusCode);
        Assert.Equal(20, calls);

        var differentClient = Context();
        differentClient.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.8");
        await pipeline.InvokeAsync(differentClient);
        Assert.Equal(200, differentClient.Response.StatusCode);
        Assert.Equal(21, calls);
    }

    [Fact]
    public async Task OversizedAuthenticationBody_IsRejectedBeforeApplicationProcessing()
    {
        using var limiter = new AuthenticationRequestLimiter();
        var called = false;
        var pipeline = new AuthenticationRequestLimitsMiddleware(context => { called = true; return Task.CompletedTask; }, limiter);
        var request = Context();
        request.Request.ContentLength = 64 * 1024 + 1;

        await pipeline.InvokeAsync(request);

        Assert.Equal(413, request.Response.StatusCode);
        Assert.False(called);
    }

    [Theory]
    [InlineData("/auth/me", "GET")]
    [InlineData("/api/files", "POST")]
    public async Task OtherRequests_AreUnaffected(string path, string method)
    {
        using var limiter = new AuthenticationRequestLimiter();
        var calls = 0;
        var pipeline = new AuthenticationRequestLimitsMiddleware(context => { calls++; return Task.CompletedTask; }, limiter);
        for (var number = 0; number < 25; number++)
        {
            var context = Context();
            context.Request.Path = path;
            context.Request.Method = method;
            context.Request.ContentLength = 1024 * 1024;
            await pipeline.InvokeAsync(context);
            Assert.Equal(200, context.Response.StatusCode);
        }
        Assert.Equal(25, calls);
    }

    private static DefaultHttpContext Context()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
        context.Request.Path = "/auth/login";
        context.Request.Method = "POST";
        context.Response.Body = new MemoryStream();
        context.RequestAborted = TestContext.Current.CancellationToken;
        return context;
    }
}
