// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using scp.filestorage.Data.Models;
using scp.filestorage.Data.Repositories;
using scp.filestorage.Services;
using SCP.StorageFSC.Services;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises durable task reconciliation for multipart sessions left in the completing state.
/// </summary>
public sealed class CompletingMultipartReconciliationTests : IDisposable
{
    /// <summary>
    /// Temporary database holding durable background queue rows during reconciliation.
    /// </summary>
    private readonly DurableQueueDatabase _database=new();

    /// <summary>
    /// Verifies that startup queues the missing merge task for a completing session and that another pass leaves one task.
    /// </summary>
    [Fact]
    public async Task Startup_HealsCompletingSessionWithoutTask_AndFurtherPassesDoNotDuplicate()
    {
        await _database.InitializeAsync();var session=await _database.SessionAsync(MultipartUploadStatus.Completing);
        await _database.SessionAsync(MultipartUploadStatus.Uploading);await _database.SessionAsync(MultipartUploadStatus.Completed);
        Assert.Empty(await _database.Tasks.GetActiveAsync(TestContext.Current.CancellationToken));
        using var provider=_database.Provider();var queue=new FileStorageBackgroundTaskQueue(provider.GetRequiredService<IServiceScopeFactory>());
        using var service=new CompletingMultipartReconciliationService(provider.GetRequiredService<IServiceScopeFactory>(),queue,NullLogger<CompletingMultipartReconciliationService>.Instance);
        await service.StartAsync(TestContext.Current.CancellationToken);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));var task=await queue.DequeueAsync(timeout.Token);
        Assert.Equal(FileStorageBackgroundTaskType.MergeMultipartUpload,task.Type);Assert.Equal(session.TenantId,task.TenantId);Assert.Equal(session.UploadId,task.ValueId);
        await service.ReconcileOnceAsync(TestContext.Current.CancellationToken);await service.ReconcileOnceAsync(TestContext.Current.CancellationToken);
        Assert.Equal(task.TaskId,Assert.Single(await _database.Tasks.GetActiveAsync(TestContext.Current.CancellationToken)).TaskId);
        await NoTask(queue);await service.StopAsync(timeout.Token);
    }

    /// <summary>
    /// Verifies that reconciliation retains the restored task ID and avoids publishing a duplicate processing event.
    /// </summary>
    [Fact]
    public async Task ExistingRestoredTask_PreservesOriginalIdentityWithoutDuplicateEvent()
    {
        await _database.InitializeAsync();var session=await _database.SessionAsync(MultipartUploadStatus.Completing);var original=FileStorageBackgroundTask.MergeMultipartUpload(session.TenantId,session.UploadId);
        using var provider=_database.Provider();var firstQueue=new FileStorageBackgroundTaskQueue(provider.GetRequiredService<IServiceScopeFactory>());await firstQueue.QueueAsync(original,TestContext.Current.CancellationToken);
        var restartedQueue=new FileStorageBackgroundTaskQueue(provider.GetRequiredService<IServiceScopeFactory>());await restartedQueue.RestoreActiveAsync(TestContext.Current.CancellationToken);
        using var service=new CompletingMultipartReconciliationService(provider.GetRequiredService<IServiceScopeFactory>(),restartedQueue,NullLogger<CompletingMultipartReconciliationService>.Instance);
        await service.ReconcileOnceAsync(TestContext.Current.CancellationToken);Assert.Equal(original.TaskId,(await restartedQueue.DequeueAsync(TestContext.Current.CancellationToken)).TaskId);await NoTask(restartedQueue);
    }

    /// <summary>
    /// Verifies that a failed durable enqueue leaves the session eligible for a later reconciliation pass.
    /// </summary>
    [Fact]
    public async Task TransientTaskPersistenceFailure_IsRetriedByNextPass()
    {
        await _database.InitializeAsync();var session=await _database.SessionAsync(MultipartUploadStatus.Completing);await _database.ExecuteAsync("CREATE TRIGGER reject_task BEFORE INSERT ON background_tasks BEGIN SELECT RAISE(ABORT,'injected transient failure'); END;");
        using var provider=_database.Provider();var queue=new FileStorageBackgroundTaskQueue(provider.GetRequiredService<IServiceScopeFactory>());
        using var service=new CompletingMultipartReconciliationService(provider.GetRequiredService<IServiceScopeFactory>(),queue,NullLogger<CompletingMultipartReconciliationService>.Instance);
        await service.ReconcileOnceAsync(TestContext.Current.CancellationToken);Assert.Empty(await _database.Tasks.GetActiveAsync(TestContext.Current.CancellationToken));await NoTask(queue);
        await _database.ExecuteAsync("DROP TRIGGER reject_task;");await service.ReconcileOnceAsync(TestContext.Current.CancellationToken);Assert.Equal(session.UploadId,(await queue.DequeueAsync(TestContext.Current.CancellationToken)).ValueId);Assert.Single(await _database.Tasks.GetActiveAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Asserts that the queue has no immediately observable event by waiting for a short canceled dequeue.
    /// </summary>
    /// <param name="queue">Background task channel to check.</param>
    private static async Task NoTask(FileStorageBackgroundTaskQueue queue){using var timeout=new CancellationTokenSource(TimeSpan.FromMilliseconds(50));await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>queue.DequeueAsync(timeout.Token).AsTask());}
    /// <summary>
    /// Disposes the temporary database backing the reconciliation tests.
    /// </summary>
    public void Dispose()=>_database.Dispose();

    /// <summary>
    /// Owns a temporary SQLite database and provides real persistence for task reconciliation.
    /// </summary>
    private sealed class DurableQueueDatabase : IDisposable,SCP.StorageFSC.Data.IDbConnectionFactory
    {
        /// <summary>
        /// Unique temporary SQLite database path owned by this fixture.
        /// </summary>
        private readonly string _path=Path.Combine(Path.GetTempPath(),$"fsc-reconcile-{Guid.NewGuid():N}.db");
        /// <summary>
        /// Gets a background task repository connected to the reconciliation database.
        /// </summary>
        public SCP.StorageFSC.Data.Repositories.BackgroundTaskRepository Tasks=>new(this);
        /// <summary>
        /// Creates a SQLite connection configured for the fixture database.
        /// </summary>
        /// <returns>An unopened connection for the caller to manage.</returns>
        public System.Data.IDbConnection CreateConnection()=>new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_path};Pooling=False;Default Timeout=30");
        /// <summary>
        /// Creates the SQLite schema for durable queue and multipart reconciliation tests.
        /// </summary>
        public async Task InitializeAsync(){scp.filestorage.Data.Handlers.DapperTypeHandlers.Register();using var connection=CreateConnection();connection.Open();Assert.True(await new SCP.StorageFSC.Data.Schema.DbSchemaV1().ApplyAsync(connection,null,null,TestContext.Current.CancellationToken));}
        /// <summary>
        /// Persists a multipart session in the selected state so it can be found during reconciliation.
        /// </summary>
        /// <param name="status">Lifecycle state assigned to the fixture session.</param>
        /// <returns>The persisted upload session.</returns>
        public async Task<MultipartUploadSession> SessionAsync(MultipartUploadStatus status){var session=new MultipartUploadSession{UploadId=Guid.CreateVersion7(),TenantId=Guid.CreateVersion7(),OriginalFileName="recovery.bin",NormalizedFileName="recovery.bin",Extension=".bin",TotalFileSize=1,PartSize=1,TotalParts=1,Status=status,StorageProvider="Disk",TempStoragePrefix="test-owned"};await new MultipartUploadSessionRepository(this).InsertAsync(session,TestContext.Current.CancellationToken);return session;}
        /// <summary>
        /// Lets the authentication tests arrange the completion order of the initial state and later notifications.
        /// </summary>
        /// <returns>Pending initial authentication response.</returns>
        public ServiceProvider Provider()=>new ServiceCollection().AddSingleton<SCP.StorageFSC.Data.Repositories.IBackgroundTaskRepository>(Tasks).AddSingleton<IMultipartUploadSessionRepository>(new MultipartUploadSessionRepository(this)).BuildServiceProvider();
        /// <summary>
        /// Executes fixture SQL against the reconciliation database using a temporary connection.
        /// </summary>
        /// <param name="sql">SQL statement used to arrange persisted test state.</param>
        public async Task ExecuteAsync(string sql){using var connection=CreateConnection();await Dapper.SqlMapper.ExecuteAsync(connection,sql);}
        /// <summary>
        /// Clears SQLite connection pools before removing the temporary database.
        /// </summary>
        public void Dispose(){Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();if(File.Exists(_path))File.Delete(_path);}
    }
}
