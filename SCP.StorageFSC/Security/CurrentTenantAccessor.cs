// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Security
{
    /// <summary>
    /// Reads the current tenant context from the active HTTP request.
    /// </summary>
    public sealed class CurrentTenantAccessor : ICurrentTenantAccessor
    {
        /// <summary>
        /// Accessor for the HTTP request whose tenant context is stored in request items.
        /// </summary>
        private readonly IHttpContextAccessor _httpContextAccessor;

        /// <summary>
        /// Initializes a new instance of the HTTP tenant accessor.
        /// </summary>
        /// <param name="httpContextAccessor">Accessor used to resolve the request active on the current asynchronous flow.</param>
        public CurrentTenantAccessor(IHttpContextAccessor httpContextAccessor)
        {
            _httpContextAccessor = httpContextAccessor;
        }

        /// <inheritdoc />
        public CurrentTenantContext? Current =>
            _httpContextAccessor.HttpContext?.GetCurrentTenant();

        /// <inheritdoc />
        public CurrentTenantContext GetRequired() =>
            Current ?? throw new SCP.StorageFSC.Services.TenantAccessDeniedException("Current tenant is not available.");
    }
}
