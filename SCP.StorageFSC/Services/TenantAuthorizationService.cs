// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Security;
using SCP.StorageFSC.SecurityPermission;

namespace SCP.StorageFSC.Services
{
    /// <summary>
    /// Applies file permissions and tenant matching to the authenticated context of the active request.
    /// </summary>
    public sealed class TenantAuthorizationService : ITenantAuthorizationService
    {
        /// <summary>
        /// Source of the request's authenticated tenant and effective permissions.
        /// </summary>
        private readonly ICurrentTenantAccessor _currentTenantAccessor;
        /// <summary>
        /// Tenant repository supplied during service activation. Tenant matching reads identifiers from the request context.
        /// </summary>
        private readonly ITenantRepository _tenantRepository;

        /// <summary>
        /// Initializes a new instance of the request tenant authorization service.
        /// </summary>
        /// <param name="currentTenantAccessor">Accessor that resolves the authenticated request tenant.</param>
        /// <param name="tenantRepository">Tenant repository supplied to the service.</param>
        public TenantAuthorizationService(
            ICurrentTenantAccessor currentTenantAccessor,
            ITenantRepository tenantRepository)
        {
            _currentTenantAccessor = currentTenantAccessor;
            _tenantRepository = tenantRepository;
        }

        /// <inheritdoc />
        public CurrentTenantContext GetRequiredCurrentTenant()
        {
            return _currentTenantAccessor.GetRequired();
        }

        /// <inheritdoc />
        public void DemandAuthenticated()
        {
            _ = _currentTenantAccessor.GetRequired();
        }

        /// <inheritdoc />
        public void DemandAdmin()
        {
            var current = _currentTenantAccessor.GetRequired();

            if (!current.IsAdmin)
                throw new TenantAccessDeniedException("Administrative token is required.");
        }

        /// <inheritdoc />
        public void DemandPermission(TenantPermission permission)
        {
            var current = _currentTenantAccessor.GetRequired();

            var allowed = permission switch
            {
                TenantPermission.None => true,
                TenantPermission.Read => current.CanRead || current.IsAdmin,
                TenantPermission.Write => current.CanWrite || current.IsAdmin,
                TenantPermission.Delete => current.CanDelete || current.IsAdmin,
                TenantPermission.Admin => current.IsAdmin,
                _ => false
            };

            if (!allowed)
                throw new TenantAccessDeniedException($"Permission '{permission}' is required.");
        }

        /// <inheritdoc />
        public Task DemandAdminOrSameTenantAsync(Guid tenantId, CancellationToken cancellationToken = default)
        {
            var current = _currentTenantAccessor.GetRequired();

            if (current.IsAdmin)
                return Task.CompletedTask;

            if (current.TenantId == tenantId)
                return Task.CompletedTask;

            throw new TenantAccessDeniedException("Access denied for another tenant.");
        }

        /// <inheritdoc />
        public async Task DemandAdminOrSameTenantGuidAsync(Guid tenantGuid, CancellationToken cancellationToken = default)
        {
            var current = _currentTenantAccessor.GetRequired();

            if (current.IsAdmin)
                return;

            if (current.TenantGuid == tenantGuid)
                return;

            throw new TenantAccessDeniedException("Access denied for another tenant.");
        }
    }
}
