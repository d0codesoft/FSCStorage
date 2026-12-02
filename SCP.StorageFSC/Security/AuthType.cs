// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp.filestorage.Security
{
    /// <summary>
    /// Defines the authentication type names stored in request claims.
    /// </summary>
    public static class AuthType
    {
        /// <summary>
        /// Claim value identifying a web session authenticated by cookies.
        /// </summary>
        public const string WebApp = "web_user";
        /// <summary>
        /// Claim value identifying a request authenticated by an API token.
        /// </summary>
        public const string ApiToken = "api_token";
    }
}
