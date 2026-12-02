// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Data;

namespace SCP.StorageFSC.Data
{
    /// <summary>
    /// Database schema contract.
    /// Allows replacing the schema implementation and using it in DbInitializer.
    /// </summary>
    public interface IDbSchema
    {
        /// <summary>
        /// Schema version applied by this class.
        /// </summary>
        int CurrentSchemaVersion { get; }

        /// <summary>
        /// Migration/version name.
        /// </summary>
        string Name { get; }

        /// <summary>
        /// Applies schema changes.
        /// </summary>
        /// <param name="connection">Database connection used to execute the migration.</param>
        /// <param name="transaction">Optional transaction used for schema and metadata changes.</param>
        /// <param name="logger">Optional logger used to report migration progress or failure.</param>
        /// <param name="cancellationToken">Token used to cancel migration work.</param>
        /// <returns>True when the migration completes successfully. Otherwise, false.</returns>
        Task<bool> ApplyAsync(IDbConnection connection, IDbTransaction? transaction, ILogger? logger, CancellationToken cancellationToken = default);
    }
}
