// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using System.Security.Cryptography;
using System.Text;
using System.Runtime.Versioning;

namespace scp.filestorage.Services.Auth
{
    /// <summary>
    /// Protects authentication secrets on Windows and Linux.
    /// Windows uses DPAPI. Linux uses ASP.NET Core DataProtection.
    /// </summary>
    public sealed class AuthenticationSecretProtector : IAuthenticationSecretProtector
    {
        /// <summary>
        /// Persisted prefix identifying secrets protected by Windows DPAPI.
        /// </summary>
        private const string WindowsPrefix = "win-dpapi-v1:";
        /// <summary>
        /// Persisted prefix identifying secrets protected by ASP.NET Core Data Protection.
        /// </summary>
        private const string LinuxPrefix = "linux-dp-v1:";

        /// <summary>
        /// Purpose-scoped data protector used for persisted Data Protection payloads.
        /// </summary>
        private readonly IDataProtector _linuxProtector;

        /// <summary>
        /// Initializes a new instance of the platform-specific authentication secret protector.
        /// </summary>
        /// <param name="dataProtectionProvider">Provider used to create the application data protector.</param>
        /// <param name="options">Options specifying its isolation purpose.</param>
        /// <exception cref="InvalidOperationException">The protection purpose is missing.</exception>
        public AuthenticationSecretProtector(
            IDataProtectionProvider dataProtectionProvider,
            IOptions<AuthenticationSecretProtectorOptions> options)
        {
            var protectorOptions = options.Value;

            if (string.IsNullOrWhiteSpace(protectorOptions.Purpose))
                throw new InvalidOperationException("Authentication secret protection purpose is not configured.");

            _linuxProtector = dataProtectionProvider.CreateProtector(protectorOptions.Purpose);
        }

        /// <inheritdoc />
        public string Protect(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new ArgumentException("Secret value cannot be empty.", nameof(value));

            if (OperatingSystem.IsWindows())
                return ProtectWindows(value);

            if (OperatingSystem.IsLinux())
                return ProtectLinux(value);

            throw new PlatformNotSupportedException("Authentication secret protection is supported only on Windows and Linux.");
        }

        /// <inheritdoc />
        public string Unprotect(string protectedValue)
        {
            if (string.IsNullOrWhiteSpace(protectedValue))
                throw new ArgumentException("Protected secret value cannot be empty.", nameof(protectedValue));

            if (protectedValue.StartsWith(WindowsPrefix, StringComparison.Ordinal))
            {
                if (!OperatingSystem.IsWindows())
                    throw new PlatformNotSupportedException("Windows DPAPI protected secrets can only be unprotected on Windows.");

                return UnprotectWindows(protectedValue);
            }

            if (protectedValue.StartsWith(LinuxPrefix, StringComparison.Ordinal))
                return UnprotectLinux(protectedValue);

            throw new CryptographicException("Unknown authentication secret protection format.");
        }

        /// <summary>
        /// Protects UTF-8 secret bytes with Windows DPAPI under the current user and clears the temporary plaintext buffer.
        /// </summary>
        /// <param name="value">Plaintext secret to encrypt.</param>
        /// <returns>Windows-format prefix followed by the Base64-protected payload.</returns>
        [SupportedOSPlatform("windows")]
        private static string ProtectWindows(string value)
        {
            var plainBytes = Encoding.UTF8.GetBytes(value);

            try
            {
                var protectedBytes = ProtectedData.Protect(
                    plainBytes,
                    optionalEntropy: null,
                    scope: DataProtectionScope.CurrentUser);
                return WindowsPrefix + Convert.ToBase64String(protectedBytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plainBytes);
            }
        }

        /// <summary>
        /// Decrypts the Windows DPAPI payload under the current user and clears the temporary plaintext buffer.
        /// </summary>
        /// <param name="protectedValue">Stored value carrying a Windows DPAPI format prefix.</param>
        /// <returns>Plaintext decoded from the decrypted UTF-8 bytes.</returns>
        [SupportedOSPlatform("windows")]
        private static string UnprotectWindows(string protectedValue)
        {
            var payload = protectedValue[WindowsPrefix.Length..];
            var protectedBytes = Convert.FromBase64String(payload);

            var plainBytes = ProtectedData.Unprotect(
                protectedBytes,
                optionalEntropy: null,
                scope: DataProtectionScope.CurrentUser);

            try
            {
                return Encoding.UTF8.GetString(plainBytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plainBytes);
            }
        }

        /// <summary>
        /// Protects the plaintext through the purpose-scoped ASP.NET Core protector.
        /// </summary>
        /// <param name="value">Plaintext secret to encrypt.</param>
        /// <returns>Data Protection format prefix and protected payload.</returns>
        private string ProtectLinux(string value)
        {
            var protectedText = _linuxProtector.Protect(value);
            return LinuxPrefix + protectedText;
        }

        /// <summary>
        /// Removes the format prefix and decrypts the payload with the configured data protector.
        /// </summary>
        /// <param name="protectedValue">Stored value carrying a Data Protection prefix.</param>
        /// <returns>The decrypted plaintext secret.</returns>
        private string UnprotectLinux(string protectedValue)
        {
            var payload = protectedValue[LinuxPrefix.Length..];
            return _linuxProtector.Unprotect(payload);
        }
    }
}
