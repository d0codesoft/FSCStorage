// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Security
{
    /// <summary>
    /// Provides access to the tenant context established for the active request.
    /// </summary>
    public interface ICurrentTenantAccessor
    {
        /// <summary>
        /// Gets the resolved tenant context, or null when none is available.
        /// </summary>
        CurrentTenantContext? Current { get; }
        /// <summary>
        /// Requires a resolved tenant context for the current request.
        /// </summary>
        /// <returns>The resolved tenant and its effective permissions.</returns>
        /// <exception cref="SCP.StorageFSC.Services.TenantAccessDeniedException">No tenant context is available.</exception>
        CurrentTenantContext GetRequired();
    }
}
