// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Security;
using System.Security.Cryptography;
using System.Text;

namespace SCP.StorageFSC.Security
{
    /// <summary>
    /// Generates API credentials and derives the digest and display prefix stored with each credential.
    /// </summary>
    public static class TokenHashHelper
    {
        /// <summary>
        /// Hashes a credential's UTF-8 bytes for storage or lookup.
        /// </summary>
        /// <param name="value">Nonempty credential to hash.</param>
        /// <returns>The SHA-256 digest in uppercase hexadecimal.</returns>
        /// <exception cref="ArgumentException">The credential is empty or consists only of whitespace.</exception>
        public static string ComputeSha256(string value)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);

            var bytes = Encoding.UTF8.GetBytes(value);
            var hash = SHA256.HashData(bytes);
            return Convert.ToHexString(hash);
        }

        /// <summary>
        /// Extracts the first characters of a token for identification in metadata.
        /// </summary>
        /// <param name="token">Nonempty API credential.</param>
        /// <param name="length">Maximum number of leading characters to return. Defaults to eight.</param>
        /// <returns>The requested prefix, or the full token when it is no longer than the requested prefix.</returns>
        public static string GetPrefix(string token, int length = 8)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(token);

            return token.Length <= length
                ? token
                : token[..length];
        }

        /// <summary>
        /// Generates a cryptographically random URL-safe API credential with the FSC prefix.
        /// </summary>
        /// <param name="length">Number of characters in the random portion of the credential. Defaults to 48.</param>
        /// <returns>The prefixed raw credential.</returns>
        public static string GenerateToken(int length = 48)
        {
            var token = $"fsc_{StrongTokenGenerator.GenerateUrlSafeStrong(length)}";
            return token;
        }
    }
}
