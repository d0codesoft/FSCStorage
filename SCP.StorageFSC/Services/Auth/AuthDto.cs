// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Data.Models;

namespace scp.filestorage.Services.Auth
{
    /// <summary>
    /// Supplies credentials, an optional authenticator code, and request metadata for password authentication.
    /// </summary>
    public sealed class LoginRequest
    {
        /// <summary>
        /// User name or email entered by the user.
        /// </summary>
        public string Login { get; init; } = string.Empty;

        /// <summary>
        /// Plain text password entered by the user.
        /// </summary>
        public string Password { get; init; } = string.Empty;

        /// <summary>
        /// Optional TOTP code from an authenticator application.
        /// When provided, authenticator-based two-factor verification can be completed in the same login request.
        /// </summary>
        public string? TwoFactorCode { get; init; }

        /// <summary>
        /// IP address of the client.
        /// </summary>
        public string? IpAddress { get; init; }

        /// <summary>
        /// User agent of the client.
        /// </summary>
        public string? UserAgent { get; init; }

        /// <summary>
        /// Remember the user on this device. When true, the authentication cookie will have a longer expiration time.
        /// </summary>
        public bool Remember { get; init; }
    }

    /// <summary>
    /// Result of password authentication.
    /// </summary>
    public sealed class LoginResult
    {
        /// <summary>
        /// Gets or initializes the account security stamp used to issue authentication state after successful sign-in.
        /// </summary>
        public string SecurityStamp { get; init; } = string.Empty;

        /// <summary>
        /// Gets or initializes the status distinguishing a completed sign-in, an outstanding challenge, and a rejected attempt.
        /// </summary>
        public AuthLoginStatus Status { get; init; }

        /// <summary>
        /// Gets or initializes the resolved account identifier when available.
        /// </summary>
        public Guid? UserId { get; init; }

        /// <summary>
        /// Gets or initializes the display name of the resolved account.
        /// </summary>
        public string UserName { get; init; } = string.Empty;

        /// <summary>
        /// Gets or initializes whether the caller must finish a second-factor challenge.
        /// </summary>
        public bool RequiresTwoFactor { get; init; }

        /// <summary>
        /// Gets or initializes the factor selected to complete the pending sign-in.
        /// </summary>
        public TwoFactorMethodType TwoFactorMethod { get; init; }

        /// <summary>
        /// Plain challenge token returned to the client.
        /// Only the hash of this token is stored in the database.
        /// </summary>
        public string? ChallengeToken { get; init; }

        /// <summary>
        /// Gets or initializes the UTC challenge deadline when a challenge is issued.
        /// </summary>
        public DateTime? ChallengeExpiresUtc { get; init; }

        /// <summary>
        /// Gets or initializes the account role names returned for successful sign-in.
        /// </summary>
        public IReadOnlyList<string> Roles { get; init; } = Array.Empty<string>();

        /// <summary>
        /// Gets whether sign-in completed successfully.
        /// </summary>
        public bool Succeeded => Status == AuthLoginStatus.Success;
    }

    /// <summary>
    /// Request used to verify a two-factor authentication code.
    /// </summary>
    public sealed class VerifyTwoFactorRequest
    {
        /// <summary>
        /// Plain challenge token previously returned by LoginAsync.
        /// </summary>
        public string ChallengeToken { get; init; } = string.Empty;

        /// <summary>
        /// Two-factor verification code entered by the user.
        /// </summary>
        public string Code { get; init; } = string.Empty;

        /// <summary>
        /// IP address of the client.
        /// </summary>
        public string? IpAddress { get; init; }

        /// <summary>
        /// User agent of the client.
        /// </summary>
        public string? UserAgent { get; init; }
    }

    /// <summary>
    /// Result of two-factor authentication verification.
    /// </summary>
    public sealed class VerifyTwoFactorResult
    {
        /// <summary>
        /// Gets or initializes the account security stamp returned for successful authentication.
        /// </summary>
        public string SecurityStamp { get; init; } = string.Empty;

        /// <summary>
        /// Gets or initializes the outcome of verifying the second-factor challenge.
        /// </summary>
        public TwoFactorVerifyStatus Status { get; init; }

        /// <summary>
        /// Gets or initializes the account identifier resolved from the challenge, when available.
        /// </summary>
        public Guid? UserId { get; init; }

        /// <summary>
        /// Gets or initializes the display name of the resolved account.
        /// </summary>
        public string UserName { get; init; } = string.Empty;

        /// <summary>
        /// Gets or initializes the role names available to the authenticated account.
        /// </summary>
        public IReadOnlyList<string> Roles { get; init; } = Array.Empty<string>();

        /// <summary>
        /// Gets whether the second-factor verification completed successfully.
        /// </summary>
        public bool Succeeded => Status == TwoFactorVerifyStatus.Success;
    }

    /// <summary>
    /// Result of authenticator application setup.
    /// </summary>
    public sealed class AuthenticatorSetupResult
    {
        /// <summary>
        /// Gets or initializes the provisioning outcome for the requested authenticator enrollment.
        /// </summary>
        public TwoFactorSetupStatus Status { get; init; }

        /// <summary>
        /// Plain TOTP secret. Show it to the user only during setup.
        /// Store only encrypted secret in the database.
        /// </summary>
        public string? Secret { get; init; }

        /// <summary>
        /// otpauth:// URI for QR code generation.
        /// </summary>
        public string? OtpAuthUri { get; init; }

        /// <summary>
        /// Base64 encoded PNG QR code.
        /// </summary>
        public string QrCodePngBase64 { get; init; } = string.Empty;
    }

    /// <summary>
    /// Request used to confirm authenticator application setup.
    /// </summary>
    public sealed class ConfirmAuthenticatorSetupRequest
    {
        /// <summary>
        /// TOTP code generated by the authenticator application.
        /// </summary>
        public string Code { get; init; } = string.Empty;
    }
}
