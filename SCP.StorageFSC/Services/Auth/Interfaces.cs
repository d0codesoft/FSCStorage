// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Models;

namespace scp.filestorage.Services.Auth
{
    /// <summary>
    /// Provides password hashing and verification.
    /// </summary>
    public interface IPasswordHashService
    {
        /// <summary>
        /// Creates a password hash suitable for storage with an account.
        /// </summary>
        /// <param name="user">Account and its current authentication state.</param>
        /// <param name="password">Nonempty password to hash.</param>
        /// <returns>The encoded password hash.</returns>
        /// <exception cref="ArgumentNullException">The account is null.</exception>
        /// <exception cref="ArgumentException">The password is empty or whitespace.</exception>
        string HashPassword(User user, string password);

        /// <summary>
        /// Checks a password against the hash stored with the account.
        /// </summary>
        /// <param name="user">Account and its current authentication state.</param>
        /// <param name="password">Candidate password to verify.</param>
        /// <returns>True if the verifier accepts the password. Otherwise, false.</returns>
        /// <exception cref="ArgumentNullException">The account is null.</exception>
        bool VerifyPassword(User user, string password);
    }

    /// <summary>
    /// Provides hashing for challenge tokens, 2FA codes, and recovery codes.
    /// </summary>
    public interface IAuthenticationHashService
    {
        /// <summary>
        /// Computes the lookup digest for a challenge token, recovery code, or one-time code.
        /// </summary>
        /// <param name="value">Nonblank secret to hash.</param>
        /// <returns>The uppercase hexadecimal SHA-256 digest.</returns>
        string HashSecret(string value);
    }

    /// <summary>
    /// Provides encryption for persisted authentication secrets.
    /// </summary>
    public interface IAuthenticationSecretProtector
    {
        /// <summary>
        /// Encrypts an authentication secret for persistence and identifies the protection format.
        /// </summary>
        /// <param name="value">Nonblank plaintext secret to protect.</param>
        /// <returns>The encrypted secret with its format prefix.</returns>
        string Protect(string value);

        /// <summary>
        /// Decodes the stored format and decrypts the associated secret.
        /// </summary>
        /// <param name="protectedValue">Persisted encrypted value including its format prefix.</param>
        /// <returns>The original plaintext secret.</returns>
        string Unprotect(string protectedValue);
    }

    /// <summary>
    /// Provides TOTP secret generation and validation.
    /// </summary>
    public interface ITotpService
    {
        /// <summary>
        /// Creates a new shared secret for authenticator enrollment.
        /// </summary>
        /// <returns>The encoded secret used to initialize a TOTP authenticator.</returns>
        string GenerateSecret();

        /// <summary>
        /// Checks whether a TOTP code matches an accepted time step.
        /// </summary>
        /// <param name="secret">Shared authenticator secret.</param>
        /// <param name="code">Submitted TOTP code.</param>
        /// <returns>True if the code is accepted. Otherwise, false.</returns>
        bool VerifyCode(string secret, string code);
        /// <summary>
        /// Checks a TOTP code and identifies the matching time step for replay protection.
        /// </summary>
        /// <param name="secret">Shared authenticator secret.</param>
        /// <param name="code">Submitted TOTP code.</param>
        /// <param name="timeStep">Matching step on success, or zero on failure.</param>
        /// <returns>True if the code is accepted. Otherwise, false.</returns>
        bool VerifyCode(string secret, string code, out long timeStep);

        /// <summary>
        /// Builds the provisioning URI that enrolls a TOTP secret.
        /// </summary>
        /// <param name="issuer">Issuer displayed in the authenticator.</param>
        /// <param name="accountName">Account label displayed in the authenticator.</param>
        /// <param name="secret">Shared authenticator secret to provision.</param>
        /// <returns>The authenticator provisioning URI.</returns>
        string CreateOtpAuthUri(string issuer, string accountName, string secret);
    }

    /// <summary>
    /// Sends one-time authentication codes to users.
    /// </summary>
    public interface IOneTimeCodeSender
    {
        /// <summary>
        /// Sends the authentication code to an email destination.
        /// </summary>
        /// <param name="email">Address that receives the code.</param>
        /// <param name="code">One-time code to deliver.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        Task SendEmailCodeAsync(string email, string code, CancellationToken cancellationToken = default);

        /// <summary>
        /// Sends the authentication code to a phone destination through the configured implementation.
        /// </summary>
        /// <param name="phoneNumber">Phone number that receives the code.</param>
        /// <param name="code">One-time code to deliver.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        Task SendSmsCodeAsync(string phoneNumber, string code, CancellationToken cancellationToken = default);
    }
}
