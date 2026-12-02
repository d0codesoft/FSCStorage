// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.ComponentModel.DataAnnotations;

namespace scp.filestorage.webui.Models
{
    /// <summary>Identifies the supported channels for a verification challenge.</summary>
    public enum TwoFactorMethodType
    {
        /// <summary>No verification channel is selected.</summary>
        None = 0,
        /// <summary>Verification uses a time-based code from an authenticator app.</summary>
        AuthenticatorApp = 1,
        /// <summary>Verification uses a code sent by email.</summary>
        Email = 2,
        /// <summary>Verification uses a code sent by SMS.</summary>
        Sms = 3
    }

    /// <summary>Classifies the outcome of configuring an account verification method.</summary>
    public enum TwoFactorSetupStatus
    {
        /// <summary>The enrollment operation completed successfully.</summary>
        Success = 0,
        /// <summary>No account matched the requested user identifier.</summary>
        UserNotFound = 1,
        /// <summary>The requested account is inactive.</summary>
        UserInactive = 2,
        /// <summary>The user already has the requested verification method.</summary>
        MethodAlreadyExists = 3,
        /// <summary>The supplied verification code did not pass validation.</summary>
        InvalidCode = 4
    }

    /// <summary>Represents a tenant and its owning account in the administration interface.</summary>
    public sealed class TenantViewModel
    {
        /// <summary>Gets or sets the internal identifier of the represented record.</summary>
        public Guid Id { get; set; }
        /// <summary>Gets or sets the identifier of the account associated with the record or form.</summary>
        public Guid UserId { get; set; }
        /// <summary>Gets or sets the login name returned for the account.</summary>
        public string UserName { get; set; } = string.Empty;
        /// <summary>Gets or sets the email address of the user who owns the tenant.</summary>
        public string UserEmail { get; set; } = string.Empty;
        /// <summary>Gets or sets whether the tenant owner's user account is active.</summary>
        public bool IsActiveUser { get; set; } = true;
        /// <summary>Gets or sets the externally visible tenant identifier used by file clients.</summary>
        public Guid TenantGuid { get; set; }
        /// <summary>Gets or sets the display name submitted or returned for the represented entity.</summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>Gets or sets whether the represented account, tenant or credential is active.</summary>
        public bool IsActive { get; set; }
        /// <summary>Gets or sets the UTC creation time returned for the entity.</summary>
        public DateTime CreatedUtc { get; set; }
        /// <summary>Gets or sets the UTC time of the latest available update.</summary>
        public DateTime? UpdatedUtc { get; set; }
    }

    /// <summary>Stores in-progress edits to a tenant's owner, name and active state.</summary>
    public sealed class TenantEditorModel
    {
        /// <summary>Gets the identifier of the account associated with the record or form.</summary>
        [Required(ErrorMessage = "Owner user is required.")]
        public Guid UserId { get; set; }

        /// <summary>Gets the display name submitted or returned for the represented entity.</summary>
        [Required(ErrorMessage = "Instance name is required.")]
        public string Name { get; set; } = string.Empty;
        /// <summary>Gets or sets whether the represented account, tenant or credential is active.</summary>
        public bool IsActive { get; set; } = true;
    }

    /// <summary>Carries owner and status fields submitted when creating or updating a tenant.</summary>
    public sealed class TenantUpsertRequest
    {
        /// <summary>Gets or sets the identifier of the account associated with the record or form.</summary>
        public Guid UserId { get; set; }
        /// <summary>Gets or sets the display name submitted or returned for the represented entity.</summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>Gets or sets whether the represented account, tenant or credential is active.</summary>
        public bool IsActive { get; set; } = true;
    }

    /// <summary>Displays the identity, scope and lifecycle of a tenant token without its plaintext value.</summary>
    public sealed class ApiTokenViewModel
    {
        /// <summary>Gets or sets the internal identifier of the represented record.</summary>
        public Guid Id { get; set; }
        /// <summary>Gets or sets the identifier of the account associated with the record or form.</summary>
        public Guid UserId { get; set; }
        /// <summary>Gets or sets the internal tenant identifier used for administration.</summary>
        public Guid TenantId { get; set; }
        /// <summary>Gets or sets the display name submitted or returned for the represented entity.</summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>Gets or sets the non-secret prefix used to recognize the associated token.</summary>
        public string TokenPrefix { get; set; } = string.Empty;
        /// <summary>Gets or sets whether the represented account, tenant or credential is active.</summary>
        public bool IsActive { get; set; }
        /// <summary>Gets or sets whether the token grants permission to read files.</summary>
        public bool CanRead { get; set; }
        /// <summary>Gets or sets whether the token grants permission to upload files.</summary>
        public bool CanWrite { get; set; }
        /// <summary>Gets or sets whether the token grants permission to delete files.</summary>
        public bool CanDelete { get; set; }
        /// <summary>Gets or sets whether the represented account, token or session has administrator privileges.</summary>
        public bool IsAdmin { get; set; }
        /// <summary>Gets or sets the UTC creation time returned for the entity.</summary>
        public DateTime CreatedUtc { get; set; }
        /// <summary>Gets or sets the UTC time when the associated credential or method was last used, when known.</summary>
        public DateTime? LastUsedUtc { get; set; }
        /// <summary>Gets or sets the optional UTC time at which the token expires.</summary>
        public DateTime? ExpiresUtc { get; set; }
        /// <summary>Gets or sets the UTC time when the token was revoked, if applicable.</summary>
        public DateTime? RevokedUtc { get; set; }

        /// <summary>Gets the formatted permission label displayed for the token.</summary>
        public string ScopesLabel =>
            string.Join(", ", GetScopes().DefaultIfEmpty("none"));

        /// <summary>Enumerates the permission names represented by the token's flags.</summary>
        /// <returns>The permission names represented by the token flags.</returns>
        private IEnumerable<string> GetScopes()
        {
            if (CanRead)
                yield return "read";

            if (CanWrite)
                yield return "write";

            if (CanDelete)
                yield return "delete";

            if (IsAdmin)
                yield return "admin";
        }
    }

    /// <summary>Displays logical tenant-file metadata alongside physical storage identifiers and checksums.</summary>
    public sealed class StoredTenantFileViewModel
    {
        /// <summary>Gets or sets the internal identifier of the logical file record.</summary>
        public Guid TenantFileId { get; set; }
        /// <summary>Gets or sets the public identifier used to access the file through the tenant API.</summary>
        public Guid FileGuid { get; set; }
        /// <summary>Gets or sets the internal tenant identifier used for administration.</summary>
        public Guid TenantId { get; set; }
        /// <summary>Gets or sets the identifier of the physical content record backing the logical file.</summary>
        public Guid StoredFileId { get; set; }
        /// <summary>Gets or sets the original file name displayed to the user.</summary>
        public string FileName { get; set; } = string.Empty;
        /// <summary>Gets or sets the optional category associated with the logical file.</summary>
        public string? Category { get; set; }
        /// <summary>Gets or sets the optional caller-defined key scoped to the tenant.</summary>
        public string? ExternalKey { get; set; }
        /// <summary>Gets or sets the media type associated with the file content.</summary>
        public string? ContentType { get; set; }
        /// <summary>Gets or sets the compression state recorded in file metadata.</summary>
        public int StateCompress { get; set; }
        /// <summary>Gets or sets the logical content length in bytes.</summary>
        public long FileSize { get; set; }
        /// <summary>Gets or sets the SHA-256 digest associated with the stored content.</summary>
        public string Sha256 { get; set; } = string.Empty;
        /// <summary>Gets or sets the CRC32 checksum recorded for the stored content.</summary>
        public string Crc32 { get; set; } = string.Empty;
        /// <summary>Gets or sets the UTC creation time returned for the entity.</summary>
        public DateTime CreatedUtc { get; set; }
    }

    /// <summary>Holds token permission switches and typed expiration text while an administrator edits the form.</summary>
    public sealed class ApiTokenEditorModel
    {
        /// <summary>Gets the display name submitted or returned for the represented entity.</summary>
        [Required(ErrorMessage = "Token name is required.")]
        public string Name { get; set; } = string.Empty;
        /// <summary>Gets or sets whether the token grants permission to read files.</summary>
        public bool CanRead { get; set; } = true;
        /// <summary>Gets or sets whether the token grants permission to upload files.</summary>
        public bool CanWrite { get; set; }
        /// <summary>Gets or sets whether the token grants permission to delete files.</summary>
        public bool CanDelete { get; set; }
        /// <summary>Gets or sets whether the represented account, token or session has administrator privileges.</summary>
        public bool IsAdmin { get; set; }
        /// <summary>Gets or sets whether the represented account, tenant or credential is active.</summary>
        public bool IsActive { get; set; } = true;
        /// <summary>Gets or sets the expiration value entered in the token form before parsing.</summary>
        public string? ExpiresUtcText { get; set; }
    }

    /// <summary>Submits an account and tenant selection when issuing a token with specified scopes.</summary>
    public sealed class CreateApiTokenRequestModel
    {
        /// <summary>Gets or sets the identifier of the account associated with the record or form.</summary>
        public Guid UserId { get; set; }
        /// <summary>Gets or sets the internal tenant identifier used for administration.</summary>
        public Guid TenantId { get; set; }
        /// <summary>Gets or sets the display name submitted or returned for the represented entity.</summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>Gets or sets whether the token grants permission to read files.</summary>
        public bool CanRead { get; set; } = true;
        /// <summary>Gets or sets whether the token grants permission to upload files.</summary>
        public bool CanWrite { get; set; }
        /// <summary>Gets or sets whether the token grants permission to delete files.</summary>
        public bool CanDelete { get; set; }
        /// <summary>Gets or sets whether the represented account, token or session has administrator privileges.</summary>
        public bool IsAdmin { get; set; }
        /// <summary>Gets or sets the optional UTC time at which the token expires.</summary>
        public DateTime? ExpiresUtc { get; set; }
    }

    /// <summary>Submits permissions and an optional expiration for a token issued in a selected tenant.</summary>
    public sealed class CreateTenantApiTokenRequestModel
    {
        /// <summary>Gets or sets the display name submitted or returned for the represented entity.</summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>Gets or sets whether the token grants permission to read files.</summary>
        public bool CanRead { get; set; } = true;
        /// <summary>Gets or sets whether the token grants permission to upload files.</summary>
        public bool CanWrite { get; set; }
        /// <summary>Gets or sets whether the token grants permission to delete files.</summary>
        public bool CanDelete { get; set; }
        /// <summary>Gets or sets whether the represented account, token or session has administrator privileges.</summary>
        public bool IsAdmin { get; set; }
        /// <summary>Gets or sets the optional UTC time at which the token expires.</summary>
        public DateTime? ExpiresUtc { get; set; }
    }

    /// <summary>Carries changes to an existing token's name, permissions, activity and expiration.</summary>
    public sealed class UpdateApiTokenRequestModel
    {
        /// <summary>Gets or sets the display name submitted or returned for the represented entity.</summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>Gets or sets whether the token grants permission to read files.</summary>
        public bool CanRead { get; set; } = true;
        /// <summary>Gets or sets whether the token grants permission to upload files.</summary>
        public bool CanWrite { get; set; }
        /// <summary>Gets or sets whether the token grants permission to delete files.</summary>
        public bool CanDelete { get; set; }
        /// <summary>Gets or sets whether the represented account, token or session has administrator privileges.</summary>
        public bool IsAdmin { get; set; }
        /// <summary>Gets or sets whether the represented account, tenant or credential is active.</summary>
        public bool IsActive { get; set; } = true;
        /// <summary>Gets or sets the optional UTC time at which the token expires.</summary>
        public DateTime? ExpiresUtc { get; set; }
    }

    /// <summary>Carries token metadata and the newly issued value for the creation dialog.</summary>
    public sealed class CreatedApiTokenViewModel
    {
        /// <summary>Gets or sets the internal identifier of the represented record.</summary>
        public Guid Id { get; set; }
        /// <summary>Gets or sets the internal tenant identifier used for administration.</summary>
        public Guid TenantId { get; set; }
        /// <summary>Gets or sets the display name submitted or returned for the represented entity.</summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>Gets or sets the non-secret prefix used to recognize the associated token.</summary>
        public string TokenPrefix { get; set; } = string.Empty;
        /// <summary>Gets or sets plaintext token returned at issuance and displayed for secure copying.</summary>
        public string Token { get; set; } = string.Empty;
        /// <summary>Gets or sets the named permissions granted when the API token was issued.</summary>
        public string[] Scopes { get; set; } = [];
        /// <summary>Gets or sets whether the represented account, token or session has administrator privileges.</summary>
        public bool IsAdmin { get; set; }
        /// <summary>Gets or sets the optional UTC time at which the token expires.</summary>
        public DateTime? ExpiresUtc { get; set; }
    }

    /// <summary>Groups a user's tenant records with account activity and security metadata.</summary>
    public sealed class UserTenantsViewModel
    {
        /// <summary>Gets or sets the identifier of the account associated with the record or form.</summary>
        public Guid UserId { get; set; }
        /// <summary>Gets or sets the login name returned for the account.</summary>
        public string UserName { get; set; } = string.Empty;
        /// <summary>Gets or sets the email address associated with the account.</summary>
        public string? Email { get; set; }
        /// <summary>Gets or sets whether the email address has been verified.</summary>
        public bool EmailConfirmed { get; set; }
        /// <summary>Gets or sets the phone number associated with the account, when provided.</summary>
        public string? PhoneNumber { get; set; }
        /// <summary>Gets or sets whether ownership of the phone number has been verified.</summary>
        public bool PhoneNumberConfirmed { get; set; }
        /// <summary>Gets or sets whether the represented account, tenant or credential is active.</summary>
        public bool IsActive { get; set; }
        /// <summary>Gets or sets whether the account is locked for sign-in.</summary>
        public bool IsLocked { get; set; }
        /// <summary>Gets or sets the UTC time when the current temporary account lock expires, if set.</summary>
        public DateTime? LockedUntilUtc { get; init; }
        /// <summary>Gets or sets the current count of recorded failed sign-in attempts.</summary>
        public int FailedLoginCount { get; init; }
        /// <summary>Gets or sets the UTC time of the most recently recorded failed sign-in, if any.</summary>
        public DateTime? LastFailedLoginUtc { get; init; }
        /// <summary>Gets or sets the UTC time of the most recent successful sign-in, if recorded.</summary>
        public DateTime? LastLoginUtc { get; init; }
        /// <summary>Gets or sets the address recorded for the latest successful sign-in, when available.</summary>
        public string? LastLoginIpAddress { get; init; }
        /// <summary>Gets or sets whether the account currently uses two-factor verification.</summary>
        public bool TwoFactorEnabled { get; set; }
        /// <summary>Gets or sets whether the account requires verification at every sign-in.</summary>
        public bool TwoFactorRequiredForEveryLogin { get; set; } = true;
        /// <summary>Gets or sets the configured verification channel to prefer during a challenge.</summary>
        public TwoFactorMethodType PreferredTwoFactorMethod { get; set; } = TwoFactorMethodType.AuthenticatorApp;
        /// <summary>Gets or sets the UTC time when two-factor verification was enabled, when recorded.</summary>
        public DateTime? TwoFactorEnabledUtc { get; init; }
        /// <summary>Gets or sets the UTC time of the latest recorded two-factor verification.</summary>
        public DateTime? TwoFactorLastUsedUtc { get; init; }
        /// <summary>Gets or sets whether the account must replace its password.</summary>
        public bool MustChangePassword { get; set; }
        /// <summary>Gets or sets the UTC time of the latest recorded password change.</summary>
        public DateTime? PasswordChangedUtc { get; init; }
        /// <summary>Gets or sets the optional UTC time when the account password expires.</summary>
        public DateTime? PasswordExpiresUtc { get; init; }
        /// <summary>Gets or sets the optional identifier linking the account to an external system.</summary>
        public string? ExternalUserId { get; init; }
        /// <summary>Gets or sets the optional administrative note attached to the account.</summary>
        public string? Comment { get; set; }
        /// <summary>Gets or sets the tenant records associated with the current result.</summary>
        public IReadOnlyList<TenantViewModel> Tenants { get; set; } = [];
    }

    /// <summary>Displays a token under its owning user and tenant in the account management view.</summary>
    public sealed class UserApiTokenViewModel
    {
        /// <summary>Gets or sets the internal identifier of the represented record.</summary>
        public Guid Id { get; set; }
        /// <summary>Gets or sets the identifier of the account associated with the record or form.</summary>
        public Guid UserId { get; set; }
        /// <summary>Gets or sets the internal tenant identifier used for administration.</summary>
        public Guid TenantId { get; set; }
        /// <summary>Gets or sets the tenant name shown in the dashboard and forms.</summary>
        public string TenantName { get; set; } = string.Empty;
        /// <summary>Gets or sets the display name submitted or returned for the represented entity.</summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>Gets or sets the non-secret prefix used to recognize the associated token.</summary>
        public string TokenPrefix { get; set; } = string.Empty;
        /// <summary>Gets or sets whether the represented account, tenant or credential is active.</summary>
        public bool IsActive { get; set; }
        /// <summary>Gets or sets whether the token grants permission to read files.</summary>
        public bool CanRead { get; set; }
        /// <summary>Gets or sets whether the token grants permission to upload files.</summary>
        public bool CanWrite { get; set; }
        /// <summary>Gets or sets whether the token grants permission to delete files.</summary>
        public bool CanDelete { get; set; }
        /// <summary>Gets or sets whether the represented account, token or session has administrator privileges.</summary>
        public bool IsAdmin { get; set; }
        /// <summary>Gets or sets the UTC creation time returned for the entity.</summary>
        public DateTime CreatedUtc { get; set; }
        /// <summary>Gets or sets the UTC time when the associated credential or method was last used, when known.</summary>
        public DateTime? LastUsedUtc { get; set; }
        /// <summary>Gets or sets the optional UTC time at which the token expires.</summary>
        public DateTime? ExpiresUtc { get; set; }
        /// <summary>Gets or sets the UTC time when the token was revoked, if applicable.</summary>
        public DateTime? RevokedUtc { get; set; }

        /// <summary>Gets the formatted permission label displayed for the token.</summary>
        public string ScopesLabel =>
            string.Join(", ", GetScopes().DefaultIfEmpty("none"));

        /// <summary>Enumerates the permission names represented by the token's flags.</summary>
        /// <returns>The permission names represented by the token flags.</returns>
        private IEnumerable<string> GetScopes()
        {
            if (CanRead)
                yield return "read";

            if (CanWrite)
                yield return "write";

            if (CanDelete)
                yield return "delete";

            if (IsAdmin)
                yield return "admin";
        }
    }

    /// <summary>Displays a managed account, its security settings and the tenants and tokens associated with it.</summary>
    public sealed class UserManagementViewModel
    {
        /// <summary>Gets or sets the identifier of the account associated with the record or form.</summary>
        public Guid UserId { get; set; }
        /// <summary>Gets or sets the login name returned for the account.</summary>
        public string UserName { get; set; } = string.Empty;
        /// <summary>Gets or sets the email address associated with the account.</summary>
        public string? Email { get; set; }
        /// <summary>Gets or sets whether the email address has been verified.</summary>
        public bool EmailConfirmed { get; set; }
        /// <summary>Gets or sets the phone number associated with the account, when provided.</summary>
        public string? PhoneNumber { get; set; }
        /// <summary>Gets or sets whether ownership of the phone number has been verified.</summary>
        public bool PhoneNumberConfirmed { get; set; }
        /// <summary>Gets or sets whether the represented account, tenant or credential is active.</summary>
        public bool IsActive { get; set; }
        /// <summary>Gets or sets whether the account is locked for sign-in.</summary>
        public bool IsLocked { get; set; }
        /// <summary>Gets or sets the UTC time when the current temporary account lock expires, if set.</summary>
        public DateTime? LockedUntilUtc { get; init; }
        /// <summary>Gets or sets the current count of recorded failed sign-in attempts.</summary>
        public int FailedLoginCount { get; init; }
        /// <summary>Gets or sets the UTC time of the most recently recorded failed sign-in, if any.</summary>
        public DateTime? LastFailedLoginUtc { get; init; }
        /// <summary>Gets or sets the UTC time of the most recent successful sign-in, if recorded.</summary>
        public DateTime? LastLoginUtc { get; init; }
        /// <summary>Gets or sets the address recorded for the latest successful sign-in, when available.</summary>
        public string? LastLoginIpAddress { get; init; }
        /// <summary>Gets or sets whether the account currently uses two-factor verification.</summary>
        public bool TwoFactorEnabled { get; set; }
        /// <summary>Gets or sets whether the account requires verification at every sign-in.</summary>
        public bool TwoFactorRequiredForEveryLogin { get; set; } = true;
        /// <summary>Gets or sets the configured verification channel to prefer during a challenge.</summary>
        public TwoFactorMethodType PreferredTwoFactorMethod { get; set; } = TwoFactorMethodType.AuthenticatorApp;
        /// <summary>Gets or sets the UTC time when two-factor verification was enabled, when recorded.</summary>
        public DateTime? TwoFactorEnabledUtc { get; init; }
        /// <summary>Gets or sets the UTC time of the latest recorded two-factor verification.</summary>
        public DateTime? TwoFactorLastUsedUtc { get; init; }
        /// <summary>Gets or sets whether the account must replace its password.</summary>
        public bool MustChangePassword { get; set; }
        /// <summary>Gets or sets the UTC time of the latest recorded password change.</summary>
        public DateTime? PasswordChangedUtc { get; init; }
        /// <summary>Gets or sets the optional UTC time when the account password expires.</summary>
        public DateTime? PasswordExpiresUtc { get; init; }
        /// <summary>Gets or sets the optional identifier linking the account to an external system.</summary>
        public string? ExternalUserId { get; init; }
        /// <summary>Gets or sets the optional administrative note attached to the account.</summary>
        public string? Comment { get; set; }
        /// <summary>Gets or sets whether the represented account, token or session has administrator privileges.</summary>
        public bool IsAdmin { get; set; }
        /// <summary>Gets or sets the UTC creation time returned for the entity.</summary>
        public DateTime CreatedUtc { get; set; }
        /// <summary>Gets or sets the UTC time of the latest available update.</summary>
        public DateTime? UpdatedUtc { get; set; }
        /// <summary>Gets or sets the tenant records associated with the current result.</summary>
        public IReadOnlyList<TenantViewModel> Tenants { get; set; } = [];
        /// <summary>Gets or sets the API-token records associated with the account.</summary>
        public IReadOnlyList<UserApiTokenViewModel> ApiTokens { get; set; } = [];
    }

    /// <summary>Stores the values entered in the account creation or editing form.</summary>
    public sealed class UserEditorModel
    {
        /// <summary>Gets the display name submitted or returned for the represented entity.</summary>
        [Required(ErrorMessage = "User name is required.")]
        public string Name { get; set; } = string.Empty;

        /// <summary>Gets the email address associated with the account.</summary>
        [EmailAddress(ErrorMessage = "Enter a valid email address.")]
        public string? Email { get; set; }

        /// <summary>Gets or sets the password entered for the requested account operation.</summary>
        public string? Password { get; set; }
        /// <summary>Gets or sets whether the represented account, tenant or credential is active.</summary>
        public bool IsActive { get; set; } = true;
        /// <summary>Gets or sets whether the represented account, token or session has administrator privileges.</summary>
        public bool IsAdmin { get; set; }
    }

    /// <summary>Stores profile changes pending submission for an existing account.</summary>
    public sealed class UserProfileEditorModel
    {
        /// <summary>Gets the display name submitted or returned for the represented entity.</summary>
        [Required(ErrorMessage = "User name is required.")]
        public string Name { get; set; } = string.Empty;

        /// <summary>Gets the email address associated with the account.</summary>
        [EmailAddress(ErrorMessage = "Enter a valid email address.")]
        public string? Email { get; set; }

        /// <summary>Gets or sets the phone number associated with the account, when provided.</summary>
        public string? PhoneNumber { get; set; }
        /// <summary>Gets or sets the optional identifier linking the account to an external system.</summary>
        public string? ExternalUserId { get; set; }
        /// <summary>Gets or sets the optional administrative note attached to the account.</summary>
        public string? Comment { get; set; }
    }

    /// <summary>Carries initial login, contact, credential and privilege settings for a new account.</summary>
    public sealed class CreateUserRequestModel
    {
        /// <summary>Gets or sets the display name submitted or returned for the represented entity.</summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>Gets or sets the email address associated with the account.</summary>
        public string? Email { get; set; }
        /// <summary>Gets or sets the password entered for the requested account operation.</summary>
        public string Password { get; set; } = string.Empty;
        /// <summary>Gets or sets whether the represented account, tenant or credential is active.</summary>
        public bool IsActive { get; set; } = true;
        /// <summary>Gets or sets whether the represented account, token or session has administrator privileges.</summary>
        public bool IsAdmin { get; set; }
    }

    /// <summary>Carries account and security settings submitted by the administrator for an existing user.</summary>
    public sealed class UpdateUserRequestModel
    {
        /// <summary>Gets or sets the display name submitted or returned for the represented entity.</summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>Gets or sets the email address associated with the account.</summary>
        public string? Email { get; set; }
        /// <summary>Gets or sets the phone number associated with the account, when provided.</summary>
        public string? PhoneNumber { get; set; }
        /// <summary>Gets or sets whether ownership of the phone number has been verified.</summary>
        public bool PhoneNumberConfirmed { get; set; }
        /// <summary>Gets or sets the password entered for the requested account operation.</summary>
        public string? Password { get; set; }
        /// <summary>Gets or sets whether the represented account, tenant or credential is active.</summary>
        public bool IsActive { get; set; } = true;
        /// <summary>Gets or sets whether the account is locked for sign-in.</summary>
        public bool IsLocked { get; set; }
        /// <summary>Gets or sets the UTC time when the current temporary account lock expires, if set.</summary>
        public DateTime? LockedUntilUtc { get; init; }
        /// <summary>Gets or sets the current count of recorded failed sign-in attempts.</summary>
        public int FailedLoginCount { get; init; }
        /// <summary>Gets or sets the UTC time of the most recently recorded failed sign-in, if any.</summary>
        public DateTime? LastFailedLoginUtc { get; init; }
        /// <summary>Gets or sets the UTC time of the most recent successful sign-in, if recorded.</summary>
        public DateTime? LastLoginUtc { get; init; }
        /// <summary>Gets or sets the address recorded for the latest successful sign-in, when available.</summary>
        public string? LastLoginIpAddress { get; init; }
        /// <summary>Gets or sets whether the account currently uses two-factor verification.</summary>
        public bool TwoFactorEnabled { get; set; }
        /// <summary>Gets or sets whether the account requires verification at every sign-in.</summary>
        public bool TwoFactorRequiredForEveryLogin { get; set; } = true;
        /// <summary>Gets or sets the configured verification channel to prefer during a challenge.</summary>
        public TwoFactorMethodType PreferredTwoFactorMethod { get; set; } = TwoFactorMethodType.AuthenticatorApp;
        /// <summary>Gets or sets the UTC time when two-factor verification was enabled, when recorded.</summary>
        public DateTime? TwoFactorEnabledUtc { get; init; }
        /// <summary>Gets or sets the UTC time of the latest recorded two-factor verification.</summary>
        public DateTime? TwoFactorLastUsedUtc { get; init; }
        /// <summary>Gets or sets whether the account must replace its password.</summary>
        public bool MustChangePassword { get; set; }
        /// <summary>Gets or sets the optional UTC time when the account password expires.</summary>
        public DateTime? PasswordExpiresUtc { get; init; }
        /// <summary>Gets or sets the optional identifier linking the account to an external system.</summary>
        public string? ExternalUserId { get; init; }
        /// <summary>Gets or sets the optional administrative note attached to the account.</summary>
        public string? Comment { get; set; }
        /// <summary>Gets or sets whether the represented account, token or session has administrator privileges.</summary>
        public bool IsAdmin { get; set; }
    }

    /// <summary>Submits profile changes without including the account password or access flags.</summary>
    public sealed class UpdateUserProfileRequestModel
    {
        /// <summary>Gets or sets the display name submitted or returned for the represented entity.</summary>
        public string Name { get; set; } = string.Empty;
        /// <summary>Gets or sets the email address associated with the account.</summary>
        public string? Email { get; set; }
        /// <summary>Gets or sets the phone number associated with the account, when provided.</summary>
        public string? PhoneNumber { get; set; }
        /// <summary>Gets or sets the optional identifier linking the account to an external system.</summary>
        public string? ExternalUserId { get; set; }
        /// <summary>Gets or sets the optional administrative note attached to the account.</summary>
        public string? Comment { get; set; }
    }

    /// <summary>Describes an account's two-factor settings and enrolled methods.</summary>
    public sealed class UserTwoFactorStatusViewModel
    {
        /// <summary>Gets or sets the identifier of the account associated with the record or form.</summary>
        public Guid UserId { get; set; }
        /// <summary>Gets or sets whether the account currently uses two-factor verification.</summary>
        public bool TwoFactorEnabled { get; set; }
        /// <summary>Gets or sets whether the account requires verification at every sign-in.</summary>
        public bool TwoFactorRequiredForEveryLogin { get; set; }
        /// <summary>Gets or sets the configured verification channel to prefer during a challenge.</summary>
        public TwoFactorMethodType PreferredTwoFactorMethod { get; set; }
        /// <summary>Gets or sets the UTC time when two-factor verification was enabled, when recorded.</summary>
        public DateTime? TwoFactorEnabledUtc { get; set; }
        /// <summary>Gets or sets the UTC time of the latest recorded two-factor verification.</summary>
        public DateTime? TwoFactorLastUsedUtc { get; set; }
        /// <summary>Gets or sets the verification method entries enrolled for the account.</summary>
        public IReadOnlyList<UserTwoFactorMethodViewModel> Methods { get; set; } = [];
    }

    /// <summary>Displays enrollment and confirmation status for one verification method.</summary>
    public sealed class UserTwoFactorMethodViewModel
    {
        /// <summary>Gets or sets the internal identifier of the represented record.</summary>
        public Guid Id { get; set; }
        /// <summary>Gets or sets the verification channel represented by the method record.</summary>
        public TwoFactorMethodType MethodType { get; set; }
        /// <summary>Gets or sets whether the verification method is enabled for the account.</summary>
        public bool IsEnabled { get; set; }
        /// <summary>Gets or sets whether enrollment of the verification method has been confirmed.</summary>
        public bool IsConfirmed { get; set; }
        /// <summary>Gets or sets whether the method is marked as the default channel.</summary>
        public bool IsDefault { get; set; }
        /// <summary>Gets or sets the redacted delivery destination displayed for the method.</summary>
        public string? MaskedDestination { get; set; }
        /// <summary>Gets or sets the UTC time when enrollment was confirmed, if recorded.</summary>
        public DateTime? ConfirmedUtc { get; set; }
        /// <summary>Gets or sets the UTC time when the associated credential or method was last used, when known.</summary>
        public DateTime? LastUsedUtc { get; set; }
    }

    /// <summary>Carries the result and enrollment material for configuring an authenticator app.</summary>
    public sealed class AuthenticatorSetupViewModel
    {
        /// <summary>Gets or sets the outcome of the authenticator enrollment request.</summary>
        public TwoFactorSetupStatus Status { get; set; }
        /// <summary>Gets or sets the enrollment secret to add to the authenticator application.</summary>
        public string? Secret { get; set; }
        /// <summary>Gets or sets the provisioning URI containing the authenticator enrollment parameters.</summary>
        public string? OtpAuthUri { get; set; }
        /// <summary>Gets or sets the base64-encoded PNG containing the enrollment QR code.</summary>
        public string QrCodePngBase64 { get; set; } = string.Empty;
    }

    /// <summary>Submits the code generated by the enrolling authenticator to confirm setup.</summary>
    public sealed class ConfirmAuthenticatorRequestModel
    {
        /// <summary>Gets or sets the current verification code generated by the enrolling authenticator.</summary>
        public string Code { get; set; } = string.Empty;
    }

    /// <summary>Submits the code sent to the user's email address to confirm ownership.</summary>
    public sealed class ConfirmUserEmailRequestModel
    {
        /// <summary>Gets or sets the verification code sent to the account's email address.</summary>
        public string Code { get; set; } = string.Empty;
    }

    /// <summary>Displays the latest sign-in, failure and password activity recorded for an account.</summary>
    public sealed class UserLoginHistoryViewModel
    {
        /// <summary>Gets or sets the UTC time of the most recent successful sign-in, if recorded.</summary>
        public DateTime? LastLoginUtc { get; set; }
        /// <summary>Gets or sets the address recorded for the latest successful sign-in, when available.</summary>
        public string? LastLoginIpAddress { get; set; }
        /// <summary>Gets or sets the UTC time of the most recently recorded failed sign-in, if any.</summary>
        public DateTime? LastFailedLoginUtc { get; set; }
        /// <summary>Gets or sets the current count of recorded failed sign-in attempts.</summary>
        public int FailedLoginCount { get; set; }
        /// <summary>Gets or sets the UTC time of the latest recorded two-factor verification.</summary>
        public DateTime? TwoFactorLastUsedUtc { get; set; }
        /// <summary>Gets or sets the UTC time of the latest recorded password change.</summary>
        public DateTime? PasswordChangedUtc { get; set; }
    }

    /// <summary>Describes an event shown in the account security activity view.</summary>
    public sealed class UserSecurityEventViewModel
    {
        /// <summary>Gets or sets the category of account security activity shown in the event list.</summary>
        public string EventType { get; set; } = string.Empty;
        /// <summary>Gets or sets the UTC time at which the security event occurred.</summary>
        public DateTime? OccurredUtc { get; set; }
        /// <summary>Gets or sets the display text associated with the recorded security event.</summary>
        public string? Description { get; set; }
    }

    /// <summary>Submits an administrator-selected password and optional change requirement.</summary>
    public sealed class ResetUserPasswordRequestModel
    {
        /// <summary>Gets or sets the replacement password to set for the account.</summary>
        public string NewPassword { get; set; } = string.Empty;
        /// <summary>Gets or sets whether the account must replace its password.</summary>
        public bool MustChangePassword { get; set; } = true;
    }

    /// <summary>Selects which enrolled verification method the server should prefer.</summary>
    public sealed class SetPreferredTwoFactorMethodRequestModel
    {
        /// <summary>Gets or sets the configured verification channel to prefer during a challenge.</summary>
        public TwoFactorMethodType PreferredTwoFactorMethod { get; set; } = TwoFactorMethodType.AuthenticatorApp;
    }

    /// <summary>Submits whether the account requires two-factor verification for each sign-in.</summary>
    public sealed class SetTwoFactorRequiredRequestModel
    {
        /// <summary>Gets or sets whether sign-in always requires two-factor verification.</summary>
        public bool Required { get; set; }
    }

    /// <summary>Carries current and replacement passwords for the signed-in account.</summary>
    public sealed class ChangePasswordRequestModel
    {
        /// <summary>Gets or sets the current password used to authorize a password change.</summary>
        public string OldPassword { get; set; } = string.Empty;
        /// <summary>Gets or sets the replacement password to set for the account.</summary>
        public string NewPassword { get; set; } = string.Empty;
    }
}
