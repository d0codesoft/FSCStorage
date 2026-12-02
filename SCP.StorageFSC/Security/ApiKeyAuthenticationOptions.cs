// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Authentication;

namespace scp.filestorage.Security
{
    /// <summary>
    /// Configures the authentication scheme and request header for API credentials.
    /// </summary>
    public sealed class ApiKeyAuthenticationOptions : AuthenticationSchemeOptions
    {
        /// <summary>
        /// Gets or sets the request header from which the handler reads the API token.
        /// </summary>
        public string HeaderName { get; set; } = "X-Api-Key";
        /// <summary>
        /// Gets or sets the configured name of the API key scheme.
        /// </summary>
        public string SchemeName { get; set; } = "ApiKey";
    }
}
