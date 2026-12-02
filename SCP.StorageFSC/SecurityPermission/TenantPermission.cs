// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.SecurityPermission
{
    /// <summary>
    /// Specifies the operation permission required by a tenant authorization check.
    /// </summary>
    public enum TenantPermission
    {
        /// <summary>
        /// Requires an authenticated tenant context without requiring an additional operation permission.
        /// </summary>
        None = 0,
        /// <summary>
        /// Requires tenant file read access.
        /// </summary>
        Read = 1,
        /// <summary>
        /// Requires tenant file write access.
        /// </summary>
        Write = 2,
        /// <summary>
        /// Requires tenant file delete access.
        /// </summary>
        Delete = 3,
        /// <summary>
        /// Requires administrative access.
        /// </summary>
        Admin = 4
    }

    /// <summary>
    /// Specifies how an endpoint restricts tenant access after authentication.
    /// </summary>
    public enum TenantAccessMode
    {
        /// <summary>
        /// Allows an authenticated caller subject to the endpoint's operation permission.
        /// </summary>
        Authenticated = 0,
        /// <summary>
        /// Restricts access to an administrator.
        /// </summary>
        AdminOnly = 1,
        /// <summary>
        /// Allows an administrator or an API token for the tenant identified by the configured route parameter.
        /// </summary>
        AdminOrSameTenant = 2
    }
}
