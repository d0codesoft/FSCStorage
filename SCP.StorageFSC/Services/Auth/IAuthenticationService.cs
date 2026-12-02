// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Models;

namespace scp.filestorage.Services.Auth
{
    /// <summary>
    /// Manages password sign-in, second-factor verification, and authenticator enrollment.
    /// </summary>
    public interface IAuthenticationService
    {
        /// <summary>
        /// Checks the account and password and either completes sign-in or issues a second-factor challenge.
        /// </summary>
        /// <param name="request">Submitted credentials, optional authenticator code, and request metadata.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The sign-in outcome with an authenticated account or a challenge when required.</returns>
        Task<LoginResult> LoginAsync(
            LoginRequest request,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Verifies a second-factor code against an outstanding login challenge.
        /// </summary>
        /// <param name="request">Challenge token, verification code, and request metadata.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Verification status and account details on success.</returns>
        Task<VerifyTwoFactorResult> VerifyTwoFactorAsync(
            VerifyTwoFactorRequest request,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Verifies a recovery code and consumes it when it is accepted for an outstanding login challenge.
        /// </summary>
        /// <param name="request">Challenge token, recovery code, and request metadata.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Verification status and account details on success.</returns>
        Task<VerifyTwoFactorResult> VerifyRecoveryCodeAsync(
            VerifyTwoFactorRequest request,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Creates an unconfirmed authenticator enrollment with a protected secret.
        /// </summary>
        /// <param name="userId">Internal identifier of the user account.</param>
        /// <param name="issuer">Display issuer used in the authenticator enrollment URI.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Setup status and the enrollment secret, URI, and QR code on success.</returns>
        Task<AuthenticatorSetupResult> BeginEnableAuthenticatorAsync(
            Guid userId,
            string issuer,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Confirms authenticator enrollment using a code from the new authenticator.
        /// </summary>
        /// <param name="userId">Internal identifier of the user account.</param>
        /// <param name="code">Current verification code produced by the authenticator.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The enrollment outcome, including whether the code and current security state permitted activation.</returns>
        Task<TwoFactorSetupStatus> ConfirmEnableAuthenticatorAsync(
            Guid userId,
            string code,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Disables two-factor authentication for the specified user.
        /// </summary>
        /// <param name="userId">Internal identifier of the user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the authentication setting was updated. Otherwise, false.</returns>
        Task<bool> DisableTwoFactorAsync(
            Guid userId,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Sets the account lock through a requested UTC time.
        /// </summary>
        /// <param name="userId">Internal identifier of the user account.</param>
        /// <param name="lockedUntilUtc">UTC time at which the lock expires.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account was updated. Otherwise, false.</returns>
        Task<bool> LockUserAsync(
            Guid userId,
            DateTime lockedUntilUtc,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Clears the account lock and its failed sign-in state.
        /// </summary>
        /// <param name="userId">Internal identifier of the user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account was updated. Otherwise, false.</returns>
        Task<bool> UnlockUserAsync(
            Guid userId,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Replaces the user's password after verifying the current password.
        /// </summary>
        /// <param name="userId">Internal identifier of the user account.</param>
        /// <param name="currentPassword">Password used to authorize the change.</param>
        /// <param name="newPassword">Replacement password to hash and store.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the password was changed. Otherwise, false.</returns>
        Task<bool> ChangePasswordAsync(
            Guid userId,
            string currentPassword,
            string newPassword,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Reads role assignments for the user.
        /// </summary>
        /// <param name="userId">Internal identifier of the user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The roles assigned to the account.</returns>
        Task<IReadOnlyList<Role>> GetUserRolesAsync(
            Guid userId,
            CancellationToken cancellationToken = default);
    }
}
