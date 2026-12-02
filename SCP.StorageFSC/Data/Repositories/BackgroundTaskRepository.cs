// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Dapper;
using Microsoft.Data.Sqlite;
using SCP.StorageFSC.Data.Models;
using System.Data;

namespace SCP.StorageFSC.Data.Repositories
{
    /// <summary>
    /// Implements transactional insertion, status transitions, and retention for SQLite background task records.
    /// </summary>
    public sealed class BackgroundTaskRepository : IBackgroundTaskRepository
    {
        /// <summary>
        /// Factory supplying connections for the durable queue and tracks execution and retention of background work.
        /// </summary>
        private readonly IDbConnectionFactory _connectionFactory;

        /// <summary>
        /// Initializes a new instance of the repository.
        /// </summary>
        /// <param name="connectionFactory">Factory supplying SQLite connections for this repository.</param>
        public BackgroundTaskRepository(IDbConnectionFactory connectionFactory)
        {
            _connectionFactory = connectionFactory;
        }

        /// <inheritdoc />
        public async Task<Guid> InsertIfNotExistsAsync(
            BackgroundTask task,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(task);

            const string sql = """
                INSERT OR IGNORE INTO background_tasks
                (
                    id,
                    task_id,
                    type,
                    status,
                    tenant_id,
                    descr,
                    value_id,
                    queued_at_utc,
                    started_at_utc,
                    completed_at_utc,
                    failed_at_utc,
                    error_message,
                    result_summary,
                    created_utc,
                    updated_utc,
                    row_version
                )
                VALUES
                (
                    @Id,
                    @TaskId,
                    @Type,
                    @Status,
                    @TenantId,
                    @Descr,
                    @ValueId,
                    @QueuedAtUtc,
                    @StartedAtUtc,
                    @CompletedAtUtc,
                    @FailedAtUtc,
                    @ErrorMessage,
                    @ResultSummary,
                    @CreatedUtc,
                    @UpdatedUtc,
                    @RowVersion
                );
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();
                if (connection.State != ConnectionState.Open) connection.Open();
                using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
                var inserted = await connection.ExecuteAsync(new CommandDefinition(sql, ToParameters(task),
                    transaction, cancellationToken: cancellationToken));
                Guid persistedId;
                if (inserted > 0) persistedId = task.Id;
                else
                {
                    const string existingSql = """
                        SELECT id FROM background_tasks
                        WHERE task_id=@TaskId OR
                            (type=@Type AND status IN (0,1)
                            AND COALESCE(tenant_id,X'00000000000000000000000000000000')=COALESCE(@TenantId,X'00000000000000000000000000000000')
                            AND COALESCE(value_id,X'00000000000000000000000000000000')=COALESCE(@ValueId,X'00000000000000000000000000000000'))
                        ORDER BY CASE WHEN task_id=@TaskId THEN 0 ELSE 1 END
                        LIMIT 1;
                        """;
                    persistedId = await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(existingSql,
                        new { task.TaskId, task.Type, task.TenantId, task.ValueId }, transaction,
                        cancellationToken: cancellationToken))
                        ?? throw new RepositoryException("Background task insert was ignored without an existing matching task.", new InvalidOperationException("No matching durable task exists."));
                }
                transaction.Commit();
                return persistedId;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException($"Failed to insert background task '{task.TaskId}' due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to insert background task '{task.TaskId}' due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public async Task<BackgroundTask?> GetByTaskIdAsync(
            Guid taskId,
            CancellationToken cancellationToken = default)
        {
            const string sql = SelectBaseSql + """

                WHERE task_id = @TaskId
                LIMIT 1;
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();

                return await connection.QuerySingleOrDefaultAsync<BackgroundTask>(new CommandDefinition(
                    sql,
                    new { TaskId = taskId },
                    cancellationToken: cancellationToken));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException($"Failed to load background task '{taskId}' due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to load background task '{taskId}' due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<BackgroundTask>> GetActiveAsync(
            CancellationToken cancellationToken = default)
        {
            const string sql = SelectBaseSql + """

                WHERE status IN (0, 1)
                ORDER BY queued_at_utc ASC;
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();

                var result = await connection.QueryAsync<BackgroundTask>(new CommandDefinition(
                    sql,
                    cancellationToken: cancellationToken));

                return result.AsList();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException("Failed to load active background tasks due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException("Failed to load active background tasks due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<BackgroundTask>> GetCompletedAsync(
            int limit = 100,
            CancellationToken cancellationToken = default)
        {
            const string sql = SelectBaseSql + """

                WHERE status IN (2, 3, 4)
                ORDER BY COALESCE(completed_at_utc, failed_at_utc, updated_utc, queued_at_utc) DESC
                LIMIT @Limit;
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();

                var result = await connection.QueryAsync<BackgroundTask>(new CommandDefinition(
                    sql,
                    new { Limit = Math.Clamp(limit, 1, 500) },
                    cancellationToken: cancellationToken));

                return result.AsList();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException("Failed to load completed background tasks due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException("Failed to load completed background tasks due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public Task<bool> MarkRunningAsync(
            Guid taskId,
            DateTime startedAtUtc,
            CancellationToken cancellationToken = default)
        {
            const string sql = """
                UPDATE background_tasks
                SET
                    status = @Status,
                    started_at_utc = COALESCE(started_at_utc, @StartedAtUtc),
                    updated_utc = @StartedAtUtc,
                    row_version = @RowVersion
                WHERE task_id = @TaskId;
                """;

            return ExecuteStatusUpdateAsync(
                sql,
                new
                {
                    TaskId = taskId,
                    Status = (short)BackgroundTaskStatus.Running,
                    StartedAtUtc = startedAtUtc,
                    RowVersion = Guid.NewGuid()
                },
                $"mark background task '{taskId}' as running",
                cancellationToken);
        }

        /// <inheritdoc />
        public Task<bool> MarkCompletedAsync(
            Guid taskId,
            DateTime completedAtUtc,
            string? resultSummary = null,
            CancellationToken cancellationToken = default)
        {
            const string sql = """
                UPDATE background_tasks
                SET
                    status = @Status,
                    completed_at_utc = @CompletedAtUtc,
                    error_message = NULL,
                    result_summary = @ResultSummary,
                    updated_utc = @CompletedAtUtc,
                    row_version = @RowVersion
                WHERE task_id = @TaskId;
                """;

            return ExecuteStatusUpdateAsync(
                sql,
                new
                {
                    TaskId = taskId,
                    Status = (short)BackgroundTaskStatus.Completed,
                    CompletedAtUtc = completedAtUtc,
                    ResultSummary = resultSummary,
                    RowVersion = Guid.NewGuid()
                },
                $"mark background task '{taskId}' as completed",
                cancellationToken);
        }

        /// <inheritdoc />
        public Task<bool> MarkFailedAsync(
            Guid taskId,
            DateTime failedAtUtc,
            string errorMessage,
            CancellationToken cancellationToken = default)
        {
            const string sql = """
                UPDATE background_tasks
                SET
                    status = @Status,
                    failed_at_utc = @FailedAtUtc,
                    error_message = @ErrorMessage,
                    updated_utc = @FailedAtUtc,
                    row_version = @RowVersion
                WHERE task_id = @TaskId;
                """;

            return ExecuteStatusUpdateAsync(
                sql,
                new
                {
                    TaskId = taskId,
                    Status = (short)BackgroundTaskStatus.Failed,
                    FailedAtUtc = failedAtUtc,
                    ErrorMessage = errorMessage,
                    RowVersion = Guid.NewGuid()
                },
                $"mark background task '{taskId}' as failed",
                cancellationToken);
        }

        /// <inheritdoc />
        public Task<bool> MarkCanceledAsync(
            Guid taskId,
            DateTime canceledAtUtc,
            string? resultSummary = null,
            CancellationToken cancellationToken = default)
        {
            const string sql = """
                UPDATE background_tasks
                SET
                    status = @Status,
                    failed_at_utc = @CanceledAtUtc,
                    error_message = NULL,
                    result_summary = @ResultSummary,
                    updated_utc = @CanceledAtUtc,
                    row_version = @RowVersion
                WHERE task_id = @TaskId;
                """;

            return ExecuteStatusUpdateAsync(
                sql,
                new
                {
                    TaskId = taskId,
                    Status = (short)BackgroundTaskStatus.Canceled,
                    CanceledAtUtc = canceledAtUtc,
                    ResultSummary = resultSummary,
                    RowVersion = Guid.NewGuid()
                },
                $"mark background task '{taskId}' as canceled",
                cancellationToken);
        }

        /// <inheritdoc />
        public async Task<bool> ExistsActiveAsync(
            short type,
            Guid? tenantId,
            Guid? valueId,
            CancellationToken cancellationToken = default)
        {
            const string sql = """
                SELECT COUNT(1)
                FROM background_tasks
                WHERE type     = @Type
                  AND status   NOT IN (@Completed, @Failed, @Canceled)
                  AND (@TenantId IS NULL OR tenant_id = @TenantId)
                  AND (@ValueId  IS NULL OR value_id  = @ValueId)
                LIMIT 1
                """;

            using var connection = _connectionFactory.CreateConnection();
            var count = await connection.ExecuteScalarAsync<int>(
                new CommandDefinition(sql,
                new
                {
                    Type       = type,
                    Completed  = (short)BackgroundTaskStatus.Completed,
                    Failed     = (short)BackgroundTaskStatus.Failed,
                    Canceled   = (short)BackgroundTaskStatus.Canceled,
                    TenantId   = tenantId,
                    ValueId    = valueId
                }, cancellationToken: cancellationToken));

            return count > 0;
        }

        /// <inheritdoc />
        public async Task<int> DeleteCompletedOlderThanAsync(
            DateTime cutoffUtc,
            CancellationToken cancellationToken = default)
        {
            const string sql = """
                
                DELETE FROM background_tasks
                WHERE status IN (2, 3, 4)
                  AND COALESCE(completed_at_utc, failed_at_utc, updated_utc, queued_at_utc) < @CutoffUtc;
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();

                return await connection.ExecuteAsync(new CommandDefinition(
                    sql,
                    new { CutoffUtc = cutoffUtc },
                    cancellationToken: cancellationToken));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException("Failed to delete old completed background tasks due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException("Failed to delete old completed background tasks due to database error.", ex);
            }
        }

        /// <summary>
        /// Runs a task status SQL command and wraps persistence errors with the operation context.
        /// </summary>
        /// <param name="sql">Statement that changes the task state.</param>
        /// <param name="parameters">Values bound to the SQL command.</param>
        /// <param name="operation">Operation description used in persistence error messages.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>True if the command updated a task row. Otherwise, false.</returns>
        private async Task<bool> ExecuteStatusUpdateAsync(
            string sql,
            object parameters,
            string operation,
            CancellationToken cancellationToken)
        {
            try
            {
                using var connection = _connectionFactory.CreateConnection();

                var affected = await connection.ExecuteAsync(new CommandDefinition(
                    sql,
                    parameters,
                    cancellationToken: cancellationToken));

                return affected > 0;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException($"Failed to {operation} due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to {operation} due to database error.", ex);
            }
        }

        /// <summary>
        /// Projects a background task into SQL parameters with the enum status represented by its stored numeric value.
        /// </summary>
        /// <param name="task">Background task to bind for insertion.</param>
        /// <returns>Named values for the insert command.</returns>
        private static object ToParameters(BackgroundTask task)
        {
            return new
            {
                task.Id,
                task.TaskId,
                task.Type,
                Status = (short)task.Status,
                task.TenantId,
                task.Descr,
                task.ValueId,
                task.QueuedAtUtc,
                task.StartedAtUtc,
                task.CompletedAtUtc,
                task.FailedAtUtc,
                task.ErrorMessage,
                task.ResultSummary,
                task.CreatedUtc,
                task.UpdatedUtc,
                task.RowVersion
            };
        }

        /// <summary>
        /// Base SQL projection mapping background task columns into the persisted task model.
        /// </summary>
        private const string SelectBaseSql = """
            SELECT
                id AS Id,
                task_id AS TaskId,
                type AS Type,
                status AS Status,
                tenant_id AS TenantId,
                descr AS Descr,
                value_id AS ValueId,
                queued_at_utc AS QueuedAtUtc,
                started_at_utc AS StartedAtUtc,
                completed_at_utc AS CompletedAtUtc,
                failed_at_utc AS FailedAtUtc,
                error_message AS ErrorMessage,
                result_summary AS ResultSummary,
                created_utc AS CreatedUtc,
                updated_utc AS UpdatedUtc,
                row_version AS RowVersion
            FROM background_tasks
            """;
    }
}
