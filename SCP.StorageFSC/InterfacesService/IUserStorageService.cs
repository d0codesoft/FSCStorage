// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Dto;

namespace SCP.StorageFSC.InterfacesService
{
    /// <summary>
    /// Provides administrative account management, profile maintenance, and authentication controls.
    /// </summary>
    public interface IUserStorageService
    {
        /// <summary>
        /// Lists managed users with their tenant and API token counts.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The accounts visible to the administrator.</returns>
        Task<IReadOnlyList<UserManagementDto>> GetUsersAsync(CancellationToken cancellationToken = default);
        /// <summary>
        /// Reads a managed account with its role and storage information.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The account details, or null if the user does not exist.</returns>
        Task<UserManagementDto?> GetUserAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Groups the existing tenants under their owning user accounts.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>User records with the corresponding tenant lists.</returns>
        Task<IReadOnlyList<UserTenantsDto>> GetUsersWithTenantsAsync(CancellationToken cancellationToken = default);
        /// <summary>
        /// Creates a user after validating the normalized account name and supplied email.
        /// </summary>
        /// <param name="request">Account profile, starting password, and management settings.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The created account's management view.</returns>
        Task<UserManagementDto> CreateUserAsync(CreateUserRequest request, CancellationToken cancellationToken = default);
        /// <summary>
        /// Updates the account profile through the profile management operation.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="request">Replacement profile and management fields.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The updated profile, or null if the user is missing or the update fails.</returns>
        Task<UserManagementDto?> UpdateUserAsync(Guid userId, UpdateUserRequest request, CancellationToken cancellationToken = default);
        /// <summary>
        /// Updates the account profile and checks that the normalized name and email remain unique.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="request">Replacement profile and management fields.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The updated profile, or null if the user is missing or the update fails.</returns>
        Task<UserManagementDto?> UpdateUserProfileAsync(Guid userId, UpdateUserProfileRequest request, CancellationToken cancellationToken = default);
        /// <summary>
        /// Enables an account for authentication.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account update succeeded. Otherwise, false.</returns>
        Task<bool> ActivateUserAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Disables an account for authentication.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account update succeeded. Otherwise, false.</returns>
        Task<bool> DeactivateUserAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Locks an account until a specified time and refreshes its security stamp.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="lockedUntilUtc">UTC time at which the lock expires.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account update succeeded. Otherwise, false.</returns>
        Task<bool> LockUserAsync(Guid userId, DateTime lockedUntilUtc, CancellationToken cancellationToken = default);
        /// <summary>
        /// Clears the account lock and failed-login state and refreshes the security stamp.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account update succeeded. Otherwise, false.</returns>
        Task<bool> UnlockUserAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Clears the failed-login count and the timestamp of the most recent failure.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account update succeeded. Otherwise, false.</returns>
        Task<bool> ResetFailedLoginCountAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Applies or clears a long-lived account lock and refreshes the security stamp.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="isBlocked">True to apply the block. False to clear an existing lock.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account update succeeded. Otherwise, false.</returns>
        Task<bool> SetUserBlockedAsync(Guid userId, bool isBlocked, CancellationToken cancellationToken = default);
        /// <summary>
        /// Replaces the password hash, clears failure counters, and refreshes the security stamp.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="request">New password and whether a password change is required at sign-in.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account update succeeded. Otherwise, false.</returns>
        Task<bool> ResetUserPasswordAsync(Guid userId, ResetUserPasswordRequest request, CancellationToken cancellationToken = default);
        /// <summary>
        /// Expires the current password immediately and requires the user to change it.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account update succeeded. Otherwise, false.</returns>
        Task<bool> ExpireUserPasswordAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Replaces the user's email and clears its confirmation.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="email">Replacement email address.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account update succeeded. Otherwise, false.</returns>
        Task<bool> ChangeUserEmailAsync(Guid userId, string email, CancellationToken cancellationToken = default);
        /// <summary>
        /// Creates and sends a time-limited confirmation code to the user's current email address.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if a confirmation code was sent. False if the user does not exist.</returns>
        Task<bool> SendUserEmailConfirmationAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Validates a pending confirmation code for the current address and enables its email factor.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="code">Confirmation code received at the account email address.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the code was accepted. False if the user does not exist.</returns>
        /// <exception cref="InvalidOperationException">The address is missing or the current challenge is missing, expired, or invalid.</exception>
        Task<bool> ConfirmUserEmailAsync(Guid userId, string code, CancellationToken cancellationToken = default);
        /// <summary>
        /// Sets email confirmation administratively and synchronizes the associated email factor.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="confirmed">Whether the account email is confirmed.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account update succeeded. Otherwise, false.</returns>
        Task<bool> SetUserEmailConfirmedAsync(Guid userId, bool confirmed, CancellationToken cancellationToken = default);
        /// <summary>
        /// Replaces the phone number, clears phone confirmation, and refreshes the security stamp.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="phoneNumber">Replacement phone number, which must contain non-whitespace text.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account update succeeded. Otherwise, false.</returns>
        Task<bool> ChangeUserPhoneAsync(Guid userId, string phoneNumber, CancellationToken cancellationToken = default);
        /// <summary>
        /// Sets the stored phone confirmation flag administratively.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="confirmed">Whether the account phone number is confirmed.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account update succeeded. Otherwise, false.</returns>
        Task<bool> SetUserPhoneConfirmedAsync(Guid userId, bool confirmed, CancellationToken cancellationToken = default);
        /// <summary>
        /// Reads the account's two-factor configuration and masked destinations.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Two-factor configuration and enrolled methods, or null if the user does not exist.</returns>
        Task<UserTwoFactorStatusDto?> GetUserTwoFactorStatusAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Enables two-factor authentication when the user has an enabled and confirmed factor.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account update succeeded. Otherwise, false.</returns>
        /// <exception cref="InvalidOperationException">The account has no enabled and confirmed factor.</exception>
        Task<bool> EnableUserTwoFactorAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Disables two-factor authentication and clears the enabled and default flags on enrolled methods.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account update succeeded. Otherwise, false.</returns>
        Task<bool> DisableUserTwoFactorAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Sets the user's preferred second-factor method for future sign-ins.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="request">The second-factor method to select as preferred.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account update succeeded. Otherwise, false.</returns>
        Task<bool> SetUserPreferredTwoFactorMethodAsync(Guid userId, SetPreferredTwoFactorMethodRequest request, CancellationToken cancellationToken = default);
        /// <summary>
        /// Updates whether the user must verify a second factor on every sign-in.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="required">Whether to require a second factor on every sign-in.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account update succeeded. Otherwise, false.</returns>
        Task<bool> SetUserTwoFactorRequiredForEveryLoginAsync(Guid userId, bool required, CancellationToken cancellationToken = default);
        /// <summary>
        /// Deletes the enrolled factors and recovery codes and resets the account's two-factor state.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account update succeeded. Otherwise, false.</returns>
        Task<bool> ResetUserTwoFactorAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Replaces the user's existing recovery codes and stores hashes of the replacements.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Fresh recovery codes for the user, or an empty array when the user does not exist.</returns>
        Task<string[]> RegenerateUserRecoveryCodesAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Rotates the security stamp used to invalidate previously issued authentication state.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account update succeeded. Otherwise, false.</returns>
        Task<bool> RefreshUserSecurityStampAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Checks whether the account exists for the session listing.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>An empty list for an existing account, or null if the user does not exist.</returns>
        Task<IReadOnlyList<UserSessionDto>?> GetUserSessionsAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Reads the account snapshot of login activity, second-factor use, and password changes.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>A list containing one account history snapshot, or null if the user does not exist.</returns>
        Task<IReadOnlyList<UserLoginHistoryDto>?> GetUserLoginHistoryAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Reads authentication audit events as security history for an existing user.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Up to 100 security events in descending UTC time order, or null if the user does not exist.</returns>
        Task<IReadOnlyList<UserSecurityEventDto>?> GetUserSecurityEventsAsync(Guid userId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Checks whether the normalized user name is available for an account.
        /// </summary>
        /// <param name="name">User name to validate and check.</param>
        /// <param name="excludingUserId">Identifier of the account to omit from the uniqueness check, or null to check all accounts.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if no other account uses the name. Otherwise, false.</returns>
        Task<bool> IsUserNameUniqueAsync(string name, Guid? excludingUserId = null, CancellationToken cancellationToken = default);
        /// <summary>
        /// Checks whether the normalized email is available for an account.
        /// </summary>
        /// <param name="email">Email address to normalize and check.</param>
        /// <param name="excludingUserId">Identifier of the account to omit from the uniqueness check, or null to check all accounts.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if no other account uses the address. Otherwise, false.</returns>
        Task<bool> IsUserEmailUniqueAsync(string email, Guid? excludingUserId = null, CancellationToken cancellationToken = default);
        /// <summary>
        /// Deletes an account and its owned data for an administrator.
        /// </summary>
        /// <param name="userId">Internal identifier of the target user account.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the account was deleted. Otherwise, false.</returns>
        /// <exception cref="InvalidOperationException">The current administrator attempts to delete their own account.</exception>
        Task<bool> DeleteUserAsync(Guid userId, CancellationToken cancellationToken = default);
    }
}
