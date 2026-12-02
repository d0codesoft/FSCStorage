using Dapper;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using scp.filestorage.Common;
using scp.filestorage.Data.Handlers;
using scp.filestorage.Data.Repositories;
using scp.filestorage.Services;
using SCP.StorageFSC.Data;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Security;
using SCP.StorageFSC.Services;
using System.Collections.Concurrent;
using System.Data;
using System.Security.Cryptography;

namespace SCP.StorageFSC.Tests;

/// <summary>Exercises production staging, publication, SQLite transactions, downloads and recovery together.</summary>
public sealed class StoragePipelineIntegrationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ConcurrentFirstSeenIdenticalUploads_ProduceOnePhysicalObjectAndSixReadableTenantLinks()
    {
        await using var fixture = new Fixture();
        await fixture.InitializeAsync();
        var bytes = Payload(512 * 1024);
        var expectedHash = Convert.ToHexString(SHA256.HashData(bytes));
        var service = fixture.Service();
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(index => Task.Run(async () =>
        {
            using var source = new MemoryStream(bytes, writable: false);
            return await service.SaveFileAsync(new() { FileName = $"copy-{index}.bin", Content = source }, Token);
        }, Token)));

        Assert.All(results, result => Assert.True(result.Success));
        Assert.Equal(6, results.Select(result => result.File!.FileGuid).Distinct().Count());
        var stored = Assert.Single(await fixture.Commits.GetAllStoredAsync(Token));
        Assert.Equal(6, stored.ReferenceCount);
        Assert.Equal(expectedHash, stored.Sha256);
        Assert.Equal(6, await fixture.CountRowsAsync("tenant_files"));
        Assert.Single(Directory.GetFiles(fixture.Paths.DataPath, "*", SearchOption.AllDirectories));
        foreach (var result in results)
        {
            await using var opened = await service.OpenReadAsync(result.File!.FileGuid, Token);
            Assert.NotNull(opened);
            using var hash = SHA256.Create();
            Assert.Equal(expectedHash, Convert.ToHexString(await hash.ComputeHashAsync(opened.Content, Token)));
            Assert.Equal(bytes.LongLength, opened.File.FileSize);
        }
        Assert.Equal(0, fixture.Limiter.GetSnapshot().Upload.ActiveTransfers);
        Assert.Equal(0, fixture.Limiter.GetSnapshot().Download.ActiveTransfers);
        Assert.Empty(Directory.GetFiles(fixture.Paths.TempPath, "*.stage", SearchOption.AllDirectories));
        await fixture.AssertForeignKeysAsync();
    }

    [Fact]
    public async Task ExternalKeySameAndDifferentContent_PreservesLogicalGuidAndExactReferencesAcrossRecovery()
    {
        await using var fixture = new Fixture();
        await fixture.InitializeAsync();
        var service = fixture.Service();
        var original = "original contents"u8.ToArray();
        var replacement = "replacement contents"u8.ToArray();
        var first = await fixture.SaveAsync(service, original, "document");
        var same = await fixture.SaveAsync(service, original, "document");
        Assert.Equal(first.File!.FileGuid, same.File!.FileGuid);
        Assert.Equal(1, Assert.Single(await fixture.Commits.GetAllStoredAsync(Token)).ReferenceCount);

        var changed = await fixture.SaveAsync(service, replacement, "document");
        Assert.Equal(first.File.FileGuid, changed.File!.FileGuid);
        Assert.Equal(1, await fixture.CountRowsAsync("tenant_files"));
        var rows = await fixture.Commits.GetAllStoredAsync(Token);
        Assert.Equal(2, rows.Count);
        var old = Assert.Single(rows, row => row.Id == first.File.StoredFileId);
        var current = Assert.Single(rows, row => row.Id == changed.File.StoredFileId);
        Assert.Equal(0, old.ReferenceCount);
        Assert.Equal(1, current.ReferenceCount);
        Assert.False(File.Exists(fixture.FullPath(old)));
        Assert.True(old.IsDeleted);

        var recovered = await fixture.Recovery().RecoverAsync(startup: false, Token);
        Assert.Equal(0, recovered.Failures);
        Assert.False(File.Exists(fixture.FullPath(old)));
        Assert.True((await fixture.Commits.FindBySha256Async(old.Sha256, Token))!.IsDeleted);
        Assert.Equal(replacement, await File.ReadAllBytesAsync(fixture.FullPath(current), Token));
        await using var download = await service.OpenReadAsync(first.File.FileGuid, Token);
        Assert.NotNull(download);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(replacement)),
            Convert.ToHexString(await SHA256.HashDataAsync(download.Content, Token)));
        await fixture.AssertForeignKeysAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CommitFailureAfterPhysicalPublication_LeavesNoMetadataAndRecoverableOrphan(bool sqliteFailure)
    {
        await using var fixture = new Fixture();
        await fixture.InitializeAsync();
        if (sqliteFailure)
        {
            using var connection = fixture.Open();
            await connection.ExecuteAsync(new CommandDefinition("CREATE TRIGGER reject_pipeline_link BEFORE INSERT ON tenant_files BEGIN SELECT RAISE(ABORT,'injected pipeline failure'); END;", cancellationToken: Token));
        }
        var rejecting = new RejectingCommitRepository(fixture.Commits, fixture.Paths);
        var service = fixture.Service(sqliteFailure ? fixture.Commits : rejecting);
        var bytes = "publication precedes the database commit"u8.ToArray();
        using var source = new MemoryStream(bytes, writable: false);
        var result = await service.SaveFileAsync(new() { FileName = "failed.bin", Content = source }, Token);

        Assert.False(result.Success);
        Assert.Equal(SaveFileStatus.StorageFailed, result.Status);
        Assert.Empty(await fixture.Commits.GetAllStoredAsync(Token));
        Assert.Equal(0, await fixture.CountRowsAsync("stored_files"));
        Assert.Equal(0, await fixture.CountRowsAsync("tenant_files"));
        var physical = Assert.Single(Directory.GetFiles(fixture.Paths.DataPath, "*", SearchOption.AllDirectories));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(physical, Token));
        if (!sqliteFailure) Assert.Equal(Path.GetFullPath(physical), Path.GetFullPath(rejecting.PublishedPath!));
        Assert.Empty(Directory.GetFiles(fixture.Paths.TempPath, "*.stage", SearchOption.AllDirectories));

        File.SetLastWriteTimeUtc(physical, DateTime.UtcNow.AddHours(-25));
        var recovery = await fixture.Recovery().RecoverAsync(startup: false, Token);
        Assert.Equal(1, recovery.ReclaimedFiles);
        Assert.False(File.Exists(physical));
        await fixture.AssertForeignKeysAsync();
    }

    [Fact]
    public async Task Recovery_ReclaimsOnlyAgedUnregisteredManagedContentAndPreservesActiveOrRecentFiles()
    {
        await using var fixture = new Fixture();
        await fixture.InitializeAsync();
        var saved = await fixture.SaveAsync(fixture.Service(), "registered active content"u8.ToArray());
        var active = Assert.Single(await fixture.Commits.GetAllStoredAsync(Token));
        File.SetLastWriteTimeUtc(fixture.FullPath(active), DateTime.UtcNow.AddHours(-72));
        var aged = await fixture.WriteManagedAsync("aged orphan"u8.ToArray(), TimeSpan.FromHours(25));
        var recent = await fixture.WriteManagedAsync("recent interrupted publication"u8.ToArray(), TimeSpan.FromHours(1));
        var sentinel = Path.Combine(fixture.Paths.DataPath, "keep.txt");
        await File.WriteAllTextAsync(sentinel, "unmanaged", Token);
        File.SetLastWriteTimeUtc(sentinel, DateTime.UtcNow.AddHours(-72));
        var nonmanaged = Path.Combine(fixture.Paths.DataPath, "unmanaged", "directory", new string('A', 64) + ".bin");
        Directory.CreateDirectory(Path.GetDirectoryName(nonmanaged)!);
        await File.WriteAllTextAsync(nonmanaged, "unmanaged hash-shaped filename", Token);
        File.SetLastWriteTimeUtc(nonmanaged, DateTime.UtcNow.AddHours(-72));

        var result = await fixture.Recovery().RecoverAsync(startup: false, Token);

        Assert.Equal(1, result.ReclaimedFiles);
        Assert.Equal(0, result.Failures);
        Assert.False(File.Exists(aged));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(fixture.FullPath(active)));
        Assert.Equal("unmanaged", await File.ReadAllTextAsync(sentinel, Token));
        Assert.Equal("unmanaged hash-shaped filename", await File.ReadAllTextAsync(nonmanaged, Token));
        Assert.Equal(1, (await fixture.Commits.FindBySha256Async(active.Sha256, Token))!.ReferenceCount);
        await using var opened = await fixture.Service().OpenReadAsync(saved.File!.FileGuid, Token);
        Assert.NotNull(opened);
        Assert.Equal(active.Sha256, Convert.ToHexString(await SHA256.HashDataAsync(opened.Content, Token)));
    }

    [Fact]
    public async Task StartupRecovery_ReclaimsOnlyOwnedStagingAndLegacyTemporaryNames()
    {
        await using var fixture = new Fixture();
        await fixture.InitializeAsync();
        var stageRoot = Path.Combine(fixture.Paths.TempPath, "staging");
        var httpRoot = Path.Combine(fixture.Paths.TempPath, "http-staging");
        Directory.CreateDirectory(stageRoot);
        Directory.CreateDirectory(httpRoot);
        var deleted = new[]
        {
            Path.Combine(stageRoot, $"{Guid.CreateVersion7():N}.stage"),
            Path.Combine(httpRoot, $"{Guid.CreateVersion7():N}.upload"),
            Path.Combine(fixture.Paths.DataPath, $".tmp_{Guid.CreateVersion7():N}"),
            Path.Combine(fixture.Paths.TempPath, $"{Guid.CreateVersion7():N}.merged")
        };
        var retained = new[]
        {
            Path.Combine(stageRoot, "unrelated.stage"), Path.Combine(httpRoot, "unrelated.upload"),
            Path.Combine(fixture.Paths.DataPath, ".tmp_keep"), Path.Combine(fixture.Paths.TempPath, "keep.merged")
        };
        foreach (var path in deleted.Concat(retained)) await File.WriteAllTextAsync(path, "sentinel", Token);

        var result = await fixture.Recovery().RecoverAsync(startup: true, Token);

        Assert.Equal(4, result.ReclaimedFiles);
        Assert.Equal(0, result.Failures);
        Assert.All(deleted, path => Assert.False(File.Exists(path)));
        foreach (var path in retained) Assert.Equal("sentinel", await File.ReadAllTextAsync(path, Token));
    }

    [Fact]
    public async Task StartupRecovery_ReclaimsFreshPrivatePublicationSiblingAndPreservesUnrelatedFiles()
    {
        await using var fixture = new Fixture();
        await fixture.InitializeAsync();
        var directory = Path.Combine(fixture.Paths.DataPath, "ab", "cd");
        Directory.CreateDirectory(directory);
        var interrupted = Path.Combine(directory, $".publish-{Guid.CreateVersion7():N}.tmp");
        var unrelated = Path.Combine(directory, ".publish-keep.tmp");
        await File.WriteAllTextAsync(interrupted, "interrupted private copy", Token);
        await File.WriteAllTextAsync(unrelated, "keep", Token);

        var recovered = await fixture.Recovery().RecoverAsync(startup: true, Token);

        Assert.Equal(1, recovered.ReclaimedFiles);
        Assert.Equal(0, recovered.Failures);
        Assert.False(File.Exists(interrupted));
        Assert.Equal("keep", await File.ReadAllTextAsync(unrelated, Token));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("short")]
    [InlineData("long")]
    public async Task VerifiedDedupUpload_RepairsMissingOrWrongSizedPhysicalContent(string failure)
    {
        await using var fixture = new Fixture();
        await fixture.InitializeAsync();
        var service = fixture.Service();
        var bytes = Payload(8192);
        var original = await fixture.SaveAsync(service, bytes);
        var stored = Assert.Single(await fixture.Commits.GetAllStoredAsync(Token));
        var physical = fixture.FullPath(stored);
        if (failure == "missing") File.Delete(physical);
        else await File.WriteAllBytesAsync(physical, new byte[failure == "short" ? 3 : bytes.Length + 1], Token);

        var repaired = await fixture.SaveAsync(service, bytes);

        Assert.Equal(original.File!.StoredFileId, repaired.File!.StoredFileId);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(physical, Token));
        Assert.Equal(2, Assert.Single(await fixture.Commits.GetAllStoredAsync(Token)).ReferenceCount);
        Assert.Equal(2, await fixture.CountRowsAsync("tenant_files"));
        await using var opened = await service.OpenReadAsync(repaired.File.FileGuid, Token);
        Assert.NotNull(opened);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), Convert.ToHexString(await SHA256.HashDataAsync(opened.Content, Token)));
        await fixture.AssertForeignKeysAsync();
    }

    private static byte[] Payload(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, 2 * 1024 * 1024);
        var bytes = new byte[length];
        for (var index = 0; index < length; index++) bytes[index] = (byte)(index % 251);
        return bytes;
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "fsc-storage-pipeline", Guid.NewGuid().ToString("N"));
        private readonly HttpContextAccessor _http;
        private readonly CurrentTenantAccessor _current;
        private readonly Tenant _tenant = new() { UserId = Guid.CreateVersion7(), ExternalTenantId = Guid.CreateVersion7(), Name = "Pipeline tenant", IsActive = true };
        internal ApplicationPaths Paths { get; }
        internal Factory Connections { get; }
        internal StorageCommitRepository Commits { get; }
        internal FileTransferLimiter Limiter { get; } = new(64, 64, long.MaxValue, long.MaxValue);
        private readonly Queue _queue = new();

        internal Fixture()
        {
            Directory.CreateDirectory(_root);
            Paths = new() { BasePath = _root, DataPath = Path.Combine(_root, "data"), TempPath = Path.Combine(_root, "temp"), LogsPath = Path.Combine(_root, "logs") };
            Directory.CreateDirectory(Paths.DataPath);
            Directory.CreateDirectory(Paths.TempPath);
            Connections = new(Path.Combine(_root, "pipeline.db"));
            Commits = new(Connections);
            _http = new() { HttpContext = new DefaultHttpContext() };
            _http.HttpContext.Items[TenantContextConstants.CurrentTenantContextItemName] = new CurrentTenantContext
            {
                TenantId = _tenant.Id, TenantGuid = _tenant.ExternalTenantId,
                CanRead = true, CanWrite = true, CanDelete = true
            };
            _current = new(_http);
        }

        internal async Task InitializeAsync()
        {
            DapperTypeHandlers.Register();
            var initializer = new DbInitializer(Connections, NullLogger<DbInitializer>.Instance);
            await initializer.InitializeAsync(Token);
            await initializer.InitializeDefaultValuesAsync(Token);
            Assert.True(await new TenantRepository(Connections).InsertAsync(_tenant, Token));
        }

        internal FileStorageService Service(IStorageCommitRepository? commits = null) => new(
            new TenantFileRepository(Connections), new StoredFileRepository(Connections), _current,
            new TenantAuthorizationService(_current, new TenantRepository(Connections)), _queue, Limiter, Paths,
            NullLogger<FileStorageService>.Instance, commits ?? Commits);

        internal StorageRecoveryService Recovery()
        {
            var sessions = new MultipartUploadSessionRepository(Connections);
            var parts = new MultipartUploadPartRepository(Connections);
            var expiration = new MultipartUploadExpirationService(sessions, parts, Paths, NullLogger<MultipartUploadExpirationService>.Instance);
            return new(Commits, sessions, parts, expiration, Paths, new StorageRecoveryState(), NullLogger<StorageRecoveryService>.Instance);
        }

        internal async Task<SaveFileResult> SaveAsync(FileStorageService service, byte[] bytes, string? externalKey = null)
        {
            using var source = new MemoryStream(bytes, writable: false);
            var result = await service.SaveFileAsync(new() { FileName = "content.bin", ExternalKey = externalKey, Content = source }, Token);
            Assert.True(result.Success);
            return result;
        }

        internal string FullPath(StoredFile file) => Path.Combine(Paths.DataPath, file.PhysicalPath);
        internal SqliteConnection Open() { var connection = (SqliteConnection)Connections.CreateConnection(); connection.Open(); return connection; }
        internal async Task<int> CountRowsAsync(string table)
        {
            var sql = table switch { "stored_files" => "SELECT COUNT(*) FROM stored_files;", "tenant_files" => "SELECT COUNT(*) FROM tenant_files;", _ => throw new ArgumentOutOfRangeException(nameof(table)) };
            using var connection = Open();
            return await connection.ExecuteScalarAsync<int>(new CommandDefinition(sql, cancellationToken: Token));
        }
        internal async Task AssertForeignKeysAsync()
        {
            using var connection = Open();
            Assert.Empty(await connection.QueryAsync(new CommandDefinition("PRAGMA foreign_key_check;", cancellationToken: Token)));
        }
        internal async Task<string> WriteManagedAsync(byte[] bytes, TimeSpan age)
        {
            var path = Path.Combine(Paths.DataPath, FileStoragePathBuilder.BuildStorageRelativePath(Convert.ToHexString(SHA256.HashData(bytes)), "orphan.bin"));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, bytes, Token);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow - age);
            return path;
        }
        public async ValueTask DisposeAsync()
        {
            await Limiter.DisposeAsync();
            _http.HttpContext = null;
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class Factory(string path) : IDbConnectionFactory
    {
        public IDbConnection CreateConnection() => new SqliteConnection($"Data Source={path};Pooling=False;Foreign Keys=True;Default Timeout=30");
    }
    private sealed class Queue : IFileStorageBackgroundTaskQueue
    {
        private readonly ConcurrentQueue<FileStorageBackgroundTask> _items = new();
        public ValueTask QueueAsync(FileStorageBackgroundTask task, CancellationToken cancellationToken = default) { _items.Enqueue(task); return ValueTask.CompletedTask; }
        public ValueTask<FileStorageBackgroundTask> DequeueAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<bool> ExistTaskAsync(FileStorageBackgroundTaskType type, Guid? tenantId, Guid? valueId, CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
    }
    private sealed class RejectingCommitRepository(IStorageCommitRepository inner, ApplicationPaths paths) : IStorageCommitRepository
    {
        internal string? PublishedPath { get; private set; }
        public Task<StoredFile?> FindBySha256Async(string sha256, CancellationToken cancellationToken = default) => inner.FindBySha256Async(sha256, cancellationToken);
        public Task<StorageCommitResult> CommitAsync(StoredFile candidate, TenantFile? link, Guid? multipartUploadId, CancellationToken cancellationToken = default)
        {
            PublishedPath = Path.Combine(paths.DataPath, candidate.PhysicalPath);
            Assert.True(File.Exists(PublishedPath));
            return Task.FromException<StorageCommitResult>(new IOException("Injected commit failure after physical publication."));
        }
        public Task<StoredFile?> DeleteTenantFileAsync(Guid tenantId, Guid fileGuid, CancellationToken cancellationToken = default) => inner.DeleteTenantFileAsync(tenantId, fileGuid, cancellationToken);
        public Task<StoredFile?> MarkOrphanDeletedAsync(Guid storedId, CancellationToken cancellationToken = default) => inner.MarkOrphanDeletedAsync(storedId, cancellationToken);
        public Task<IReadOnlyList<StoredFile>> GetAllStoredAsync(CancellationToken cancellationToken = default) => inner.GetAllStoredAsync(cancellationToken);
    }
}
