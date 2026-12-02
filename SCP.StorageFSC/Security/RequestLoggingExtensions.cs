// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Serilog;

namespace SCP.StorageFSC.Security
{
    /// <summary>Configures request diagnostics for the application pipeline.</summary>
    public static class RequestLoggingExtensions
    {
        /// <summary>Adds request logging to the HTTP pipeline.</summary>
        /// <param name="app">Application whose services or middleware pipeline receive the configuration.</param>
        /// <returns>The application pipeline with request logging registered.</returns>
        public static IApplicationBuilder UseApplicationRequestLogging(this IApplicationBuilder app)
        {
            return app.UseSerilogRequestLogging(options =>
            {
                options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
                {
                    var tenant = httpContext.GetCurrentTenant();

                    if (tenant is not null)
                    {
                        diagnosticContext.Set("TenantGuid", tenant.TenantGuid);
                        diagnosticContext.Set("TenantId", tenant.TenantId);
                        diagnosticContext.Set("TenantName", tenant.TenantName);
                        diagnosticContext.Set("TokenId", tenant.TokenId);
                        diagnosticContext.Set("IsAdmin", tenant.IsAdmin);
                    }

                    diagnosticContext.Set("RequestHost", httpContext.Request.Host.Value);
                    diagnosticContext.Set("RequestScheme", httpContext.Request.Scheme);
                };
            });
        }
    }
}
