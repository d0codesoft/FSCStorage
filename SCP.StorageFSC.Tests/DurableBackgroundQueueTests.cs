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

public sealed class DurableBackgroundQueueTests : IDisposable
{
    private readonly string _path=Path.Combine(Path.GetTempPath(),$"fsc-durable-queue-{Guid.NewGuid():N}.db");
    private CancellationToken Token=>TestContext.Current.CancellationToken;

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

    [Fact]
    public async Task QueueBeforeStartupRestore_DoesNotDuplicateNewOrDurableEvents()
    {
        var repository=await Initialize();var old=Row(0);await repository.InsertIfNotExistsAsync(old,Token);
        using var provider=Provider(repository);var queue=Queue(provider);var fresh=FileStorageBackgroundTask.CleanupDeletedTenantFiles();
        await queue.QueueAsync(fresh,Token);await queue.RestoreActiveAsync(Token);
        Assert.Equal(old.TaskId,(await queue.DequeueAsync(Token)).TaskId);Assert.Equal(fresh.TaskId,(await queue.DequeueAsync(Token)).TaskId);await NoTask(queue);
    }

    [Fact]
    public async Task ConcurrentQueue_DeduplicatesDurableRowAndInProcessEvent()
    {
        var repository=await Initialize();using var provider=Provider(repository);var queue=Queue(provider);var tenant=Guid.CreateVersion7();var upload=Guid.CreateVersion7();
        await Task.WhenAll(Enumerable.Range(0,12).Select(_=>queue.QueueAsync(FileStorageBackgroundTask.MergeMultipartUpload(tenant,upload),Token).AsTask()));
        var active=Assert.Single(await repository.GetActiveAsync(Token));Assert.Equal(active.TaskId,(await queue.DequeueAsync(Token)).TaskId);await NoTask(queue);
    }

    [Fact]
    public async Task InsertConflict_ReturnsExistingDatabaseId_AndGuidPredicatesUseBlobHandlers()
    {
        var repository=await Initialize();var first=Row(0);var second=Row(0);second.TenantId=first.TenantId;second.ValueId=first.ValueId;
        Assert.Equal(first.Id,await repository.InsertIfNotExistsAsync(first,Token));Assert.Equal(first.Id,await repository.InsertIfNotExistsAsync(second,Token));
        Assert.Single(await repository.GetActiveAsync(Token));Assert.Null(await repository.GetByTaskIdAsync(second.TaskId,Token));
        Assert.True(await repository.ExistsActiveAsync(first.Type,first.TenantId,first.ValueId,Token));Assert.False(await repository.ExistsActiveAsync(first.Type,Guid.CreateVersion7(),first.ValueId,Token));
    }

    [Fact]
    public async Task CancellationAfterDatabaseCommit_CannotLoseTheChannelEvent()
    {
        var repository=await Initialize();using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(Token);var cancelAfterCommit=new CancelAfterCommitRepository(repository,cancellation);
        using var provider=Provider(cancelAfterCommit);var queue=Queue(provider);var task=FileStorageBackgroundTask.CheckDatabaseConsistency();
        await queue.QueueAsync(task,cancellation.Token);Assert.True(cancellation.IsCancellationRequested);Assert.Equal(task.TaskId,(await queue.DequeueAsync(Token)).TaskId);Assert.Equal(task.TaskId,Assert.Single(await repository.GetActiveAsync(Token)).TaskId);
    }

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

    private async Task<BackgroundTaskRepository> Initialize(){DapperTypeHandlers.Register();using var connection=new SqliteConnection($"Data Source={_path};Pooling=False");await connection.OpenAsync(Token);Assert.True(await new DbSchemaV1().ApplyAsync(connection,null,null,Token));return new BackgroundTaskRepository(new Factory(_path));}
    private static BackgroundTask Row(short type,BackgroundTaskStatus status=BackgroundTaskStatus.Queued)=>new(){TaskId=Guid.CreateVersion7(),Type=type,Status=status,TenantId=type%2==0?Guid.CreateVersion7():null,ValueId=type==0?Guid.CreateVersion7():null,Descr="durability test"};
    private static ServiceProvider Provider(IBackgroundTaskRepository repository)=>new ServiceCollection().AddSingleton(repository).BuildServiceProvider();
    private static FileStorageBackgroundTaskQueue Queue(ServiceProvider provider)=>new(provider.GetRequiredService<IServiceScopeFactory>());
    private static async Task NoTask(FileStorageBackgroundTaskQueue queue){using var timeout=new CancellationTokenSource(TimeSpan.FromMilliseconds(50));await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>queue.DequeueAsync(timeout.Token).AsTask());}
    public void Dispose(){SqliteConnection.ClearAllPools();if(File.Exists(_path))File.Delete(_path);}
    private sealed class Factory(string path):IDbConnectionFactory{public IDbConnection CreateConnection()=>new SqliteConnection($"Data Source={path};Pooling=False;Default Timeout=30");}
    private sealed class CancelAfterCommitRepository(IBackgroundTaskRepository inner,CancellationTokenSource cancellation):IBackgroundTaskRepository
    {
        public async Task<Guid> InsertIfNotExistsAsync(BackgroundTask task,CancellationToken token=default){var id=await inner.InsertIfNotExistsAsync(task,token);cancellation.Cancel();return id;}
        public Task<BackgroundTask?> GetByTaskIdAsync(Guid id,CancellationToken token=default)=>inner.GetByTaskIdAsync(id,token);
        public Task<IReadOnlyList<BackgroundTask>> GetActiveAsync(CancellationToken token=default)=>inner.GetActiveAsync(token);
        public Task<IReadOnlyList<BackgroundTask>> GetCompletedAsync(int limit=100,CancellationToken token=default)=>inner.GetCompletedAsync(limit,token);
        public Task<bool> MarkRunningAsync(Guid id,DateTime utc,CancellationToken token=default)=>inner.MarkRunningAsync(id,utc,token);
        public Task<bool> MarkCompletedAsync(Guid id,DateTime utc,string? result=null,CancellationToken token=default)=>inner.MarkCompletedAsync(id,utc,result,token);
        public Task<bool> MarkFailedAsync(Guid id,DateTime utc,string error,CancellationToken token=default)=>inner.MarkFailedAsync(id,utc,error,token);
        public Task<bool> MarkCanceledAsync(Guid id,DateTime utc,string? result=null,CancellationToken token=default)=>inner.MarkCanceledAsync(id,utc,result,token);
        public Task<int> DeleteCompletedOlderThanAsync(DateTime cutoff,CancellationToken token=default)=>inner.DeleteCompletedOlderThanAsync(cutoff,token);
        public Task<bool> ExistsActiveAsync(short type,Guid? tenant,Guid? value,CancellationToken token=default)=>inner.ExistsActiveAsync(type,tenant,value,token);
    }
}
