// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Dapper;
using Microsoft.Data.Sqlite;
using scp.filestorage.Data.Handlers;
using SCP.StorageFSC.Data;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using System.Data;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises persistence of background tasks and the distinction between active and terminal states.
/// </summary>
public sealed class BackgroundTaskRepositoryTests
{
    /// <summary>
    /// Verifies that active queries include queued and running tasks and completed queries include all terminal states.
    /// </summary>
    [Fact]
    public async Task GetActiveAndCompletedAsync_QueryBackgroundTasks()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        DapperTypeHandlers.Register();

        var databasePath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={databasePath};Pooling=False";

        try
        {
            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync(cancellationToken);
                await CreateSchemaAsync(connection);

                await InsertTaskAsync(connection, BackgroundTaskStatus.Queued);
                await InsertTaskAsync(connection, BackgroundTaskStatus.Running);
                await InsertTaskAsync(connection, BackgroundTaskStatus.Completed);
                await InsertTaskAsync(connection, BackgroundTaskStatus.Failed);
                await InsertTaskAsync(connection, BackgroundTaskStatus.Canceled);
            }

            var repository = new BackgroundTaskRepository(new TestConnectionFactory(connectionString));

            var active = await repository.GetActiveAsync(cancellationToken);
            var completed = await repository.GetCompletedAsync(cancellationToken: cancellationToken);

            Assert.Equal(2, active.Count);
            Assert.All(active, task => Assert.True(
                task.Status is BackgroundTaskStatus.Queued or BackgroundTaskStatus.Running));
            Assert.Equal(3, completed.Count);
            Assert.All(completed, task => Assert.True(
                task.Status is BackgroundTaskStatus.Completed or BackgroundTaskStatus.Failed or BackgroundTaskStatus.Canceled));
        }
        finally
        {
            SqliteConnection.ClearAllPools();

            if (File.Exists(databasePath))
                File.Delete(databasePath);
        }
    }

    /// <summary>
    /// Verifies that canceling a task records the terminal timestamp and result summary without an error message.
    /// </summary>
    [Fact]
    public async Task MarkCanceledAsync_StoresCanceledTerminalState()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        DapperTypeHandlers.Register();

        var databasePath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={databasePath};Pooling=False";
        var taskId = Guid.NewGuid();
        var canceledAtUtc = DateTime.UtcNow;

        try
        {
            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync(cancellationToken);
                await CreateSchemaAsync(connection);
                await InsertTaskAsync(connection, BackgroundTaskStatus.Running, taskId);
            }

            var repository = new BackgroundTaskRepository(new TestConnectionFactory(connectionString));

            var updated = await repository.MarkCanceledAsync(
                taskId,
                canceledAtUtc,
                "Application shutdown canceled the task.",
                cancellationToken);
            var task = await repository.GetByTaskIdAsync(taskId, cancellationToken);

            Assert.True(updated);
            Assert.NotNull(task);
            Assert.Equal(BackgroundTaskStatus.Canceled, task.Status);
            Assert.Null(task.ErrorMessage);
            Assert.Equal("Application shutdown canceled the task.", task.ResultSummary);
            Assert.NotNull(task.FailedAtUtc);
        }
        finally
        {
            SqliteConnection.ClearAllPools();

            if (File.Exists(databasePath))
                File.Delete(databasePath);
        }
    }

    /// <summary>
    /// Verifies that the insert stores the task description, tenant ID, and associated value ID.
    /// </summary>
    [Fact]
    public async Task InsertIfNotExistsAsync_PersistsTenantIdAndDescr()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        DapperTypeHandlers.Register();

        var databasePath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={databasePath};Pooling=False";
        var tenantId = Guid.NewGuid();
        var valueId = Guid.NewGuid();

        try
        {
            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync(cancellationToken);
                await CreateSchemaAsync(connection);
            }

            var repository = new BackgroundTaskRepository(new TestConnectionFactory(connectionString));
            var task = new BackgroundTask
            {
                TaskId = Guid.CreateVersion7(),
                Type = 0,
                Status = BackgroundTaskStatus.Queued,
                TenantId = tenantId,
                Descr = "Merge multipart upload test",
                ValueId = valueId,
                QueuedAtUtc = DateTime.UtcNow
            };

            await repository.InsertIfNotExistsAsync(task, cancellationToken);
            var saved = await repository.GetByTaskIdAsync(task.TaskId, cancellationToken);

            Assert.NotNull(saved);
            Assert.Equal(tenantId, saved.TenantId);
            Assert.Equal("Merge multipart upload test", saved.Descr);
            Assert.Equal(valueId, saved.ValueId);
        }
        finally
        {
            SqliteConnection.ClearAllPools();

            if (File.Exists(databasePath))
                File.Delete(databasePath);
        }
    }

    /// <summary>
    /// Creates the SQLite background task table and indexes used by the repository fixture.
    /// </summary>
    /// <param name="connection">Fixture connection on which to create the schema.</param>
    private static async Task CreateSchemaAsync(IDbConnection connection)
    {
        await connection.ExecuteAsync("""
            CREATE TABLE background_tasks
            (
                id BLOB NOT NULL PRIMARY KEY CHECK(length(id) = 16),
                task_id BLOB NOT NULL CHECK(length(task_id) = 16),
                type INTEGER NOT NULL,
                status INTEGER NOT NULL,
                tenant_id BLOB NULL CHECK(tenant_id IS NULL OR length(tenant_id) = 16),
                descr TEXT NOT NULL,
                value_id BLOB NULL CHECK(value_id IS NULL OR length(value_id) = 16),
                queued_at_utc TEXT NOT NULL,
                started_at_utc TEXT NULL,
                completed_at_utc TEXT NULL,
                failed_at_utc TEXT NULL,
                error_message TEXT NULL,
                result_summary TEXT NULL,
                created_utc TEXT NOT NULL,
                updated_utc TEXT NULL,
                row_version BLOB NOT NULL CHECK(length(row_version) = 16)
            );
            """);
    }

    /// <summary>
    /// Seeds a background task with the specified lifecycle state.
    /// </summary>
    /// <param name="connection">Database connection used to write the task row.</param>
    /// <param name="status">Lifecycle state assigned to the task.</param>
    /// <param name="taskId">Public task ID to use, or null to generate one.</param>
    private static async Task InsertTaskAsync(
        IDbConnection connection,
        BackgroundTaskStatus status,
        Guid? taskId = null)
    {
        var nowUtc = DateTime.UtcNow;

        await connection.ExecuteAsync("""
            INSERT INTO background_tasks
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
                1,
                @Status,
                @TenantId,
                @Descr,
                NULL,
                @QueuedAtUtc,
                @StartedAtUtc,
                @CompletedAtUtc,
                @FailedAtUtc,
                NULL,
                @ResultSummary,
                @CreatedUtc,
                @UpdatedUtc,
                @RowVersion
            );
            """,
            new
            {
                Id = Guid.NewGuid(),
                TaskId = taskId ?? Guid.NewGuid(),
                Status = (short)status,
                TenantId = Guid.NewGuid(),
                Descr = $"Task {status}",
                QueuedAtUtc = nowUtc,
                StartedAtUtc = status == BackgroundTaskStatus.Running ? nowUtc : null as DateTime?,
                CompletedAtUtc = status == BackgroundTaskStatus.Completed ? nowUtc : null as DateTime?,
                FailedAtUtc = status == BackgroundTaskStatus.Failed ? nowUtc : null as DateTime?,
                ResultSummary = status == BackgroundTaskStatus.Completed ? "ok" : null,
                CreatedUtc = nowUtc,
                UpdatedUtc = nowUtc,
                RowVersion = Guid.NewGuid()
            });
    }

    /// <summary>
    /// Creates SQLite connections for the background-task persistence tests.
    /// </summary>
    private sealed class TestConnectionFactory : IDbConnectionFactory
    {
        /// <summary>
        /// SQLite connection string used by the fixture connection factory.
        /// </summary>
        private readonly string _connectionString;

        /// <summary>
        /// Initializes the background-task connection factory.
        /// </summary>
        /// <param name="connectionString">Connection string for the temporary SQLite database.</param>
        public TestConnectionFactory(string connectionString)
        {
            _connectionString = connectionString;
        }

        /// <summary>
        /// Creates a SQLite connection configured for the fixture database.
        /// </summary>
        /// <returns>An unopened connection for the caller to manage.</returns>
        public IDbConnection CreateConnection()
        {
            return new SqliteConnection(_connectionString);
        }
    }
}
