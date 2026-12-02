// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Dto;

namespace SCP.StorageFSC.InterfacesService
{
    /// <summary>
    /// Records the outcomes of API token authentication and authorization.
    /// </summary>
    public interface IApiAuthenticationAuditService
    {
        /// <summary>
        /// Records a successful token authentication with the resolved token and tenant context.
        /// </summary>
        /// <param name="context">HTTP request whose authentication succeeded.</param>
        /// <param name="result">Validated token details used to identify the audited token.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        Task LogSuccessAsync(HttpContext context, ApiTokenValidationResult result, CancellationToken cancellationToken = default);
        /// <summary>
        /// Records a rejected token authentication attempt.
        /// </summary>
        /// <param name="context">HTTP request whose authentication failed.</param>
        /// <param name="errorMessage">Reason to include in the audit record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        Task LogFailureAsync(HttpContext context, string errorMessage, CancellationToken cancellationToken = default);
        /// <summary>
        /// Records an authenticated API request that lacked the required authorization.
        /// </summary>
        /// <param name="context">HTTP request denied by authorization.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        Task LogForbiddenAsync(HttpContext context, CancellationToken cancellationToken = default);
    }
}
