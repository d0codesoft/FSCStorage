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
using scp.filestorage.Data.Models;
using scp.filestorage.Data.Repositories;
using scp.filestorage.Services.Auth;

namespace SCP.StorageFSC.Services
{
    /// <summary>Coordinates user administration, tenant ownership, authentication method management, and security audit access.</summary>
    public sealed class UserStorageService : IUserStorageService
    {
        /// <summary>Repository used to load and update tenants owned by a user.</summary>
        private readonly ITenantRepository _tenantRepository;
        /// <summary>Repository used to list and manage a user's API tokens.</summary>
        private readonly IApiTokenRepository _apiTokenRepository;
        /// <summary>Repository storing user accounts and profile details.</summary>
        private readonly IUserRepository _userRepository;
        /// <summary>Repository used to manage persisted administrator role assignments.</summary>
        private readonly IUserRoleRepository _userRoleRepository;
        /// <summary>Repository used to manage outstanding second-factor challenges.</summary>
        private readonly IUserTwoFactorChallengeRepository _twoFactorChallengeRepository;
        /// <summary>Repository supplying user-owned tenant file associations.</summary>
        private readonly ITenantFileRepository _tenantFileRepository;
        /// <summary>Repository supplying backing file details for tenant file responses.</summary>
        private readonly IStoredFileRepository _storedFileRepository;
        /// <summary>Repository recording deleted tenants for deferred cleanup.</summary>
        private readonly IDeletedTenantRepository _deletedTenantRepository;
        /// <summary>Service creating password hashes for account changes.</summary>
        private readonly IPasswordHashService _passwordHashService;
        /// <summary>Repository storing enrolled second-factor methods.</summary>
        private readonly IUserTwoFactorMethodRepository _twoFactorMethodRepository;
        /// <summary>Repository storing second-factor recovery code state.</summary>
        private readonly IUserRecoveryCodeRepository _recoveryCodeRepository;
        /// <summary>Service hashing verification and recovery codes.</summary>
        private readonly IAuthenticationHashService _authenticationHashService;
        /// <summary>Service recording or reading authentication security events.</summary>
        private readonly IUserAuthenticationAuditService _userAuthenticationAuditService;
        /// <summary>Transport for delivering email verification codes.</summary>
        private readonly IOneTimeCodeSender _oneTimeCodeSender;
        /// <summary>Accessor used to identify and authorize the current request principal.</summary>
        private readonly IHttpContextAccessor _httpContextAccessor;
        /// <summary>Logger for user-management activity.</summary>
        private readonly ILogger<UserStorageService> _logger;

        /// <summary>Initializes user management and its tenant, authentication, and authorization dependencies.</summary>
        /// <param name="tenantRepository">Repository for user-owned tenants.</param>
        /// <param name="apiTokenRepository">Repository for user API tokens.</param>
        /// <param name="userRepository">Repository for accounts and profile information.</param>
        /// <param name="userRoleRepository">Repository for user role assignments.</param>
        /// <param name="twoFactorChallengeRepository">Repository for outstanding second-factor challenges.</param>
        /// <param name="tenantFileRepository">Repository for tenant file associations.</param>
        /// <param name="storedFileRepository">Repository for backing file details.</param>
        /// <param name="deletedTenantRepository">Repository for deferred deleted-tenant cleanup.</param>
        /// <param name="passwordHashService">Service for creating password hashes.</param>
        /// <param name="twoFactorMethodRepository">Repository for enrolled second factors.</param>
        /// <param name="recoveryCodeRepository">Repository for recovery code state.</param>
        /// <param name="authenticationHashService">Service for hashing authentication codes.</param>
        /// <param name="userAuthenticationAuditService">Service for authentication audit events.</param>
        /// <param name="oneTimeCodeSender">Sender for one-time codes.</param>
        /// <param name="httpContextAccessor">Accessor for the authenticated request principal.</param>
        /// <param name="logger">Logger for user management activity.</param>
        public UserStorageService(
            ITenantRepository tenantRepository,
            IApiTokenRepository apiTokenRepository,
            IUserRepository userRepository,
            IUserRoleRepository userRoleRepository,
            IUserTwoFactorChallengeRepository twoFactorChallengeRepository,
            ITenantFileRepository tenantFileRepository,
            IStoredFileRepository storedFileRepository,
            IDeletedTenantRepository deletedTenantRepository,
            IPasswordHashService passwordHashService,
            IUserTwoFactorMethodRepository twoFactorMethodRepository,
            IUserRecoveryCodeRepository recoveryCodeRepository,
            IAuthenticationHashService authenticationHashService,
            IUserAuthenticationAuditService userAuthenticationAuditService,
            IOneTimeCodeSender oneTimeCodeSender,
            IHttpContextAccessor httpContextAccessor,
            ILogger<UserStorageService> logger)
        {
            _tenantRepository = tenantRepository;
            _apiTokenRepository = apiTokenRepository;
            _userRepository = userRepository;
            _userRoleRepository = userRoleRepository;
            _twoFactorChallengeRepository = twoFactorChallengeRepository;
            _tenantFileRepository = tenantFileRepository;
            _storedFileRepository = storedFileRepository;
            _deletedTenantRepository = deletedTenantRepository;
            _passwordHashService = passwordHashService;
            _twoFactorMethodRepository = twoFactorMethodRepository;
            _recoveryCodeRepository = recoveryCodeRepository;
            _authenticationHashService = authenticationHashService;
            _userAuthenticationAuditService = userAuthenticationAuditService;
            _oneTimeCodeSender = oneTimeCodeSender;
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
        public async Task<IReadOnlyList<UserTenantsDto>> GetUsersWithTenantsAsync(
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var users = await _userRepository.GetAllAsync(cancellationToken);
            var tenants = await _tenantRepository.GetAllAsync(cancellationToken);
            var tenantsByUserId = tenants
                .GroupBy(tenant => tenant.UserId)
                .ToDictionary(group => group.Key, group => (IReadOnlyList<TenantDto>)group.Select(MapTenant).ToList());

            foreach (var tenantList in tenantsByUserId.Values)
            {
                foreach (var tenantDto in tenantList)
                {
                    await FillUserInformationToDtoTenant(tenantDto, cancellationToken);
                }
            }

            return users
                .Select(user => new UserTenantsDto
                {
                    UserId = user.Id,
                    UserName = user.Name,
                    Email = user.Email,
                    EmailConfirmed = user.EmailConfirmed,
                    PhoneNumber = user.PhoneNumber,
                    PhoneNumberConfirmed = user.PhoneNumberConfirmed,
                    IsActive = user.IsActive,
                    IsLocked = user.IsLocked && (!user.LockedUntilUtc.HasValue || user.LockedUntilUtc > DateTime.UtcNow),
                    LockedUntilUtc = user.LockedUntilUtc,
                    FailedLoginCount = user.FailedLoginCount,
                    LastFailedLoginUtc = user.LastFailedLoginUtc,
                    LastLoginUtc = user.LastLoginUtc,
                    LastLoginIpAddress = user.LastLoginIpAddress,
                    TwoFactorEnabled = user.TwoFactorEnabled,
                    TwoFactorRequiredForEveryLogin = user.TwoFactorRequiredForEveryLogin,
                    PreferredTwoFactorMethod = user.PreferredTwoFactorMethod,
                    TwoFactorEnabledUtc = user.TwoFactorEnabledUtc,
                    TwoFactorLastUsedUtc = user.TwoFactorLastUsedUtc,
                    MustChangePassword = user.MustChangePassword,
                    PasswordChangedUtc = user.PasswordChangedUtc,
                    PasswordExpiresUtc = user.PasswordExpiresUtc,
                    ExternalUserId = user.ExternalUserId,
                    Comment = user.Comment,
                    Tenants = tenantsByUserId.TryGetValue(user.Id, out var userTenants)
                        ? userTenants
                        : []
                })
                .ToList();
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<UserManagementDto>> GetUsersAsync(
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var users = await _userRepository.GetAllAsync(cancellationToken);
            var tenants = await _tenantRepository.GetAllAsync(cancellationToken);
            var tokens = new List<ApiToken>();

            foreach (var user in users)
            {
                tokens.AddRange(await _apiTokenRepository.GetByUserIdAsync(user.Id, cancellationToken));
            }

            var rolesByUserId = new Dictionary<Guid, bool>();
            foreach (var user in users)
            {
                rolesByUserId[user.Id] = await _userRoleRepository.UserHasRoleAsync(
                    user.Id,
                    SystemRoles.AdministratorId,
                    cancellationToken);
            }

            var tenantsByUserId = tenants
                .GroupBy(tenant => tenant.UserId)
                .ToDictionary(group => group.Key, group => (IReadOnlyList<TenantDto>)group.Select(MapTenant).ToList());

            foreach (var tenantList in tenantsByUserId.Values)
            {
                foreach (var tenantDto in tenantList)
                {
                    await FillUserInformationToDtoTenant(tenantDto, cancellationToken);
                }
            }

            var tenantNamesById = tenants.ToDictionary(x => x.Id, x => x.Name);
            var tokensByUserId = tokens
                .GroupBy(token => token.UserId)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyList<UserApiTokenDto>)group
                        .Select(token => MapUserToken(
                            token,
                            token.TenantId.HasValue && tenantNamesById.TryGetValue(token.TenantId.Value, out var tenantName)
                                ? tenantName
                                : string.Empty))
                        .ToList());

            return users
                .Select(user => new UserManagementDto
                {
                    UserId = user.Id,
                    UserName = user.Name,
                    Email = user.Email,
                    EmailConfirmed = user.EmailConfirmed,
                    PhoneNumber = user.PhoneNumber,
                    PhoneNumberConfirmed = user.PhoneNumberConfirmed,
                    IsActive = user.IsActive,
                    IsLocked = user.IsLocked && (!user.LockedUntilUtc.HasValue || user.LockedUntilUtc > DateTime.UtcNow),
                    LockedUntilUtc = user.LockedUntilUtc,
                    FailedLoginCount = user.FailedLoginCount,
                    LastFailedLoginUtc = user.LastFailedLoginUtc,
                    LastLoginUtc = user.LastLoginUtc,
                    LastLoginIpAddress = user.LastLoginIpAddress,
                    TwoFactorEnabled = user.TwoFactorEnabled,
                    TwoFactorRequiredForEveryLogin = user.TwoFactorRequiredForEveryLogin,
                    PreferredTwoFactorMethod = user.PreferredTwoFactorMethod,
                    TwoFactorEnabledUtc = user.TwoFactorEnabledUtc,
                    TwoFactorLastUsedUtc = user.TwoFactorLastUsedUtc,
                    MustChangePassword = user.MustChangePassword,
                    PasswordChangedUtc = user.PasswordChangedUtc,
                    PasswordExpiresUtc = user.PasswordExpiresUtc,
                    ExternalUserId = user.ExternalUserId,
                    Comment = user.Comment,
                    IsAdmin = rolesByUserId.TryGetValue(user.Id, out var isAdmin) && isAdmin,
                    CreatedUtc = user.CreatedUtc,
                    UpdatedUtc = user.UpdatedUtc,
                    Tenants = tenantsByUserId.TryGetValue(user.Id, out var userTenants) ? userTenants : [],
                    ApiTokens = tokensByUserId.TryGetValue(user.Id, out var userTokens) ? userTokens : []
                })
                .ToList();
        }

        /// <inheritdoc />
        public async Task<UserManagementDto> CreateUserAsync(
            CreateUserRequest request,
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var userName = ValidateUserName(request.Name);
            var normalizedUserName = Normalize(userName);
            var normalizedEmail = NormalizeEmail(request.Email);

            if (await _userRepository.GetByNormalizedNameAsync(normalizedUserName, cancellationToken) is not null)
                throw new InvalidOperationException($"User with name '{request.Name}' already exists.");

            if (normalizedEmail is not null &&
                await _userRepository.GetByNormalizedEmailAsync(normalizedEmail, cancellationToken) is not null)
            {
                throw new InvalidOperationException($"User with email '{request.Email}' already exists.");
            }

            var user = new User
            {
                Name = userName,
                NormalizedName = normalizedUserName,
                Email = NormalizeNullableText(request.Email),
                NormalizedEmail = normalizedEmail,
                PhoneNumber = NormalizeNullableText(request.PhoneNumber),
                PasswordHash = string.Empty,
                IsActive = request.IsActive,
                MustChangePassword = request.MustChangePassword,
                TwoFactorEnabled = false,
                TwoFactorRequiredForEveryLogin = false,
                PreferredTwoFactorMethod = TwoFactorMethodType.None,
                CreatedUtc = DateTime.UtcNow
            };

            var password = string.IsNullOrWhiteSpace(request.TemporaryPassword)
                ? request.Password
                : request.TemporaryPassword;
            if (string.IsNullOrWhiteSpace(password))
                throw new ArgumentException("Temporary password is required.", nameof(request));

            user.PasswordHash = _passwordHashService.HashPassword(user, password);
            user.PasswordChangedUtc = DateTime.UtcNow;

            var created = await _userRepository.InsertAsync(user, cancellationToken);
            if (!created)
                throw new InvalidOperationException("Failed to create user.");

            if (request.IsAdmin)
            {
                await EnsureAdminRoleAsync(user.Id, shouldBeAdmin: true, cancellationToken);
            }

            _logger.LogInformation(
                "User created. UserId={UserId}, UserName={UserName}, IsAdmin={IsAdmin}",
                user.Id,
                user.Name,
                request.IsAdmin);

            return await GetUserManagementAsync(user, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<UserManagementDto?> GetUserAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            return user is null ? null : await GetUserManagementAsync(user, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<UserManagementDto?> UpdateUserAsync(
            Guid userId,
            UpdateUserRequest request,
            CancellationToken cancellationToken = default)
        {
            return await UpdateUserProfileAsync(userId, request, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<UserManagementDto?> UpdateUserProfileAsync(
            Guid userId,
            UpdateUserProfileRequest request,
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return null;

            var userName = ValidateUserName(request.Name);
            var normalizedUserName = Normalize(userName);
            var normalizedEmail = NormalizeEmail(request.Email);

            var existingByName = await _userRepository.GetByNormalizedNameAsync(normalizedUserName, cancellationToken);
            if (existingByName is not null && existingByName.Id != user.Id)
                throw new InvalidOperationException($"User with name '{request.Name}' already exists.");

            if (normalizedEmail is not null)
            {
                var existingByEmail = await _userRepository.GetByNormalizedEmailAsync(normalizedEmail, cancellationToken);
                if (existingByEmail is not null && existingByEmail.Id != user.Id)
                    throw new InvalidOperationException($"User with email '{request.Email}' already exists.");
            }

            user.Name = userName;
            user.NormalizedName = normalizedUserName;
            var email = NormalizeNullableText(request.Email);
            if (!string.Equals(user.Email, email, StringComparison.Ordinal))
            {
                user.EmailConfirmed = false;
                user.SecurityStamp = Guid.NewGuid().ToString("N");
                await DisableEmailTwoFactorMethodAsync(user, cancellationToken);
            }

            user.Email = email;
            user.NormalizedEmail = normalizedEmail;
            user.PhoneNumber = NormalizeNullableText(request.PhoneNumber);
            user.ExternalUserId = NormalizeNullableText(request.ExternalUserId);
            user.Comment = NormalizeNullableText(request.Comment);

            user.MarkUpdated();

            var updated = await _userRepository.UpdateAsync(user, cancellationToken);
            if (!updated)
                return null;

            _logger.LogInformation(
                "User updated. UserId={UserId}, UserName={UserName}, IsActive={IsActive}, IsAdmin={IsAdmin}",
                user.Id,
                user.Name,
                user.IsActive,
                await _userRoleRepository.UserHasRoleAsync(user.Id, SystemRoles.AdministratorId, cancellationToken));

            return await GetUserManagementAsync(user, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<bool> SetUserBlockedAsync(
            Guid userId,
            bool isBlocked,
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return false;

            user.IsLocked = isBlocked;
            user.LockedUntilUtc = isBlocked ? DateTime.UtcNow.AddYears(100) : null;
            user.SecurityStamp = Guid.NewGuid().ToString("N");
            user.MarkUpdated();

            var updated = await _userRepository.UpdateAsync(user, cancellationToken);
            if (updated)
            {
                _logger.LogInformation(
                    "User block state updated. UserId={UserId}, IsBlocked={IsBlocked}",
                    user.Id,
                    isBlocked);
            }

            return updated;
        }

        /// <inheritdoc />
        public async Task<bool> ActivateUserAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            return await SetUserActiveAsync(userId, true, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<bool> DeactivateUserAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            return await SetUserActiveAsync(userId, false, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<bool> LockUserAsync(
            Guid userId,
            DateTime lockedUntilUtc,
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return false;

            user.IsLocked = true;
            user.LockedUntilUtc = lockedUntilUtc.Kind == DateTimeKind.Utc
                ? lockedUntilUtc
                : lockedUntilUtc.ToUniversalTime();
            user.SecurityStamp = Guid.NewGuid().ToString("N");
            user.MarkUpdated();

            return await _userRepository.UpdateAsync(user, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<bool> UnlockUserAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return false;

            user.IsLocked = false;
            user.LockedUntilUtc = null;
            user.FailedLoginCount = 0;
            user.LastFailedLoginUtc = null;
            user.SecurityStamp = Guid.NewGuid().ToString("N");
            user.MarkUpdated();

            return await _userRepository.UpdateAsync(user, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<bool> ResetFailedLoginCountAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return false;

            user.FailedLoginCount = 0;
            user.LastFailedLoginUtc = null;
            user.MarkUpdated();

            return await _userRepository.UpdateAsync(user, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<bool> ResetUserPasswordAsync(
            Guid userId,
            ResetUserPasswordRequest request,
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            if (string.IsNullOrWhiteSpace(request.NewPassword))
                throw new ArgumentException("New password is required.", nameof(request));

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return false;

            user.PasswordHash = _passwordHashService.HashPassword(user, request.NewPassword);
            user.PasswordChangedUtc = DateTime.UtcNow;
            user.SecurityStamp = Guid.NewGuid().ToString("N");
            user.FailedLoginCount = 0;
            user.LastFailedLoginUtc = null;
            user.MustChangePassword = request.MustChangePassword;
            user.PasswordExpiresUtc = null;
            user.MarkUpdated();

            return await _userRepository.UpdateAsync(user, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<bool> ExpireUserPasswordAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return false;

            user.MustChangePassword = true;
            user.PasswordExpiresUtc = DateTime.UtcNow;
            user.MarkUpdated();

            return await _userRepository.UpdateAsync(user, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<bool> ChangeUserEmailAsync(Guid userId, string email, CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var normalizedEmail = NormalizeEmail(email)
                ?? throw new ArgumentException("Email is required.", nameof(email));

            var existing = await _userRepository.GetByNormalizedEmailAsync(normalizedEmail, cancellationToken);
            if (existing is not null && existing.Id != userId)
                throw new InvalidOperationException($"User with email '{email}' already exists.");

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return false;

            user.Email = NormalizeNullableText(email);
            user.NormalizedEmail = normalizedEmail;
            user.EmailConfirmed = false;
            user.SecurityStamp = Guid.NewGuid().ToString("N");
            await DisableEmailTwoFactorMethodAsync(user, cancellationToken);
            user.MarkUpdated();

            return await _userRepository.UpdateAsync(user, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<bool> SendUserEmailConfirmationAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return false;

            if (string.IsNullOrWhiteSpace(user.Email))
                throw new InvalidOperationException("User email is required before confirmation.");

            if (user.EmailConfirmed)
            {
                await EnsureEmailTwoFactorMethodAsync(user, cancellationToken);
                return true;
            }

            var code = CreateNumericCode(6);
            var challenge = new UserTwoFactorChallenge
            {
                UserId = user.Id,
                MethodType = TwoFactorMethodType.Email,
                CodeHash = _authenticationHashService.HashSecret(code),
                Destination = user.Email,
                Status = TwoFactorChallengeStatus.Pending,
                ExpiresUtc = DateTime.UtcNow.AddMinutes(10),
                CreatedIpAddress = _httpContextAccessor.HttpContext?.Connection.RemoteIpAddress?.ToString(),
                UserAgent = _httpContextAccessor.HttpContext?.Request.Headers.UserAgent.ToString()
            };

            await _twoFactorChallengeRepository.InsertAsync(challenge, cancellationToken);
            await _oneTimeCodeSender.SendEmailCodeAsync(user.Email, code, cancellationToken);

            _logger.LogInformation(
                "Email confirmation code sent. UserId={UserId}, Email={MaskedEmail}",
                user.Id,
                MaskEmail(user.Email));

            return true;
        }

        /// <inheritdoc />
        public async Task<bool> ConfirmUserEmailAsync(Guid userId, string code, CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            if (string.IsNullOrWhiteSpace(code))
                throw new ArgumentException("Email confirmation code is required.", nameof(code));

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return false;

            if (string.IsNullOrWhiteSpace(user.Email))
                throw new InvalidOperationException("User email is required before confirmation.");

            var challenges = await _twoFactorChallengeRepository.GetPendingByUserIdAsync(user.Id, cancellationToken);
            var challenge = challenges
                .Where(item =>
                    item.MethodType == TwoFactorMethodType.Email &&
                    item.Status == TwoFactorChallengeStatus.Pending &&
                    string.Equals(item.Destination, user.Email, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(item => item.CreatedUtc)
                .FirstOrDefault();

            if (challenge is null)
                throw new InvalidOperationException("Email confirmation challenge was not found or has expired.");

            if (challenge.ExpiresUtc <= DateTime.UtcNow)
            {
                challenge.Status = TwoFactorChallengeStatus.Expired;
                challenge.MarkUpdated();
                await _twoFactorChallengeRepository.UpdateAsync(challenge, cancellationToken);
                throw new InvalidOperationException("Email confirmation code has expired.");
            }

            var codeHash = _authenticationHashService.HashSecret(code.Trim());
            if (!string.Equals(challenge.CodeHash, codeHash, StringComparison.Ordinal))
            {
                challenge.FailedAttemptCount++;
                if (challenge.FailedAttemptCount >= challenge.MaxFailedAttemptCount)
                {
                    challenge.Status = TwoFactorChallengeStatus.Blocked;
                }

                challenge.MarkUpdated();
                await _twoFactorChallengeRepository.UpdateAsync(challenge, cancellationToken);
                throw new InvalidOperationException("Email confirmation code is invalid.");
            }

            challenge.Status = TwoFactorChallengeStatus.Verified;
            challenge.VerifiedUtc = DateTime.UtcNow;
            challenge.VerifiedIpAddress = _httpContextAccessor.HttpContext?.Connection.RemoteIpAddress?.ToString();
            challenge.MarkUpdated();
            await _twoFactorChallengeRepository.UpdateAsync(challenge, cancellationToken);

            user.EmailConfirmed = true;
            user.SecurityStamp = Guid.NewGuid().ToString("N");
            user.MarkUpdated();
            await _userRepository.UpdateAsync(user, cancellationToken);

            await EnsureEmailTwoFactorMethodAsync(user, cancellationToken);

            _logger.LogInformation(
                "Email confirmed. UserId={UserId}, Email={MaskedEmail}",
                user.Id,
                MaskEmail(user.Email));

            return true;
        }

        /// <inheritdoc />
        public async Task<bool> SetUserEmailConfirmedAsync(Guid userId, bool confirmed, CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return false;

            user.EmailConfirmed = confirmed;
            if (!confirmed)
            {
                await DisableEmailTwoFactorMethodAsync(user, cancellationToken);
            }

            user.MarkUpdated();

            var updated = await _userRepository.UpdateAsync(user, cancellationToken);
            if (updated && confirmed)
            {
                await EnsureEmailTwoFactorMethodAsync(user, cancellationToken);
            }

            return updated;
        }

        /// <inheritdoc />
        public async Task<bool> ChangeUserPhoneAsync(Guid userId, string phoneNumber, CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            if (string.IsNullOrWhiteSpace(phoneNumber))
                throw new ArgumentException("Phone number is required.", nameof(phoneNumber));

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return false;

            user.PhoneNumber = NormalizeNullableText(phoneNumber);
            user.PhoneNumberConfirmed = false;
            user.SecurityStamp = Guid.NewGuid().ToString("N");
            user.MarkUpdated();

            return await _userRepository.UpdateAsync(user, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<bool> SetUserPhoneConfirmedAsync(Guid userId, bool confirmed, CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return false;

            user.PhoneNumberConfirmed = confirmed;
            user.MarkUpdated();

            return await _userRepository.UpdateAsync(user, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<UserTwoFactorStatusDto?> GetUserTwoFactorStatusAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return null;

            var methods = await _twoFactorMethodRepository.GetByUserIdAsync(userId, cancellationToken);
            return new UserTwoFactorStatusDto
            {
                UserId = user.Id,
                TwoFactorEnabled = user.TwoFactorEnabled,
                TwoFactorRequiredForEveryLogin = user.TwoFactorRequiredForEveryLogin,
                PreferredTwoFactorMethod = user.PreferredTwoFactorMethod,
                TwoFactorEnabledUtc = user.TwoFactorEnabledUtc,
                TwoFactorLastUsedUtc = user.TwoFactorLastUsedUtc,
                Methods = methods.Select(method => new UserTwoFactorMethodDto
                {
                    Id = method.Id,
                    MethodType = method.MethodType,
                    IsEnabled = method.IsEnabled,
                    IsConfirmed = method.IsConfirmed,
                    IsDefault = method.IsDefault,
                    MaskedDestination = method.MaskedDestination,
                    ConfirmedUtc = method.ConfirmedUtc,
                    LastUsedUtc = method.LastUsedUtc
                }).ToList()
            };
        }

        /// <inheritdoc />
        public async Task<bool> EnableUserTwoFactorAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return false;

            var methods = await _twoFactorMethodRepository.GetByUserIdAsync(user.Id, cancellationToken);
            if (!methods.Any(method => method.IsEnabled && method.IsConfirmed))
                throw new InvalidOperationException("At least one enabled and confirmed two-factor method is required.");

            user.TwoFactorEnabled = true;
            user.TwoFactorEnabledUtc ??= DateTime.UtcNow;
            user.MarkUpdated();

            return await _userRepository.UpdateAsync(user, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<bool> DisableUserTwoFactorAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return false;

            var methods = await _twoFactorMethodRepository.GetByUserIdAsync(user.Id, cancellationToken);
            foreach (var method in methods)
            {
                method.IsEnabled = false;
                method.IsDefault = false;
                method.MarkUpdated();
                await _twoFactorMethodRepository.UpdateAsync(method, cancellationToken);
            }

            user.TwoFactorEnabled = false;
            user.TwoFactorEnabledUtc = null;
            user.TwoFactorLastUsedUtc = null;
            user.SecurityStamp = Guid.NewGuid().ToString("N");
            user.MarkUpdated();

            return await _userRepository.UpdateAsync(user, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<bool> SetUserPreferredTwoFactorMethodAsync(
            Guid userId,
            SetPreferredTwoFactorMethodRequest request,
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return false;

            user.PreferredTwoFactorMethod = request.PreferredTwoFactorMethod;
            user.MarkUpdated();

            return await _userRepository.UpdateAsync(user, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<bool> SetUserTwoFactorRequiredForEveryLoginAsync(
            Guid userId,
            bool required,
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return false;

            user.TwoFactorRequiredForEveryLogin = required;
            user.MarkUpdated();

            return await _userRepository.UpdateAsync(user, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<bool> ResetUserTwoFactorAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return false;

            var methods = await _twoFactorMethodRepository.GetByUserIdAsync(user.Id, cancellationToken);
            foreach (var method in methods)
            {
                await _twoFactorMethodRepository.DeleteAsync(method.Id, cancellationToken);
            }

            await _recoveryCodeRepository.DeleteByUserIdAsync(user.Id, cancellationToken);

            user.TwoFactorEnabled = false;
            user.TwoFactorEnabledUtc = null;
            user.TwoFactorLastUsedUtc = null;
            user.PreferredTwoFactorMethod = TwoFactorMethodType.None;
            user.SecurityStamp = Guid.NewGuid().ToString("N");
            user.MarkUpdated();

            return await _userRepository.UpdateAsync(user, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<string[]> RegenerateUserRecoveryCodesAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return [];

            var codes = Enumerable.Range(0, 10)
                .Select(_ => CreateRecoveryCode())
                .ToArray();

            await _recoveryCodeRepository.DeleteByUserIdAsync(user.Id, cancellationToken);
            await _recoveryCodeRepository.InsertManyAsync(
                codes.Select(code => new UserRecoveryCode
                {
                    UserId = user.Id,
                    CodeHash = _authenticationHashService.HashSecret(code),
                    CreatedUtc = DateTime.UtcNow
                }),
                cancellationToken);

            user.SecurityStamp = Guid.NewGuid().ToString("N");
            user.MarkUpdated();
            await _userRepository.UpdateAsync(user, cancellationToken);

            return codes;
        }

        /// <inheritdoc />
        public async Task<bool> RefreshUserSecurityStampAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return false;

            user.SecurityStamp = Guid.NewGuid().ToString("N");
            user.MarkUpdated();

            return await _userRepository.UpdateAsync(user, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<UserSessionDto>?> GetUserSessionsAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            EnsureAdmin();
            return await _userRepository.GetByIdAsync(userId, cancellationToken) is null
                ? null
                : [];
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<UserLoginHistoryDto>?> GetUserLoginHistoryAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return null;

            return
            [
                new UserLoginHistoryDto
                {
                    LastLoginUtc = user.LastLoginUtc,
                    LastLoginIpAddress = user.LastLoginIpAddress,
                    LastFailedLoginUtc = user.LastFailedLoginUtc,
                    FailedLoginCount = user.FailedLoginCount,
                    TwoFactorLastUsedUtc = user.TwoFactorLastUsedUtc,
                    PasswordChangedUtc = user.PasswordChangedUtc
                }
            ];
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<UserSecurityEventDto>?> GetUserSecurityEventsAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return null;

            var notifications = await _userAuthenticationAuditService.GetNotificationsAsync(
                userId,
                pageNumber: 1,
                pageSize: 100,
                cancellationToken);

            return notifications.Items
                .Select(item => new UserSecurityEventDto
                {
                    EventType = item.EventType,
                    OccurredUtc = item.CreatedUtc,
                    Description = BuildSecurityEventDescription(item)
                })
                .OrderByDescending(item => item.OccurredUtc)
                .ToList();
        }

        /// <summary>Returns the administrator-visible authentication audit for the selected account.</summary>
        /// <param name="userId">Identifier of the account whose events are requested.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Security events for the account, or null when the account does not exist.</returns>
        public Task<IReadOnlyList<UserSecurityEventDto>?> GetUserAuditAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            return GetUserSecurityEventsAsync(userId, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<bool> IsUserNameUniqueAsync(string name, Guid? excludingUserId = null, CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var normalizedName = Normalize(ValidateUserName(name));
            var user = await _userRepository.GetByNormalizedNameAsync(normalizedName, cancellationToken);
            return user is null || user.Id == excludingUserId;
        }

        /// <inheritdoc />
        public async Task<bool> IsUserEmailUniqueAsync(string email, Guid? excludingUserId = null, CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            var normalizedEmail = NormalizeEmail(email)
                ?? throw new ArgumentException("Email is required.", nameof(email));

            var user = await _userRepository.GetByNormalizedEmailAsync(normalizedEmail, cancellationToken);
            return user is null || user.Id == excludingUserId;
        }

        /// <inheritdoc />
        public async Task<bool> DeleteUserAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            EnsureAdmin();

            if (GetRequiredCurrentUserId() == userId)
                throw new InvalidOperationException("The current administrator cannot delete their own account.");

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return false;

            if (await _userRoleRepository.UserHasRoleAsync(userId, SystemRoles.AdministratorId, cancellationToken))
            {
                await EnsureMoreThanOneAdminAsync(userId, cancellationToken);
            }

            var tenants = await _tenantRepository.GetByUserIdAsync(userId, cancellationToken);

            foreach (var tenant in tenants)
            {
                await DeleteTenantOwnedDataAsync(tenant, cancellationToken);
            }

            var remainingTokens = await _apiTokenRepository.GetByUserIdAsync(userId, cancellationToken);
            foreach (var token in remainingTokens)
            {
                await _apiTokenRepository.DeleteAsync(token.Id, cancellationToken);
            }

            var deleted = await _userRepository.DeleteAsync(userId, cancellationToken);
            if (deleted)
            {
                _logger.LogInformation(
                    "User deleted. UserId={UserId}, UserName={UserName}, DeletedTenantCount={DeletedTenantCount}",
                    user.Id,
                    user.Name,
                    tenants.Count);
            }

            return deleted;
        }

        /// <summary>Requires administrator access and updates whether the specified account is active.</summary>
        /// <param name="userId">Identifier of the account to update.</param>
        /// <param name="isActive">New activity flag for the account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Whether an account was found and the update completed.</returns>
        private async Task<bool> SetUserActiveAsync(
            Guid userId,
            bool isActive,
            CancellationToken cancellationToken)
        {
            EnsureAdmin();

            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
            if (user is null)
                return false;

            if (!isActive && await _userRoleRepository.UserHasRoleAsync(userId, SystemRoles.AdministratorId, cancellationToken))
            {
                await EnsureMoreThanOneAdminAsync(userId, cancellationToken);
            }

            user.IsActive = isActive;
            if (!isActive)
            {
                user.SecurityStamp = Guid.NewGuid().ToString("N");
            }

            user.MarkUpdated();

            return await _userRepository.UpdateAsync(user, cancellationToken);
        }

        /// <summary>Formats an audit description with the event type, outcome, address, and available failure reason.</summary>
        /// <param name="notification">Authentication notification to describe.</param>
        /// <returns>Display text for the security event.</returns>
        private static string BuildSecurityEventDescription(UserAuthenticationNotificationDto notification)
        {
            var status = notification.IsSuccess ? "succeeded" : "failed";
            var reason = string.IsNullOrWhiteSpace(notification.FailureReason)
                ? string.Empty
                : $" Reason: {notification.FailureReason}.";

            return $"{notification.EventType} {status}. IP: {notification.ClientIp}.{reason}";
        }

        /// <summary>Generates a recovery code using nine cryptographically random bytes.</summary>
        /// <returns>Lowercase hexadecimal recovery code.</returns>
        private static string CreateRecoveryCode()
        {
            Span<byte> bytes = stackalloc byte[9];
            System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

        /// <summary>Generates a cryptographically random decimal verification code without leading zeroes.</summary>
        /// <param name="digits">Positive number of decimal digits.</param>
        /// <returns>Generated verification code as text.</returns>
        private static string CreateNumericCode(int digits)
        {
            if (digits <= 0)
                throw new ArgumentOutOfRangeException(nameof(digits));

            var min = (int)Math.Pow(10, digits - 1);
            var max = (int)Math.Pow(10, digits);
            return System.Security.Cryptography.RandomNumberGenerator.GetInt32(min, max).ToString();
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

        /// <summary>Requires a nonblank account name and trims surrounding whitespace.</summary>
        /// <param name="name">Submitted user name.</param>
        /// <returns>Trimmed user name.</returns>
        private static string ValidateUserName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("User name is required.", nameof(name));

            return name.Trim();
        }

        /// <summary>Combines an account with its role, tenants, and API token metadata for administrative display.</summary>
        /// <param name="user">Existing user record to present.</param>
        /// <param name="cancellationToken">Token used to cancel related repository reads.</param>
        /// <returns>Administrative account details with associated tenants and tokens.</returns>
        private async Task<UserManagementDto> GetUserManagementAsync(User user, CancellationToken cancellationToken)
        {
            var tenants = await _tenantRepository.GetByUserIdAsync(user.Id, cancellationToken);
            var tokens = await _apiTokenRepository.GetByUserIdAsync(user.Id, cancellationToken);
            var isAdmin = await _userRoleRepository.UserHasRoleAsync(user.Id, SystemRoles.AdministratorId, cancellationToken);
            var tenantNamesById = tenants.ToDictionary(x => x.Id, x => x.Name);

            return new UserManagementDto
            {
                UserId = user.Id,
                UserName = user.Name,
                Email = user.Email,
                EmailConfirmed = user.EmailConfirmed,
                PhoneNumber = user.PhoneNumber,
                PhoneNumberConfirmed = user.PhoneNumberConfirmed,
                IsActive = user.IsActive,
                IsLocked = user.IsLocked && (!user.LockedUntilUtc.HasValue || user.LockedUntilUtc > DateTime.UtcNow),
                LockedUntilUtc = user.LockedUntilUtc,
                FailedLoginCount = user.FailedLoginCount,
                LastFailedLoginUtc = user.LastFailedLoginUtc,
                LastLoginUtc = user.LastLoginUtc,
                LastLoginIpAddress = user.LastLoginIpAddress,
                TwoFactorEnabled = user.TwoFactorEnabled,
                TwoFactorRequiredForEveryLogin = user.TwoFactorRequiredForEveryLogin,
                PreferredTwoFactorMethod = user.PreferredTwoFactorMethod,
                TwoFactorEnabledUtc = user.TwoFactorEnabledUtc,
                TwoFactorLastUsedUtc = user.TwoFactorLastUsedUtc,
                MustChangePassword = user.MustChangePassword,
                PasswordChangedUtc = user.PasswordChangedUtc,
                PasswordExpiresUtc = user.PasswordExpiresUtc,
                ExternalUserId = user.ExternalUserId,
                Comment = user.Comment,
                IsAdmin = isAdmin,
                CreatedUtc = user.CreatedUtc,
                UpdatedUtc = user.UpdatedUtc,
                Tenants = tenants.Select(MapTenant).ToList(),
                ApiTokens = tokens
                    .Select(token => MapUserToken(
                        token,
                        token.TenantId.HasValue && tenantNamesById.TryGetValue(token.TenantId.Value, out var tenantName)
                            ? tenantName
                            : string.Empty))
                    .ToList()
            };
        }

        /// <summary>Adds or removes the administrator assignment to match the requested state.</summary>
        /// <param name="userId">Identifier of the account whose role is being adjusted.</param>
        /// <param name="shouldBeAdmin">Whether the account should hold the administrator role.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        private async Task EnsureAdminRoleAsync(Guid userId, bool shouldBeAdmin, CancellationToken cancellationToken)
        {
            var existingAssignment = await _userRoleRepository.GetByUserIdAndRoleIdAsync(
                userId,
                SystemRoles.AdministratorId,
                cancellationToken);

            if (shouldBeAdmin)
            {
                if (existingAssignment is null)
                {
                    await _userRoleRepository.InsertAsync(new UserRole
                    {
                        UserId = userId,
                        RoleId = SystemRoles.AdministratorId,
                        CreatedUtc = DateTime.UtcNow
                    }, cancellationToken);
                }

                return;
            }

            if (existingAssignment is not null)
            {
                await _userRoleRepository.DeleteAsync(existingAssignment.Id, cancellationToken);
            }
        }

        /// <summary>Checks that administrator access remains available before removing an administrator.</summary>
        /// <param name="userIdBeingRemoved">Account that would lose administrator access.</param>
        /// <param name="cancellationToken">Token used to cancel account and role lookups.</param>
        private async Task EnsureMoreThanOneAdminAsync(Guid userIdBeingRemoved, CancellationToken cancellationToken)
        {
            var users = await _userRepository.GetAllAsync(cancellationToken);
            var adminCount = 0;

            foreach (var user in users)
            {
                if (await _userRoleRepository.UserHasRoleAsync(user.Id, SystemRoles.AdministratorId, cancellationToken))
                {
                    adminCount++;
                }
            }

            if (adminCount <= 1)
                throw new InvalidOperationException("The last administrator account cannot be removed or demoted.");
        }

        /// <summary>Records the tenant for deferred cleanup before deleting the active tenant entry.</summary>
        /// <param name="tenant">Tenant selected for removal.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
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

        /// <summary>Creates or synchronizes the email second factor when the account has a confirmed address.</summary>
        /// <param name="user">Account with its current email address and confirmation state.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        private async Task EnsureEmailTwoFactorMethodAsync(User user, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(user.Email) || !user.EmailConfirmed)
                return;

            var method = await _twoFactorMethodRepository.GetByUserAndTypeAsync(
                user.Id,
                TwoFactorMethodType.Email,
                cancellationToken);

            var now = DateTime.UtcNow;
            if (method is null)
            {
                await _twoFactorMethodRepository.InsertAsync(new UserTwoFactorMethod
                {
                    UserId = user.Id,
                    MethodType = TwoFactorMethodType.Email,
                    IsEnabled = true,
                    IsConfirmed = true,
                    IsDefault = false,
                    Destination = user.Email,
                    MaskedDestination = MaskEmail(user.Email),
                    ConfirmedUtc = now,
                    CreatedUtc = now
                }, cancellationToken);

                return;
            }

            method.IsEnabled = true;
            method.IsConfirmed = true;
            method.Destination = user.Email;
            method.MaskedDestination = MaskEmail(user.Email);
            method.ConfirmedUtc ??= now;
            method.MarkUpdated();

            await _twoFactorMethodRepository.UpdateAsync(method, cancellationToken);
        }

        /// <summary>Disables an existing email-based second factor for the account.</summary>
        /// <param name="user">Account whose email second factor is being disabled.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        private async Task DisableEmailTwoFactorMethodAsync(User user, CancellationToken cancellationToken)
        {
            var method = await _twoFactorMethodRepository.GetByUserAndTypeAsync(
                user.Id,
                TwoFactorMethodType.Email,
                cancellationToken);

            if (method is null)
                return;

            method.IsEnabled = false;
            method.IsDefault = false;
            method.MarkUpdated();
            await _twoFactorMethodRepository.UpdateAsync(method, cancellationToken);

            var methods = await _twoFactorMethodRepository.GetByUserIdAsync(user.Id, cancellationToken);
            if (methods.Any(item => item.Id != method.Id && item.IsEnabled && item.IsConfirmed))
                return;

            user.TwoFactorEnabled = false;
            user.TwoFactorEnabledUtc = null;
            user.TwoFactorLastUsedUtc = null;
            user.PreferredTwoFactorMethod = TwoFactorMethodType.None;
        }

        /// <summary>Creates a comparison key by trimming and converting text to invariant uppercase.</summary>
        /// <param name="value">Non-null text to normalize.</param>
        /// <returns>Trimmed invariant-uppercase text.</returns>
        private static string Normalize(string value)
        {
            return value.Trim().ToUpperInvariant();
        }

        /// <summary>Creates an invariant uppercase comparison key for a supplied email address.</summary>
        /// <param name="value">Optional email address.</param>
        /// <returns>Trimmed uppercase address, or null when blank.</returns>
        private static string? NormalizeEmail(string? value)
        {
            var normalized = NormalizeNullableText(value);
            return normalized is null ? null : normalized.ToUpperInvariant();
        }

        /// <summary>Treats missing and whitespace-only input as null.</summary>
        /// <param name="value">Optional input text.</param>
        /// <returns>Trimmed text when present, otherwise null.</returns>
        private static string? NormalizeNullableText(string? value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>Obscures the local part of an email address for display.</summary>
        /// <param name="email">Email address to mask.</param>
        /// <returns>Masked address with its domain retained when available.</returns>
        private static string MaskEmail(string email)
        {
            var atIndex = email.IndexOf('@', StringComparison.Ordinal);
            if (atIndex <= 1)
                return "***";

            var name = email[..atIndex];
            var domain = email[(atIndex + 1)..];
            var visibleName = name.Length <= 2 ? name[0].ToString() : name[..2];

            return $"{visibleName}***@{domain}";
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

        /// <summary>Combines token metadata with the current tenant name for user management.</summary>
        /// <param name="token">Persisted token record.</param>
        /// <param name="tenantName">Display name of the related tenant.</param>
        /// <returns>User token metadata response without the usable key.</returns>
        private static UserApiTokenDto MapUserToken(ApiToken token, string tenantName)
        {
            return new UserApiTokenDto
            {
                Id = token.Id,
                UserId = token.UserId,
                TenantId = token.TenantId ?? Guid.Empty,
                TenantName = tenantName,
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
