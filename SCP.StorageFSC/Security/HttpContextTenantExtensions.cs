// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Security
{
    /// <summary>
    /// Provides access to the tenant stored on the HTTP request by authentication middleware.
    /// </summary>
    public static class HttpContextTenantExtensions
    {
        /// <summary>
        /// Retrieves the typed tenant context stored on the request.
        /// </summary>
        /// <param name="httpContext">HTTP request context whose items hold the resolved tenant.</param>
        /// <returns>The resolved tenant context, or null when it is absent.</returns>
        public static CurrentTenantContext? GetCurrentTenant(this HttpContext httpContext)
        {
            if (httpContext.Items.TryGetValue(
                    TenantContextConstants.CurrentTenantContextItemName,
                    out var value) &&
                value is CurrentTenantContext tenantContext)
            {
                return tenantContext;
            }

            return null;
        }

        /// <summary>
        /// Retrieves the tenant context and requires a previously resolved tenant.
        /// </summary>
        /// <param name="httpContext">HTTP request context whose items hold the resolved tenant.</param>
        /// <returns>The resolved tenant and its effective permissions.</returns>
        /// <exception cref="SCP.StorageFSC.Services.TenantAccessDeniedException">The request has no resolved tenant context.</exception>
        public static CurrentTenantContext GetRequiredCurrentTenant(this HttpContext httpContext)
        {
            return httpContext.GetCurrentTenant()
                   ?? throw new SCP.StorageFSC.Services.TenantAccessDeniedException("Current tenant context is not available.");
        }
    }
}
