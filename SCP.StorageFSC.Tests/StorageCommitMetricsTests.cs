using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using scp.filestorage.Common;
using scp.filestorage.Data.Handlers;
using scp.filestorage.Services;
using scp.filestorage.Data.Dto;
using scp.filestorage.Data.Repositories;
using SCP.StorageFSC.Data;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.Data.Schema;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Security;
using SCP.StorageFSC.SecurityPermission;
using SCP.StorageFSC.Services;
using System.Data;

namespace SCP.StorageFSC.Tests;

[Collection("Storage metrics")]
public sealed class StorageCommitMetricsTests : IAsyncDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fsc-commit-metrics", Guid.NewGuid().ToString("N"));
    private readonly FileTransferLimiter _limiter = new(4, 20, long.MaxValue, long.MaxValue);
    private string DatabasePath => Path.Combine(_root, "storage.db");

    [Fact]
    public async Task MultipartDedup_CompletedPathsComeFromAuthoritativeStoredObject()
    {
        var ct = TestContext.Current.CancellationToken;
        var files = await ServiceAsync();
        var first = await files.SaveFileAsync(Request("hello"u8.ToArray()), ct);
        Assert.True(first.Success);
        var factory = new Factory(DatabasePath);
        var storedFiles = new StoredFileRepository(factory);
        var stored = await storedFiles.GetByIdAsync(first.File!.StoredFileId, ct);
        var accessor = new Accessor(new CurrentTenantContext { TenantId = first.File.TenantId, CanWrite = true, CanRead = true, IsAdmin = true });
        var authorization = new Authorization(accessor);
        var paths = new ApplicationPaths { BasePath = _root, DataPath = Path.Combine(_root, "data"), TempPath = Path.Combine(_root, "temp"), LogsPath = Path.Combine(_root, "logs") };
        var options = new SystemSettingsRuntimeOptions(); options.UpdateMultipart(new() { MinPartSizeBytes = 1, MaxPartSizeBytes = 10 });
        var sessions = new MultipartUploadSessionRepository(factory);
        var parts = new MultipartUploadPartRepository(factory);
        var multipart = new FileStorageMultipartService(sessions, parts, new Queue(), _limiter, options, paths,
            NullLogger<FileStorageMultipartService>.Instance, authorization, storedFiles);
        var init = await multipart.InitAsync(new InitMultipartUploadRequestDto
        { TenantId = first.File.TenantId, FileName = "alias.bin", FileSize = 5, PartSize = 5 }, ct);
        await multipart.UploadPartAsync(new UploadMultipartPartRequestDto
        { UploadId = init.UploadId, PartNumber = 1, ContentLength = 5, Content = new MemoryStream("hello"u8.ToArray()) }, ct);
        await multipart.CompleteAsync(new() { UploadId = init.UploadId }, ct);
        await new MultipartUploadBackgroundTaskProcessor(sessions, parts, files, paths,
            NullLogger<MultipartUploadBackgroundTaskProcessor>.Instance).MergePartsAsync(init.UploadId, ct);

        var status = await multipart.GetStatusAsync(init.UploadId, ct);
        var repeated = await multipart.CompleteAsync(new() { UploadId = init.UploadId }, ct);
        Assert.Equal(first.File.StoredFileId, status!.StoredFileId);
        Assert.Equal(stored!.PhysicalPath, status.RelativePath);
        Assert.Equal(stored.PhysicalPath, repeated.RelativePath);
        Assert.EndsWith(".txt", status.RelativePath);
        var expectedPath = Path.GetFullPath(Path.Combine(paths.DataPath, stored.PhysicalPath));
        Assert.Equal(expectedPath, status.PhysicalPath);
        Assert.Equal(expectedPath, repeated.PhysicalPath);
        Assert.True(File.Exists(status.PhysicalPath));
        Assert.Equal("hello", await File.ReadAllTextAsync(repeated.PhysicalPath, ct));
        Assert.Single(await new StorageCommitRepository(factory).GetAllStoredAsync(ct));
    }

    [Fact]
    public async Task CommitMetrics_CountLogicalPayloadDeduplicationAndActualReclamation()
    {
        var service = await ServiceAsync();
        var before = StorageTransferMetrics.GetSnapshot();
        var first = await service.SaveFileAsync(Request("hello"u8.ToArray()), TestContext.Current.CancellationToken);
        var second = await service.SaveFileAsync(Request("hello"u8.ToArray()), TestContext.Current.CancellationToken);
        Assert.True(first.Success);
        Assert.True(second.Success);
        var saved = StorageTransferMetrics.GetSnapshot();
        Assert.Equal(before.CommittedFiles + 2, saved.CommittedFiles);
        Assert.Equal(before.CommittedPayloadBytes + 10, saved.CommittedPayloadBytes);
        Assert.Equal(before.DeduplicatedFiles + 1, saved.DeduplicatedFiles);
        Assert.Equal(before.StagedBytes + 10, saved.StagedBytes);
        Assert.Equal(before.HashedBytes + 10, saved.HashedBytes);
        Assert.Equal(before.ActiveTemporaryFiles, saved.ActiveTemporaryFiles);
        Assert.Equal(before.ActiveTemporaryBytes, saved.ActiveTemporaryBytes);
        Assert.True(saved.CommitSeconds > before.CommitSeconds);
        await service.DeleteFileAsync(first.File!.FileGuid, TestContext.Current.CancellationToken);
        Assert.Equal(before.ReclaimedFiles, StorageTransferMetrics.GetSnapshot().ReclaimedFiles);
        await service.DeleteFileAsync(second.File!.FileGuid, TestContext.Current.CancellationToken);
        var removed = StorageTransferMetrics.GetSnapshot();
        Assert.Equal(before.ReclaimedFiles + 1, removed.ReclaimedFiles);
        Assert.Equal(before.ReclaimedBytes + 5, removed.ReclaimedBytes);
    }

    [Fact]
    public async Task FailedCommit_DoesNotCountSuccessfulPayloadAndReleasesTemporaryOwnership()
    {
        var service = await ServiceAsync();
        using (var connection = Open())
            await connection.ExecuteAsync("CREATE TRIGGER reject_commit BEFORE INSERT ON tenant_files BEGIN SELECT RAISE(ABORT,'injected failure'); END;");
        var before = StorageTransferMetrics.GetSnapshot();
        var result = await service.SaveFileAsync(Request("hello"u8.ToArray()), TestContext.Current.CancellationToken);
        Assert.False(result.Success);
        Assert.Equal(SaveFileStatus.StorageFailed, result.Status);
        var after = StorageTransferMetrics.GetSnapshot();
        Assert.Equal(before.FailedCommits + 1, after.FailedCommits);
        Assert.Equal(before.CommittedFiles, after.CommittedFiles);
        Assert.Equal(before.CommittedPayloadBytes, after.CommittedPayloadBytes);
        Assert.Equal(before.ActiveTemporaryFiles, after.ActiveTemporaryFiles);
        Assert.Equal(before.ActiveTemporaryBytes, after.ActiveTemporaryBytes);
    }

    private async Task<FileStorageService> ServiceAsync()
    {
        Directory.CreateDirectory(Path.Combine(_root, "data"));
        DapperTypeHandlers.Register();
        using (var connection = Open()) Assert.True(await new DbSchemaV1().ApplyAsync(connection, null, null, TestContext.Current.CancellationToken));
        var factory = new Factory(DatabasePath);
        var tenant = new Tenant { UserId = Guid.CreateVersion7(), ExternalTenantId = Guid.CreateVersion7(), Name = "Owner", IsActive = true };
        await new TenantRepository(factory).InsertAsync(tenant, TestContext.Current.CancellationToken);
        var accessor = new Accessor(new CurrentTenantContext { TenantId = tenant.Id, CanWrite = true, CanDelete = true, CanRead = true, IsAdmin = true });
        return new(new TenantFileRepository(factory), new StoredFileRepository(factory), accessor, new Authorization(accessor), new Queue(), _limiter,
            new ApplicationPaths { BasePath = _root, DataPath = Path.Combine(_root, "data"), TempPath = Path.Combine(_root, "temp"), LogsPath = Path.Combine(_root, "logs") },
            NullLogger<FileStorageService>.Instance, new StorageCommitRepository(factory));
    }
    private static SaveFileRequest Request(byte[] bytes) => new() { FileName = "file.txt", Content = new MemoryStream(bytes) };
    private SqliteConnection Open() { var connection = new SqliteConnection($"Data Source={DatabasePath};Pooling=False;Foreign Keys=True"); connection.Open(); return connection; }
    public async ValueTask DisposeAsync() { await _limiter.DisposeAsync(); if (Directory.Exists(_root)) Directory.Delete(_root, true); }
    private sealed class Factory(string path) : IDbConnectionFactory
    {
        public IDbConnection CreateConnection() => new SqliteConnection($"Data Source={path};Pooling=False;Foreign Keys=True");
    }
    private sealed class Accessor(CurrentTenantContext current) : ICurrentTenantAccessor
    {
        public CurrentTenantContext? Current { get; set; } = current;
        public CurrentTenantContext GetRequired() => Current!;
    }
    private sealed class Authorization(Accessor accessor) : ITenantAuthorizationService
    {
        public CurrentTenantContext GetRequiredCurrentTenant() => accessor.GetRequired();
        public void DemandAuthenticated() { }
        public void DemandAdmin() { }
        public void DemandPermission(TenantPermission permission) { }
        public Task DemandAdminOrSameTenantAsync(Guid tenantId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DemandAdminOrSameTenantGuidAsync(Guid tenantGuid, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
    private sealed class Queue : IFileStorageBackgroundTaskQueue
    {
        public ValueTask QueueAsync(FileStorageBackgroundTask task, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask<FileStorageBackgroundTask> DequeueAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<bool> ExistTaskAsync(FileStorageBackgroundTaskType type, Guid? tenantId, Guid? valueId, CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
    }
}
