// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using scp.filestorage.Common;
using scp.filestorage.Data.Handlers;
using scp.filestorage.Services;
using SCP.StorageFSC.Data;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.Data.Schema;
using SCP.StorageFSC.Services;
using System.Data;
using System.Security.Cryptography;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises integrity findings for stored content, deletion races, and cancellation of consistency checks.
/// </summary>
public sealed class StorageIntegrityStateTests : IDisposable
{
    /// <summary>
    /// Unique temporary directory containing files created by this test fixture.
    /// </summary>
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fsc-integrity-cache", Guid.NewGuid().ToString("N"));
    /// <summary>
    /// Gets the path of this fixture's SQLite database.
    /// </summary>
    private string DatabasePath => Path.Combine(_root, "storage.db");
    /// <summary>
    /// Gets the application directories isolated under the fixture's temporary root.
    /// </summary>
    private ApplicationPaths Paths => new() { BasePath = _root, DataPath = Path.Combine(_root, "data"), TempPath = Path.Combine(_root, "temp"), LogsPath = Path.Combine(_root, "logs") };

    /// <summary>
    /// Verifies that an integrity scan caches the measured result for the selected form of corruption.
    /// </summary>
    /// <param name="corruption">Corruption to apply to the stored file.</param>
    /// <param name="missing">Expected count of missing objects.</param>
    /// <param name="hash">Expected count of hash mismatches.</param>
    /// <param name="size">Expected count of size mismatches.</param>
    [Theory]
    [InlineData("missing", 1, 0, 0)]
    [InlineData("hash", 0, 1, 0)]
    [InlineData("size", 0, 1, 1)]
    public async Task Check_CachesActualCriticalFileFindings(string corruption, int missing, int hash, int size)
    {
        await InitializeAsync();
        var physical = Path.Combine(Paths.DataPath, "file.bin");
        if (corruption == "missing") File.Delete(physical);
        else await File.WriteAllTextAsync(physical, corruption == "hash" ? "other" : "longer", TestContext.Current.CancellationToken);
        using var state = new StorageIntegrityState();
        Assert.Null(state.Current.CheckedUtc);
        Assert.Null(state.Current.IsConsistent);
        var result = await Service(state).CheckAsync(TestContext.Current.CancellationToken);
        Assert.Equal(result.CheckedAtUtc, state.Current.CheckedUtc);
        Assert.False(state.Current.IsConsistent);
        Assert.Equal(missing, state.Current.MissingFiles);
        Assert.Equal(hash, state.Current.HashMismatches);
        Assert.Equal(size, state.Current.SizeMismatches);
    }

    /// <summary>
    /// Verifies that a file intentionally deleted during an integrity scan is not cached as missing content.
    /// </summary>
    [Fact]
    public async Task Check_DeletionAfterEnumerationCannotCacheFalseMissingContent()
    {
        var (stored, tenant, fileGuid) = await InitializeAsync();
        using var state = new StorageIntegrityState();
        var gate = await StorageContentSynchronization.AcquireAsync(stored.Sha256, TestContext.Current.CancellationToken);
        Task<FileStorageConsistencyCheckResult> check;
        try
        {
            check = Service(state).CheckAsync(TestContext.Current.CancellationToken);
            Assert.False(check.IsCompleted);
            var storage = new StorageCommitRepository(new Factory(DatabasePath));
            await storage.DeleteTenantFileAsync(tenant, fileGuid, TestContext.Current.CancellationToken);
            await storage.MarkOrphanDeletedAsync(stored.Id, TestContext.Current.CancellationToken);
            File.Delete(Path.Combine(Paths.DataPath, stored.PhysicalPath));
        }
        finally { gate.Dispose(); }
        var result = await check;
        Assert.True(result.IsConsistent);
        Assert.Equal(0, result.CheckedFiles);
        Assert.True(state.Current.IsConsistent);
        Assert.Equal(0, state.Current.MissingFiles);
    }

    /// <summary>
    /// Verifies that a canceled integrity scan preserves the previously completed snapshot.
    /// </summary>
    [Fact]
    public async Task Check_CancellationDoesNotReplaceLastCompletedSnapshot()
    {
        var (stored, _, _) = await InitializeAsync();
        using var state = new StorageIntegrityState();
        await Service(state).CheckAsync(TestContext.Current.CancellationToken);
        var before = state.Current;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var gate = await StorageContentSynchronization.AcquireAsync(stored.Sha256, TestContext.Current.CancellationToken);
        var check = Service(state).CheckAsync(cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check);
        Assert.Same(before, state.Current);
    }

    /// <summary>
    /// Creates the temporary storage directory and applies the database schema for integrity reports.
    /// </summary>
    /// <returns>Stored object, tenant ID, and public file ID used by the integrity scan.</returns>
    private async Task<(StoredFile Stored, Guid Tenant, Guid FileGuid)> InitializeAsync()
    {
        Directory.CreateDirectory(Paths.DataPath);
        DapperTypeHandlers.Register();
        using (var connection = new SqliteConnection($"Data Source={DatabasePath};Pooling=False;Foreign Keys=True"))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            Assert.True(await new DbSchemaV1().ApplyAsync(connection, null, null, TestContext.Current.CancellationToken));
        }
        var tenant = new Tenant { UserId = Guid.CreateVersion7(), ExternalTenantId = Guid.CreateVersion7(), Name = "Owner", IsActive = true };
        await new TenantRepository(new Factory(DatabasePath)).InsertAsync(tenant, TestContext.Current.CancellationToken);
        var stored = new StoredFile
        {
            Sha256 = Convert.ToHexString(SHA256.HashData("hello"u8)), Crc32 = Convert.ToHexString(System.IO.Hashing.Crc32.Hash("hello"u8)),
            FileSize = 5, PhysicalPath = "file.bin", OriginalFileName = "file.bin"
        };
        await File.WriteAllTextAsync(Path.Combine(Paths.DataPath, "file.bin"), "hello", TestContext.Current.CancellationToken);
        var fileGuid = Guid.CreateVersion7();
        await new StorageCommitRepository(new Factory(DatabasePath)).CommitAsync(stored,
            new TenantFile { TenantId = tenant.Id, FileGuid = fileGuid, FileName = "file.bin", IsActive = true }, null, TestContext.Current.CancellationToken);
        return (stored, tenant.Id, fileGuid);
    }
    /// <summary>
    /// Creates the integrity checker with the real repositories for the fixture.
    /// </summary>
    /// <param name="state">State object that receives the completed findings.</param>
    /// <returns>Consistency service connected to the test storage paths and database.</returns>
    private FileStorageConsistencyService Service(StorageIntegrityState state) => new(new StoredFileRepository(new Factory(DatabasePath)),
        new TenantFileRepository(new Factory(DatabasePath)), Paths, NullLogger<FileStorageConsistencyService>.Instance, state);
    /// <summary>
    /// Removes the temporary directory and any content created by the test.
    /// </summary>
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
    /// <summary>
    /// Creates SQLite connections to the integrity-scan fixture database.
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
