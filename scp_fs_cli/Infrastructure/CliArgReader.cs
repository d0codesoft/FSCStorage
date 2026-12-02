// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp_fs_cli.Infrastructure
{
    /// <summary>Tracks consumed option and positional arguments so client commands can reject extra input.</summary>
    public sealed class CliArgReader
    {
        /// <summary>Original command arguments in arrival order.</summary>
        private readonly string[] _args;
        /// <summary>Positions consumed as option names, values or positional arguments.</summary>
        private readonly HashSet<int> _usedIndexes = [];

        /// <summary>Initializes a new instance of the CliArgReader class.</summary>
        /// <param name="args">Command arguments used to resolve command options and values.</param>
        public CliArgReader(string[] args)
        {
            _args = args;
        }

        /// <summary>Consumes the first unused positional argument for the command.</summary>
        /// <param name="name">Name of the entity or argument being resolved.</param>
        /// <returns>The consumed positional argument.</returns>
        /// <exception cref="ArgumentException">No unused positional argument remains.</exception>
        public string ReadRequiredValue(string name)
        {
            for (var i = 0; i < _args.Length; i++)
            {
                if (_usedIndexes.Contains(i) || _args[i].StartsWith("-", StringComparison.Ordinal))
                    continue;

                _usedIndexes.Add(i);
                return _args[i];
            }

            throw new ArgumentException($"Missing required argument: {name}");
        }

        /// <summary>Consumes the first occurrence of a named option and its following value.</summary>
        /// <param name="optionName">Name of the switch to consume.</param>
        /// <returns>The consumed option value, or null if absent.</returns>
        /// <exception cref="ArgumentException">The selected option is missing its value.</exception>
        public string? ReadOptionalValue(string optionName)
        {
            for (var i = 0; i < _args.Length; i++)
            {
                if (!string.Equals(_args[i], optionName, StringComparison.OrdinalIgnoreCase))
                    continue;

                _usedIndexes.Add(i);
                var valueIndex = i + 1;
                if (valueIndex >= _args.Length || _args[valueIndex].StartsWith("-", StringComparison.Ordinal))
                    throw new ArgumentException($"Option {optionName} requires a value.");

                _usedIndexes.Add(valueIndex);
                return _args[valueIndex];
            }

            return null;
        }

        /// <summary>Consumes and parses an integer option or uses the supplied default.</summary>
        /// <param name="optionName">Name of the switch to consume.</param>
        /// <param name="defaultValue">Value returned when the optional switch is absent.</param>
        /// <returns>The parsed value or the supplied default when absent.</returns>
        public int ReadInt(string optionName, int defaultValue)
        {
            var value = ReadOptionalValue(optionName);
            if (value is null)
                return defaultValue;

            if (!int.TryParse(value, out var result))
                throw new ArgumentException($"Option {optionName} must be an integer.");

            return result;
        }

        /// <summary>Checks for extra positional arguments, duplicate options or unknown switches after parsing.</summary>
        /// <returns>True if any argument remains unused.</returns>
        public bool HasUnconsumedArguments() => _usedIndexes.Count != _args.Length;
    }
}
