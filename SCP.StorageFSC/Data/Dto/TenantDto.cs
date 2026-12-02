// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Models;

namespace SCP.StorageFSC.Data.Dto
{
    /// <summary>
    /// Supplies the owner and display name for a new tenant.
    /// </summary>
    public sealed class CreateTenantRequest
    {
        /// <summary>
        /// Gets or sets the internal identifier of the existing account that will own the tenant.
        /// </summary>
        public Guid UserId { get; set; }
        /// <summary>
        /// Gets or sets the name requested for the new tenant.
        /// </summary>
        public string Name { get; set; } = string.Empty;
    }

    /// <summary>
    /// Replaces a tenant's display name and active status.
    /// </summary>
    public sealed class UpdateTenantRequest
    {
        /// <summary>
        /// Gets or sets the replacement tenant name.
        /// </summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets whether the tenant is available for storage operations.
        /// </summary>
        public bool IsActive { get; set; } = true;
    }

    /// <summary>
    /// Describes a tenant and the current account that owns it.
    /// </summary>
    public sealed class TenantDto
    {
        /// <summary>
        /// Gets or sets the internal tenant identifier used by management operations.
        /// </summary>
        public Guid Id { get; set; }
        /// <summary>
        /// Gets or sets the internal identifier of the tenant owner.
        /// </summary>
        public Guid UserId { get; set; }
        /// <summary>
        /// Gets or sets the display name of the tenant owner's account.
        /// </summary>
        public string UserName { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the tenant owner's email address.
        /// </summary>
        public string UserEmail { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets whether the tenant owner's account is active.
        /// </summary>
        public bool IsActiveUser { get; set; } = true;
        /// <summary>
        /// Gets or sets the public identifier used to select a tenant in API requests.
        /// </summary>
        public Guid TenantGuid { get; set; }
        /// <summary>
        /// Gets or sets the tenant's display name.
        /// </summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets whether the tenant is available for storage operations.
        /// </summary>
        public bool IsActive { get; set; }
        /// <summary>
        /// Gets or sets the UTC time when the tenant was created.
        /// </summary>
        public DateTime CreatedUtc { get; set; }
        /// <summary>
        /// Gets or sets the most recent recorded tenant change in UTC, if available.
        /// </summary>
        public DateTime? UpdatedUtc { get; set; }
    }

    /// <summary>
    /// Specifies the tenant, owner, and permissions for issuing an API credential.
    /// </summary>
    public sealed class CreateApiTokenRequest
    {
        /// <summary>
        /// Gets or sets the token owner's identifier, or an empty GUID to use the tenant's owner.
        /// </summary>
        public Guid UserId { get; set; }
        /// <summary>
        /// Gets or sets the internal identifier of the tenant to which the credential is bound.
        /// </summary>
        public Guid TenantId { get; set; }
        /// <summary>
        /// Gets or sets the display name assigned to the credential.
        /// </summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets whether the token grants permission to read files.
        /// </summary>
        public bool CanRead { get; set; } = true;
        /// <summary>
        /// Gets or sets whether the token grants permission to write files.
        /// </summary>
        public bool CanWrite { get; set; }
        /// <summary>
        /// Gets or sets whether the token grants permission to delete files.
        /// </summary>
        public bool CanDelete { get; set; }
        /// <summary>
        /// Gets or sets whether the token grants administrative access.
        /// </summary>
        public bool IsAdmin { get; set; }
        /// <summary>
        /// Gets or sets the UTC expiration time, or null for no expiration.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; }
    }

    /// <summary>
    /// Specifies the permissions and expiration of a token for an already selected tenant.
    /// </summary>
    public sealed class CreateTenantApiTokenRequest
    {
        /// <summary>
        /// Gets or sets the display name assigned to the credential.
        /// </summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets whether the token grants permission to read files.
        /// </summary>
        public bool CanRead { get; set; } = true;
        /// <summary>
        /// Gets or sets whether the token grants permission to write files.
        /// </summary>
        public bool CanWrite { get; set; }
        /// <summary>
        /// Gets or sets whether the token grants permission to delete files.
        /// </summary>
        public bool CanDelete { get; set; }
        /// <summary>
        /// Gets or sets whether the token grants administrative access.
        /// </summary>
        public bool IsAdmin { get; set; }
        /// <summary>
        /// Gets or sets the UTC expiration time, or null for no expiration.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; }
    }

    /// <summary>
    /// Replaces the stored settings of an issued API token.
    /// </summary>
    public sealed class UpdateApiTokenRequest
    {
        /// <summary>
        /// Gets or sets the display name assigned to the credential.
        /// </summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets whether the token grants permission to read files.
        /// </summary>
        public bool CanRead { get; set; } = true;
        /// <summary>
        /// Gets or sets whether the token grants permission to write files.
        /// </summary>
        public bool CanWrite { get; set; }
        /// <summary>
        /// Gets or sets whether the token grants permission to delete files.
        /// </summary>
        public bool CanDelete { get; set; }
        /// <summary>
        /// Gets or sets whether the token grants administrative access.
        /// </summary>
        public bool IsAdmin { get; set; }
        /// <summary>
        /// Gets or sets whether the token is active for validation.
        /// </summary>
        public bool IsActive { get; set; } = true;
        /// <summary>
        /// Gets or sets the UTC expiration time, or null for no expiration.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; }
    }

    /// <summary>
    /// Describes a stored API token using metadata safe to return after issuance.
    /// </summary>
    public sealed class ApiTokenDto
    {
        /// <summary>
        /// Gets or sets the internal identifier of the token record.
        /// </summary>
        public Guid Id { get; set; }
        /// <summary>
        /// Gets or sets the internal identifier of the user account that owns the token.
        /// </summary>
        public Guid UserId { get; set; }
        /// <summary>
        /// Gets or sets the internal identifier of the tenant to which the token belongs.
        /// </summary>
        public Guid TenantId { get; set; }
        /// <summary>
        /// Gets or sets the display name assigned to the credential.
        /// </summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the shorter identification prefix shown in place of the full API credential.
        /// </summary>
        public string TokenPrefix { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets whether the stored token is enabled.
        /// </summary>
        public bool IsActive { get; set; }
        /// <summary>
        /// Gets or sets whether the token grants permission to read files.
        /// </summary>
        public bool CanRead { get; set; }
        /// <summary>
        /// Gets or sets whether the token grants permission to write files.
        /// </summary>
        public bool CanWrite { get; set; }
        /// <summary>
        /// Gets or sets whether the token grants permission to delete files.
        /// </summary>
        public bool CanDelete { get; set; }
        /// <summary>
        /// Gets or sets whether the token grants administrative access.
        /// </summary>
        public bool IsAdmin { get; set; }
        /// <summary>
        /// Gets or sets the UTC time at which the token was issued.
        /// </summary>
        public DateTime CreatedUtc { get; set; }
        /// <summary>
        /// Gets or sets the most recent recorded token usage in UTC, when available.
        /// </summary>
        public DateTime? LastUsedUtc { get; set; }
        /// <summary>
        /// Gets or sets the UTC expiration time, or null for no expiration.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; }
        /// <summary>
        /// Gets or sets the UTC time at which the token was revoked, or null when it has no recorded revocation.
        /// </summary>
        public DateTime? RevokedUtc { get; set; }
    }

    /// <summary>
    /// Describes an account and the tenants it owns, including current sign-in settings.
    /// </summary>
    public sealed class UserTenantsDto
    {
        /// <summary>
        /// Gets or sets the internal identifier of the account.
        /// </summary>
        public Guid UserId { get; set; }
        /// <summary>
        /// Gets or sets the account's display name.
        /// </summary>
        public string UserName { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the account email address, or null when no address is configured.
        /// </summary>
        public string? Email { get; set; }
        /// <summary>
        /// Gets or sets whether ownership of the account email has been confirmed.
        /// </summary>
        public bool EmailConfirmed { get; set; }
        /// <summary>
        /// Gets or sets the account phone number, or null when no number is configured.
        /// </summary>
        public string? PhoneNumber { get; set; }
        /// <summary>
        /// Gets or sets whether ownership of the account phone number has been confirmed.
        /// </summary>
        public bool PhoneNumberConfirmed { get; set; }
        /// <summary>
        /// Gets or sets whether the account is active.
        /// </summary>
        public bool IsActive { get; set; }
        /// <summary>
        /// Gets or sets whether the account has a recorded lock.
        /// </summary>
        public bool IsLocked { get; set; }
        /// <summary>
        /// Gets or initializes the UTC deadline for a timed lock when available.
        /// </summary>
        public DateTime? LockedUntilUtc { get; init; }
        /// <summary>
        /// Gets or initializes the current consecutive failed-login count.
        /// </summary>
        public int FailedLoginCount { get; init; }
        /// <summary>
        /// Gets or initializes the most recent failed sign-in in UTC, if recorded.
        /// </summary>
        public DateTime? LastFailedLoginUtc { get; init; }
        /// <summary>
        /// Gets or initializes the most recent successful sign-in in UTC, if recorded.
        /// </summary>
        public DateTime? LastLoginUtc { get; init; }
        /// <summary>
        /// Gets or initializes the recorded IP address from the most recent successful sign-in, if available.
        /// </summary>
        public string? LastLoginIpAddress { get; init; }
        /// <summary>
        /// Gets or sets whether second-factor authentication is enabled.
        /// </summary>
        public bool TwoFactorEnabled { get; set; }
        /// <summary>
        /// Gets or sets whether every sign-in requires a second factor.
        /// </summary>
        public bool TwoFactorRequiredForEveryLogin { get; set; } = true;
        /// <summary>
        /// Gets or sets the second-factor method preferred by the user.
        /// </summary>
        public TwoFactorMethodType PreferredTwoFactorMethod { get; set; } = TwoFactorMethodType.AuthenticatorApp;
        /// <summary>
        /// Gets or initializes the UTC time when two-factor authentication was enabled, when recorded.
        /// </summary>
        public DateTime? TwoFactorEnabledUtc { get; init; }
        /// <summary>
        /// Gets or initializes the most recent recorded use of a second factor in UTC, when available.
        /// </summary>
        public DateTime? TwoFactorLastUsedUtc { get; init; }
        /// <summary>
        /// Gets or sets whether the user is required to change the password at sign-in.
        /// </summary>
        public bool MustChangePassword { get; set; }
        /// <summary>
        /// Gets or initializes the most recent recorded password change in UTC, when available.
        /// </summary>
        public DateTime? PasswordChangedUtc { get; init; }
        /// <summary>
        /// Gets or initializes the password's UTC expiration time, or null when no expiration is set.
        /// </summary>
        public DateTime? PasswordExpiresUtc { get; init; }
        /// <summary>
        /// Gets or initializes the optional user identifier from an external system.
        /// </summary>
        public string? ExternalUserId { get; init; }
        /// <summary>
        /// Gets or sets the optional account management note.
        /// </summary>
        public string? Comment { get; set; }
        /// <summary>
        /// Gets or sets the tenants owned by the account.
        /// </summary>
        public IReadOnlyList<TenantDto> Tenants { get; set; } = [];
    }

    /// <summary>
    /// Supplies the initial user profile, credentials, and access settings.
    /// </summary>
    public sealed class CreateUserRequest
    {
        /// <summary>
        /// Gets or sets the new account's requested user name.
        /// </summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the account email address, or null when no address is configured.
        /// </summary>
        public string? Email { get; set; }
        /// <summary>
        /// Gets or sets the account phone number, or null when no number is configured.
        /// </summary>
        public string? PhoneNumber { get; set; }
        /// <summary>
        /// Gets or sets the optional initial password that takes precedence over the password field when supplied.
        /// </summary>
        public string? TemporaryPassword { get; set; }
        /// <summary>
        /// Gets or sets the initial password used when no temporary password is supplied.
        /// </summary>
        public string Password { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets whether the new account is active.
        /// </summary>
        public bool IsActive { get; set; } = true;
        /// <summary>
        /// Gets or sets whether the user must change the starting password at sign-in.
        /// </summary>
        public bool MustChangePassword { get; set; } = true;
        /// <summary>
        /// Gets or sets whether the new account receives the administrator role.
        /// </summary>
        public bool IsAdmin { get; set; }
    }

    /// <summary>
    /// Supplies replacement identity and contact details for an existing account.
    /// </summary>
    public class UpdateUserProfileRequest
    {
        /// <summary>
        /// Gets or sets the replacement user name.
        /// </summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the account email address, or null when no address is configured.
        /// </summary>
        public string? Email { get; set; }
        /// <summary>
        /// Gets or sets the account phone number, or null when no number is configured.
        /// </summary>
        public string? PhoneNumber { get; set; }
        /// <summary>
        /// Gets or initializes the optional replacement user identifier from an external system.
        /// </summary>
        public string? ExternalUserId { get; init; }
        /// <summary>
        /// Gets or sets the optional replacement account note.
        /// </summary>
        public string? Comment { get; set; }
    }

    /// <summary>
    /// Carries the profile fields accepted by the user update endpoint.
    /// </summary>
    public sealed class UpdateUserRequest : UpdateUserProfileRequest
    {
    }

    /// <summary>
    /// Supplies the requested account lock end time and optional reason.
    /// </summary>
    public sealed class LockUserRequest
    {
        /// <summary>
        /// Gets or sets the UTC deadline for a timed lock.
        /// </summary>
        public DateTime LockedUntilUtc { get; set; }
        /// <summary>
        /// Gets or sets the optional explanation supplied with the lock request.
        /// </summary>
        public string? Reason { get; set; }
    }

    /// <summary>
    /// Supplies proof of the current password and the requested replacement.
    /// </summary>
    public sealed class ChangeUserPasswordRequest
    {
        /// <summary>
        /// Gets or sets the current password used to authorize the change.
        /// </summary>
        public string CurrentPassword { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the replacement password.
        /// </summary>
        public string NewPassword { get; set; } = string.Empty;
    }

    /// <summary>
    /// Supplies a replacement password set by an administrator.
    /// </summary>
    public sealed class ResetUserPasswordRequest
    {
        /// <summary>
        /// Gets or sets the replacement password to hash and persist.
        /// </summary>
        public string NewPassword { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets whether a further password change is required at sign-in.
        /// </summary>
        public bool MustChangePassword { get; set; } = true;
    }

    /// <summary>
    /// Supplies a replacement email for an existing user.
    /// </summary>
    public sealed class ChangeUserEmailRequest
    {
        /// <summary>
        /// Gets or sets the new email address to associate with the account.
        /// </summary>
        public string Email { get; set; } = string.Empty;
    }

    /// <summary>
    /// Supplies an email code to verify ownership of the current account address.
    /// </summary>
    public sealed class ConfirmUserEmailRequest
    {
        /// <summary>
        /// Gets or sets the code sent to the user's current email address.
        /// </summary>
        public string Code { get; set; } = string.Empty;
    }

    /// <summary>
    /// Supplies the replacement phone number for an existing account.
    /// </summary>
    public sealed class ChangeUserPhoneRequest
    {
        /// <summary>
        /// Gets or sets the new phone number to associate with the account.
        /// </summary>
        public string PhoneNumber { get; set; } = string.Empty;
    }

    /// <summary>
    /// Selects the account's preferred second-factor method.
    /// </summary>
    public sealed class SetPreferredTwoFactorMethodRequest
    {
        /// <summary>
        /// Gets or sets the second-factor method preferred by the user.
        /// </summary>
        public TwoFactorMethodType PreferredTwoFactorMethod { get; set; } = TwoFactorMethodType.AuthenticatorApp;
    }

    /// <summary>
    /// Controls whether an existing account must use a second factor on every sign-in.
    /// </summary>
    public sealed class SetTwoFactorRequiredRequest
    {
        /// <summary>
        /// Gets or sets whether every sign-in requires a second factor.
        /// </summary>
        public bool Required { get; set; }
    }

    /// <summary>
    /// Supplies a code from the authenticator being enrolled.
    /// </summary>
    public sealed class ConfirmAuthenticatorRequest
    {
        /// <summary>
        /// Gets or sets the current authenticator code to verify before enrollment is confirmed.
        /// </summary>
        public string Code { get; set; } = string.Empty;
    }

    /// <summary>
    /// Reports an account's current second-factor policy and enrolled methods.
    /// </summary>
    public sealed class UserTwoFactorStatusDto
    {
        /// <summary>
        /// Gets or sets the internal identifier of the account.
        /// </summary>
        public Guid UserId { get; set; }
        /// <summary>
        /// Gets or sets whether second-factor authentication is enabled.
        /// </summary>
        public bool TwoFactorEnabled { get; set; }
        /// <summary>
        /// Gets or sets whether every sign-in requires a second factor.
        /// </summary>
        public bool TwoFactorRequiredForEveryLogin { get; set; }
        /// <summary>
        /// Gets or sets the second-factor method preferred by the user.
        /// </summary>
        public TwoFactorMethodType PreferredTwoFactorMethod { get; set; }
        /// <summary>
        /// Gets or sets the UTC time when two-factor authentication was enabled, when recorded.
        /// </summary>
        public DateTime? TwoFactorEnabledUtc { get; set; }
        /// <summary>
        /// Gets or sets the most recent recorded use of a second factor in UTC, when available.
        /// </summary>
        public DateTime? TwoFactorLastUsedUtc { get; set; }
        /// <summary>
        /// Gets or sets the enrolled method metadata available for the account.
        /// </summary>
        public IReadOnlyList<UserTwoFactorMethodDto> Methods { get; set; } = [];
    }

    /// <summary>
    /// Exposes second-factor enrollment metadata with a masked delivery destination.
    /// </summary>
    public sealed class UserTwoFactorMethodDto
    {
        /// <summary>
        /// Gets or sets the internal identifier of the enrolled method.
        /// </summary>
        public Guid Id { get; set; }
        /// <summary>
        /// Gets or sets the authentication mechanism used by the enrollment.
        /// </summary>
        public TwoFactorMethodType MethodType { get; set; }
        /// <summary>
        /// Gets or sets whether the enrolled method is enabled.
        /// </summary>
        public bool IsEnabled { get; set; }
        /// <summary>
        /// Gets or sets whether the enrollment was verified.
        /// </summary>
        public bool IsConfirmed { get; set; }
        /// <summary>
        /// Gets or sets whether this enrollment is the account's default.
        /// </summary>
        public bool IsDefault { get; set; }
        /// <summary>
        /// Gets or sets the display-safe destination, if a delivery destination applies.
        /// </summary>
        public string? MaskedDestination { get; set; }
        /// <summary>
        /// Gets or sets the UTC confirmation time, when recorded.
        /// </summary>
        public DateTime? ConfirmedUtc { get; set; }
        /// <summary>
        /// Gets or sets the most recent recorded use of the method in UTC, when available.
        /// </summary>
        public DateTime? LastUsedUtc { get; set; }
    }

    /// <summary>
    /// Represents identifying and client details for a user session.
    /// </summary>
    public sealed class UserSessionDto
    {
        /// <summary>
        /// Gets or sets the session's identifying value.
        /// </summary>
        public string SessionId { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the UTC session creation time, if available.
        /// </summary>
        public DateTime? CreatedUtc { get; set; }
        /// <summary>
        /// Gets or sets the most recent UTC activity time, if available.
        /// </summary>
        public DateTime? LastUsedUtc { get; set; }
        /// <summary>
        /// Gets or sets the recorded client IP address for the session.
        /// </summary>
        public string? IpAddress { get; set; }
        /// <summary>
        /// Gets or sets the recorded user-agent value for the session.
        /// </summary>
        public string? UserAgent { get; set; }
    }

    /// <summary>
    /// Summarizes recorded sign-in activity and password changes for an account.
    /// </summary>
    public sealed class UserLoginHistoryDto
    {
        /// <summary>
        /// Gets or sets the most recent successful sign-in in UTC, if recorded.
        /// </summary>
        public DateTime? LastLoginUtc { get; set; }
        /// <summary>
        /// Gets or sets the recorded IP address from the most recent successful sign-in, if available.
        /// </summary>
        public string? LastLoginIpAddress { get; set; }
        /// <summary>
        /// Gets or sets the most recent failed sign-in in UTC, if recorded.
        /// </summary>
        public DateTime? LastFailedLoginUtc { get; set; }
        /// <summary>
        /// Gets or sets the current consecutive failed-login count.
        /// </summary>
        public int FailedLoginCount { get; set; }
        /// <summary>
        /// Gets or sets the most recent recorded use of a second factor in UTC, when available.
        /// </summary>
        public DateTime? TwoFactorLastUsedUtc { get; set; }
        /// <summary>
        /// Gets or sets the most recent recorded password change in UTC, when available.
        /// </summary>
        public DateTime? PasswordChangedUtc { get; set; }
    }

    /// <summary>
    /// Shows a security event projected from user authentication history.
    /// </summary>
    public sealed class UserSecurityEventDto
    {
        /// <summary>
        /// Gets or sets the category of the user security event.
        /// </summary>
        public string EventType { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the UTC time of the event, when available.
        /// </summary>
        public DateTime? OccurredUtc { get; set; }
        /// <summary>
        /// Gets or sets the display text explaining the recorded event.
        /// </summary>
        public string? Description { get; set; }
    }

    /// <summary>
    /// Reports whether an account name or email address is available.
    /// </summary>
    public sealed class UniqueCheckResultDto
    {
        /// <summary>
        /// Gets or sets whether no other account uses the requested value.
        /// </summary>
        public bool IsUnique { get; set; }
    }

    /// <summary>
    /// Describes an account's API token and the tenant associated with it.
    /// </summary>
    public sealed class UserApiTokenDto
    {
        /// <summary>
        /// Gets or sets the internal identifier of the token record.
        /// </summary>
        public Guid Id { get; set; }
        /// <summary>
        /// Gets or sets the internal identifier of the user account that owns the token.
        /// </summary>
        public Guid UserId { get; set; }
        /// <summary>
        /// Gets or sets the internal identifier of the tenant to which the token belongs.
        /// </summary>
        public Guid TenantId { get; set; }
        /// <summary>
        /// Gets or sets the display name of the tenant associated with the token.
        /// </summary>
        public string TenantName { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the display name assigned to the credential.
        /// </summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the shorter identification prefix shown in place of the full API credential.
        /// </summary>
        public string TokenPrefix { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets whether the stored token is enabled.
        /// </summary>
        public bool IsActive { get; set; }
        /// <summary>
        /// Gets or sets whether the token grants permission to read files.
        /// </summary>
        public bool CanRead { get; set; }
        /// <summary>
        /// Gets or sets whether the token grants permission to write files.
        /// </summary>
        public bool CanWrite { get; set; }
        /// <summary>
        /// Gets or sets whether the token grants permission to delete files.
        /// </summary>
        public bool CanDelete { get; set; }
        /// <summary>
        /// Gets or sets whether the token grants administrative access.
        /// </summary>
        public bool IsAdmin { get; set; }
        /// <summary>
        /// Gets or sets the UTC time at which the token was issued.
        /// </summary>
        public DateTime CreatedUtc { get; set; }
        /// <summary>
        /// Gets or sets the most recent recorded token usage in UTC, when available.
        /// </summary>
        public DateTime? LastUsedUtc { get; set; }
        /// <summary>
        /// Gets or sets the UTC expiration time, or null for no expiration.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; }
        /// <summary>
        /// Gets or sets the UTC time at which the token was revoked, or null when it has no recorded revocation.
        /// </summary>
        public DateTime? RevokedUtc { get; set; }
    }

    /// <summary>
    /// Provides the administrative view of an account, its tenants, and token metadata.
    /// </summary>
    public sealed class UserManagementDto
    {
        /// <summary>
        /// Gets or sets the internal identifier of the account.
        /// </summary>
        public Guid UserId { get; set; }
        /// <summary>
        /// Gets or sets the account's display name.
        /// </summary>
        public string UserName { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the account email address, or null when no address is configured.
        /// </summary>
        public string? Email { get; set; }
        /// <summary>
        /// Gets or sets whether ownership of the account email has been confirmed.
        /// </summary>
        public bool EmailConfirmed { get; set; }
        /// <summary>
        /// Gets or sets the account phone number, or null when no number is configured.
        /// </summary>
        public string? PhoneNumber { get; set; }
        /// <summary>
        /// Gets or sets whether ownership of the account phone number has been confirmed.
        /// </summary>
        public bool PhoneNumberConfirmed { get; set; }
        /// <summary>
        /// Gets or sets whether the account is active.
        /// </summary>
        public bool IsActive { get; set; }
        /// <summary>
        /// Gets or sets whether the account has a recorded lock.
        /// </summary>
        public bool IsLocked { get; set; }
        /// <summary>
        /// Gets or initializes the UTC deadline for a timed lock when available.
        /// </summary>
        public DateTime? LockedUntilUtc { get; init; }
        /// <summary>
        /// Gets or initializes the current consecutive failed-login count.
        /// </summary>
        public int FailedLoginCount { get; init; }
        /// <summary>
        /// Gets or initializes the most recent failed sign-in in UTC, if recorded.
        /// </summary>
        public DateTime? LastFailedLoginUtc { get; init; }
        /// <summary>
        /// Gets or initializes the most recent successful sign-in in UTC, if recorded.
        /// </summary>
        public DateTime? LastLoginUtc { get; init; }
        /// <summary>
        /// Gets or initializes the recorded IP address from the most recent successful sign-in, if available.
        /// </summary>
        public string? LastLoginIpAddress { get; init; }
        /// <summary>
        /// Gets or sets whether second-factor authentication is enabled.
        /// </summary>
        public bool TwoFactorEnabled { get; set; }
        /// <summary>
        /// Gets or sets whether every sign-in requires a second factor.
        /// </summary>
        public bool TwoFactorRequiredForEveryLogin { get; set; } = true;
        /// <summary>
        /// Gets or sets the second-factor method preferred by the user.
        /// </summary>
        public TwoFactorMethodType PreferredTwoFactorMethod { get; set; } = TwoFactorMethodType.AuthenticatorApp;
        /// <summary>
        /// Gets or initializes the UTC time when two-factor authentication was enabled, when recorded.
        /// </summary>
        public DateTime? TwoFactorEnabledUtc { get; init; }
        /// <summary>
        /// Gets or initializes the most recent recorded use of a second factor in UTC, when available.
        /// </summary>
        public DateTime? TwoFactorLastUsedUtc { get; init; }
        /// <summary>
        /// Gets or sets whether the user is required to change the password at sign-in.
        /// </summary>
        public bool MustChangePassword { get; set; }
        /// <summary>
        /// Gets or initializes the most recent recorded password change in UTC, when available.
        /// </summary>
        public DateTime? PasswordChangedUtc { get; init; }
        /// <summary>
        /// Gets or initializes the password's UTC expiration time, or null when no expiration is set.
        /// </summary>
        public DateTime? PasswordExpiresUtc { get; init; }
        /// <summary>
        /// Gets or initializes the optional user identifier from an external system.
        /// </summary>
        public string? ExternalUserId { get; init; }
        /// <summary>
        /// Gets or sets the optional account management note.
        /// </summary>
        public string? Comment { get; set; }
        /// <summary>
        /// Gets or sets whether the account is assigned the administrator role.
        /// </summary>
        public bool IsAdmin { get; set; }
        /// <summary>
        /// Gets or sets the UTC time the account was created.
        /// </summary>
        public DateTime CreatedUtc { get; set; }
        /// <summary>
        /// Gets or sets the most recent recorded account change in UTC, if available.
        /// </summary>
        public DateTime? UpdatedUtc { get; set; }
        /// <summary>
        /// Gets or sets the tenants owned by the account.
        /// </summary>
        public IReadOnlyList<TenantDto> Tenants { get; set; } = [];
        /// <summary>
        /// Gets or sets the API token metadata associated with the account.
        /// </summary>
        public IReadOnlyList<UserApiTokenDto> ApiTokens { get; set; } = [];
    }

    /// <summary>
    /// Carries the persisted token summary and raw credential after issuing or rotating a token.
    /// </summary>
    public sealed class CreatedApiTokenResult
    {
        /// <summary>
        /// Gets or sets the metadata persisted for the issued credential.
        /// </summary>
        public ApiTokenDto Token { get; set; } = new();
        /// <summary>
        /// Gets or sets the raw credential returned at issuance.
        /// </summary>
        public string PlainTextToken { get; set; } = string.Empty;
    }

    /// <summary>
    /// Returns a newly issued API credential with its identification and authorization metadata.
    /// </summary>
    public sealed class CreatedApiTokenResponse
    {
        /// <summary>
        /// Gets or sets the internal identifier of the token record.
        /// </summary>
        public Guid Id { get; set; }
        /// <summary>
        /// Gets or sets the internal identifier of the tenant to which the token belongs.
        /// </summary>
        public Guid TenantId { get; set; }
        /// <summary>
        /// Gets or sets the display name assigned to the credential.
        /// </summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the shorter identification prefix shown in place of the full API credential.
        /// </summary>
        public string TokenPrefix { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the raw credential returned at issuance.
        /// </summary>
        public string Token { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the file operation scopes derived from the token permissions.
        /// </summary>
        public string[] Scopes { get; set; } = [];
        /// <summary>
        /// Gets or sets whether the token grants administrative access.
        /// </summary>
        public bool IsAdmin { get; set; }
        /// <summary>
        /// Gets or sets the UTC expiration time, or null for no expiration.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; }

        /// <summary>
        /// Maps the issued token and its permission flags into the credential issuance response.
        /// </summary>
        /// <param name="result">Newly issued credential and its persisted metadata.</param>
        /// <returns>Token response including the raw credential and derived file scopes.</returns>
        public static CreatedApiTokenResponse FromResult(CreatedApiTokenResult result)
        {
            return new CreatedApiTokenResponse
            {
                Id = result.Token.Id,
                TenantId = result.Token.TenantId,
                Name = result.Token.Name,
                TokenPrefix = result.Token.TokenPrefix,
                Token = result.PlainTextToken,
                Scopes = ApiTokenScopes.FromPermissions(
                    result.Token.CanRead,
                    result.Token.CanWrite,
                    result.Token.CanDelete),
                IsAdmin = result.Token.IsAdmin,
                ExpiresUtc = result.Token.ExpiresUtc
            };
        }
    }

    /// <summary>
    /// Maps stored file operation permissions into the corresponding API scope names.
    /// </summary>
    public static class ApiTokenScopes
    {
        /// <summary>
        /// Builds the canonical scope list from the granted file permissions.
        /// </summary>
        /// <param name="canRead">Whether the token allows file reads.</param>
        /// <param name="canWrite">Whether the token allows file writes.</param>
        /// <param name="canDelete">Whether the token allows file deletions.</param>
        /// <returns>Granted file scopes in read, write, and delete order, or an empty array when no grant applies.</returns>
        public static string[] FromPermissions(bool canRead, bool canWrite, bool canDelete)
        {
            var scopes = new List<string>(3);

            if (canRead)
                scopes.Add("files.read");

            if (canWrite)
                scopes.Add("files.write");

            if (canDelete)
                scopes.Add("files.delete");

            return scopes.ToArray();
        }
    }
}
