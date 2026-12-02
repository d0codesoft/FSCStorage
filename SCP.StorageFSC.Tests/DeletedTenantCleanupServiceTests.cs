// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using scp.filestorage.Common;
using scp.filestorage.Data.Handlers;
using SCP.StorageFSC.Data;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.Data.Schema;
using SCP.StorageFSC.Services;
using System.Data;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises physical cleanup, tombstone retention, and retry behavior for deleted tenant data.
/// </summary>
public sealed class DeletedTenantCleanupServiceTests : IDisposable
{
    /// <summary>
    /// Unique temporary directory containing files created by this test fixture.
    /// </summary>
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fsc-orphan-removal", Guid.NewGuid().ToString("N"));
    /// <summary>
    /// Gets whether Windows-specific assertions should run on the current host.
    /// </summary>
    public static bool IsWindows => OperatingSystem.IsWindows();
    /// <summary>
    /// Gets the path of this fixture's SQLite database.
    /// </summary>
    private string DatabasePath => Path.Combine(_root, "storage.db");
    /// <summary>
    /// Gets the application directories isolated under the fixture's temporary root.
    /// </summary>
    private ApplicationPaths Paths => new() { BasePath = _root, DataPath = Path.Combine(_root, "data"), TempPath = Path.Combine(_root, "temp"), LogsPath = Path.Combine(_root, "logs") };

    /// <summary>
    /// Verifies that successful orphan cleanup removes content, preserves its tombstone, and completes the tenant cleanup marker.
    /// </summary>
    [Fact]
    public async Task Cleanup_DeletesPhysicalOrphanRetainsTombstoneAndCompletesMarker()
    {
        var file = await InitializeAsync(createFile: true);
        var result = await Service().CleanupAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, result.DeletedFileCount);
        Assert.Equal(1, result.CleanedTenantCount);
        Assert.False(File.Exists(PhysicalPath(file)));
        Assert.True((await Repository().FindBySha256Async(file.Sha256, TestContext.Current.CancellationToken))!.IsDeleted);
        Assert.Empty(await Markers().GetPendingCleanupAsync(TestContext.Current.CancellationToken));
        Assert.False(await StorageObjectRemoval.TryRemoveAsync(file, Repository(), Paths, NullLogger.Instance, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that cleanup does not report a physical deletion when the target content is already absent.
    /// </summary>
    [Fact]
    public async Task Cleanup_MissingPhysicalContentIsNotCountedAsADeletion()
    {
        var file = await InitializeAsync(createFile: false);
        var result = await Service().CleanupAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, result.DeletedFileCount);
        Assert.Equal(1, result.CleanedTenantCount);
        Assert.True((await Repository().FindBySha256Async(file.Sha256, TestContext.Current.CancellationToken))!.IsDeleted);
    }

    /// <summary>
    /// Verifies that a locked orphan leaves its cleanup pending so a subsequent pass can remove the content.
    /// </summary>
    [Fact(SkipUnless = nameof(IsWindows), Skip = "Windows sharing rules are required to deny deleting an open file.")]
    public async Task Cleanup_LockedOrphanRetainsMarkerAndRetriesTombstone()
    {
        var file = await InitializeAsync(createFile: true);
        using (var lockedFile = new FileStream(PhysicalPath(file), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var failed = await Service().CleanupAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0, failed.DeletedFileCount);
            Assert.Equal(0, failed.CleanedTenantCount);
            Assert.Single(await Markers().GetPendingCleanupAsync(TestContext.Current.CancellationToken));
            Assert.True((await Repository().FindBySha256Async(file.Sha256, TestContext.Current.CancellationToken))!.IsDeleted);
        }
        var retried = await Service().CleanupAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, retried.DeletedFileCount);
        Assert.Equal(1, retried.CleanedTenantCount);
    }

    /// <summary>
    /// Verifies that orphan removal acquires the publication gate before refreshing the stored file's reference count.
    /// </summary>
    [Fact]
    public async Task Removal_ContentPublicationGatePrecedesFreshReferenceCheck()
    {
        var file = await InitializeAsync(createFile: true);
        var tenant = new Tenant { UserId = Guid.CreateVersion7(), ExternalTenantId = Guid.CreateVersion7(), Name = "Owner", IsActive = true };
        await new TenantRepository(new Factory(DatabasePath)).InsertAsync(tenant, TestContext.Current.CancellationToken);
        var gate = await StorageContentSynchronization.AcquireAsync(file.Sha256, TestContext.Current.CancellationToken);
        Task<bool> removal;
        try
        {
            removal = StorageObjectRemoval.TryRemoveAsync(file, Repository(), Paths, NullLogger.Instance, TestContext.Current.CancellationToken);
            Assert.False(removal.IsCompleted);
            await Repository().CommitAsync(file, new TenantFile
            { TenantId = tenant.Id, FileGuid = Guid.CreateVersion7(), FileName = "file.bin", IsActive = true }, null, TestContext.Current.CancellationToken);
        }
        finally { gate.Dispose(); }
        Assert.False(await removal);
        Assert.True(File.Exists(PhysicalPath(file)));
        Assert.False((await Repository().FindBySha256Async(file.Sha256, TestContext.Current.CancellationToken))!.IsDeleted);
    }

    /// <summary>
    /// Verifies that a stored path outside the storage root is protected and leaves cleanup pending.
    /// </summary>
    [Fact]
    public async Task Cleanup_UnsafePathCannotDeleteOutsideRootOrCompleteMarker()
    {
        var file = await InitializeAsync(createFile: false);
        var outside = Path.Combine(_root, "outside.bin");
        await File.WriteAllTextAsync(outside, "preserve", TestContext.Current.CancellationToken);
        using (var connection = Open())
            await connection.ExecuteAsync("UPDATE stored_files SET physical_path='../outside.bin' WHERE id=@Id;", new { file.Id });
        var result = await Service().CleanupAsync(TestContext.Current.CancellationToken);
        Assert.Equal("preserve", await File.ReadAllTextAsync(outside, TestContext.Current.CancellationToken));
        Assert.Equal(0, result.CleanedTenantCount);
        Assert.False((await Repository().FindBySha256Async(file.Sha256, TestContext.Current.CancellationToken))!.IsDeleted);
    }

    /// <summary>
    /// Verifies that batched GUIDs match persisted binary IDs and that a failed batch does not partially complete cleanup.
    /// </summary>
    [Fact]
    public async Task MarkCleanupCompleted_BindsGuidBatchThroughHandlersAndRollsBackTogether()
    {
        await InitializeAsync(createFile: false);
        await Markers().InsertAsync(new DeletedTenant
        {
            TenantId = Guid.CreateVersion7(), UserId = Guid.CreateVersion7(), TenantGuid = Guid.CreateVersion7(),
            TenantName = "Blocked", DeletedUtc = DateTime.UtcNow
        }, TestContext.Current.CancellationToken);
        var markers = await Markers().GetPendingCleanupAsync(TestContext.Current.CancellationToken);
        var ids = markers.Select(marker => marker.Id).ToArray();
        using (var connection = Open())
            await connection.ExecuteAsync("CREATE TRIGGER reject_marker BEFORE UPDATE ON deleted_tenants WHEN OLD.tenant_name='Blocked' BEGIN SELECT RAISE(ABORT,'injected failure'); END;");
        await Assert.ThrowsAsync<RepositoryException>(() => Markers().MarkCleanupCompletedAsync(ids, DateTime.UtcNow, TestContext.Current.CancellationToken));
        Assert.Equal(2, (await Markers().GetPendingCleanupAsync(TestContext.Current.CancellationToken)).Count);
        using (var connection = Open()) await connection.ExecuteAsync("DROP TRIGGER reject_marker;");
        Assert.Equal(2, await Markers().MarkCleanupCompletedAsync(ids, DateTime.UtcNow, TestContext.Current.CancellationToken));
        Assert.Empty(await Markers().GetPendingCleanupAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Initializes the schema and seeds metadata for an orphan eligible for tenant cleanup.
    /// </summary>
    /// <param name="createFile">Whether to create the corresponding physical object as well as its metadata.</param>
    /// <returns>Stored-file metadata for the orphan seeded in the fixture database.</returns>
    private async Task<StoredFile> InitializeAsync(bool createFile)
    {
        Directory.CreateDirectory(Paths.DataPath);
        DapperTypeHandlers.Register();
        using (var connection = Open())
        {
            Assert.True(await new DbSchemaV1().ApplyAsync(connection, null, null, TestContext.Current.CancellationToken));
            Assert.True(await new DbSchemaV5().ApplyAsync(connection, null, null, TestContext.Current.CancellationToken));
        }
        var file = new StoredFile
        {
            Sha256 = new string('A', 64), Crc32 = "A1B2C3D4", FileSize = 5, PhysicalPath = "file.bin", OriginalFileName = "file.bin", ReferenceCount = 0
        };
        await new StoredFileRepository(new Factory(DatabasePath)).InsertAsync(file, TestContext.Current.CancellationToken);
        if (createFile) await File.WriteAllTextAsync(PhysicalPath(file), "hello", TestContext.Current.CancellationToken);
        await Markers().InsertAsync(new DeletedTenant
        { TenantId = Guid.CreateVersion7(), UserId = Guid.CreateVersion7(), TenantGuid = Guid.CreateVersion7(), TenantName = "Deleted", DeletedUtc = DateTime.UtcNow }, TestContext.Current.CancellationToken);
        return file;
    }
    /// <summary>
    /// Resolves an orphan's stored path under the fixture data directory.
    /// </summary>
    /// <param name="file">Stored object whose relative path is resolved.</param>
    /// <returns>Absolute file path to use for fixture assertions.</returns>
    private string PhysicalPath(StoredFile file) => Path.Combine(Paths.DataPath, file.PhysicalPath);
    /// <summary>
    /// Creates the stored-file repository used to inspect the cleanup database.
    /// </summary>
    /// <returns>Repository connected to the fixture.</returns>
    private StorageCommitRepository Repository() => new(new Factory(DatabasePath));
    /// <summary>
    /// Creates the repository that records pending and completed tenant cleanup.
    /// </summary>
    /// <returns>Deleted-tenant repository connected to the fixture.</returns>
    private DeletedTenantRepository Markers() => new(new Factory(DatabasePath));
    /// <summary>
    /// Constructs the cleanup service with fixture repositories and isolated storage paths.
    /// </summary>
    /// <returns>Service ready to run a cleanup pass.</returns>
    private DeletedTenantCleanupService Service() => new(Markers(), Repository(), Paths, NullLogger<DeletedTenantCleanupService>.Instance);
    /// <summary>
    /// Opens a SQLite connection to the current test fixture.
    /// </summary>
    /// <returns>An open database connection that the caller must dispose.</returns>
    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={DatabasePath};Pooling=False;Foreign Keys=True"); connection.Open(); return connection;
    }
    /// <summary>
    /// Removes the temporary directory and any content created by the test.
    /// </summary>
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
    /// <summary>
    /// Opens connections to the temporary SQLite database used by deletion cleanup tests.
    /// </summary>
    /// <param name="path">Database file path.</param>
    private sealed class Factory(string path) : IDbConnectionFactory
    {
        /// <summary>
        /// Creates a SQLite connection configured for the fixture database.
        /// </summary>
        /// <returns>An unopened connection for the caller to manage.</returns>
        public IDbConnection CreateConnection() => new SqliteConnection($"Data Source={path};Pooling=False;Foreign Keys=True");
    }
}
