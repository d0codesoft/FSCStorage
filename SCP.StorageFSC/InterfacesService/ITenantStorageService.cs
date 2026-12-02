// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Dto;

namespace SCP.StorageFSC.InterfacesService
{
    /// <summary>
    /// Manages tenant ownership, tenant file listings, and the API credentials tied to tenants.
    /// </summary>
    public interface ITenantStorageService
    {
        /// <summary>
        /// Creates an active tenant with a new public identifier for an existing owner.
        /// </summary>
        /// <param name="request">Tenant name and existing owner's user identifier.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The created tenant and its owner metadata.</returns>
        /// <exception cref="InvalidOperationException">The owner does not exist or the tenant name is already in use.</exception>
        Task<TenantDto> CreateTenantAsync(CreateTenantRequest request, CancellationToken cancellationToken = default);
        /// <summary>
        /// Updates a tenant's name and active status for an administrator.
        /// </summary>
        /// <param name="tenantId">Internal identifier of the target tenant.</param>
        /// <param name="request">Replacement name and active status.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The updated tenant, or null if the tenant is missing or the update fails.</returns>
        Task<TenantDto?> UpdateTenantAsync(Guid tenantId, UpdateTenantRequest request, CancellationToken cancellationToken = default);
        /// <summary>
        /// Finds a tenant by its internal identifier and checks administrator or owner access.
        /// </summary>
        /// <param name="tenantId">Internal identifier of the target tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The tenant with owner metadata, or null if the tenant is missing and the caller can query it.</returns>
        Task<TenantDto?> GetTenantByIdAsync(Guid tenantId, CancellationToken cancellationToken = default);

        /// <summary>Checks that the current web user may export the submitted token for the specified tenant.</summary>
        /// <param name="tenantId">Tenant that owns the token.</param>
        /// <param name="tokenId">Identifier of the token specified by the route.</param>
        /// <param name="apiToken">Full secret presented by the caller.</param>
        /// <param name="cancellationToken">Token used to cancel repository access.</param>
        /// <returns>The public tenant GUID when export is authorized, otherwise null.</returns>
        Task<Guid?> GetClientConfigurationTenantGuidAsync(Guid tenantId, Guid tokenId, string apiToken, CancellationToken cancellationToken = default);
        /// <summary>
        /// Finds a tenant by its public identifier and checks administrator or owner access.
        /// </summary>
        /// <param name="tenantGuid">Public identifier of the requested tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The tenant with owner metadata, or null if the tenant is missing and the caller can query it.</returns>
        Task<TenantDto?> GetTenantByGuidAsync(Guid tenantGuid, CancellationToken cancellationToken = default);
        /// <summary>
        /// Lists all tenants for administrators and owned tenants for other authenticated users.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The tenants visible to the caller, with owner metadata.</returns>
        Task<IReadOnlyList<TenantDto>> GetTenantsAsync(CancellationToken cancellationToken = default);
        /// <summary>
        /// Lists tenant file records backed by existing, undeleted storage objects.
        /// </summary>
        /// <param name="tenantId">Internal identifier of the target tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The available file metadata, or an empty list if an administrator requests a missing tenant.</returns>
        Task<IReadOnlyList<StoredTenantFileDto>> GetTenantFilesAsync(Guid tenantId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Disables a tenant for an administrator, leaving its metadata in storage.
        /// </summary>
        /// <param name="tenantId">Internal identifier of the target tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the tenant was already disabled or the update succeeded. Otherwise, false.</returns>
        Task<bool> DisableTenantAsync(Guid tenantId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Removes tenant-owned records for an administrator and schedules storage reclamation.
        /// </summary>
        /// <param name="tenantId">Internal identifier of the target tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the tenant was deleted. Otherwise, false.</returns>
        Task<bool> DeleteTenantAsync(Guid tenantId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Issues a tenant API credential for the tenant owner and stores its hash.
        /// </summary>
        /// <param name="request">Token name, tenant, permissions, optional expiration, and owner. An empty owner identifier selects the tenant owner.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The new token's metadata and its raw credential, which is available only at issuance.</returns>
        Task<CreatedApiTokenResult> CreateApiTokenAsync(CreateApiTokenRequest request, CancellationToken cancellationToken = default);
        /// <summary>
        /// Issues an API credential whose owner is derived from the specified tenant.
        /// </summary>
        /// <param name="tenantId">Internal identifier of the target tenant.</param>
        /// <param name="request">Token name, permissions, and optional expiration.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The new token metadata and raw credential, or null if the tenant is missing.</returns>
        Task<CreatedApiTokenResult?> CreateTenantApiTokenAsync(Guid tenantId, CreateTenantApiTokenRequest request, CancellationToken cancellationToken = default);
        /// <summary>
        /// Updates an API token's metadata, permissions, and activation for an administrator.
        /// </summary>
        /// <param name="tokenId">Internal identifier of the token record.</param>
        /// <param name="request">Replacement token name, permissions, activation state, and expiration.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The updated token metadata, or null if the token is missing or the update fails.</returns>
        Task<ApiTokenDto?> UpdateApiTokenAsync(Guid tokenId, UpdateApiTokenRequest request, CancellationToken cancellationToken = default);
        /// <summary>
        /// Reads stored metadata for one API token as an administrator.
        /// </summary>
        /// <param name="tokenId">Internal identifier of the token record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The token metadata, or null if the token is missing.</returns>
        Task<ApiTokenDto?> GetApiTokenByIdAsync(Guid tokenId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Lists a tenant's API tokens for an administrator or its authenticated owner.
        /// </summary>
        /// <param name="tenantId">Internal identifier of the target tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching token metadata, without raw credentials.</returns>
        Task<IReadOnlyList<ApiTokenDto>> GetTenantTokensAsync(Guid tenantId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Deactivates an API token and records its UTC revocation time.
        /// </summary>
        /// <param name="tokenId">Internal identifier of the token record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if revocation succeeded or the token was already revoked. Otherwise, false.</returns>
        Task<bool> RevokeApiTokenAsync(Guid tokenId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Removes an API token record by identifier for an administrator.
        /// </summary>
        /// <param name="tokenId">Internal identifier of the token record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the token was deleted. Otherwise, false.</returns>
        Task<bool> DeleteApiTokenAsync(Guid tokenId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Removes an API token for an administrator after verifying that it belongs to the requested tenant.
        /// </summary>
        /// <param name="tenantId">Internal identifier of the target tenant.</param>
        /// <param name="tokenId">Internal identifier of the token record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the matching tenant token was deleted. Otherwise, false.</returns>
        Task<bool> DeleteTenantApiTokenAsync(Guid tenantId, Guid tokenId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Creates a replacement credential for a tenant-bound token and revokes the previous credential.
        /// </summary>
        /// <param name="tokenId">Internal identifier of the token record.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Replacement token metadata and its raw credential, or null if the previous token is missing.</returns>
        /// <exception cref="InvalidOperationException">The original token is not bound to a tenant.</exception>
        Task<CreatedApiTokenResult?> RotateApiTokenAsync(Guid tokenId, CancellationToken cancellationToken = default);
    }
}
