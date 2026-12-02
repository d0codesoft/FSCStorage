// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Dto;
using scp.filestorage.InterfacesService;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.Security;
using scp.filestorage.Data.Repositories;

namespace SCP.StorageFSC.Services
{
    /// <summary>
    /// Authenticates database-backed API tokens without retaining their raw credentials.
    /// </summary>
    public sealed class ApiTokenService : IApiTokenService
    {
        /// <summary>
        /// Source of token hashes, ownership, expiration, and permissions.
        /// </summary>
        private readonly IApiTokenRepository _apiTokenRepository;
        /// <summary>
        /// Source of the token owner's active and lockout state.
        /// </summary>
        private readonly IUserRepository _userRepository;

        /// <summary>
        /// Initializes a new instance of the token validation service.
        /// </summary>
        /// <param name="apiTokenRepository">Repository used to find tokens by their SHA-256 hash.</param>
        /// <param name="userRepository">Repository used to check the account that owns the token.</param>
        public ApiTokenService(IApiTokenRepository apiTokenRepository, IUserRepository userRepository)
        {
            _apiTokenRepository = apiTokenRepository;
            _userRepository = userRepository;
        }

        /// <inheritdoc />
        public async Task<ApiTokenValidationResult?> ValidateAsync(
            string presentedToken,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(presentedToken))
                return null;

            var hash = TokenHashHelper.ComputeSha256(presentedToken);

            var token = await _apiTokenRepository.GetByHashAsync(hash, cancellationToken);

            if (token is null || !token.IsActive)
                return null;

            if (token.RevokedUtc.HasValue)
                return null;

            if (token.ExpiresUtc.HasValue && token.ExpiresUtc.Value <= DateTime.UtcNow)
                return null;

            var user = await _userRepository.GetByIdAsync(token.UserId, cancellationToken);
            if (user is null || !user.IsActive ||
                (user.IsLocked && (user.LockedUntilUtc is null || user.LockedUntilUtc > DateTime.UtcNow)))
                return null;

            var scopes = BuildScopes(token);

            return new ApiTokenValidationResult
            {
                Success = true,
                TokenId = token.Id,
                TenantId = token.TenantId,
                IsAdmin = token.IsAdmin,
                Name = token.Name,
                Roles = Array.Empty<string>(),
                Scopes = scopes
            };
        }

        /// <summary>
        /// Converts persisted permission flags into the claim aliases consumed by authorization.
        /// </summary>
        /// <param name="token">Validated token whose permission flags are translated.</param>
        /// <returns>An array containing granted scope aliases, or an empty array when the token grants none.</returns>
        private static string[] BuildScopes(Data.Models.ApiToken token)
        {
            var scopes = new List<string>(3);

            if (token.CanRead)
            {
                scopes.Add("read");
                scopes.Add("files.read");
            }

            if (token.CanWrite)
            {
                scopes.Add("write");
                scopes.Add("files.write");
            }

            if (token.CanDelete)
            {
                scopes.Add("delete");
                scopes.Add("files.delete");
            }

            if (token.IsAdmin)
                scopes.Add("admin");

            return scopes.ToArray();
        }
    }
}
