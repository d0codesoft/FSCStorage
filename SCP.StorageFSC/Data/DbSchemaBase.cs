// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Dapper;
using System.Data;

namespace SCP.StorageFSC.Data
{
    /// <summary>
    /// Executes a versioned SQLite migration as a batched Dapper command and reports execution failure.
    /// </summary>
    public abstract class DbSchemaBase : IDbSchema
    {
        /// <inheritdoc />
        public abstract int CurrentSchemaVersion { get; }

        /// <inheritdoc />
        public abstract string Name { get; }

        /// <summary>
        /// Gets the SQL batch executed by the default schema application.
        /// </summary>
        protected abstract string Sql { get; }

        /// <summary>
        /// Executes the migration SQL batch and reports command execution failures.
        /// </summary>
        /// <param name="connection">Database connection used to execute the migration.</param>
        /// <param name="transaction">Optional transaction supplied by the schema initializer.</param>
        /// <param name="logger">Optional logger for migration failures. When absent, errors go to the console.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True when the SQL batch executes successfully. Otherwise, false.</returns>
        public virtual async Task<bool> ApplyAsync(
            IDbConnection connection,
            IDbTransaction? transaction, 
            ILogger? logger,
            CancellationToken cancellationToken = default)
        {
            try
            {
                await connection.ExecuteAsync(new CommandDefinition(
                    Sql,
                    transaction: transaction,
                    cancellationToken: cancellationToken));

                return true;
            }
            catch (Exception ex)
            {
                if (logger != null)
                {
                    logger.LogError(ex, "Failed to apply schema version {Version}: {Name}", CurrentSchemaVersion, Name);
                }
                else
                {
                    Console.Error.WriteLine($"Failed to apply schema version {CurrentSchemaVersion}: {Name}");
                    Console.Error.WriteLine(ex.ToString());
                }
            }
            return false;
        }
    }
}
