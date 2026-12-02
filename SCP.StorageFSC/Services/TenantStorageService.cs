// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Security;
using System.Security.Claims;
using scp.filestorage.Data.Repositories;
using scp.filestorage.Data.Models;
using scp.filestorage.Services.Auth;
using IApiTokenService = scp.filestorage.InterfacesService.IApiTokenService;

namespace SCP.StorageFSC.Services
{
    /// <summary>Coordinates tenant storage management, ownership checks, and tenant-scoped API token operations.</summary>
    public sealed class TenantStorageService : ITenantStorageService
    {
        /// <summary>Repository supplying durable tenant identities and ownership.</summary>
        private readonly ITenantRepository _tenantRepository;
        /// <summary>Repository supplying tenant API token metadata and updates.</summary>
        private readonly IApiTokenRepository _apiTokenRepository;
        /// <summary>Applies the standard active-token and account checks to a presented secret.</summary>
        private readonly IApiTokenService _apiTokenService;
        /// <summary>Repository used to resolve tenant owners and user information.</summary>
        private readonly IUserRepository _userRepository;
        /// <summary>Repository supplying tenant file associations.</summary>
        private readonly ITenantFileRepository _tenantFileRepository;
        /// <summary>Repository supplying shared backing file metadata.</summary>
        private readonly IStoredFileRepository _storedFileRepository;
        /// <summary>Repository that records tenant deletion for deferred storage cleanup.</summary>
        private readonly IDeletedTenantRepository _deletedTenantRepository;
        /// <summary>Source of the current authenticated request identity and administrator role.</summary>
        private readonly IHttpContextAccessor _httpContextAccessor;
        /// <summary>Logger for tenant management operations.</summary>
        private readonly ILogger<TenantStorageService> _logger;

        /// <summary>Initializes tenant management with tenant, user, token, and file repositories.</summary>
        /// <param name="tenantRepository">Repository for tenant identities and ownership.</param>
        /// <param name="apiTokenRepository">Repository for tenant API token operations.</param>
        /// <param name="apiTokenService">Validator for presented API token secrets.</param>
        /// <param name="userRepository">Repository for tenant owner information.</param>
        /// <param name="tenantFileRepository">Repository for tenant file associations.</param>
        /// <param name="storedFileRepository">Repository for backing storage metadata.</param>
        /// <param name="deletedTenantRepository">Repository recording deferred tenant cleanup.</param>
        /// <param name="httpContextAccessor">Accessor for the current caller identity and roles.</param>
        /// <param name="logger">Logger for tenant management operations.</param>
        public TenantStorageService(
            ITenantRepository tenantRepository,
            IApiTokenRepository apiTokenRepository,
            IApiTokenService apiTokenService,
            IUserRepository userRepository,
            ITenantFileRepository tenantFileRepository,
            IStoredFileRepository storedFileRepository,
            IDeletedTenantRepository deletedTenantRepository,
            IHttpContextAccessor httpContextAccessor,
            ILogger<TenantStorageService> logger)
        {
            _tenantRepository = tenantRepository;
            _apiTokenRepository = apiTokenRepository;
            _apiTokenService = apiTokenService;
            _userRepository = userRepository;
            _tenantFileRepository = tenantFileRepository;
            _storedFileRepository = storedFileRepository;
            _deletedTenantRepository = deletedTenantRepository;
            _httpContextAccessor = httpContextAccessor;
            _logger = logger;
        }

        /// <summary>Adds available owner name, email, and activity state to a tenant response.</summary>
        /// <param name="tenantDto">Tenant response whose owner fields are populated.</param>
        /// <param name="cancellationToken">Token used to cancel owner lookup.</param>
        private async Task FillUserInformationToDtoTenant(TenantDto tenantDto, CancellationToken cancellationToken)
        {
            var user = await _userRepository.GetByIdAsync(tenantDto.UserId, cancellationToken);
            if (user is not null)
            {
                tenantDto.UserName = user.Name;
                tenantDto.UserEmail = user.Email ?? string.Empty;
                tenantDto.IsActiveUser = user.IsActive;
            }
        }

        /// <inheritdoc />
        public async Task<TenantDto> CreateTenantAsync(
            CreateTenantRequest request,
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var normalizedName = ValidateTenantName(request.Name);
            var owner = await _userRepository.GetByIdAsync(request.UserId, cancellationToken);
            if (owner is null)
                throw new InvalidOperationException($"User {request.UserId} not found.");

            var existing = await _tenantRepository.GetByNameAsync(normalizedName, cancellationToken);
            if (existing is not null)
                throw new InvalidOperationException($"Tenant with name '{request.Name}' already exists.");

            var entity = new Tenant
            {
                UserId = owner.Id,
                ExternalTenantId = Guid.CreateVersion7(),
                Name = normalizedName,
                IsActive = true,
                CreatedUtc = DateTime.UtcNow
            };

            _ = await _tenantRepository.InsertAsync(entity, cancellationToken);

            _logger.LogInformation(
                "Tenant created. TenantId={TenantId}, TenantGuid={TenantGuid}, Name={TenantName}",
                entity.Id,
                entity.ExternalTenantId,
                entity.Name);

            var result = MapTenant(entity);
            await FillUserInformationToDtoTenant(result, cancellationToken);

            return result;
        }

        /// <inheritdoc />
        public async Task<TenantDto?> UpdateTenantAsync(
            Guid tenantId,
            UpdateTenantRequest request,
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var tenant = await _tenantRepository.GetByIdAsync(tenantId, cancellationToken);
            if (tenant is null)
                return null;

            var normalizedName = ValidateTenantName(request.Name);

            if (!string.Equals(tenant.Name, normalizedName, StringComparison.Ordinal))
            {
                var existing = await _tenantRepository.GetByNameAsync(normalizedName, cancellationToken);
                if (existing is not null && existing.Id != tenantId)
                    throw new InvalidOperationException($"Tenant with name '{request.Name}' already exists.");
            }

            tenant.Name = normalizedName;
            tenant.IsActive = request.IsActive;
            tenant.MarkUpdated();

            var updated = await _tenantRepository.UpdateAsync(tenant, cancellationToken);
            if (!updated)
                return null;

            _logger.LogInformation(
                "Tenant updated. TenantId={TenantId}, TenantGuid={TenantGuid}, Name={TenantName}, IsActive={IsActive}",
                tenant.Id,
                tenant.ExternalTenantId,
                tenant.Name,
                tenant.IsActive);

            var result = MapTenant(tenant);
            await FillUserInformationToDtoTenant(result, cancellationToken);

            return result;
        }

        /// <inheritdoc />
        public async Task<TenantDto?> GetTenantByIdAsync(
            Guid tenantId,
            CancellationToken cancellationToken = default)
        {
            var tenant = await _tenantRepository.GetByIdAsync(tenantId, cancellationToken);
            await DemandAdminOrTenantOwnerAsync(tenant, cancellationToken);

            if (tenant is null)
                return null;

            var tenantDto = MapTenant(tenant);
            await FillUserInformationToDtoTenant(tenantDto, cancellationToken);

            return tenantDto;
        }

        /// <inheritdoc />
        public async Task<TenantDto?> GetTenantByGuidAsync(
            Guid tenantGuid,
            CancellationToken cancellationToken = default)
        {
            var tenant = await _tenantRepository.GetByGuidAsync(tenantGuid, cancellationToken);
            await DemandAdminOrTenantOwnerAsync(tenant, cancellationToken);

            if (tenant is null)
                return null;

            var tenantDto = MapTenant(tenant);
            await FillUserInformationToDtoTenant(tenantDto, cancellationToken);

            return tenantDto;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<TenantDto>> GetTenantsAsync(
            CancellationToken cancellationToken = default)
        {
            IReadOnlyList<Tenant> tenants;

            if (IsCurrentUserAdmin())
            {
                tenants = await _tenantRepository.GetAllAsync(cancellationToken);
            }
            else
            {
                var userId = GetRequiredCurrentUserId();
                tenants = await _tenantRepository.GetByUserIdAsync(userId, cancellationToken);
            }

            var result = tenants.Select(MapTenant).ToList();

            foreach (var tenantDto in result)
            {
                await FillUserInformationToDtoTenant(tenantDto, cancellationToken);
            }

            return result;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<StoredTenantFileDto>> GetTenantFilesAsync(
            Guid tenantId,
            CancellationToken cancellationToken = default)
        {
            var tenant = await _tenantRepository.GetByIdAsync(tenantId, cancellationToken);
            await DemandAdminOrTenantOwnerAsync(tenant, cancellationToken);

            if (tenant is null)
                return [];

            var tenantFiles = await _tenantFileRepository.GetByTenantIdAsync(
                tenant.Id,
                cancellationToken);

            var result = new List<StoredTenantFileDto>(tenantFiles.Count);

            foreach (var tenantFile in tenantFiles)
            {
                var storedFile = await _storedFileRepository.GetByIdAsync(
                    tenantFile.StoredFileId,
                    cancellationToken);

                if (storedFile is null || storedFile.IsDeleted)
                    continue;

                result.Add(MapTenantFile(tenantFile, storedFile));
            }

            return result;
        }
        /// <inheritdoc />
        public async Task<bool> DisableTenantAsync(
            Guid tenantId,
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var tenant = await _tenantRepository.GetByIdAsync(tenantId, cancellationToken);
            if (tenant is null)
                return false;

            if (!tenant.IsActive)
                return true;

            tenant.IsActive = false;

            var updated = await _tenantRepository.UpdateAsync(tenant, cancellationToken);

            if (updated)
            {
                _logger.LogInformation(
                    "Tenant disabled. TenantId={TenantId}, TenantGuid={TenantGuid}",
                    tenant.Id,
                    tenant.ExternalTenantId);
            }

            return updated;
        }

        /// <inheritdoc />
        public async Task<bool> DeleteTenantAsync(
            Guid tenantId,
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var tenant = await _tenantRepository.GetByIdAsync(tenantId, cancellationToken);
            if (tenant is null)
                return false;

            var deleted = await DeleteTenantOwnedDataAsync(tenant, cancellationToken);

            if (deleted)
            {
                _logger.LogInformation(
                    "Tenant deleted. TenantId={TenantId}",
                    tenantId);
            }

            return deleted;
        }

        /// <inheritdoc />
        public async Task<CreatedApiTokenResult> CreateApiTokenAsync(
            CreateApiTokenRequest request,
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            if (string.IsNullOrWhiteSpace(request.Name))
                throw new ArgumentException("Token name is required.", nameof(request));

            var tenant = await _tenantRepository.GetByIdAsync(request.TenantId, cancellationToken);
            if (tenant is null)
                throw new InvalidOperationException($"Tenant {request.TenantId} not found.");

            var effectiveUserId = request.UserId == Guid.Empty ? tenant.UserId : request.UserId;
            if (tenant.UserId != effectiveUserId)
                throw new InvalidOperationException("API token owner must match the tenant owner.");

            var plainTextToken = TokenHashHelper.GenerateToken();
            var tokenHash = TokenHashHelper.ComputeSha256(plainTextToken);

            var entity = new ApiToken
            {
                UserId = effectiveUserId,
                TenantId = request.TenantId,
                Name = request.Name.Trim(),
                TokenHash = tokenHash,
                TokenPrefix = TokenHashHelper.GetPrefix(plainTextToken),
                IsActive = true,
                CanRead = request.CanRead,
                CanWrite = request.CanWrite,
                CanDelete = request.CanDelete,
                IsAdmin = request.IsAdmin,
                CreatedUtc = DateTime.UtcNow,
                ExpiresUtc = request.ExpiresUtc
            };

            _ = await _apiTokenRepository.InsertAsync(entity, cancellationToken);

            _logger.LogInformation(
                "API token created. TokenId={TokenId}, TenantId={TenantId}, IsAdmin={IsAdmin}, Prefix={TokenPrefix}",
                entity.Id,
                entity.TenantId,
                entity.IsAdmin,
                entity.TokenPrefix);

            return new CreatedApiTokenResult
            {
                Token = MapToken(entity),
                PlainTextToken = plainTextToken
            };
        }

        /// <inheritdoc />
        public async Task<CreatedApiTokenResult?> CreateTenantApiTokenAsync(
            Guid tenantId,
            CreateTenantApiTokenRequest request,
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var tenant = await _tenantRepository.GetByIdAsync(tenantId, cancellationToken);
            if (tenant is null)
                return null;

            return await CreateApiTokenAsync(new CreateApiTokenRequest
            {
                UserId = tenant.UserId,
                TenantId = tenant.Id,
                Name = request.Name,
                CanRead = request.CanRead,
                CanWrite = request.CanWrite,
                CanDelete = request.CanDelete,
                IsAdmin = request.IsAdmin,
                ExpiresUtc = request.ExpiresUtc
            }, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<ApiTokenDto?> UpdateApiTokenAsync(
            Guid tokenId,
            UpdateApiTokenRequest request,
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var token = await _apiTokenRepository.GetByIdAsync(tokenId, cancellationToken);
            if (token is null)
                return null;

            token.Name = ValidateTokenName(request.Name);
            token.CanRead = request.CanRead;
            token.CanWrite = request.CanWrite;
            token.CanDelete = request.CanDelete;
            token.IsAdmin = request.IsAdmin;
            token.IsActive = request.IsActive;
            token.ExpiresUtc = request.ExpiresUtc;
            token.RevokedUtc = request.IsActive ? null : token.RevokedUtc ?? DateTime.UtcNow;
            token.MarkUpdated();

            var updated = await _apiTokenRepository.UpdateAsync(token, cancellationToken);
            if (!updated)
                return null;

            _logger.LogInformation(
                "API token updated. TokenId={TokenId}, TenantId={TenantId}, IsActive={IsActive}, IsAdmin={IsAdmin}",
                token.Id,
                token.TenantId,
                token.IsActive,
                token.IsAdmin);

            return MapToken(token);
        }

        /// <inheritdoc />
        public async Task<Guid?> GetClientConfigurationTenantGuidAsync(Guid tenantId, Guid tokenId, string apiToken, CancellationToken cancellationToken = default)
        {
            var tenant = await _tenantRepository.GetByIdAsync(tenantId, cancellationToken);
            if (tenant is null || !tenant.IsActive)
                return null;

            await DemandAdminOrTenantOwnerAsync(tenant, cancellationToken);
            var token = await _apiTokenRepository.GetByIdAsync(tokenId, cancellationToken);
            if (token is null || token.TenantId != tenantId || (!IsCurrentUserAdmin() && token.UserId != GetRequiredCurrentUserId()))
                return null;

            var validation = await _apiTokenService.ValidateAsync(apiToken, cancellationToken);
            return validation is { Success: true } && validation.TokenId == tokenId && validation.TenantId == tenantId
                ? tenant.ExternalTenantId
                : null;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<ApiTokenDto>> GetTenantTokensAsync(
            Guid tenantId,
            CancellationToken cancellationToken = default)
        {
            IReadOnlyList<ApiToken> tokens;

            if (IsCurrentUserAdmin())
            {
                tokens = await _apiTokenRepository.GetByTenantIdAsync(tenantId, cancellationToken);
            }
            else
            {
                var tenant = await _tenantRepository.GetByIdAsync(tenantId, cancellationToken);
                await DemandAdminOrTenantOwnerAsync(tenant, cancellationToken);

                var userId = GetRequiredCurrentUserId();
                tokens = await _apiTokenRepository.GetByTenantIdAndUserIdAsync(tenantId, userId, cancellationToken);
            }

            return tokens.Select(MapToken).ToList();
        }

        /// <inheritdoc />
        public async Task<ApiTokenDto?> GetApiTokenByIdAsync(
            Guid tokenId,
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var token = await _apiTokenRepository.GetByIdAsync(tokenId, cancellationToken);
            return token is null ? null : MapToken(token);
        }

        /// <inheritdoc />
        public async Task<bool> RevokeApiTokenAsync(
            Guid tokenId,
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var token = await _apiTokenRepository.GetByIdAsync(tokenId, cancellationToken);
            if (token is null)
                return false;

            if (!token.IsActive && token.RevokedUtc.HasValue)
                return true;

            var result = await _apiTokenRepository.RevokeAsync(tokenId, DateTime.UtcNow, cancellationToken);

            if (result)
            {
                _logger.LogInformation(
                    "API token revoked. TokenId={TokenId}, TenantId={TenantId}",
                    token.Id,
                    token.TenantId);
            }

            return result;
        }

        /// <inheritdoc />
        public async Task<bool> DeleteApiTokenAsync(
            Guid tokenId,
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            return await _apiTokenRepository.DeleteAsync(tokenId, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<bool> DeleteTenantApiTokenAsync(
            Guid tenantId,
            Guid tokenId,
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var token = await _apiTokenRepository.GetByIdAsync(tokenId, cancellationToken);
            if (token is null || token.TenantId != tenantId)
                return false;

            return await _apiTokenRepository.DeleteAsync(tokenId, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<CreatedApiTokenResult?> RotateApiTokenAsync(
            Guid tokenId,
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var token = await _apiTokenRepository.GetByIdAsync(tokenId, cancellationToken);
            if (token is null)
                return null;

            if (!token.TenantId.HasValue)
                throw new InvalidOperationException("Only tenant-bound API tokens can be rotated.");

            var plainTextToken = TokenHashHelper.GenerateToken();
            var replacement = new ApiToken
            {
                TenantId = token.TenantId,
                Name = token.Name,
                TokenHash = TokenHashHelper.ComputeSha256(plainTextToken),
                TokenPrefix = TokenHashHelper.GetPrefix(plainTextToken),
                IsActive = true,
                CanRead = token.CanRead,
                CanWrite = token.CanWrite,
                CanDelete = token.CanDelete,
                IsAdmin = token.IsAdmin,
                CreatedUtc = DateTime.UtcNow,
                ExpiresUtc = token.ExpiresUtc
            };

            _ = await _apiTokenRepository.InsertAsync(replacement, cancellationToken);
            _ = await _apiTokenRepository.RevokeAsync(tokenId, DateTime.UtcNow, cancellationToken);

            _logger.LogInformation(
                "API token rotated. OldTokenId={OldTokenId}, NewTokenId={NewTokenId}, TenantId={TenantId}, Prefix={TokenPrefix}",
                token.Id,
                replacement.Id,
                replacement.TenantId,
                replacement.TokenPrefix);

            return new CreatedApiTokenResult
            {
                Token = MapToken(replacement),
                PlainTextToken = plainTextToken
            };
        }
        /// <summary>Requires the current request to carry administrator privileges.</summary>
        private void EnsureAdmin()
        {
            if (!IsCurrentUserAdmin())
                throw new UnauthorizedAccessException("Administrative token is required.");
        }

        /// <summary>Checks the current request principal for administrator privileges.</summary>
        /// <returns>True if the principal is an administrator.</returns>
        private bool IsCurrentUserAdmin()
        {
            return _httpContextAccessor.HttpContext?.User?.IsInRole("Admin") == true;
        }

        /// <summary>Reads the authenticated user identifier from the current request.</summary>
        /// <returns>Valid user identifier carried by the principal.</returns>
        private Guid GetRequiredCurrentUserId()
        {
            var user = _httpContextAccessor.HttpContext?.User
                ?? throw new UnauthorizedAccessException("Authenticated user is required.");

            if (!Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
                throw new UnauthorizedAccessException("Authenticated user identifier is missing.");

            return userId;
        }

        /// <summary>Requires administrator or owner access for an existing tenant.</summary>
        /// <param name="tenant">Tenant under authorization, or null when no record exists.</param>
        /// <param name="cancellationToken">Token checked while evaluating access.</param>
        private async Task DemandAdminOrTenantOwnerAsync(Tenant? tenant, CancellationToken cancellationToken)
        {
            if (tenant is null)
                return;

            if (IsCurrentUserAdmin())
                return;

            var userId = GetRequiredCurrentUserId();
            if (tenant.UserId == userId)
                return;

            await Task.CompletedTask;
            throw new UnauthorizedAccessException("Access to another user's tenant is denied.");
        }

        /// <summary>Requires a nonblank tenant name and trims surrounding whitespace.</summary>
        /// <param name="name">Submitted tenant name.</param>
        /// <returns>Trimmed tenant name.</returns>
        private static string ValidateTenantName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Tenant name is required.", nameof(name));

            return name.Trim();
        }
        /// <summary>Requires a nonblank API token name and trims surrounding whitespace.</summary>
        /// <param name="name">Submitted token name.</param>
        /// <returns>Trimmed token name.</returns>
        private static string ValidateTokenName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Token name is required.", nameof(name));

            return name.Trim();
        }
        /// <summary>Records the tenant for deferred cleanup before deleting the active tenant entry.</summary>
        /// <param name="tenant">Tenant marked for deletion.</param>
        /// <param name="cancellationToken">Token used to cancel repository writes.</param>
        /// <returns>Whether the tenant repository deleted the active tenant entry.</returns>
        private async Task<bool> DeleteTenantOwnedDataAsync(Tenant tenant, CancellationToken cancellationToken)
        {
            await _deletedTenantRepository.InsertAsync(new DeletedTenant
            {
                TenantId = tenant.Id,
                UserId = tenant.UserId,
                TenantGuid = tenant.ExternalTenantId,
                TenantName = tenant.Name,
                DeletedUtc = DateTime.UtcNow,
                CreatedUtc = DateTime.UtcNow
            }, cancellationToken);

            return await _tenantRepository.DeleteAsync(tenant.Id, cancellationToken);
        }
        /// <summary>Projects persisted tenant identity, ownership, and status into a response.</summary>
        /// <param name="tenant">Persisted tenant record.</param>
        /// <returns>Tenant response before owner enrichment.</returns>
        private static TenantDto MapTenant(Tenant tenant)
        {
            return new TenantDto
            {
                Id = tenant.Id,
                UserId = tenant.UserId,
                TenantGuid = tenant.ExternalTenantId,
                Name = tenant.Name,
                IsActive = tenant.IsActive,
                CreatedUtc = tenant.CreatedUtc,
                UpdatedUtc = tenant.UpdatedUtc
            };
        }

        /// <summary>Combines tenant file metadata with information about its backing object.</summary>
        /// <param name="tenantFile">Tenant-specific file association.</param>
        /// <param name="storedFile">Stored object holding the file content.</param>
        /// <returns>File response scoped to the tenant association.</returns>
        private static StoredTenantFileDto MapTenantFile(TenantFile tenantFile, StoredFile storedFile)
        {
            return new StoredTenantFileDto
            {
                TenantFileId = tenantFile.Id,
                FileGuid = tenantFile.FileGuid,
                TenantId = tenantFile.TenantId,
                StoredFileId = tenantFile.StoredFileId,
                FileName = tenantFile.FileName,
                Category = tenantFile.Category,
                ExternalKey = tenantFile.ExternalKey,
                ContentType = storedFile.ContentType,
                StateCompress = storedFile.StateCompress,
                FileSize = storedFile.FileSize,
                Sha256 = storedFile.Sha256,
                Crc32 = storedFile.Crc32,
                CreatedUtc = tenantFile.CreatedUtc
            };
        }

        /// <summary>Projects a tenant API token into response metadata.</summary>
        /// <param name="token">Persisted API token record.</param>
        /// <returns>Token metadata response without the usable API key.</returns>
        private static ApiTokenDto MapToken(ApiToken token)
        {
            return new ApiTokenDto
            {
                Id = token.Id,
                UserId = token.UserId,
                TenantId = token.TenantId ?? Guid.Empty,
                Name = token.Name,
                TokenPrefix = token.TokenPrefix,
                IsActive = token.IsActive,
                CanRead = token.CanRead,
                CanWrite = token.CanWrite,
                CanDelete = token.CanDelete,
                IsAdmin = token.IsAdmin,
                CreatedUtc = token.CreatedUtc,
                LastUsedUtc = token.LastUsedUtc,
                ExpiresUtc = token.ExpiresUtc,
                RevokedUtc = token.RevokedUtc
            };
        }
    }
}
