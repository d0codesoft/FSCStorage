// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.Data.Dto
{
    /// <summary>
    /// Describes the token identity and permissions available after credential validation.
    /// </summary>
    public sealed class ApiTokenValidationResult
    {
        /// <summary>
        /// Gets or initializes whether token validation succeeded.
        /// </summary>
        public bool Success { get; init; }
        /// <summary>
        /// Gets or initializes the internal identifier of the validated token.
        /// </summary>
        public Guid TokenId { get; init; }
        /// <summary>
        /// Gets or initializes the internal identifier of the bound tenant, or null for an unbound token.
        /// </summary>
        public Guid? TenantId { get; init; }
        /// <summary>
        /// Gets or initializes whether the credential grants administrative access.
        /// </summary>
        public bool IsAdmin { get; init; }
        /// <summary>
        /// Gets or initializes the validated token's display name.
        /// </summary>
        public string Name { get; init; } = "";
        /// <summary>
        /// Gets or initializes the role claims to include in the authenticated principal.
        /// </summary>
        public IReadOnlyCollection<string> Roles { get; init; } = Array.Empty<string>();
        /// <summary>
        /// Gets or initializes the granted scope claims used by authorization.
        /// </summary>
        public IReadOnlyCollection<string> Scopes { get; init; } = Array.Empty<string>();
    }
}
