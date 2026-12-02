// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace fsc_adm_cli.Infrastructure
{
    /// <summary>Reads named administrative command options and validates typed values before sending requests.</summary>
    public static class CliArgReader
    {
        /// <summary>Reads the value following the first matching administrative option.</summary>
        /// <param name="args">Command arguments used to resolve command options and values.</param>
        /// <param name="keys">Accepted aliases for the option to look up.</param>
        /// <returns>The option value, or null when no alias occurs.</returns>
        public static string? GetValue(string[] args, params string[] keys)
        {
            for (var i = 0; i < args.Length; i++)
            {
                foreach (var key in keys)
                {
                    if (!string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (i + 1 == args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                        throw new ArgumentException($"Option {key} requires a value.");
                    return args[i + 1];
                }
            }

            return null;
        }

        /// <summary>Checks whether any supplied alias occurs as a command flag.</summary>
        /// <param name="args">Command arguments used to resolve command options and values.</param>
        /// <param name="keys">Accepted aliases for the option to look up.</param>
        /// <returns>True if any alias is present.</returns>
        public static bool HasFlag(string[] args, params string[] keys)
        {
            foreach (var arg in args)
            {
                foreach (var key in keys)
                {
                    if (string.Equals(arg, key, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }

            return false;
        }

        /// <summary>Reads an optional nonempty GUID and rejects malformed explicit input.</summary>
        /// <param name="args">Command arguments used to resolve command options and values.</param>
        /// <param name="keys">Accepted aliases for the option to look up.</param>
        /// <returns>The parsed GUID, or null when the option is absent.</returns>
        public static Guid? GetGuid(string[] args, params string[] keys)
        {
            var value = GetValue(args, keys);
            return value is null ? null : Guid.TryParse(value, out var guid) && guid != Guid.Empty
                ? guid : throw new ArgumentException($"Option {keys[0]} requires a non-empty GUID.");
        }

        /// <summary>Attempts to convert an administrative option to a signed 32-bit integer.</summary>
        /// <param name="args">Command arguments used to resolve command options and values.</param>
        /// <param name="keys">Accepted aliases for the option to look up.</param>
        /// <returns>The parsed integer, or null when absent or malformed.</returns>
        public static int? GetInt32(string[] args, params string[] keys)
        {
            var value = GetValue(args, keys);
            return int.TryParse(value, out var result) ? result : null;
        }

        /// <summary>Reads an optional expiration and normalizes it to UTC.</summary>
        /// <param name="args">Command arguments used to resolve command options and values.</param>
        /// <param name="keys">Accepted aliases for the option to look up.</param>
        /// <returns>The UTC expiration, or null when the option is absent.</returns>
        public static DateTimeOffset? GetDateTimeOffset(string[] args, params string[] keys)
        {
            var value = GetValue(args, keys);
            return value is null ? null : DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var result)
                ? result : throw new ArgumentException($"Option {keys[0]} requires a valid UTC expiration.");
        }
    }
}
