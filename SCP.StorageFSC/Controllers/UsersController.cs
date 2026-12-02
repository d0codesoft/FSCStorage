// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Security;
using scp.filestorage.Services;
using scp.filestorage.Services.Auth;
using FscAuthenticationService = scp.filestorage.Services.Auth.IAuthenticationService;

namespace scp.filestorage.Controllers
{
    /// <summary>Exposes account, sign-in policy, credential and security management operations.</summary>
    [ApiController]
    [Route("ui-api/users")]
    [Authorize(Policy = ApiTokenAuthenticationExtensions.AdminOnlyPolicy)]
    public sealed class UsersController : ControllerBase
    {
        /// <summary>Issuer label supplied during authenticator provisioning.</summary>
        private const string AuthenticatorIssuer = "FSCStorage";

        /// <summary>Service that manages user accounts and authentication method configuration.</summary>
        private readonly IUserStorageService _userStorageService;
        /// <summary>Durable background queue used to submit pending storage work.</summary>
        private readonly IFileStorageBackgroundTaskQueue _backgroundTaskQueue;
        /// <summary>Service that verifies account credentials and controls authentication state.</summary>
        private readonly FscAuthenticationService _authenticationService;
        /// <summary>Logger used for request-level operation diagnostics.</summary>
        private readonly ILogger<UsersController> _logger;

        /// <summary>Initializes a new instance of the UsersController class.</summary>
        /// <param name="userStorageService">Business service that manages account profile, status and security state.</param>
        /// <param name="backgroundTaskQueue">Persistent queue that accepts storage jobs.</param>
        /// <param name="authenticationService">Service responsible for credential checks and authorized password changes.</param>
        /// <param name="logger">Logger used for diagnostics while reading the authenticated user context.</param>
        public UsersController(
            IUserStorageService userStorageService,
            IFileStorageBackgroundTaskQueue backgroundTaskQueue,
            FscAuthenticationService authenticationService,
            ILogger<UsersController> logger)
        {
            _userStorageService = userStorageService;
            _backgroundTaskQueue = backgroundTaskQueue;
            _authenticationService = authenticationService;
            _logger = logger;
        }

        /// <summary>Lists managed accounts.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The list of managed user records.</returns>
        [HttpGet]
        [ProducesResponseType(typeof(IReadOnlyList<UserManagementDto>), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetUsers(CancellationToken cancellationToken)
        {
            return Ok(await _userStorageService.GetUsersAsync(cancellationToken));
        }

        /// <summary>Retrieves the selected account's profile and administrative state.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>User details or HTTP 404 if the account does not exist.</returns>
        [HttpGet("{userId:guid}")]
        [ProducesResponseType(typeof(UserManagementDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<IActionResult> GetUser(Guid userId, CancellationToken cancellationToken)
        {
            var result = await _userStorageService.GetUserAsync(userId, cancellationToken);
            return result is null ? NotFound() : Ok(result);
        }

        /// <summary>Lists managed accounts grouped with their tenant records.</summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Managed users with their associated tenants.</returns>
        [HttpGet("tenants")]
        [ProducesResponseType(typeof(IReadOnlyList<UserTenantsDto>), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetUsersWithTenants(CancellationToken cancellationToken)
        {
            return Ok(await _userStorageService.GetUsersWithTenantsAsync(cancellationToken));
        }

        /// <summary>Creates an account from administrator-provided profile and access settings.</summary>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The created user and its resource URI, or a validation or conflict response.</returns>
        [HttpPost]
        [ProducesResponseType(typeof(UserManagementDto), StatusCodes.Status201Created)]
        public async Task<IActionResult> CreateUser(
            [FromBody] CreateUserRequest request,
            CancellationToken cancellationToken)
        {
            try
            {
                var result = await _userStorageService.CreateUserAsync(request, cancellationToken);
                return CreatedAtAction(nameof(GetUser), new { userId = result.UserId }, result);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(new { error = ex.Message });
            }
        }

        /// <summary>Persists edits to the selected account's management settings.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The updated user, or the applicable validation, lookup or conflict error.</returns>
        [HttpPut("{userId:guid}")]
        [ProducesResponseType(typeof(UserManagementDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<IActionResult> UpdateUser(
            Guid userId,
            [FromBody] UpdateUserProfileRequest request,
            CancellationToken cancellationToken)
        {
            try
            {
                var result = await _userStorageService.UpdateUserProfileAsync(userId, request, cancellationToken);
                return result is null ? NotFound() : Ok(result);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(new { error = ex.Message });
            }
        }

        /// <summary>Deletes an account and queues cleanup of associated deleted tenants.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>An empty success response, or an account lookup or conflict error.</returns>
        [HttpDelete("{userId:guid}")]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<IActionResult> DeleteUser(Guid userId, CancellationToken cancellationToken)
        {
            try
            {
                if (!await _userStorageService.DeleteUserAsync(userId, cancellationToken))
                    return NotFound();

                await _backgroundTaskQueue.QueueAsync(
                    FileStorageBackgroundTask.CleanupDeletedTenantFiles(),
                    cancellationToken);

                return NoContent();
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(new { error = ex.Message });
            }
        }

        /// <summary>Enables sign-in for the specified account.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>HTTP 204 when changed, or HTTP 404 if the account is absent.</returns>
        [HttpPost("{userId:guid}/activate")]
        public async Task<IActionResult> ActivateUser(Guid userId, CancellationToken cancellationToken)
            => await NoContentOrNotFoundAsync(_userStorageService.ActivateUserAsync(userId, cancellationToken));

        /// <summary>Disables sign-in for the specified account.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>HTTP 204 when changed, or HTTP 404 if the account is absent.</returns>
        [HttpPost("{userId:guid}/deactivate")]
        public async Task<IActionResult> DeactivateUser(Guid userId, CancellationToken cancellationToken)
            => await NoContentOrNotFoundAsync(_userStorageService.DeactivateUserAsync(userId, cancellationToken));

        /// <summary>Applies an account lock with the requested expiration, if supplied.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>HTTP 204 when locked, or HTTP 404 if the account is absent.</returns>
        [HttpPost("{userId:guid}/lock")]
        public async Task<IActionResult> LockUser(
            Guid userId,
            [FromBody] LockUserRequest request,
            CancellationToken cancellationToken)
            => await NoContentOrNotFoundAsync(_userStorageService.LockUserAsync(userId, request.LockedUntilUtc, cancellationToken));

        /// <summary>Clears the lock on the specified account.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>HTTP 204 when unlocked, or HTTP 404 if the account is absent.</returns>
        [HttpPost("{userId:guid}/unlock")]
        public async Task<IActionResult> UnlockUser(Guid userId, CancellationToken cancellationToken)
            => await NoContentOrNotFoundAsync(_userStorageService.UnlockUserAsync(userId, cancellationToken));

        /// <summary>Applies an account lock through the compatibility endpoint.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The result of locking the specified account through the compatibility route.</returns>
        [HttpPost("{userId:guid}/block")]
        [ApiExplorerSettings(IgnoreApi = true)]
        public Task<IActionResult> BlockUserLegacy(Guid userId, CancellationToken cancellationToken)
        {
            return LockUser(
                userId,
                new LockUserRequest { LockedUntilUtc = DateTime.UtcNow.AddYears(100) },
                cancellationToken);
        }

        /// <summary>Clears an account lock through the compatibility endpoint.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The result of unlocking the specified account through the compatibility route.</returns>
        [HttpPost("{userId:guid}/unblock")]
        [ApiExplorerSettings(IgnoreApi = true)]
        public Task<IActionResult> UnblockUserLegacy(Guid userId, CancellationToken cancellationToken)
        {
            return UnlockUser(userId, cancellationToken);
        }

        /// <summary>Clears the failed sign-in counter for the specified account.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>HTTP 204 on success, or HTTP 404 if the account is absent.</returns>
        [HttpPost("{userId:guid}/reset-failed-login-count")]
        public async Task<IActionResult> ResetFailedLoginCount(Guid userId, CancellationToken cancellationToken)
            => await NoContentOrNotFoundAsync(_userStorageService.ResetFailedLoginCountAsync(userId, cancellationToken));

        /// <summary>Applies a password replacement after checking the supplied current password.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>An empty success response or an error for invalid input or authentication.</returns>
        [HttpPost("{userId:guid}/password/change")]
        public async Task<IActionResult> ChangePassword(
            Guid userId,
            [FromBody] ChangeUserPasswordRequest request,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(request.CurrentPassword) || string.IsNullOrWhiteSpace(request.NewPassword))
                return BadRequest(new { error = "Current password and new password are required." });

            return await _authenticationService.ChangePasswordAsync(
                userId,
                request.CurrentPassword,
                request.NewPassword,
                cancellationToken)
                ? NoContent()
                : NotFound();
        }

        /// <summary>Applies an administrator-requested password reset for the specified account.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The administrative reset outcome or a validation or missing-account error.</returns>
        [HttpPost("{userId:guid}/password/reset")]
        public async Task<IActionResult> ResetPassword(
            Guid userId,
            [FromBody] ResetUserPasswordRequest request,
            CancellationToken cancellationToken)
        {
            try
            {
                return await NoContentOrNotFoundAsync(_userStorageService.ResetUserPasswordAsync(userId, request, cancellationToken));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        /// <summary>Marks the specified account's password as expired.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>HTTP 204 when changed, or HTTP 404 if the account is absent.</returns>
        [HttpPost("{userId:guid}/password/expire")]
        public async Task<IActionResult> ExpirePassword(Guid userId, CancellationToken cancellationToken)
            => await NoContentOrNotFoundAsync(_userStorageService.ExpireUserPasswordAsync(userId, cancellationToken));

        /// <summary>Updates the account's email address through the profile service.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>An empty success response or the applicable lookup, validation or conflict error.</returns>
        [HttpPost("{userId:guid}/email/change")]
        public async Task<IActionResult> ChangeEmail(
            Guid userId,
            [FromBody] ChangeUserEmailRequest request,
            CancellationToken cancellationToken)
        {
            try
            {
                return await NoContentOrNotFoundAsync(_userStorageService.ChangeUserEmailAsync(userId, request.Email, cancellationToken));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(new { error = ex.Message });
            }
        }

        /// <summary>Verifies the submitted email confirmation code for the specified account.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>An empty success response or the applicable lookup, validation or conflict error.</returns>
        [HttpPost("{userId:guid}/email/confirm")]
        public async Task<IActionResult> ConfirmEmail(
            Guid userId,
            [FromBody] ConfirmUserEmailRequest request,
            CancellationToken cancellationToken)
        {
            try
            {
                return await NoContentOrNotFoundAsync(_userStorageService.ConfirmUserEmailAsync(userId, request.Code, cancellationToken));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(new { error = ex.Message });
            }
        }

        /// <summary>Clears the confirmation state of the specified account's email address.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>HTTP 204 on success, or HTTP 404 if the account is absent.</returns>
        [HttpPost("{userId:guid}/email/unconfirm")]
        public async Task<IActionResult> UnconfirmEmail(Guid userId, CancellationToken cancellationToken)
            => await NoContentOrNotFoundAsync(_userStorageService.SetUserEmailConfirmedAsync(userId, false, cancellationToken));

        /// <summary>Requests delivery of an email confirmation code for the selected account.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The confirmation dispatch result or the applicable lookup or conflict error.</returns>
        [HttpPost("{userId:guid}/email/send-confirmation")]
        public async Task<IActionResult> SendEmailConfirmation(Guid userId, CancellationToken cancellationToken)
        {
            try
            {
                return await _userStorageService.SendUserEmailConfirmationAsync(userId, cancellationToken)
                    ? Accepted()
                    : NotFound();
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(new { error = ex.Message });
            }
        }

        /// <summary>Updates the account's phone number.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>An empty success response or an invalid-input or missing-account error.</returns>
        [HttpPost("{userId:guid}/phone/change")]
        public async Task<IActionResult> ChangePhone(
            Guid userId,
            [FromBody] ChangeUserPhoneRequest request,
            CancellationToken cancellationToken)
        {
            try
            {
                return await NoContentOrNotFoundAsync(_userStorageService.ChangeUserPhoneAsync(userId, request.PhoneNumber, cancellationToken));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        /// <summary>Marks the selected account's phone number as confirmed.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>HTTP 204 when confirmed, or HTTP 404 if the account is absent.</returns>
        [HttpPost("{userId:guid}/phone/confirm")]
        public async Task<IActionResult> ConfirmPhone(Guid userId, CancellationToken cancellationToken)
            => await NoContentOrNotFoundAsync(_userStorageService.SetUserPhoneConfirmedAsync(userId, true, cancellationToken));

        /// <summary>Clears the confirmation state of the selected account's phone number.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>HTTP 204 when the flag is cleared, or HTTP 404 if the account is absent.</returns>
        [HttpPost("{userId:guid}/phone/unconfirm")]
        public async Task<IActionResult> UnconfirmPhone(Guid userId, CancellationToken cancellationToken)
            => await NoContentOrNotFoundAsync(_userStorageService.SetUserPhoneConfirmedAsync(userId, false, cancellationToken));

        /// <summary>Returns an accepted response for the phone confirmation request.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <returns>An HTTP 202 response.</returns>
        [HttpPost("{userId:guid}/phone/send-confirmation")]
        public IActionResult SendPhoneConfirmation(Guid userId)
        {
            _logger.LogInformation("Phone confirmation requested for user {UserId}.", userId);
            return Accepted();
        }

        /// <summary>Reads the account's enrolled verification methods and preference settings.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Verification settings and methods, or HTTP 404 if the account is absent.</returns>
        [HttpGet("{userId:guid}/2fa/status")]
        public async Task<IActionResult> GetTwoFactorStatus(Guid userId, CancellationToken cancellationToken)
        {
            var result = await _userStorageService.GetUserTwoFactorStatusAsync(userId, cancellationToken);
            return result is null ? NotFound() : Ok(result);
        }

        /// <summary>Starts authenticator setup and returns the provisioning details or setup status.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Enrollment information or HTTP 404 if the account is absent.</returns>
        [HttpPost("{userId:guid}/2fa/setup-authenticator")]
        public async Task<IActionResult> SetupAuthenticator(Guid userId, CancellationToken cancellationToken)
        {
            var result = await _authenticationService.BeginEnableAuthenticatorAsync(userId, AuthenticatorIssuer, cancellationToken);
            return result.Status == TwoFactorSetupStatus.UserNotFound ? NotFound() : Ok(result);
        }

        /// <summary>Checks an authenticator code and maps the enrollment outcome to an HTTP response.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The HTTP response corresponding to the authenticator confirmation outcome.</returns>
        [HttpPost("{userId:guid}/2fa/confirm-authenticator")]
        public async Task<IActionResult> ConfirmAuthenticator(
            Guid userId,
            [FromBody] ConfirmAuthenticatorRequest request,
            CancellationToken cancellationToken)
        {
            var status = await _authenticationService.ConfirmEnableAuthenticatorAsync(userId, request.Code, cancellationToken);
            return status switch
            {
                TwoFactorSetupStatus.Success => NoContent(),
                TwoFactorSetupStatus.UserNotFound => NotFound(),
                TwoFactorSetupStatus.InvalidCode => BadRequest(new { error = "Authenticator code is invalid." }),
                _ => Conflict(new { error = status.ToString() })
            };
        }

        /// <summary>Enables two-factor verification for the specified account.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>HTTP 204 when enabled, or HTTP 404 if the account is absent.</returns>
        [HttpPost("{userId:guid}/2fa/enable")]
        public async Task<IActionResult> EnableTwoFactor(Guid userId, CancellationToken cancellationToken)
            => await NoContentOrNotFoundAsync(_userStorageService.EnableUserTwoFactorAsync(userId, cancellationToken));

        /// <summary>Disables two-factor verification for the specified account.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>HTTP 204 when disabled, or HTTP 404 if the account is absent.</returns>
        [HttpPost("{userId:guid}/2fa/disable")]
        public async Task<IActionResult> DisableTwoFactor(Guid userId, CancellationToken cancellationToken)
            => await NoContentOrNotFoundAsync(_userStorageService.DisableUserTwoFactorAsync(userId, cancellationToken));

        /// <summary>Stores the account's preferred verification channel.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>HTTP 204 when the preference is written, or HTTP 404 if the account is absent.</returns>
        [HttpPost("{userId:guid}/2fa/set-preferred-method")]
        public async Task<IActionResult> SetPreferredTwoFactorMethod(
            Guid userId,
            [FromBody] SetPreferredTwoFactorMethodRequest request,
            CancellationToken cancellationToken)
            => await NoContentOrNotFoundAsync(_userStorageService.SetUserPreferredTwoFactorMethodAsync(userId, request, cancellationToken));

        /// <summary>Sets whether each sign-in requires the account's second factor.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>HTTP 204 when written, or HTTP 404 if the account is absent.</returns>
        [HttpPost("{userId:guid}/2fa/set-required-for-every-login")]
        public async Task<IActionResult> SetRequiredForEveryLogin(
            Guid userId,
            [FromBody] SetTwoFactorRequiredRequest request,
            CancellationToken cancellationToken)
            => await NoContentOrNotFoundAsync(_userStorageService.SetUserTwoFactorRequiredForEveryLoginAsync(userId, request.Required, cancellationToken));

        /// <summary>Resets the selected account's enrolled verification state.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>HTTP 204 on success, or HTTP 404 if the account is absent.</returns>
        [HttpPost("{userId:guid}/2fa/reset")]
        public async Task<IActionResult> ResetTwoFactor(Guid userId, CancellationToken cancellationToken)
            => await NoContentOrNotFoundAsync(_userStorageService.ResetUserTwoFactorAsync(userId, cancellationToken));

        /// <summary>Replaces the selected account's recovery codes and returns the replacement values.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Replacement recovery codes, or HTTP 404 when no account result is returned.</returns>
        [HttpPost("{userId:guid}/2fa/recovery-codes/regenerate")]
        public async Task<IActionResult> RegenerateRecoveryCodes(Guid userId, CancellationToken cancellationToken)
        {
            var codes = await _userStorageService.RegenerateUserRecoveryCodesAsync(userId, cancellationToken);
            return codes.Length == 0 ? NotFound() : Ok(new { recoveryCodes = codes });
        }

        /// <summary>Updates the account security stamp used to validate sessions.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>HTTP 204 when refreshed, or HTTP 404 if the account is absent.</returns>
        [HttpPost("{userId:guid}/security-stamp/refresh")]
        public async Task<IActionResult> RefreshSecurityStamp(Guid userId, CancellationToken cancellationToken)
            => await NoContentOrNotFoundAsync(_userStorageService.RefreshUserSecurityStampAsync(userId, cancellationToken));

        /// <summary>Invalidates existing account sessions by refreshing the security stamp.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>HTTP 204 on success, or HTTP 404 if the account is absent.</returns>
        [HttpPost("{userId:guid}/sessions/revoke")]
        [HttpPost("{userId:guid}/sessions/revoke-all")]
        public async Task<IActionResult> RevokeSessions(Guid userId, CancellationToken cancellationToken)
            => await NoContentOrNotFoundAsync(_userStorageService.RefreshUserSecurityStampAsync(userId, cancellationToken));

        /// <summary>Returns the available session information for the selected account.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Session summary, or HTTP 404 if the account is absent.</returns>
        [HttpGet("{userId:guid}/sessions")]
        public async Task<IActionResult> GetSessions(Guid userId, CancellationToken cancellationToken)
        {
            var result = await _userStorageService.GetUserSessionsAsync(userId, cancellationToken);
            return result is null ? NotFound() : Ok(result);
        }

        /// <summary>Returns the selected account's sign-in activity.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Recorded sign-in activity, or HTTP 404 if the account is absent.</returns>
        [HttpGet("{userId:guid}/login-history")]
        public async Task<IActionResult> GetLoginHistory(Guid userId, CancellationToken cancellationToken)
        {
            var result = await _userStorageService.GetUserLoginHistoryAsync(userId, cancellationToken);
            return result is null ? NotFound() : Ok(result);
        }

        /// <summary>Returns the security events available for the selected account.</summary>
        /// <param name="userId">User identifier used to assign ownership to a tenant.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Security history, or HTTP 404 if the account is absent.</returns>
        [HttpGet("{userId:guid}/security-events")]
        [HttpGet("{userId:guid}/audit")]
        public async Task<IActionResult> GetSecurityEvents(Guid userId, CancellationToken cancellationToken)
        {
            var result = await _userStorageService.GetUserSecurityEventsAsync(userId, cancellationToken);
            return result is null ? NotFound() : Ok(result);
        }

        /// <summary>Checks whether the proposed account name is already in use.</summary>
        /// <param name="name">Name of the entity or argument being resolved.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The result indicating whether the account name is available.</returns>
        [HttpGet("check-name")]
        public async Task<IActionResult> CheckName([FromQuery] string name, CancellationToken cancellationToken)
        {
            return Ok(new UniqueCheckResultDto
            {
                IsUnique = await _userStorageService.IsUserNameUniqueAsync(name, cancellationToken: cancellationToken)
            });
        }

        /// <summary>Checks whether the proposed account email is already in use.</summary>
        /// <param name="email">Proposed email address checked for uniqueness.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The result indicating whether the account email is available.</returns>
        [HttpGet("check-email")]
        public async Task<IActionResult> CheckEmail([FromQuery] string email, CancellationToken cancellationToken)
        {
            return Ok(new UniqueCheckResultDto
            {
                IsUnique = await _userStorageService.IsUserEmailUniqueAsync(email, cancellationToken: cancellationToken)
            });
        }

        /// <summary>Maps the underlying mutation result to an empty success or missing-resource response.</summary>
        /// <param name="operation">Mutation task whose result indicates whether a target was found.</param>
        /// <returns>HTTP 204 when the mutation found its target, or HTTP 404 otherwise.</returns>
        private static async Task<IActionResult> NoContentOrNotFoundAsync(Task<bool> operation)
        {
            return await operation ? new NoContentResult() : new NotFoundResult();
        }
    }
}
