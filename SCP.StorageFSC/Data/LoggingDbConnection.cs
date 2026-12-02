// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.Extensions.Logging;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace SCP.StorageFSC.Data
{
    /// <summary>
    /// Wraps a provider connection to log lifecycle events and create instrumented database commands.
    /// </summary>
    internal sealed class LoggingDbConnection : DbConnection
    {
        /// <summary>
        /// Provider connection that performs database operations and is disposed with the wrapper.
        /// </summary>
        private readonly DbConnection _innerConnection;
        /// <summary>
        /// Logger used for connection events and passed to created commands.
        /// </summary>
        private readonly ILogger _logger;

        /// <summary>
        /// Initializes a new instance of the logging connection wrapper.
        /// </summary>
        /// <param name="innerConnection">Provider connection owned by this wrapper.</param>
        /// <param name="logger">Logger for connection and command activity.</param>
        public LoggingDbConnection(DbConnection innerConnection, ILogger logger)
        {
            _innerConnection = innerConnection;
            _logger = logger;
        }

        /// <inheritdoc />
        [AllowNull]
        public override string ConnectionString
        {
            get => _innerConnection.ConnectionString;
            set => _innerConnection.ConnectionString = value;
        }

        /// <inheritdoc />
        public override string Database => _innerConnection.Database;

        /// <inheritdoc />
        public override string DataSource => _innerConnection.DataSource;

        /// <inheritdoc />
        public override string ServerVersion => _innerConnection.ServerVersion;

        /// <inheritdoc />
        public override ConnectionState State => _innerConnection.State;

        /// <inheritdoc />
        public override int ConnectionTimeout => _innerConnection.ConnectionTimeout;

        /// <inheritdoc />
        public override void ChangeDatabase(string databaseName)
        {
            _innerConnection.ChangeDatabase(databaseName);
        }

        /// <summary>
        /// Closes the provider connection and logs the completed close.
        /// </summary>
        public override void Close()
        {
            _innerConnection.Close();
            _logger.LogInformation("Database connection closed.");
        }

        /// <summary>
        /// Opens the provider connection and logs when the open completes.
        /// </summary>
        public override void Open()
        {
            _innerConnection.Open();
            _logger.LogInformation("Database connection opened.");
        }

        /// <summary>
        /// Logs the open attempt and opens the provider connection asynchronously.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public override Task OpenAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("Opening database connection asynchronously.");
            return _innerConnection.OpenAsync(cancellationToken);
        }

        /// <summary>
        /// Logs the isolation level and starts a transaction on the provider connection.
        /// </summary>
        /// <param name="isolationLevel">Transaction isolation requested by the caller.</param>
        /// <returns>Transaction created by the provider connection.</returns>
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
        {
            _logger.LogInformation("Beginning database transaction with isolation level: {IsolationLevel}.", isolationLevel);
            return _innerConnection.BeginTransaction(isolationLevel);
        }

        /// <summary>
        /// Creates a command backed by the provider and wrapped for timing and error logging.
        /// </summary>
        /// <returns>A caller-owned command wrapper associated with the connection.</returns>
        protected override DbCommand CreateDbCommand()
        {
            return new LoggingDbCommand(_innerConnection.CreateCommand(), this, _logger);
        }

        /// <summary>
        /// Disposes the owned provider connection when releasing managed resources.
        /// </summary>
        /// <param name="disposing">Whether to release managed resources.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _innerConnection.Dispose();
            }

            base.Dispose(disposing);
        }

        /// <summary>
        /// Asynchronously disposes the owned provider connection.
        /// </summary>
        public override ValueTask DisposeAsync()
        {
            return _innerConnection.DisposeAsync();
        }
    }
}
