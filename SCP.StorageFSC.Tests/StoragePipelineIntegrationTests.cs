// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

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
    /// <summary>
    /// Gets the xUnit cancellation token for the current test case.
    /// </summary>
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// Verifies that concurrent first uploads of identical content publish one physical object and all six links can be downloaded.
    /// </summary>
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

    /// <summary>
    /// Verifies that repeating or replacing content at one external key preserves its logical GUID and the correct references after recovery.
    /// </summary>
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

    /// <summary>
    /// Verifies that a failed metadata commit after publication leaves no persisted file link and that recovery can reclaim the orphaned object.
    /// </summary>
    /// <param name="sqliteFailure">Whether to simulate the commit failure in SQLite.</param>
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

    /// <summary>
    /// Verifies that recovery targets aged, unregistered managed objects and protects referenced and recent content.
    /// </summary>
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

    /// <summary>
    /// Verifies that startup removes known staging artifacts while leaving unrelated temporary names untouched.
    /// </summary>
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

    /// <summary>
    /// Verifies that even a newly created abandoned publication sibling is eligible for startup cleanup without affecting unrelated files.
    /// </summary>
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

    /// <summary>
    /// Verifies that reuploading matching content repairs an absent or wrong-sized stored object.
    /// </summary>
    /// <param name="failure">Condition to simulate on the existing physical object before reupload.</param>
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

    /// <summary>
    /// Builds repeatable file content for concurrent publication and recovery scenarios.
    /// </summary>
    /// <param name="length">Requested byte count from zero through two mebibytes.</param>
    /// <returns>Byte array of the requested length.</returns>
    /// <exception cref="ArgumentOutOfRangeException">When the requested length is negative or exceeds two mebibytes.</exception>
    private static byte[] Payload(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, 2 * 1024 * 1024);
        var bytes = new byte[length];
        for (var index = 0; index < length; index++) bytes[index] = (byte)(index % 251);
        return bytes;
    }

    /// <summary>
    /// Owns a temporary filesystem and SQLite database wired to production storage services for integration tests.
    /// </summary>
    private sealed class Fixture : IAsyncDisposable
    {
        /// <summary>
        /// Unique temporary directory containing files created by this test fixture.
        /// </summary>
        private readonly string _root = Path.Combine(Path.GetTempPath(), "fsc-storage-pipeline", Guid.NewGuid().ToString("N"));
        /// <summary>
        /// HTTP context accessor used to set up a tenant request for real storage operations.
        /// </summary>
        private readonly HttpContextAccessor _http;
        /// <summary>
        /// Tenant accessor used by the storage service to resolve the fixture request.
        /// </summary>
        private readonly CurrentTenantAccessor _current;
        /// <summary>
        /// Active tenant seeded into the integration database and associated with test requests.
        /// </summary>
        private readonly Tenant _tenant = new() { UserId = Guid.CreateVersion7(), ExternalTenantId = Guid.CreateVersion7(), Name = "Pipeline tenant", IsActive = true };
        /// <summary>
        /// Gets the integration fixture's temporary storage, staging, and other application paths.
        /// </summary>
        internal ApplicationPaths Paths { get; }
        /// <summary>
        /// Gets the connection factory for the integration database.
        /// </summary>
        internal Factory Connections { get; }
        /// <summary>
        /// Gets the production commit repository attached to the integration database.
        /// </summary>
        internal StorageCommitRepository Commits { get; }
        /// <summary>
        /// Gets the transfer limiter used by the integration service.
        /// </summary>
        internal FileTransferLimiter Limiter { get; } = new(64, 64, long.MaxValue, long.MaxValue);
        /// <summary>
        /// Captures the integration service's background work without starting a hosted worker.
        /// </summary>
        private readonly Queue _queue = new();

        /// <summary>
        /// Creates the isolated storage and database paths and builds the integration services around the fixture tenant.
        /// </summary>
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

        /// <summary>
        /// Applies the application schema, persists the active tenant, and configures the integration request context.
        /// </summary>
        internal async Task InitializeAsync()
        {
            DapperTypeHandlers.Register();
            var initializer = new DbInitializer(Connections, NullLogger<DbInitializer>.Instance);
            await initializer.InitializeAsync(Token);
            await initializer.InitializeDefaultValuesAsync(Token);
            Assert.True(await new TenantRepository(Connections).InsertAsync(_tenant, Token));
        }

        /// <summary>
        /// Builds a production storage service for the fixture and allows a custom commit repository for injected failures.
        /// </summary>
        /// <param name="commits">Commit repository to use, or null to use the real fixture repository.</param>
        /// <returns>Storage service wired to the fixture filesystem and database.</returns>
        internal FileStorageService Service(IStorageCommitRepository? commits = null) => new(
            new TenantFileRepository(Connections), new StoredFileRepository(Connections), _current,
            new TenantAuthorizationService(_current, new TenantRepository(Connections)), _queue, Limiter, Paths,
            NullLogger<FileStorageService>.Instance, commits ?? Commits);

        /// <summary>
        /// Wires the recovery service to the fixture repositories and storage paths.
        /// </summary>
        /// <returns>Service ready to run a recovery pass for the isolated repository.</returns>
        internal StorageRecoveryService Recovery()
        {
            var sessions = new MultipartUploadSessionRepository(Connections);
            var parts = new MultipartUploadPartRepository(Connections);
            var expiration = new MultipartUploadExpirationService(sessions, parts, Paths, NullLogger<MultipartUploadExpirationService>.Instance);
            return new(Commits, sessions, parts, expiration, Paths, new StorageRecoveryState(), NullLogger<StorageRecoveryService>.Instance);
        }

        /// <summary>
        /// Saves fixture content using the real file storage service and checks that a file is returned.
        /// </summary>
        /// <param name="service">Storage service used to commit the file.</param>
        /// <param name="bytes">Payload persisted by the test.</param>
        /// <param name="externalKey">Optional tenant key used to replace an existing link.</param>
        /// <returns>Saved file information from the service.</returns>
        internal async Task<SaveFileResult> SaveAsync(FileStorageService service, byte[] bytes, string? externalKey = null)
        {
            using var source = new MemoryStream(bytes, writable: false);
            var result = await service.SaveFileAsync(new() { FileName = "content.bin", ExternalKey = externalKey, Content = source }, Token);
            Assert.True(result.Success);
            return result;
        }

        /// <summary>
        /// Resolves a stored object's relative location under the integration fixture's data directory.
        /// </summary>
        /// <param name="file">Stored object whose path is resolved.</param>
        /// <returns>Absolute path used for filesystem assertions.</returns>
        internal string FullPath(StoredFile file) => Path.Combine(Paths.DataPath, file.PhysicalPath);
        /// <summary>
        /// Opens a SQLite connection to the current test fixture.
        /// </summary>
        /// <returns>An open database connection that the caller must dispose.</returns>
        internal SqliteConnection Open() { var connection = (SqliteConnection)Connections.CreateConnection(); connection.Open(); return connection; }
        /// <summary>
        /// Counts records in either managed-content or tenant-link metadata.
        /// </summary>
        /// <param name="table">Name of the stored_files or tenant_files table.</param>
        /// <returns>Number of rows currently stored in the selected table.</returns>
        /// <exception cref="ArgumentOutOfRangeException">When the requested table is outside the supported pair.</exception>
        internal async Task<int> CountRowsAsync(string table)
        {
            var sql = table switch { "stored_files" => "SELECT COUNT(*) FROM stored_files;", "tenant_files" => "SELECT COUNT(*) FROM tenant_files;", _ => throw new ArgumentOutOfRangeException(nameof(table)) };
            using var connection = Open();
            return await connection.ExecuteScalarAsync<int>(new CommandDefinition(sql, cancellationToken: Token));
        }
        /// <summary>
        /// Runs SQLite's foreign key check and requires it to return no violations.
        /// </summary>
        internal async Task AssertForeignKeysAsync()
        {
            using var connection = Open();
            Assert.Empty(await connection.QueryAsync(new CommandDefinition("PRAGMA foreign_key_check;", cancellationToken: Token)));
        }
        /// <summary>
        /// Writes unregistered managed content with a chosen file age for recovery eligibility checks.
        /// </summary>
        /// <param name="bytes">File bytes used to compute its managed path.</param>
        /// <param name="age">Age to assign through the file's modification time.</param>
        /// <returns>Absolute path of the written object.</returns>
        internal async Task<string> WriteManagedAsync(byte[] bytes, TimeSpan age)
        {
            var path = Path.Combine(Paths.DataPath, FileStoragePathBuilder.BuildStorageRelativePath(Convert.ToHexString(SHA256.HashData(bytes)), "orphan.bin"));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, bytes, Token);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow - age);
            return path;
        }
        /// <summary>
        /// Releases the fixture's transfer resources and removes its temporary files.
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            await Limiter.DisposeAsync();
            _http.HttpContext = null;
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
    }

    /// <summary>
    /// Creates connections to the integration fixture's SQLite database.
    /// </summary>
    /// <param name="path">Database file path.</param>
    private sealed class Factory(string path) : IDbConnectionFactory
    {
        /// <summary>
        /// Creates a SQLite connection configured for the fixture database.
        /// </summary>
        /// <returns>An unopened connection for the caller to manage.</returns>
        public IDbConnection CreateConnection() => new SqliteConnection($"Data Source={path};Pooling=False;Foreign Keys=True;Default Timeout=30");
    }
    /// <summary>
    /// Lets pipeline integration tests use storage services without starting the hosted background processors.
    /// </summary>
    private sealed class Queue : IFileStorageBackgroundTaskQueue
    {
        /// <summary>
        /// Fixture collection of queued storage work.
        /// </summary>
        private readonly ConcurrentQueue<FileStorageBackgroundTask> _items = new();
        /// <summary>
        /// Records scheduled work in the integration fixture's queue.
        /// </summary>
        /// <param name="task">Task requested by the caller.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        public ValueTask QueueAsync(FileStorageBackgroundTask task, CancellationToken cancellationToken = default) { _items.Enqueue(task); return ValueTask.CompletedTask; }
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public ValueTask<FileStorageBackgroundTask> DequeueAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        /// <summary>
        /// Reports no scheduled task without evaluating the supplied search criteria.
        /// </summary>
        /// <param name="type">Background task type to search for.</param>
        /// <param name="tenantId">Internal tenant ID to match.</param>
        /// <param name="valueId">Optional work item ID used to narrow the match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>False for all requests in this fixture.</returns>
        public ValueTask<bool> ExistTaskAsync(FileStorageBackgroundTaskType type, Guid? tenantId, Guid? valueId, CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
    }
    /// <summary>
    /// Records the published file and fails metadata commits so integration tests can verify orphan recovery.
    /// </summary>
    /// <param name="inner">Repository used for unaffected storage operations.</param>
    /// <param name="paths">Paths used to locate the physical file that was already published.</param>
    private sealed class RejectingCommitRepository(IStorageCommitRepository inner, ApplicationPaths paths) : IStorageCommitRepository
    {
        /// <summary>
        /// Gets the absolute path of the published object seen before the injected metadata commit failure.
        /// </summary>
        internal string? PublishedPath { get; private set; }
        /// <summary>
        /// Passes deduplication lookup through to the real commit repository.
        /// </summary>
        /// <param name="sha256">SHA-256 fingerprint to match.</param>
        /// <param name="cancellationToken">Cancellation token forwarded to the wrapped repository.</param>
        /// <returns>Stored metadata for matching content, or null when absent.</returns>
        public Task<StoredFile?> FindBySha256Async(string sha256, CancellationToken cancellationToken = default) => inner.FindBySha256Async(sha256, cancellationToken);
        /// <summary>
        /// Confirms that the candidate content reached its final path, then injects a metadata commit failure.
        /// </summary>
        /// <param name="candidate">Candidate object metadata offered to the commit.</param>
        /// <param name="link">Tenant link requested by the caller and unused by the rejecting repository.</param>
        /// <param name="multipartUploadId">Optional upload ID supplied by the caller and unused by the rejecting repository.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the rejecting repository.</param>
        /// <returns>A faulted operation that reports the injected I/O failure.</returns>
        /// <exception cref="IOException">Reported by the returned task after the publication assertion succeeds.</exception>
        public Task<StorageCommitResult> CommitAsync(StoredFile candidate, TenantFile? link, Guid? multipartUploadId, CancellationToken cancellationToken = default)
        {
            PublishedPath = Path.Combine(paths.DataPath, candidate.PhysicalPath);
            Assert.True(File.Exists(PublishedPath));
            return Task.FromException<StorageCommitResult>(new IOException("Injected commit failure after physical publication."));
        }
        /// <summary>
        /// Passes deletion of an active tenant link through to the real repository.
        /// </summary>
        /// <param name="tenantId">Internal tenant ID to match.</param>
        /// <param name="fileGuid">Public file ID to match.</param>
        /// <param name="cancellationToken">Cancellation token forwarded to the wrapped repository.</param>
        /// <returns>Stored object returned by the real repository, or null when none is returned.</returns>
        public Task<StoredFile?> DeleteTenantFileAsync(Guid tenantId, Guid fileGuid, CancellationToken cancellationToken = default) => inner.DeleteTenantFileAsync(tenantId, fileGuid, cancellationToken);
        /// <summary>
        /// Delegates orphan disposition to the real repository.
        /// </summary>
        /// <param name="storedId">Internal ID of the stored physical object.</param>
        /// <param name="cancellationToken">Cancellation token forwarded to the wrapped repository.</param>
        /// <returns>Marked stored object, or null if the real repository does not mark one.</returns>
        public Task<StoredFile?> MarkOrphanDeletedAsync(Guid storedId, CancellationToken cancellationToken = default) => inner.MarkOrphanDeletedAsync(storedId, cancellationToken);
        /// <summary>
        /// Passes stored metadata enumeration through to the real repository.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token forwarded to the wrapped repository.</param>
        /// <returns>Stored file records returned by the real repository.</returns>
        public Task<IReadOnlyList<StoredFile>> GetAllStoredAsync(CancellationToken cancellationToken = default) => inner.GetAllStoredAsync(cancellationToken);
    }
}
