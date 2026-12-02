// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using scp.filestorage.Data.Handlers;
using scp.filestorage.Services;
using SCP.StorageFSC.Data;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.Data.Schema;
using System.Data;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises durable background task identity, restoration, deduplication, and failure recovery across the repository and channel.
/// </summary>
public sealed class DurableBackgroundQueueTests : IDisposable
{
    /// <summary>
    /// Unique temporary SQLite database path owned by this fixture.
    /// </summary>
    private readonly string _path=Path.Combine(Path.GetTempPath(),$"fsc-durable-queue-{Guid.NewGuid():N}.db");
    /// <summary>
    /// Gets the xUnit cancellation token for the current test case.
    /// </summary>
    private CancellationToken Token=>TestContext.Current.CancellationToken;

    /// <summary>
    /// Verifies that startup republishes each unfinished task using its original ID while omitting terminal tasks.
    /// </summary>
    [Fact]
    public async Task Restore_RequeuesAllQueuedAndRunningTypesWithOriginalIdentityExactlyOnce()
    {
        var repository=await Initialize();var rows=new List<BackgroundTask>();
        for(short type=0;type<4;type++){
            var row=Row(type,type%2==0?BackgroundTaskStatus.Queued:BackgroundTaskStatus.Running);
            row.QueuedAtUtc=new DateTime(2026,12,2,7,0,0,DateTimeKind.Utc).AddSeconds(type);
            await repository.InsertIfNotExistsAsync(row,Token);rows.Add(row);
        }
        await repository.InsertIfNotExistsAsync(Row(0,BackgroundTaskStatus.Completed),Token);
        await repository.InsertIfNotExistsAsync(Row(1,BackgroundTaskStatus.Failed),Token);
        await repository.InsertIfNotExistsAsync(Row(2,BackgroundTaskStatus.Canceled),Token);
        using var provider=Provider(repository);var queue=Queue(provider);
        await Task.WhenAll(queue.RestoreActiveAsync(Token).AsTask(),queue.RestoreActiveAsync(Token).AsTask());
        foreach(var row in rows){var restored=await queue.DequeueAsync(Token);Assert.Equal(row.TaskId,restored.TaskId);Assert.Equal((FileStorageBackgroundTaskType)row.Type,restored.Type);Assert.Equal(row.TenantId,restored.TenantId);Assert.Equal(row.ValueId??Guid.Empty,restored.ValueId);Assert.Equal(row.QueuedAtUtc,restored.CreatedAtUtc);Assert.Equal(DateTimeKind.Utc,restored.CreatedAtUtc.Kind);}
        await NoTask(queue);Assert.Equal(4,(await repository.GetActiveAsync(Token)).Count);
    }

    /// <summary>
    /// Verifies that restoration avoids republishing work already placed on the channel before startup.
    /// </summary>
    [Fact]
    public async Task QueueBeforeStartupRestore_DoesNotDuplicateNewOrDurableEvents()
    {
        var repository=await Initialize();var old=Row(0);await repository.InsertIfNotExistsAsync(old,Token);
        using var provider=Provider(repository);var queue=Queue(provider);var fresh=FileStorageBackgroundTask.CleanupDeletedTenantFiles();
        await queue.QueueAsync(fresh,Token);await queue.RestoreActiveAsync(Token);
        Assert.Equal(old.TaskId,(await queue.DequeueAsync(Token)).TaskId);Assert.Equal(fresh.TaskId,(await queue.DequeueAsync(Token)).TaskId);await NoTask(queue);
    }

    /// <summary>
    /// Verifies that concurrent enqueue calls for the same work share a persisted row and publish only one processing event.
    /// </summary>
    [Fact]
    public async Task ConcurrentQueue_DeduplicatesDurableRowAndInProcessEvent()
    {
        var repository=await Initialize();using var provider=Provider(repository);var queue=Queue(provider);var tenant=Guid.CreateVersion7();var upload=Guid.CreateVersion7();
        await Task.WhenAll(Enumerable.Range(0,12).Select(_=>queue.QueueAsync(FileStorageBackgroundTask.MergeMultipartUpload(tenant,upload),Token).AsTask()));
        var active=Assert.Single(await repository.GetActiveAsync(Token));Assert.Equal(active.TaskId,(await queue.DequeueAsync(Token)).TaskId);await NoTask(queue);
    }

    /// <summary>
    /// Verifies that a duplicate insert yields the stored task ID and that GUID filters find the binary database values.
    /// </summary>
    [Fact]
    public async Task InsertConflict_ReturnsExistingDatabaseId_AndGuidPredicatesUseBlobHandlers()
    {
        var repository=await Initialize();var first=Row(0);var second=Row(0);second.TenantId=first.TenantId;second.ValueId=first.ValueId;
        Assert.Equal(first.Id,await repository.InsertIfNotExistsAsync(first,Token));Assert.Equal(first.Id,await repository.InsertIfNotExistsAsync(second,Token));
        Assert.Single(await repository.GetActiveAsync(Token));Assert.Null(await repository.GetByTaskIdAsync(second.TaskId,Token));
        Assert.True(await repository.ExistsActiveAsync(first.Type,first.TenantId,first.ValueId,Token));Assert.False(await repository.ExistsActiveAsync(first.Type,Guid.CreateVersion7(),first.ValueId,Token));
    }

    /// <summary>
    /// Verifies that cancellation after persistence does not prevent publication of the task to the channel.
    /// </summary>
    [Fact]
    public async Task CancellationAfterDatabaseCommit_CannotLoseTheChannelEvent()
    {
        var repository=await Initialize();using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(Token);var cancelAfterCommit=new CancelAfterCommitRepository(repository,cancellation);
        using var provider=Provider(cancelAfterCommit);var queue=Queue(provider);var task=FileStorageBackgroundTask.CheckDatabaseConsistency();
        await queue.QueueAsync(task,cancellation.Token);Assert.True(cancellation.IsCancellationRequested);Assert.Equal(task.TaskId,(await queue.DequeueAsync(Token)).TaskId);Assert.Equal(task.TaskId,Assert.Single(await repository.GetActiveAsync(Token)).TaskId);
    }

    /// <summary>
    /// Verifies that concurrent insertions converge on one active task ID and completion permits another task for the same work.
    /// </summary>
    [Fact]
    public async Task ConcurrentRepositoryInserts_ReturnOnePersistedIdAndPermitNewTaskAfterCompletion()
    {
        var repository=await Initialize();var tenant=Guid.CreateVersion7();var value=Guid.CreateVersion7();
        var proposals=Enumerable.Range(0,6).Select(_=>new BackgroundTask{TaskId=Guid.CreateVersion7(),Type=0,TenantId=tenant,ValueId=value,Descr="race"}).ToArray();
        var ids=await Task.WhenAll(proposals.Select(row=>Task.Run(()=>repository.InsertIfNotExistsAsync(row,Token))));
        Assert.Single(ids.Distinct());var active=Assert.Single(await repository.GetActiveAsync(Token));Assert.Equal(active.Id,ids[0]);
        Assert.True(await repository.MarkCompletedAsync(active.TaskId,DateTime.UtcNow,cancellationToken:Token));
        var next=new BackgroundTask{TaskId=Guid.CreateVersion7(),Type=0,TenantId=tenant,ValueId=value,Descr="next"};
        Assert.Equal(next.Id,await repository.InsertIfNotExistsAsync(next,Token));Assert.Equal(next.TaskId,Assert.Single(await repository.GetActiveAsync(Token)).TaskId);
    }

    /// <summary>
    /// Verifies that a failed insert publishes no event and that retrying after recovery can enqueue the work.
    /// </summary>
    [Fact]
    public async Task DatabaseFailure_PublishesNoPhantomEventAndLaterQueueAttemptSucceeds()
    {
        var repository=await Initialize();using var provider=Provider(repository);var queue=Queue(provider);var task=FileStorageBackgroundTask.CleanupDeletedTenantFiles();
        using(var connection=new SqliteConnection($"Data Source={_path};Pooling=False"))
            await connection.ExecuteAsync("CREATE TRIGGER reject_queue BEFORE INSERT ON background_tasks BEGIN SELECT RAISE(ABORT,'injected failure'); END;");
        await Assert.ThrowsAsync<RepositoryException>(()=>queue.QueueAsync(task,Token).AsTask());Assert.Empty(await repository.GetActiveAsync(Token));await NoTask(queue);
        using(var connection=new SqliteConnection($"Data Source={_path};Pooling=False"))await connection.ExecuteAsync("DROP TRIGGER reject_queue;");
        await queue.QueueAsync(task,Token);Assert.Equal(task.TaskId,(await queue.DequeueAsync(Token)).TaskId);
    }

    /// <summary>
    /// Registers binary GUID handling and applies the base schema used to persist background tasks.
    /// </summary>
    /// <returns>Background task repository connected to the initialized database.</returns>
    private async Task<BackgroundTaskRepository> Initialize(){DapperTypeHandlers.Register();using var connection=new SqliteConnection($"Data Source={_path};Pooling=False");await connection.OpenAsync(Token);Assert.True(await new DbSchemaV1().ApplyAsync(connection,null,null,Token));return new BackgroundTaskRepository(new Factory(_path));}
    /// <summary>
    /// Constructs a queue row with optional tenant and value references determined by its task type.
    /// </summary>
    /// <param name="type">Background task type value.</param>
    /// <param name="status">Initial lifecycle state, defaulting to queued.</param>
    /// <returns>Task row ready to insert.</returns>
    private static BackgroundTask Row(short type,BackgroundTaskStatus status=BackgroundTaskStatus.Queued)=>new(){TaskId=Guid.CreateVersion7(),Type=type,Status=status,TenantId=type%2==0?Guid.CreateVersion7():null,ValueId=type==0?Guid.CreateVersion7():null,Descr="durability test"};
    /// <summary>
    /// Builds a dependency injection provider that supplies the selected repository to the queue.
    /// </summary>
    /// <param name="repository">Task repository to register as a singleton.</param>
    /// <returns>Provider that the caller owns.</returns>
    private static ServiceProvider Provider(IBackgroundTaskRepository repository)=>new ServiceCollection().AddSingleton(repository).BuildServiceProvider();
    /// <summary>
    /// Constructs a durable queue that can open service scopes to access the repository.
    /// </summary>
    /// <param name="provider">Provider containing the task repository.</param>
    /// <returns>Queue ready to persist or restore background work.</returns>
    private static FileStorageBackgroundTaskQueue Queue(ServiceProvider provider)=>new(provider.GetRequiredService<IServiceScopeFactory>());
    /// <summary>
    /// Asserts that the queue has no immediately observable event by waiting for a short canceled dequeue.
    /// </summary>
    /// <param name="queue">Background task channel to check.</param>
    private static async Task NoTask(FileStorageBackgroundTaskQueue queue){using var timeout=new CancellationTokenSource(TimeSpan.FromMilliseconds(50));await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>queue.DequeueAsync(timeout.Token).AsTask());}
    /// <summary>
    /// Clears SQLite connection pools before removing the temporary database.
    /// </summary>
    public void Dispose(){SqliteConnection.ClearAllPools();if(File.Exists(_path))File.Delete(_path);}
    /// <summary>
    /// Opens connections to the temporary queue database with pooling disabled.
    /// </summary>
    /// <param name="path">Database file path.</param>
    private sealed class Factory(string path):IDbConnectionFactory{/** <summary> Creates a SQLite connection configured for the fixture database. </summary> <returns>An unopened connection for the caller to manage.</returns> */ public IDbConnection CreateConnection()=>new SqliteConnection($"Data Source={path};Pooling=False;Default Timeout=30");}
    /// <summary>
    /// Wraps the durable task repository so insertion can cancel the caller immediately after persistence.
    /// </summary>
    /// <param name="inner">Underlying repository that commits the task row.</param>
    /// <param name="cancellation">Source canceled after a successful insert.</param>
    private sealed class CancelAfterCommitRepository(IBackgroundTaskRepository inner,CancellationTokenSource cancellation):IBackgroundTaskRepository
    {
        /// <summary>
        /// Cancels the test caller immediately after the durable insert completes.
        /// </summary>
        /// <param name="task">Task requested by the caller.</param>
        /// <param name="token">Token passed to the durable repository call.</param>
        /// <returns>Task ID returned by the durable repository.</returns>
        public async Task<Guid> InsertIfNotExistsAsync(BackgroundTask task,CancellationToken token=default){var id=await inner.InsertIfNotExistsAsync(task,token);cancellation.Cancel();return id;}
        /// <summary>
        /// Looks up a task in the durable repository.
        /// </summary>
        /// <param name="id">Public ID of the durable task.</param>
        /// <param name="token">Token passed to the durable repository call.</param>
        /// <returns>Stored task, or null when the requested public task ID is absent.</returns>
        public Task<BackgroundTask?> GetByTaskIdAsync(Guid id,CancellationToken token=default)=>inner.GetByTaskIdAsync(id,token);
        /// <summary>
        /// Queries the durable repository for queued and running tasks.
        /// </summary>
        /// <param name="token">Token passed to the durable repository call.</param>
        /// <returns>Active task rows returned by the repository.</returns>
        public Task<IReadOnlyList<BackgroundTask>> GetActiveAsync(CancellationToken token=default)=>inner.GetActiveAsync(token);
        /// <summary>
        /// Queries terminal tasks from the durable repository.
        /// </summary>
        /// <param name="limit">Maximum number of terminal tasks requested.</param>
        /// <param name="token">Token passed to the durable repository call.</param>
        /// <returns>Terminal rows returned by the repository.</returns>
        public Task<IReadOnlyList<BackgroundTask>> GetCompletedAsync(int limit=100,CancellationToken token=default)=>inner.GetCompletedAsync(limit,token);
        /// <summary>
        /// Delegates the transition to running to the durable repository.
        /// </summary>
        /// <param name="id">Public ID of the task to change.</param>
        /// <param name="utc">UTC time recorded for this state change.</param>
        /// <param name="token">Token passed to the durable repository call.</param>
        /// <returns>Whether the durable repository updated the task.</returns>
        public Task<bool> MarkRunningAsync(Guid id,DateTime utc,CancellationToken token=default)=>inner.MarkRunningAsync(id,utc,token);
        /// <summary>
        /// Delegates the transition to completed to the durable repository.
        /// </summary>
        /// <param name="id">Public ID of the task to change.</param>
        /// <param name="utc">UTC time recorded for this state change.</param>
        /// <param name="result">Optional outcome summary stored on the task.</param>
        /// <param name="token">Token passed to the durable repository call.</param>
        /// <returns>Whether the durable repository updated the task.</returns>
        public Task<bool> MarkCompletedAsync(Guid id,DateTime utc,string? result=null,CancellationToken token=default)=>inner.MarkCompletedAsync(id,utc,result,token);
        /// <summary>
        /// Delegates the transition to failed to the durable repository.
        /// </summary>
        /// <param name="id">Public ID of the task to change.</param>
        /// <param name="utc">UTC time recorded for this state change.</param>
        /// <param name="error">Failure message stored on the task.</param>
        /// <param name="token">Token passed to the durable repository call.</param>
        /// <returns>Whether the durable repository updated the task.</returns>
        public Task<bool> MarkFailedAsync(Guid id,DateTime utc,string error,CancellationToken token=default)=>inner.MarkFailedAsync(id,utc,error,token);
        /// <summary>
        /// Delegates the transition to canceled to the durable repository.
        /// </summary>
        /// <param name="id">Public ID of the task to change.</param>
        /// <param name="utc">UTC time recorded for this state change.</param>
        /// <param name="result">Optional outcome summary stored on the task.</param>
        /// <param name="token">Token passed to the durable repository call.</param>
        /// <returns>Whether the durable repository updated the task.</returns>
        public Task<bool> MarkCanceledAsync(Guid id,DateTime utc,string? result=null,CancellationToken token=default)=>inner.MarkCanceledAsync(id,utc,result,token);
        /// <summary>
        /// Delegates deletion of old terminal tasks to the durable repository.
        /// </summary>
        /// <param name="cutoff">UTC threshold selecting older terminal tasks.</param>
        /// <param name="token">Token passed to the durable repository call.</param>
        /// <returns>Number of terminal rows removed.</returns>
        public Task<int> DeleteCompletedOlderThanAsync(DateTime cutoff,CancellationToken token=default)=>inner.DeleteCompletedOlderThanAsync(cutoff,token);
        /// <summary>
        /// Checks the durable repository for active work matching the supplied identity.
        /// </summary>
        /// <param name="type">Background task type to search for.</param>
        /// <param name="tenant">Optional tenant ID for the task match.</param>
        /// <param name="value">Optional work item ID for the task match.</param>
        /// <param name="token">Token passed to the durable repository call.</param>
        /// <returns>True if the wrapped repository finds active work, otherwise false.</returns>
        public Task<bool> ExistsActiveAsync(short type,Guid? tenant,Guid? value,CancellationToken token=default)=>inner.ExistsActiveAsync(type,tenant,value,token);
    }
}
