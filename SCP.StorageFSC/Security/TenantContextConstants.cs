// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Security
{
    /// <summary>
    /// Defines the request item key shared by tenant middleware and accessors.
    /// </summary>
    public static class TenantContextConstants
    {
        /// <summary>
        /// HTTP context item key under which the resolved tenant is stored.
        /// </summary>
        public const string CurrentTenantContextItemName = "__CURRENT_TENANT_CONTEXT__";
    }
}
