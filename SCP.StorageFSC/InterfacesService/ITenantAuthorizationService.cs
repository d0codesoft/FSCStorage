// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Security;
using SCP.StorageFSC.SecurityPermission;

namespace SCP.StorageFSC.InterfacesService
{
    /// <summary>
    /// Enforces request authentication, token permissions, and same-tenant access.
    /// </summary>
    public interface ITenantAuthorizationService
    {
        /// <summary>
        /// Resolves the authenticated tenant context for the active request.
        /// </summary>
        /// <returns>The established request tenant and its permissions.</returns>
        /// <exception cref="SCP.StorageFSC.Services.TenantAccessDeniedException">The request has no authenticated tenant context.</exception>
        CurrentTenantContext GetRequiredCurrentTenant();

        /// <summary>
        /// Requires an established tenant context for the active request.
        /// </summary>
        void DemandAuthenticated();
        /// <summary>
        /// Requires an authenticated request with administrative token access.
        /// </summary>
        void DemandAdmin();
        /// <summary>
        /// Requires the specified tenant permission, with administrative access satisfying file operations.
        /// </summary>
        /// <param name="permission">Permission required for the requested operation.</param>
        void DemandPermission(TenantPermission permission);

        /// <summary>
        /// Allows an administrator or a request whose tenant matches the internal tenant identifier.
        /// </summary>
        /// <param name="tenantId">Internal identifier of the tenant to authorize.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The authorization check does not observe it.</param>
        Task DemandAdminOrSameTenantAsync(Guid tenantId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Allows an administrator or a request whose tenant matches the public tenant identifier.
        /// </summary>
        /// <param name="tenantGuid">Public identifier of the tenant to authorize.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The authorization check does not observe it.</param>
        Task DemandAdminOrSameTenantGuidAsync(Guid tenantGuid, CancellationToken cancellationToken = default);
    }
}
