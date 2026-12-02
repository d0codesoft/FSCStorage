// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Services
{
    /// <summary>
    /// Indicates that a request lacks an authenticated tenant context or the required tenant access.
    /// </summary>
    public sealed class TenantAccessDeniedException : Exception
    {
        /// <summary>
        /// Initializes a new instance of the tenant access denial exception.
        /// </summary>
        /// <param name="message">Reason the tenant access check failed.</param>
        public TenantAccessDeniedException(string message)
            : base(message)
        {
        }
    }
}
