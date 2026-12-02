// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Security
{
    /// <summary>Carries the administrative credential values used by the first-run bootstrap configuration.</summary>
    public sealed class AdminBootstrapConfig
    {
        /// <summary>Gets or sets the bootstrap administrator's account name.</summary>
        public string Name { get; set; } = "Administrator";
        /// <summary>Gets or sets the issued bootstrap API credential stored in the protected configuration.</summary>
        public string Key { get; set; } = string.Empty;
        /// <summary>Gets or sets the initial administrative password stored in the protected configuration.</summary>
        public string Password { get; set; } = string.Empty;
    }
}
