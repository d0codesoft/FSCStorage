// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Security.Cryptography;

namespace scp.filestorage.Security
{
    /// <summary>
    /// Cryptographically secure token generator.
    /// Suitable for API keys, access tokens, one-time tokens, and so on.
    /// </summary>
    public static class StrongTokenGenerator
    {
        /// <summary>Uppercase character group offered by password generation.</summary>
        public const string Uppercase = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        /// <summary>Lowercase character group offered by password generation.</summary>
        public const string Lowercase = "abcdefghijklmnopqrstuvwxyz";
        /// <summary>Numeric character group offered by password generation.</summary>
        public const string Digits = "0123456789";

        /// <summary>
        /// URL-safe special characters. This is usually enough for an API token.
        /// </summary>
        public const string UrlSafeSpecial = "";

        /// <summary>
        /// A wider set of special characters.
        /// Use only if it is explicitly known that such characters are allowed
        /// in HTTP headers, configuration, JSON, URLs, CLI, and similar contexts.
        /// </summary>
        public const string ExtendedSpecial = "_-!.~";

        /// <summary>Alphabet used for random tokens suitable for transport as text.</summary>
        public const string DefaultUrlSafeAlphabet = Uppercase + Lowercase + Digits + UrlSafeSpecial;

        /// <summary>
        /// Generates a token from the specified alphabet.
        /// </summary>
        /// <param name="length">Maximum slice length visible to the caller, measured in bytes.</param>
        /// <param name="alphabet">Character set used to generate a random token or password.</param>
        /// <returns>Random secret string using the supplied character set and length.</returns>
        public static string Generate(int length = 40, string? alphabet = null)
        {
            alphabet ??= DefaultUrlSafeAlphabet;

            ValidateLength(length);
            ValidateAlphabet(alphabet);

            var chars = new char[length];

            for (var i = 0; i < chars.Length; i++)
            {
                chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
            }

            return new string(chars);
        }

        /// <summary>
        /// Generates a strong token with the required presence of:
        /// - at least one uppercase letter
        /// - at least one lowercase letter
        /// - at least one digit
        /// - at least one special character
        /// </summary>
        /// <param name="length">Maximum slice length visible to the caller, measured in bytes.</param>
        /// <param name="requireUppercase">Whether at least one uppercase character is required.</param>
        /// <param name="requireLowercase">Whether at least one lowercase character is required.</param>
        /// <param name="requireDigit">Whether at least one numeric character is required.</param>
        /// <param name="requireSpecial">Whether at least one character from the configured special alphabet is required.</param>
        /// <param name="specialAlphabet">Character set used when special characters are requested.</param>
        /// <returns>Random password satisfying the requested required character groups.</returns>
        public static string GenerateStrong(
            int length = 40,
            bool requireUppercase = true,
            bool requireLowercase = true,
            bool requireDigit = true,
            bool requireSpecial = true,
            string specialAlphabet = UrlSafeSpecial)
        {
            ValidateLength(length);
            if (requireSpecial)
                ValidateAlphabet(specialAlphabet, nameof(specialAlphabet));

            var requiredGroupsCount =
                (requireUppercase ? 1 : 0) +
                (requireLowercase ? 1 : 0) +
                (requireDigit ? 1 : 0) +
                (requireSpecial ? 1 : 0);

            if (requiredGroupsCount == 0)
            {
                return Generate(length);
            }

            if (length < requiredGroupsCount)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(length),
                    $"Length must be at least {requiredGroupsCount} when required groups are enabled.");
            }

            var allAlphabet = BuildAlphabet(
                includeUppercase: requireUppercase || true,
                includeLowercase: requireLowercase || true,
                includeDigits: requireDigit || true,
                includeSpecial: requireSpecial || true,
                specialAlphabet: specialAlphabet);

            var result = new char[length];
            var index = 0;

            if (requireUppercase)
                result[index++] = GetRandomChar(Uppercase);

            if (requireLowercase)
                result[index++] = GetRandomChar(Lowercase);

            if (requireDigit)
                result[index++] = GetRandomChar(Digits);

            if (requireSpecial)
                result[index++] = GetRandomChar(specialAlphabet);

            while (index < result.Length)
            {
                result[index++] = GetRandomChar(allAlphabet);
            }

            Shuffle(result);

            return new string(result);
        }

        /// <summary>
        /// Generates a URL-safe token with required character categories.
        /// </summary>
        /// <param name="length">Maximum slice length visible to the caller, measured in bytes.</param>
        /// <returns>Random secret from the URL-safe password alphabet.</returns>
        public static string GenerateUrlSafeStrong(int length = 40)
        {
            return GenerateStrong(
                length: length,
                requireUppercase: true,
                requireLowercase: true,
                requireDigit: true,
                requireSpecial: !string.IsNullOrEmpty(UrlSafeSpecial),
                specialAlphabet: UrlSafeSpecial);
        }

        /// <summary>
        /// Generates a token only for URL-safe scenarios without group guarantees.
        /// </summary>
        /// <param name="length">Maximum slice length visible to the caller, measured in bytes.</param>
        /// <returns>Random URL-safe API credential string.</returns>
        public static string GenerateUrlSafe(int length = 40)
        {
            return Generate(length, DefaultUrlSafeAlphabet);
        }

        /// <summary>Selects a character from the supplied alphabet using the cryptographic random generator.</summary>
        /// <param name="alphabet">Character set used to generate a random token or password.</param>
        /// <returns>A randomly selected character from the allowed alphabet.</returns>
        private static char GetRandomChar(string alphabet)
        {
            return alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        }

        /// <summary>Shuffles the generated characters using cryptographically chosen indices.</summary>
        /// <param name="buffer">Destination buffer for a read, or source buffer for the unsupported write overload.</param>
        private static void Shuffle(Span<char> buffer)
        {
            for (var i = buffer.Length - 1; i > 0; i--)
            {
                var j = RandomNumberGenerator.GetInt32(i + 1);
                (buffer[i], buffer[j]) = (buffer[j], buffer[i]);
            }
        }

        /// <summary>Assembles the requested character groups into an alphabet for password generation.</summary>
        /// <param name="includeUppercase">Whether the password alphabet contains uppercase letters.</param>
        /// <param name="includeLowercase">Whether the password alphabet contains lowercase letters.</param>
        /// <param name="includeDigits">Whether the password alphabet contains numeric digits.</param>
        /// <param name="includeSpecial">Whether the password alphabet contains the supplied punctuation group.</param>
        /// <param name="specialAlphabet">Character set used when special characters are requested.</param>
        /// <returns>Combined character groups permitted for generated passwords.</returns>
        private static string BuildAlphabet(
            bool includeUppercase,
            bool includeLowercase,
            bool includeDigits,
            bool includeSpecial,
            string specialAlphabet)
        {
            var alphabet = string.Empty;

            if (includeUppercase)
                alphabet += Uppercase;

            if (includeLowercase)
                alphabet += Lowercase;

            if (includeDigits)
                alphabet += Digits;

            if (includeSpecial)
                alphabet += specialAlphabet;

            ValidateAlphabet(alphabet);

            return alphabet;
        }

        /// <summary>Rejects a requested secret length outside the generator's accepted range.</summary>
        /// <param name="length">Maximum slice length visible to the caller, measured in bytes.</param>
        private static void ValidateLength(int length)
        {
            if (length <= 0)
                throw new ArgumentOutOfRangeException(nameof(length), "Length must be greater than 0.");
        }

        /// <summary>Rejects an invalid alphabet for random character selection.</summary>
        /// <param name="alphabet">Character set used to generate a random token or password.</param>
        /// <param name="paramName">API parameter name to include when the supplied alphabet is rejected.</param>
        private static void ValidateAlphabet(string alphabet, string paramName = "alphabet")
        {
            if (string.IsNullOrWhiteSpace(alphabet))
                throw new ArgumentException("Alphabet cannot be null, empty, or whitespace.", paramName);

            if (alphabet.Length == 0)
                throw new ArgumentException("Alphabet cannot be empty.", paramName);

            Span<bool> seen = stackalloc bool[char.MaxValue + 1];

            foreach (var ch in alphabet)
            {
                if (seen[ch])
                {
                    throw new ArgumentException(
                        $"Alphabet contains duplicate character '{ch}'.",
                        paramName);
                }

                seen[ch] = true;
            }
        }
    }
}
