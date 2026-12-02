// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Dto;

namespace scp.filestorage.InterfacesService
{
    /// <summary>
    /// Validates presented API credentials before a tenant context is established.
    /// </summary>
    public interface IApiTokenService
    {
        /// <summary>
        /// Validates the credential and derives its scopes from the stored token permissions.
        /// </summary>
        /// <param name="presentedToken">Raw API credential received from the caller.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Validated token metadata and scopes, or null when authentication fails.</returns>
        Task<ApiTokenValidationResult?> ValidateAsync(
            string presentedToken,
            CancellationToken cancellationToken = default);
    }
}
