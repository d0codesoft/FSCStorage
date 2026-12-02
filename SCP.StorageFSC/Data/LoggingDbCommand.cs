// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.Extensions.Logging;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace SCP.StorageFSC.Data
{
    /// <summary>
    /// Wraps a provider command and logs execution duration, outcome, SQL text, and redacted parameter metadata.
    /// </summary>
    internal sealed class LoggingDbCommand : DbCommand
    {
        /// <summary>
        /// Provider command that executes the SQL and owns the bound parameter collection.
        /// </summary>
        private readonly DbCommand _innerCommand;
        /// <summary>
        /// Connection exposed by the wrapper as its owning connection.
        /// </summary>
        private readonly DbConnection _connection;
        /// <summary>
        /// Logger used to record successful and failed command execution.
        /// </summary>
        private readonly ILogger _logger;

        /// <summary>
        /// Initializes a new instance of the logging command wrapper.
        /// </summary>
        /// <param name="innerCommand">Provider command owned by this wrapper.</param>
        /// <param name="connection">Connection exposed as the command's owner.</param>
        /// <param name="logger">Logger used to record command outcomes.</param>
        public LoggingDbCommand(DbCommand innerCommand, DbConnection connection, ILogger logger)
        {
            _innerCommand = innerCommand;
            _connection = connection;
            _logger = logger;
        }

        /// <inheritdoc />
        [AllowNull]
        public override string CommandText
        {
            get => _innerCommand.CommandText;
            set => _innerCommand.CommandText = value;
        }

        /// <inheritdoc />
        public override int CommandTimeout
        {
            get => _innerCommand.CommandTimeout;
            set => _innerCommand.CommandTimeout = value;
        }

        /// <inheritdoc />
        public override CommandType CommandType
        {
            get => _innerCommand.CommandType;
            set => _innerCommand.CommandType = value;
        }

        /// <inheritdoc />
        public override bool DesignTimeVisible
        {
            get => _innerCommand.DesignTimeVisible;
            set => _innerCommand.DesignTimeVisible = value;
        }

        /// <inheritdoc />
        public override UpdateRowSource UpdatedRowSource
        {
            get => _innerCommand.UpdatedRowSource;
            set => _innerCommand.UpdatedRowSource = value;
        }

        /// <summary>
        /// Gets the owning wrapper connection or sets the underlying provider connection for execution.
        /// </summary>
        [AllowNull]
        protected override DbConnection DbConnection
        {
            get => _connection;
            set => _innerCommand.Connection = value is LoggingDbConnection loggingConnection
                ? Unwrap(loggingConnection)
                : value;
        }

        /// <inheritdoc />
        protected override DbParameterCollection DbParameterCollection => _innerCommand.Parameters;

        /// <inheritdoc />
        protected override DbTransaction? DbTransaction
        {
            get => _innerCommand.Transaction;
            set => _innerCommand.Transaction = value;
        }

        /// <inheritdoc />
        public override void Cancel()
        {
            _innerCommand.Cancel();
        }

        /// <inheritdoc />
        public override int ExecuteNonQuery()
        {
            return ExecuteWithLogging(_innerCommand.ExecuteNonQuery, nameof(ExecuteNonQuery));
        }

        /// <inheritdoc />
        public override object? ExecuteScalar()
        {
            return ExecuteWithLogging(_innerCommand.ExecuteScalar, nameof(ExecuteScalar));
        }

        /// <inheritdoc />
        public override void Prepare()
        {
            _innerCommand.Prepare();
        }

        /// <inheritdoc />
        protected override DbParameter CreateDbParameter()
        {
            return _innerCommand.CreateParameter();
        }

        /// <inheritdoc />
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            return ExecuteWithLogging(() => _innerCommand.ExecuteReader(behavior), nameof(ExecuteDbDataReader));
        }

        /// <inheritdoc />
        public override async Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
        {
            return await ExecuteWithLoggingAsync(() => _innerCommand.ExecuteNonQueryAsync(cancellationToken), nameof(ExecuteNonQueryAsync));
        }

        /// <inheritdoc />
        public override async Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken)
        {
            return await ExecuteWithLoggingAsync(() => _innerCommand.ExecuteScalarAsync(cancellationToken), nameof(ExecuteScalarAsync));
        }

        /// <inheritdoc />
        protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
        {
            return await ExecuteWithLoggingAsync(() => _innerCommand.ExecuteReaderAsync(behavior, cancellationToken), nameof(ExecuteDbDataReaderAsync));
        }

        /// <summary>
        /// Disposes the owned provider command when releasing managed resources.
        /// </summary>
        /// <param name="disposing">Whether to release managed resources.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _innerCommand.Dispose();
            }

            base.Dispose(disposing);
        }

        /// <summary>
        /// Asynchronously disposes the owned provider command.
        /// </summary>
        public override ValueTask DisposeAsync()
        {
            return _innerCommand.DisposeAsync();
        }

        /// <summary>
        /// Times synchronous command execution and records success or failure before propagating its outcome.
        /// </summary>
        /// <typeparam name="T">Result produced by the synchronous provider command.</typeparam>
        /// <param name="execute">Delegate that runs the provider command.</param>
        /// <param name="operationName">Name of the command operation used in diagnostics.</param>
        /// <returns>The result produced by the provider command.</returns>
        private T ExecuteWithLogging<T>(Func<T> execute, string operationName)
        {
            var stopwatch = Stopwatch.StartNew();

            try
            {
                var result = execute();
                stopwatch.Stop();
                LogSuccess(operationName, stopwatch.ElapsedMilliseconds);
                return result;
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                LogFailure(operationName, stopwatch.ElapsedMilliseconds, ex);
                throw;
            }
        }

        /// <summary>
        /// Times asynchronous command execution and records success or failure before propagating its outcome.
        /// </summary>
        /// <typeparam name="T">Result produced by the asynchronous provider command.</typeparam>
        /// <param name="execute">Delegate that runs the provider command.</param>
        /// <param name="operationName">Name of the command operation used in diagnostics.</param>
        /// <returns>The result produced by the provider command.</returns>
        private async Task<T> ExecuteWithLoggingAsync<T>(Func<Task<T>> execute, string operationName)
        {
            var stopwatch = Stopwatch.StartNew();

            try
            {
                var result = await execute();
                stopwatch.Stop();
                LogSuccess(operationName, stopwatch.ElapsedMilliseconds);
                return result;
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                LogFailure(operationName, stopwatch.ElapsedMilliseconds, ex);
                throw;
            }
        }

        /// <summary>
        /// Logs a command's completed execution and parameter names with redacted values.
        /// </summary>
        /// <param name="operationName">Name of the command operation used in diagnostics.</param>
        /// <param name="elapsedMilliseconds">Measured duration of command execution in milliseconds.</param>
        private void LogSuccess(string operationName, long elapsedMilliseconds)
        {
            _logger.LogDebug(
                "SQL command executed successfully. Operation: {Operation}. DurationMs: {DurationMs}. CommandType: {CommandType}. Sql: {Sql}. Parameters: {Parameters}",
                operationName,
                elapsedMilliseconds,
                CommandType,
                CommandText,
                FormatParameters());
        }

        /// <summary>
        /// Logs a command failure and redacted parameter information alongside its exception.
        /// </summary>
        /// <param name="operationName">Name of the command operation used in diagnostics.</param>
        /// <param name="elapsedMilliseconds">Measured duration of command execution in milliseconds.</param>
        /// <param name="exception">Exception thrown by command execution.</param>
        private void LogFailure(string operationName, long elapsedMilliseconds, Exception exception)
        {
            _logger.LogError(
                exception,
                "SQL command failed. Operation: {Operation}. DurationMs: {DurationMs}. CommandType: {CommandType}. Sql: {Sql}. Parameters: {Parameters}",
                operationName,
                elapsedMilliseconds,
                CommandType,
                CommandText,
                FormatParameters());
        }

        /// <summary>
        /// Formats parameter names for diagnostic logs with every parameter value replaced by a redaction marker.
        /// </summary>
        /// <returns>Bracketed parameter name list with redacted values, or an empty bracket pair when there are no parameters.</returns>
        private string FormatParameters()
        {
            if (_innerCommand.Parameters.Count == 0)
                return "[]";

            var builder = new StringBuilder();
            builder.Append('[');

            for (int i = 0; i < _innerCommand.Parameters.Count; i++)
            {
                if (_innerCommand.Parameters[i] is not DbParameter parameter)
                    continue;

                if (builder.Length > 1)
                    builder.Append(", ");

                builder.Append(parameter.ParameterName);
                builder.Append('=');
                builder.Append("[redacted]");
            }

            builder.Append(']');
            return builder.ToString();
        }

        /// <summary>
        /// Retrieves the provider connection from the wrapper for assignment to a provider command.
        /// </summary>
        /// <param name="connection">Logging wrapper to unwrap.</param>
        /// <returns>The live provider connection owned by the wrapper.</returns>
        private static DbConnection Unwrap(LoggingDbConnection connection)
        {
            var field = typeof(LoggingDbConnection).GetField("_innerConnection", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            return (DbConnection)field!.GetValue(connection)!;
        }
    }
}
