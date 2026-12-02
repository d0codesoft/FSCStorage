// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using System.Data.Common;
using System.Data;

namespace SCP.StorageFSC.Data
{
    /// <summary>
    /// Creates SQLite connections and wraps them for diagnostic logging.
    /// </summary>
    public sealed class SqliteConnectionFactory : IDbConnectionFactory
    {
        /// <summary>
        /// Provider settings used to connect to the SQLite database.
        /// </summary>
        private readonly string _connectionString;
        /// <summary>
        /// Logger used by the connection wrapper and to report failed SQLite initialization.
        /// </summary>
        private readonly ILogger<SqliteConnectionFactory> _logger;

        /// <summary>
        /// Initializes a new instance of the SQLite connection factory.
        /// </summary>
        /// <param name="connectionString">Provider connection string used for each new connection.</param>
        /// <param name="logger">Logger for SQLite setup and wrapped database operations.</param>
        public SqliteConnectionFactory(
            string connectionString,
            ILogger<SqliteConnectionFactory> logger)
        {
            _connectionString = connectionString;
            _logger = logger;
        }

        /// <summary>
        /// Creates a SQLite connection and attempts to open it with foreign keys enabled and a 30-second busy timeout.
        /// </summary>
        /// <returns>A caller-owned logging wrapper for the provider connection.</returns>
        /// <remarks>Connection setup errors are logged before returning the wrapper.</remarks>
        public IDbConnection CreateConnection()
        {
            DbConnection connection = new SqliteConnection(_connectionString);

            try
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    PRAGMA foreign_keys=ON;
                    PRAGMA busy_timeout=30000;
                """;
                command.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to set PRAGMA settings for SQLite connection.");
            }

            return new LoggingDbConnection(connection, _logger);
        }
    }
}
