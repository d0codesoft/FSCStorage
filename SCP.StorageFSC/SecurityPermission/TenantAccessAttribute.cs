// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Mvc;

namespace SCP.StorageFSC.SecurityPermission
{
    /// <summary>
    /// Attaches a tenant authorization filter to a controller or action.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false)]
    public sealed class TenantAccessAttribute : TypeFilterAttribute
    {
        /// <summary>
        /// Initializes a new instance of the tenant access attribute.
        /// </summary>
        /// <param name="accessMode">Authorization restriction to enforce.</param>
        /// <param name="requiredPermission">Additional operation permission, defaulting to no additional permission.</param>
        /// <param name="routeParameterName">Optional action or route parameter carrying the internal tenant identifier.</param>
        /// <param name="routeParameterGuidName">Optional action or route parameter carrying the public tenant identifier.</param>
        public TenantAccessAttribute(
            TenantAccessMode accessMode,
            TenantPermission requiredPermission = TenantPermission.None,
            string? routeParameterName = null,
            string? routeParameterGuidName = null)
            : base(typeof(TenantAccessFilter))
        {
            Arguments = new object[]
            {
                new TenantAccessOptions
                {
                    AccessMode = accessMode,
                    RequiredPermission = requiredPermission,
                    RouteParameterName = routeParameterName,
                    RouteParameterGuidName = routeParameterGuidName
                }
            };
        }
    }
}
