// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Collections.Concurrent;

namespace scp_fs_cli.Operations
{
    /// <summary>Maintains the command registry and determines help-display order.</summary>
    public sealed class ManagerOperation
    {
        /// <summary>Case-insensitive lookup table for registered command names.</summary>
        private readonly ConcurrentDictionary<string, IUnitOperation> _operations =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Gets the operations in help-display order.</summary>
        public IEnumerable<IUnitOperation> Operations =>
            _operations.Values
                .OrderBy(GetDisplayOrder)
                .ThenBy(x => x.Key, StringComparer.OrdinalIgnoreCase);

        /// <summary>Adds a command under its case-insensitive key and rejects collisions.</summary>
        /// <param name="operation">Command to register or rank for help display.</param>
        public void Register(IUnitOperation operation)
        {
            ArgumentNullException.ThrowIfNull(operation);

            if (!_operations.TryAdd(operation.Key, operation))
                throw new InvalidOperationException($"Operation with key '{operation.Key}' is already registered.");
        }

        /// <summary>Resolves a registered command by key without executing it.</summary>
        /// <param name="key">Case-insensitive name used to find a registered command.</param>
        /// <param name="operation">Resolved command on success, or null if the key is unknown.</param>
        /// <returns>True if the dispatcher found a command for the key.</returns>
        public bool TryGet(string key, out IUnitOperation? operation)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                operation = null;
                return false;
            }

            return _operations.TryGetValue(key, out operation);
        }

        /// <summary>Places the upload and status commands before other commands in help output.</summary>
        /// <param name="operation">Command to register or rank for help display.</param>
        /// <returns>Sort priority used by the help catalog.</returns>
        private static int GetDisplayOrder(IUnitOperation operation)
        {
            return operation.Key.ToLowerInvariant() switch
            {
                "upload" => 0,
                "status" => 1,
                _ => 100
            };
        }
    }
}
