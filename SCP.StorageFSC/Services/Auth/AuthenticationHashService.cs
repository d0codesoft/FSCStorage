// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Security.Cryptography;
using System.Text;

namespace scp.filestorage.Services.Auth
{
    /// <summary>
    /// Derives a SHA-256 digest for lookup and comparison of authentication secrets.
    /// </summary>
    public sealed class AuthenticationHashService : IAuthenticationHashService
    {
        /// <inheritdoc />
        public string HashSecret(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new ArgumentException("Value cannot be empty.", nameof(value));

            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
            return Convert.ToHexString(bytes);
        }
    }
}
