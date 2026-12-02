using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SCP.StorageFSC.Security;
using System.Net;

namespace SCP.StorageFSC.Tests;

public sealed class ServerTransportSecurityTests
{
    [Theory]
    [InlineData("http", null, "203.0.113.2", false, 400)]
    [InlineData("https", null, "203.0.113.2", false, 204)]
    [InlineData("http", "https", "203.0.113.2", true, 400)]
    [InlineData("http", "https", "127.0.0.1", false, 400)]
    [InlineData("http", "https", "127.0.0.1", true, 204)]
    [InlineData("http", "http", "127.0.0.1", true, 400)]
    public async Task Pipeline_AllowsOnlyTlsOrExplicitTrustedTlsProxy(
        string scheme, string? forwardedScheme, string remoteIp, bool forwardedEnabled, int expectedStatus)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ForwardedHeaders:Enabled"] = forwardedEnabled.ToString(),
            ["ForwardedHeaders:KnownProxies:0"] = "127.0.0.1"
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTransportSecurity(configuration);
        await using var provider = services.BuildServiceProvider();
        var builder = new ApplicationBuilder(provider);
        builder.UseTransportSecurity();
        var nextCalled = false;
        builder.Run(context =>
        {
            nextCalled = true;
            context.Response.StatusCode = 204;
            return Task.CompletedTask;
        });
        var context = new DefaultHttpContext { RequestServices = provider };
        context.Request.Scheme = scheme;
        context.Request.Path = "/auth/login";
        context.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp);
        context.Response.Body = new MemoryStream();
        if (forwardedScheme is not null)
            context.Request.Headers["X-Forwarded-Proto"] = forwardedScheme;

        await builder.Build()(context);

        Assert.Equal(expectedStatus, context.Response.StatusCode);
        Assert.Equal(expectedStatus == 204, nextCalled);
        Assert.False(context.Response.Headers.ContainsKey("Location"));
        if (expectedStatus == 400)
            Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public void Pipeline_WhenForwardingEnabledWithoutTrustedProxy_RejectsConfiguration()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ForwardedHeaders:Enabled"] = "true"
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTransportSecurity(configuration);
        using var provider = services.BuildServiceProvider();
        var builder = new ApplicationBuilder(provider);

        Assert.Throws<InvalidOperationException>(() => builder.UseTransportSecurity().Build());
    }

    [Theory]
    [InlineData("/auth/login", true)]
    [InlineData("/ui-api/api-tokens", true)]
    [InlineData("/api/files/123", true)]
    [InlineData("/app.css", false)]
    public async Task Pipeline_PreventsContentSniffingAndSensitiveResponseCaching(string path, bool sensitive)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTransportSecurity(new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();
        var builder = new ApplicationBuilder(provider);
        builder.UseTransportSecurity();
        builder.Run(_ => Task.CompletedTask);
        var context = new DefaultHttpContext { RequestServices = provider };
        context.Request.Scheme = "https";
        context.Request.Path = path;

        await builder.Build()(context);

        Assert.Equal("nosniff", context.Response.Headers.XContentTypeOptions.ToString());
        if (sensitive)
            Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        else
            Assert.Empty(context.Response.Headers.CacheControl.ToString());
    }
}
