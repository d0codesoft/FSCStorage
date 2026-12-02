// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Models;
using scp.filestorage.Data.Repositories;
using SCP.StorageFSC.Data.Models;
using System.Security.Cryptography;

namespace scp.filestorage.Services.Auth
{
    /// <summary>
    /// Coordinates password authentication, persisted login challenges, and second-factor verification.
    /// </summary>
    public sealed class AuthenticationService : IAuthenticationService
    {
        /// <summary>
        /// Failed password attempts allowed before the repository applies lockout.
        /// </summary>
        private const int MaxFailedPasswordAttempts = 5;
        /// <summary>
        /// Duration of a lockout triggered by failed password attempts.
        /// </summary>
        private static readonly TimeSpan UserLockoutDuration = TimeSpan.FromMinutes(15);
        /// <summary>
        /// Validity period of a login challenge before the second factor must be verified.
        /// </summary>
        private static readonly TimeSpan LoginChallengeLifetime = TimeSpan.FromMinutes(5);
        /// <summary>
        /// Validity period of an issued email or SMS verification code.
        /// </summary>
        private static readonly TimeSpan TwoFactorCodeLifetime = TimeSpan.FromMinutes(5);

        /// <summary>
        /// Repository for account identity, state, and changes to authentication status.
        /// </summary>
        private readonly IUserRepository _userRepository;
        /// <summary>
        /// Repository for enrolled factors and used authenticator time steps.
        /// </summary>
        private readonly IUserTwoFactorMethodRepository _twoFactorMethodRepository;
        /// <summary>
        /// Repository for challenge state and attempt tracking for delivered codes.
        /// </summary>
        private readonly IUserTwoFactorChallengeRepository _twoFactorChallengeRepository;
        /// <summary>
        /// Repository for pending password-verified sign-in challenges.
        /// </summary>
        private readonly IUserLoginChallengeRepository _loginChallengeRepository;
        /// <summary>
        /// Repository for hashed single-use recovery codes.
        /// </summary>
        private readonly IUserRecoveryCodeRepository _recoveryCodeRepository;
        /// <summary>
        /// Repository for assigned account roles.
        /// </summary>
        private readonly IUserRoleRepository _userRoleRepository;
        /// <summary>
        /// Service that verifies submitted passwords and hashes replacements.
        /// </summary>
        private readonly IPasswordHashService _passwordHashService;
        /// <summary>
        /// Service that hashes one-time codes and login challenge tokens.
        /// </summary>
        private readonly IAuthenticationHashService _hashService;
        /// <summary>
        /// Protector for persisted authenticator enrollment secrets.
        /// </summary>
        private readonly IAuthenticationSecretProtector _secretProtector;
        /// <summary>
        /// Service that makes and verifies time-based authenticator codes.
        /// </summary>
        private readonly ITotpService _totpService;
        /// <summary>
        /// Sender for email or SMS verification codes.
        /// </summary>
        private readonly IOneTimeCodeSender _oneTimeCodeSender;
        /// <summary>
        /// Encoder that renders an authenticator provisioning URI as a QR code.
        /// </summary>
        private readonly IQrCodeService _qrCodeService;

        /// <summary>
        /// Initializes a new instance of the account authentication service.
        /// </summary>
        /// <param name="userRepository">Repository for account identity, state, and changes to authentication status.</param>
        /// <param name="twoFactorMethodRepository">Repository for enrolled factors and used authenticator time steps.</param>
        /// <param name="twoFactorChallengeRepository">Repository for challenge state and attempt tracking for delivered codes.</param>
        /// <param name="loginChallengeRepository">Repository for pending password-verified sign-in challenges.</param>
        /// <param name="recoveryCodeRepository">Repository for hashed single-use recovery codes.</param>
        /// <param name="userRoleRepository">Repository for assigned account roles.</param>
        /// <param name="passwordHashService">Service that verifies submitted passwords and hashes replacements.</param>
        /// <param name="hashService">Service that hashes one-time codes and login challenge tokens.</param>
        /// <param name="secretProtector">Protector for persisted authenticator enrollment secrets.</param>
        /// <param name="totpService">Service that makes and verifies time-based authenticator codes.</param>
        /// <param name="oneTimeCodeSender">Sender for email or SMS verification codes.</param>
        /// <param name="qrCodeService">Encoder that renders an authenticator provisioning URI as a QR code.</param>
        public AuthenticationService(
            IUserRepository userRepository,
            IUserTwoFactorMethodRepository twoFactorMethodRepository,
            IUserTwoFactorChallengeRepository twoFactorChallengeRepository,
            IUserLoginChallengeRepository loginChallengeRepository,
            IUserRecoveryCodeRepository recoveryCodeRepository,
            IUserRoleRepository userRoleRepository,
            IPasswordHashService passwordHashService,
            IAuthenticationHashService hashService,
            IAuthenticationSecretProtector secretProtector,
            ITotpService totpService,
            IOneTimeCodeSender oneTimeCodeSender,
            IQrCodeService qrCodeService)
        {
            _userRepository = userRepository;
            _twoFactorMethodRepository = twoFactorMethodRepository;
            _twoFactorChallengeRepository = twoFactorChallengeRepository;
            _loginChallengeRepository = loginChallengeRepository;
            _recoveryCodeRepository = recoveryCodeRepository;
            _userRoleRepository = userRoleRepository;
            _passwordHashService = passwordHashService;
            _hashService = hashService;
            _secretProtector = secretProtector;
            _totpService = totpService;
            _oneTimeCodeSender = oneTimeCodeSender;
            _qrCodeService = qrCodeService;
        }

        /// <inheritdoc />
        public async Task<LoginResult> LoginAsync(
            LoginRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            var login = request.Login.Trim();

            if (string.IsNullOrWhiteSpace(login) || string.IsNullOrWhiteSpace(request.Password))
            {
                return new LoginResult
                {
                    Status = AuthLoginStatus.InvalidCredentials
                };
            }

            var user = await FindUserByLoginAsync(login, cancellationToken);

            if (user is null)
            {
                return new LoginResult
                {
                    Status = AuthLoginStatus.UserNotFound
                };
            }

            var validationStatus = ValidateUserState(user);

            if (validationStatus != AuthLoginStatus.Success)
            {
                return new LoginResult
                {
                    Status = validationStatus,
                    UserId = user.Id,
                    UserName = user.Name
                };
            }

            var passwordValid = _passwordHashService.VerifyPassword(user, request.Password);

            if (!passwordValid)
            {
                await RegisterFailedPasswordAttemptAsync(user, cancellationToken);

                return new LoginResult
                {
                    Status = AuthLoginStatus.InvalidCredentials,
                    UserId = user.Id,
                    UserName = user.Name
                };
            }

            if (!await RegisterSuccessfulPasswordAttemptAsync(user, request.IpAddress, cancellationToken))
                return new LoginResult { Status = AuthLoginStatus.InvalidCredentials };

            if (user.MustChangePassword)
            {
                return new LoginResult
                {
                    Status = AuthLoginStatus.PasswordChangeRequired,
                    UserId = user.Id,
                    UserName = user.Name
                };
            }

            if (user.PasswordExpiresUtc is not null && user.PasswordExpiresUtc <= DateTime.UtcNow)
            {
                return new LoginResult
                {
                    Status = AuthLoginStatus.PasswordExpired,
                    UserId = user.Id,
                    UserName = user.Name
                };
            }

            if (user.TwoFactorEnabled && user.TwoFactorRequiredForEveryLogin)
            {
                var twoFactorMethod = await ResolveTwoFactorMethodAsync(user, cancellationToken);

                if (twoFactorMethod is null)
                {
                    return new LoginResult
                    {
                        Status = AuthLoginStatus.InvalidCredentials,
                        UserId = user.Id,
                        UserName = user.Name
                    };
                }

                if (twoFactorMethod.MethodType is TwoFactorMethodType.AuthenticatorApp &&
                    !string.IsNullOrWhiteSpace(request.TwoFactorCode))
                {
                    var authenticatorVerified = await VerifyAuthenticatorCodeAsync(
                        user.Id,
                        request.TwoFactorCode,
                        cancellationToken);

                    if (authenticatorVerified)
                    {
                        if (!await _userRepository.RecordAuthenticationSuccessAsync(user.Id, user.SecurityStamp, true, true, request.IpAddress, cancellationToken))
                            return new LoginResult { Status = AuthLoginStatus.InvalidCredentials };

                        var authenticatedRoles = await GetUserRoleNamesAsync(user.Id, cancellationToken);

                        return new LoginResult
                        {
                            Status = AuthLoginStatus.Success,
                            SecurityStamp = user.SecurityStamp,
                            UserId = user.Id,
                            UserName = user.Name,
                            Roles = authenticatedRoles
                        };
                    }
                }

                var plainChallengeToken = CreateSecureToken();
                var challengeTokenHash = _hashService.HashSecret(plainChallengeToken);
                var expiresUtc = DateTime.UtcNow.Add(LoginChallengeLifetime);

                Guid? twoFactorChallengeId = null;

                if (twoFactorMethod.MethodType is TwoFactorMethodType.Email or TwoFactorMethodType.Sms)
                {
                    var code = CreateNumericCode(6);
                    var codeHash = _hashService.HashSecret(code);

                    var destination = GetTwoFactorDestination(user, twoFactorMethod);

                    var challenge = new UserTwoFactorChallenge
                    {
                        UserId = user.Id,
                        UserTwoFactorMethodId = twoFactorMethod.Id,
                        MethodType = twoFactorMethod.MethodType,
                        CodeHash = codeHash,
                        Destination = destination,
                        Status = TwoFactorChallengeStatus.Pending,
                        ExpiresUtc = DateTime.UtcNow.Add(TwoFactorCodeLifetime),
                        CreatedIpAddress = request.IpAddress,
                        UserAgent = request.UserAgent
                    };

                    await _twoFactorChallengeRepository.InsertAsync(challenge, cancellationToken);

                    twoFactorChallengeId = challenge.Id;

                    if (twoFactorMethod.MethodType == TwoFactorMethodType.Email)
                    {
                        await _oneTimeCodeSender.SendEmailCodeAsync(destination, code, cancellationToken);
                    }
                    else
                    {
                        await _oneTimeCodeSender.SendSmsCodeAsync(destination, code, cancellationToken);
                    }
                }

                var loginChallenge = new UserLoginChallenge
                {
                    UserId = user.Id,
                    ChallengeTokenHash = challengeTokenHash,
                    SecurityStamp = user.SecurityStamp,
                    MethodType = twoFactorMethod.MethodType,
                    TwoFactorChallengeId = twoFactorChallengeId,
                    Status = UserLoginChallengeStatus.Pending,
                    ExpiresUtc = expiresUtc,
                    IpAddress = request.IpAddress,
                    UserAgent = request.UserAgent
                };

                await _loginChallengeRepository.InsertAsync(loginChallenge, cancellationToken);

                return new LoginResult
                {
                    Status = AuthLoginStatus.TwoFactorRequired,
                    UserId = user.Id,
                    UserName = user.Name,
                    RequiresTwoFactor = true,
                    TwoFactorMethod = twoFactorMethod.MethodType,
                    ChallengeToken = plainChallengeToken,
                    ChallengeExpiresUtc = expiresUtc
                };
            }

            var roles = await GetUserRoleNamesAsync(user.Id, cancellationToken);

            return new LoginResult
            {
                Status = AuthLoginStatus.Success,
                SecurityStamp = user.SecurityStamp,
                UserId = user.Id,
                UserName = user.Name,
                Roles = roles
            };
        }

        /// <inheritdoc />
        public async Task<VerifyTwoFactorResult> VerifyTwoFactorAsync(
            VerifyTwoFactorRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            if (string.IsNullOrWhiteSpace(request.ChallengeToken) || string.IsNullOrWhiteSpace(request.Code))
            {
                return new VerifyTwoFactorResult
                {
                    Status = TwoFactorVerifyStatus.InvalidChallenge
                };
            }

            var challengeTokenHash = _hashService.HashSecret(request.ChallengeToken);

            var loginChallenge = await _loginChallengeRepository.GetByTokenHashAsync(
                challengeTokenHash,
                cancellationToken);

            if (loginChallenge is null || loginChallenge.Status != UserLoginChallengeStatus.Pending || loginChallenge.CompletedUtc is not null)
            {
                return new VerifyTwoFactorResult
                {
                    Status = TwoFactorVerifyStatus.InvalidChallenge
                };
            }

            if (loginChallenge.ExpiresUtc <= DateTime.UtcNow)
            {
                loginChallenge.Status = UserLoginChallengeStatus.Expired;
                loginChallenge.MarkUpdated();

                await _loginChallengeRepository.UpdateAsync(loginChallenge, cancellationToken);

                return new VerifyTwoFactorResult
                {
                    Status = TwoFactorVerifyStatus.ChallengeExpired,
                    UserId = loginChallenge.UserId
                };
            }

            if (loginChallenge.FailedAttemptCount >= loginChallenge.MaxFailedAttemptCount)
            {
                loginChallenge.Status = UserLoginChallengeStatus.Blocked;
                loginChallenge.MarkUpdated();

                await _loginChallengeRepository.UpdateAsync(loginChallenge, cancellationToken);

                return new VerifyTwoFactorResult
                {
                    Status = TwoFactorVerifyStatus.ChallengeBlocked,
                    UserId = loginChallenge.UserId
                };
            }

            var user = await _userRepository.GetByIdAsync(loginChallenge.UserId, cancellationToken);

            if (user is null)
            {
                return new VerifyTwoFactorResult
                {
                    Status = TwoFactorVerifyStatus.InvalidChallenge
                };
            }

            var userStatus = ValidateUserForTwoFactor(user);

            if (!string.Equals(loginChallenge.SecurityStamp, user.SecurityStamp, StringComparison.Ordinal))
                return new VerifyTwoFactorResult { Status = TwoFactorVerifyStatus.InvalidChallenge };

            if (userStatus != TwoFactorVerifyStatus.Success)
            {
                return new VerifyTwoFactorResult
                {
                    Status = userStatus,
                    UserId = user.Id,
                    UserName = user.Name
                };
            }

            var verified = loginChallenge.MethodType switch
            {
                TwoFactorMethodType.AuthenticatorApp => await VerifyAuthenticatorCodeAsync(
                    user.Id,
                    request.Code,
                    cancellationToken),

                TwoFactorMethodType.Email or TwoFactorMethodType.Sms => await VerifyEmailOrSmsCodeAsync(
                    loginChallenge,
                    request.Code,
                    request.IpAddress,
                    cancellationToken),

                _ => false
            };

            if (!verified)
            {
                await _loginChallengeRepository.RecordFailedAttemptAsync(loginChallenge.Id, cancellationToken);

                return new VerifyTwoFactorResult
                {
                    Status = TwoFactorVerifyStatus.InvalidCode,
                    UserId = user.Id,
                    UserName = user.Name
                };
            }

            loginChallenge.Status = UserLoginChallengeStatus.Completed;
            loginChallenge.CompletedUtc = DateTime.UtcNow;
            loginChallenge.MarkUpdated();

            if (!await _loginChallengeRepository.UpdateAsync(loginChallenge, cancellationToken))
            {
                return new VerifyTwoFactorResult { Status = TwoFactorVerifyStatus.InvalidChallenge };
            }

            if (!await _userRepository.RecordAuthenticationSuccessAsync(user.Id, user.SecurityStamp, true, true, request.IpAddress, cancellationToken))
                return new VerifyTwoFactorResult { Status = TwoFactorVerifyStatus.InvalidChallenge };

            var roles = await GetUserRoleNamesAsync(user.Id, cancellationToken);

            return new VerifyTwoFactorResult
            {
                Status = TwoFactorVerifyStatus.Success,
                SecurityStamp = user.SecurityStamp,
                UserId = user.Id,
                UserName = user.Name,
                Roles = roles
            };
        }

        /// <inheritdoc />
        public async Task<VerifyTwoFactorResult> VerifyRecoveryCodeAsync(
            VerifyTwoFactorRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            if (string.IsNullOrWhiteSpace(request.ChallengeToken) || string.IsNullOrWhiteSpace(request.Code))
                return new VerifyTwoFactorResult { Status = TwoFactorVerifyStatus.InvalidChallenge };

            var challengeTokenHash = _hashService.HashSecret(request.ChallengeToken);

            var loginChallenge = await _loginChallengeRepository.GetByTokenHashAsync(
                challengeTokenHash,
                cancellationToken);

            if (loginChallenge is null || loginChallenge.Status != UserLoginChallengeStatus.Pending || loginChallenge.CompletedUtc is not null)
            {
                return new VerifyTwoFactorResult
                {
                    Status = TwoFactorVerifyStatus.InvalidChallenge
                };
            }

            if (loginChallenge.ExpiresUtc <= DateTime.UtcNow)
            {
                loginChallenge.Status = UserLoginChallengeStatus.Expired;
                loginChallenge.MarkUpdated();

                await _loginChallengeRepository.UpdateAsync(loginChallenge, cancellationToken);

                return new VerifyTwoFactorResult
                {
                    Status = TwoFactorVerifyStatus.ChallengeExpired,
                    UserId = loginChallenge.UserId
                };
            }

            if (loginChallenge.FailedAttemptCount >= loginChallenge.MaxFailedAttemptCount)
                return new VerifyTwoFactorResult { Status = TwoFactorVerifyStatus.ChallengeBlocked };

            var user = await _userRepository.GetByIdAsync(loginChallenge.UserId, cancellationToken);

            if (user is null)
            {
                return new VerifyTwoFactorResult
                {
                    Status = TwoFactorVerifyStatus.InvalidChallenge
                };
            }

            var userStatus = ValidateUserForTwoFactor(user);
            if (!string.Equals(loginChallenge.SecurityStamp, user.SecurityStamp, StringComparison.Ordinal))
                return new VerifyTwoFactorResult { Status = TwoFactorVerifyStatus.InvalidChallenge };
            if (userStatus != TwoFactorVerifyStatus.Success)
                return new VerifyTwoFactorResult { Status = userStatus, UserId = user.Id, UserName = user.Name };

            var codeHash = _hashService.HashSecret(request.Code);

            var recoveryCode = await _recoveryCodeRepository.GetUnusedByHashAsync(
                user.Id,
                codeHash,
                cancellationToken);

            if (recoveryCode is null)
            {
                await _loginChallengeRepository.RecordFailedAttemptAsync(loginChallenge.Id, cancellationToken);

                return new VerifyTwoFactorResult
                {
                    Status = TwoFactorVerifyStatus.InvalidCode,
                    UserId = user.Id,
                    UserName = user.Name
                };
            }

            var consumed = await _recoveryCodeRepository.MarkUsedAsync(
                recoveryCode.Id,
                DateTime.UtcNow,
                request.IpAddress,
                request.UserAgent,
                cancellationToken);

            if (!consumed)
                return new VerifyTwoFactorResult { Status = TwoFactorVerifyStatus.InvalidCode };

            loginChallenge.Status = UserLoginChallengeStatus.Completed;
            loginChallenge.CompletedUtc = DateTime.UtcNow;
            loginChallenge.MarkUpdated();

            if (!await _loginChallengeRepository.UpdateAsync(loginChallenge, cancellationToken))
                return new VerifyTwoFactorResult { Status = TwoFactorVerifyStatus.InvalidChallenge };

            if (!await _userRepository.RecordAuthenticationSuccessAsync(user.Id, user.SecurityStamp, true, true, request.IpAddress, cancellationToken))
                return new VerifyTwoFactorResult { Status = TwoFactorVerifyStatus.InvalidChallenge };

            var roles = await GetUserRoleNamesAsync(user.Id, cancellationToken);

            return new VerifyTwoFactorResult
            {
                Status = TwoFactorVerifyStatus.Success,
                SecurityStamp = user.SecurityStamp,
                UserId = user.Id,
                UserName = user.Name,
                Roles = roles
            };
        }

        /// <inheritdoc />
        public async Task<AuthenticatorSetupResult> BeginEnableAuthenticatorAsync(
            Guid userId,
            string issuer,
            CancellationToken cancellationToken = default)
        {
            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);

            if (user is null)
            {
                return new AuthenticatorSetupResult
                {
                    Status = TwoFactorSetupStatus.UserNotFound
                };
            }

            if (!user.IsActive)
            {
                return new AuthenticatorSetupResult
                {
                    Status = TwoFactorSetupStatus.UserInactive
                };
            }

            var existingMethod = await _twoFactorMethodRepository.GetByUserAndTypeAsync(
                user.Id,
                TwoFactorMethodType.AuthenticatorApp,
                cancellationToken);

            if (existingMethod is not null && existingMethod.IsEnabled && existingMethod.IsConfirmed)
            {
                return new AuthenticatorSetupResult
                {
                    Status = TwoFactorSetupStatus.MethodAlreadyExists
                };
            }

            var secret = _totpService.GenerateSecret();
            var protectedSecret = _secretProtector.Protect(secret);

            if (existingMethod is null)
            {
                var method = new UserTwoFactorMethod
                {
                    UserId = user.Id,
                    MethodType = TwoFactorMethodType.AuthenticatorApp,
                    IsEnabled = false,
                    IsConfirmed = false,
                    IsDefault = true,
                    SecretEncrypted = protectedSecret
                };

                await _twoFactorMethodRepository.InsertAsync(method, cancellationToken);
            }
            else
            {
                existingMethod.IsEnabled = false;
                existingMethod.IsConfirmed = false;
                existingMethod.IsDefault = true;
                existingMethod.SecretEncrypted = protectedSecret;
                existingMethod.LastUsedTimeStep = null;
                existingMethod.ConfirmedUtc = null;
                existingMethod.MarkUpdated();

                await _twoFactorMethodRepository.UpdateAsync(existingMethod, cancellationToken);
            }

            var accountName = user.Email ?? user.Name;
            var otpAuthUri = _totpService.CreateOtpAuthUri(issuer, accountName, secret);

            return new AuthenticatorSetupResult
            {
                Status = TwoFactorSetupStatus.Success,
                Secret = secret,
                OtpAuthUri = otpAuthUri,
                QrCodePngBase64 = _qrCodeService.GeneratePngBase64(otpAuthUri)
            };
        }

        /// <inheritdoc />
        public async Task<TwoFactorSetupStatus> ConfirmEnableAuthenticatorAsync(
            Guid userId,
            string code,
            CancellationToken cancellationToken = default)
        {
            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);

            if (user is null)
                return TwoFactorSetupStatus.UserNotFound;

            if (!user.IsActive)
                return TwoFactorSetupStatus.UserInactive;

            var method = await _twoFactorMethodRepository.GetByUserAndTypeAsync(
                user.Id,
                TwoFactorMethodType.AuthenticatorApp,
                cancellationToken);

            if (method is null || string.IsNullOrWhiteSpace(method.SecretEncrypted))
                return TwoFactorSetupStatus.MethodAlreadyExists;

            var secret = _secretProtector.Unprotect(method.SecretEncrypted);

            if (!_totpService.VerifyCode(secret, code, out var timeStep))
                return TwoFactorSetupStatus.InvalidCode;

            return await _twoFactorMethodRepository.TryConfirmAuthenticatorAsync(
                user.Id, user.SecurityStamp, method.Id, method.RowVersion, timeStep,
                Guid.NewGuid().ToString("N"), cancellationToken)
                ? TwoFactorSetupStatus.Success
                : TwoFactorSetupStatus.SecurityStateChanged;
        }

        /// <inheritdoc />
        public async Task<bool> DisableTwoFactorAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);

            if (user is null)
                return false;

            return await _twoFactorMethodRepository.TryDisableForUserAsync(
                user.Id, user.SecurityStamp, Guid.NewGuid().ToString("N"), cancellationToken);
        }

        /// <inheritdoc />
        public async Task<bool> LockUserAsync(
            Guid userId,
            DateTime lockedUntilUtc,
            CancellationToken cancellationToken = default)
        {
            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);

            if (user is null)
                return false;

            return await _userRepository.TrySetLockStateAsync(user.Id, user.SecurityStamp,
                true, lockedUntilUtc, Guid.NewGuid().ToString("N"), cancellationToken);
        }

        /// <inheritdoc />
        public async Task<bool> UnlockUserAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);

            if (user is null)
                return false;

            return await _userRepository.TrySetLockStateAsync(user.Id, user.SecurityStamp,
                false, null, Guid.NewGuid().ToString("N"), cancellationToken);
        }

        /// <inheritdoc />
        public async Task<bool> ChangePasswordAsync(
            Guid userId,
            string currentPassword,
            string newPassword,
            CancellationToken cancellationToken = default)
        {
            var user = await _userRepository.GetByIdAsync(userId, cancellationToken);

            if (user is null || !user.IsActive)
                return false;

            if (!_passwordHashService.VerifyPassword(user, currentPassword))
                return false;

            var passwordHash = _passwordHashService.HashPassword(user, newPassword);
            return await _userRepository.TryChangePasswordAsync(user.Id, user.SecurityStamp,
                passwordHash, Guid.NewGuid().ToString("N"), cancellationToken);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<Role>> GetUserRolesAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            return _userRoleRepository.GetRolesByUserIdAsync(userId, cancellationToken);
        }

        /// <summary>
        /// Looks up an account by normalized email when the identifier contains an at sign, or by normalized user name otherwise.
        /// </summary>
        /// <param name="login">Submitted email address or user name.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching account, or null when lookup fails.</returns>
        private async Task<User?> FindUserByLoginAsync(
            string login,
            CancellationToken cancellationToken)
        {
            var normalized = Normalize(login);

            if (login.Contains('@', StringComparison.Ordinal))
            {
                return await _userRepository.GetByNormalizedEmailAsync(
                    normalized,
                    cancellationToken);
            }

            return await _userRepository.GetByNormalizedNameAsync(
                normalized,
                cancellationToken);
        }

        /// <summary>
        /// Checks whether an account is active and free from a current lockout before password authentication.
        /// </summary>
        /// <param name="user">Account and its current authentication state.</param>
        /// <returns>The account eligibility status for password authentication.</returns>
        private static AuthLoginStatus ValidateUserState(User user)
        {
            if (!user.IsActive)
                return AuthLoginStatus.UserInactive;

            if (user.IsLocked)
            {
                if (user.LockedUntilUtc is null)
                    return AuthLoginStatus.UserLocked;

                if (user.LockedUntilUtc > DateTime.UtcNow)
                    return AuthLoginStatus.UserLocked;
            }

            return AuthLoginStatus.Success;
        }

        /// <summary>
        /// Checks whether the account can continue the second-factor step.
        /// </summary>
        /// <param name="user">Account and its current authentication state.</param>
        /// <returns>Success for an active and unlocked account, or the relevant account rejection status.</returns>
        private static TwoFactorVerifyStatus ValidateUserForTwoFactor(User user)
        {
            if (!user.IsActive)
                return TwoFactorVerifyStatus.UserInactive;

            if (user.IsLocked && (user.LockedUntilUtc is null || user.LockedUntilUtc > DateTime.UtcNow))
                return TwoFactorVerifyStatus.UserLocked;

            return TwoFactorVerifyStatus.Success;
        }

        /// <summary>
        /// Records a failed password attempt against the current security stamp and supplies the account lockout policy.
        /// </summary>
        /// <param name="user">Account and its current authentication state.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the repository applied the attempt to the current account state. Otherwise, false.</returns>
        private Task<bool> RegisterFailedPasswordAttemptAsync(
            User user,
            CancellationToken cancellationToken)
        {
            return _userRepository.RecordPasswordFailureAsync(user.Id, user.SecurityStamp, MaxFailedPasswordAttempts, DateTime.UtcNow.Add(UserLockoutDuration), cancellationToken);
        }

        /// <summary>
        /// Records successful password verification and completes sign-in only if no factor or password change remains pending.
        /// </summary>
        /// <param name="user">Account and its current authentication state.</param>
        /// <param name="ipAddress">Client IP address to record, or null when unavailable.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the repository accepted the update against the current security stamp. Otherwise, false.</returns>
        private Task<bool> RegisterSuccessfulPasswordAttemptAsync(
            User user,
            string? ipAddress,
            CancellationToken cancellationToken)
        {
            var completeLogin = (!user.TwoFactorEnabled || !user.TwoFactorRequiredForEveryLogin) &&
                !user.MustChangePassword && (user.PasswordExpiresUtc is null || user.PasswordExpiresUtc > DateTime.UtcNow);
            return _userRepository.RecordAuthenticationSuccessAsync(user.Id, user.SecurityStamp, completeLogin, false, ipAddress, cancellationToken);
        }

        /// <summary>
        /// Selects a usable second factor, trying the default, then the user preference, then the first usable enrollment.
        /// </summary>
        /// <param name="user">Account and its current authentication state.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The chosen second factor, or null when no usable enrollment exists.</returns>
        private async Task<UserTwoFactorMethod?> ResolveTwoFactorMethodAsync(
            User user,
            CancellationToken cancellationToken)
        {
            var defaultMethod = await _twoFactorMethodRepository.GetDefaultAsync(
                user.Id,
                cancellationToken);

            if (IsMethodUsable(defaultMethod))
                return defaultMethod;

            var preferredMethod = await _twoFactorMethodRepository.GetByUserAndTypeAsync(
                user.Id,
                user.PreferredTwoFactorMethod,
                cancellationToken);

            if (IsMethodUsable(preferredMethod))
                return preferredMethod;

            var methods = await _twoFactorMethodRepository.GetByUserIdAsync(
                user.Id,
                cancellationToken);

            return methods.FirstOrDefault(IsMethodUsable);
        }

        /// <summary>
        /// Checks whether an enrollment is enabled, confirmed, and outside an active lockout.
        /// </summary>
        /// <param name="method">Candidate second-factor enrollment, or null when no enrollment exists.</param>
        /// <returns>True if the enrollment can be used for verification. Otherwise, false.</returns>
        private static bool IsMethodUsable(UserTwoFactorMethod? method)
        {
            if (method is null)
                return false;

            if (!method.IsEnabled || !method.IsConfirmed)
                return false;

            if (method.LockedUntilUtc is not null && method.LockedUntilUtc > DateTime.UtcNow)
                return false;

            return true;
        }

        /// <summary>
        /// Verifies the authenticator code and atomically records the matched time step to prevent reuse.
        /// </summary>
        /// <param name="userId">Internal identifier of the user account.</param>
        /// <param name="code">Submitted authenticator code.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the code matches and its time step was accepted. Otherwise, false.</returns>
        private async Task<bool> VerifyAuthenticatorCodeAsync(
            Guid userId,
            string code,
            CancellationToken cancellationToken)
        {
            var method = await _twoFactorMethodRepository.GetByUserAndTypeAsync(
                userId,
                TwoFactorMethodType.AuthenticatorApp,
                cancellationToken);

            if (!IsMethodUsable(method) || string.IsNullOrWhiteSpace(method!.SecretEncrypted))
                return false;

            var secret = _secretProtector.Unprotect(method.SecretEncrypted);

            var verified = _totpService.VerifyCode(secret, code, out var timeStep);

            if (verified)
            {
                return await _twoFactorMethodRepository.TryUseTimeStepAsync(method.Id, method.SecretEncrypted, timeStep, cancellationToken);
            }

            await _twoFactorMethodRepository.RecordFailedAttemptAsync(method.Id, cancellationToken);

            return false;
        }

        /// <summary>
        /// Checks a pending one-time code with fixed-time hash comparison and updates the challenge on expiry, failure, or verification.
        /// </summary>
        /// <param name="loginChallenge">Outstanding login challenge referring to the code challenge.</param>
        /// <param name="code">Submitted email or SMS code.</param>
        /// <param name="verifiedIpAddress">Client IP to associate with successful verification, or null when unavailable.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the pending code was accepted. Otherwise, false.</returns>
        private async Task<bool> VerifyEmailOrSmsCodeAsync(
            UserLoginChallenge loginChallenge,
            string code,
            string? verifiedIpAddress,
            CancellationToken cancellationToken)
        {
            if (loginChallenge.TwoFactorChallengeId is null)
                return false;

            var challenge = await _twoFactorChallengeRepository.GetByIdAsync(
                loginChallenge.TwoFactorChallengeId.Value,
                cancellationToken);

            if (challenge is null || challenge.Status != TwoFactorChallengeStatus.Pending)
                return false;

            if (challenge.ExpiresUtc <= DateTime.UtcNow)
            {
                challenge.Status = TwoFactorChallengeStatus.Expired;
                challenge.MarkUpdated();

                await _twoFactorChallengeRepository.UpdateAsync(challenge, cancellationToken);

                return false;
            }

            if (challenge.FailedAttemptCount >= challenge.MaxFailedAttemptCount)
            {
                challenge.Status = TwoFactorChallengeStatus.Blocked;
                challenge.MarkUpdated();

                await _twoFactorChallengeRepository.UpdateAsync(challenge, cancellationToken);

                return false;
            }

            var codeHash = _hashService.HashSecret(code);

            if (!CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(challenge.CodeHash),
                    Convert.FromHexString(codeHash)))
            {
                challenge.FailedAttemptCount++;

                if (challenge.FailedAttemptCount >= challenge.MaxFailedAttemptCount)
                {
                    challenge.Status = TwoFactorChallengeStatus.Blocked;
                }

                challenge.MarkUpdated();

                await _twoFactorChallengeRepository.UpdateAsync(challenge, cancellationToken);

                return false;
            }

            challenge.Status = TwoFactorChallengeStatus.Verified;
            challenge.VerifiedUtc = DateTime.UtcNow;
            challenge.VerifiedIpAddress = verifiedIpAddress;
            challenge.MarkUpdated();

            await _twoFactorChallengeRepository.UpdateAsync(challenge, cancellationToken);

            return true;
        }

        /// <summary>
        /// Resolves the configured delivery destination or falls back to the account's email or phone.
        /// </summary>
        /// <param name="user">Account and its current authentication state.</param>
        /// <param name="method">Email or SMS enrollment for the requested destination.</param>
        /// <returns>The destination to which an authentication code should be sent.</returns>
        /// <exception cref="InvalidOperationException">No destination is configured for the supplied enrollment.</exception>
        private static string GetTwoFactorDestination(
            User user,
            UserTwoFactorMethod method)
        {
            if (!string.IsNullOrWhiteSpace(method.Destination))
                return method.Destination;

            return method.MethodType switch
            {
                TwoFactorMethodType.Email when !string.IsNullOrWhiteSpace(user.Email) => user.Email,
                TwoFactorMethodType.Sms when !string.IsNullOrWhiteSpace(user.PhoneNumber) => user.PhoneNumber,
                _ => throw new InvalidOperationException("Two-factor destination is not configured.")
            };
        }

        /// <summary>
        /// Projects a user's persisted role assignments into claim values.
        /// </summary>
        /// <param name="userId">Internal identifier of the user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The assigned role names.</returns>
        private async Task<IReadOnlyList<string>> GetUserRoleNamesAsync(
            Guid userId,
            CancellationToken cancellationToken)
        {
            var roles = await _userRoleRepository.GetRolesByUserIdAsync(
                userId,
                cancellationToken);

            return roles
                .Select(x => x.Name)
                .ToArray();
        }

        /// <summary>
        /// Normalizes account identifiers before repository lookup.
        /// </summary>
        /// <param name="value">Identifier supplied by the caller.</param>
        /// <returns>The trimmed identifier converted to invariant uppercase.</returns>
        private static string Normalize(string value)
        {
            return value.Trim().ToUpperInvariant();
        }

        /// <summary>
        /// Generates a cryptographically random token for a new login challenge.
        /// </summary>
        /// <returns>The Base64 encoding of 32 random bytes.</returns>
        private static string CreateSecureToken()
        {
            Span<byte> bytes = stackalloc byte[32];
            RandomNumberGenerator.Fill(bytes);
            return Convert.ToBase64String(bytes);
        }

        /// <summary>
        /// Generates a random decimal verification code and preserves leading zeroes.
        /// </summary>
        /// <param name="length">Positive number of digits to generate.</param>
        /// <returns>The generated decimal digit string.</returns>
        /// <exception cref="ArgumentOutOfRangeException">The requested length is zero or negative.</exception>
        private static string CreateNumericCode(int length)
        {
            if (length <= 0)
                throw new ArgumentOutOfRangeException(nameof(length));

            var chars = new char[length];

            for (var i = 0; i < chars.Length; i++)
            {
                chars[i] = (char)('0' + RandomNumberGenerator.GetInt32(0, 10));
            }

            return new string(chars);
        }
    }
}
