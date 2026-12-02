using Microsoft.AspNetCore.HttpOverrides;
using SCP.StorageFSC.Data.Dto;
using System.Net;
using System.Security.Authentication;

namespace SCP.StorageFSC.Security;

public static class TransportSecurityExtensions
{
    public static IServiceCollection AddTransportSecurity(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.None;
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();
            options.ForwardLimit = 1;
            if (!configuration.GetValue<bool>("ForwardedHeaders:Enabled"))
                return;

            var addresses = configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [];
            foreach (var address in addresses)
            {
                if (!IPAddress.TryParse(address, out var proxy))
                    throw new InvalidOperationException("ForwardedHeaders:KnownProxies must contain valid IP addresses.");
                options.KnownProxies.Add(proxy);
            }

            if (options.KnownProxies.Count == 0)
                throw new InvalidOperationException("Forwarded headers require at least one explicitly trusted proxy IP address.");

            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.RequireHeaderSymmetry = configuration.GetValue<bool>("ForwardedHeaders:RequireHeaderSymmetry");
        });
        services.Configure<Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions>(options =>
            options.ConfigureHttpsDefaults(https => https.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13));
        services.AddHsts(options => options.MaxAge = TimeSpan.FromDays(365));
        return services;
    }

    public static IApplicationBuilder UseTransportSecurity(this IApplicationBuilder app)
    {
        app.UseForwardedHeaders();
        app.UseHsts();
        return app.Use(async (context, next) =>
        {
            context.Response.Headers.XContentTypeOptions = "nosniff";
            if (context.Request.Path.StartsWithSegments("/auth")
                || context.Request.Path.StartsWithSegments("/ui-api")
                || context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.Headers.CacheControl = "no-store";
            }

            if (context.Request.IsHttps)
            {
                await next(context);
                return;
            }

            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            context.Response.Headers.CacheControl = "no-store";
            await context.Response.WriteAsJsonAsync(ApiErrorResponse.Create(
                context, "HttpsRequired", "HTTPS is required."));
        });
    }
}
