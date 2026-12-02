// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Dapper;
using Microsoft.Data.Sqlite;
using scp.filestorage.Data.Handlers;
using scp.filestorage.Data.Models;
using scp.filestorage.Data.Repositories;
using SCP.StorageFSC.Data;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.Data.Schema;
using System.Data;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises transactional storage commits, tenant usage, file references, multipart completion, and schema migration.
/// </summary>
public sealed class StorageCommitRepositoryTests : IDisposable
{
    /// <summary>
    /// Unique temporary SQLite database path owned by this fixture.
    /// </summary>
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"fsc-storage-commit-{Guid.NewGuid():N}.db");

    /// <summary>
    /// Verifies that creating and deleting an active file link adjust persisted tenant usage with the corresponding link changes.
    /// </summary>
    [Fact]
    public async Task CommitAndDelete_UpdateLogicalTenantUsageWithinTheirTransactions()
    {
        var tenant = await InitializeAsync();
        var repository = Repository();
        var first = await repository.CommitAsync(Candidate(), Link(tenant, "document"), null, TestContext.Current.CancellationToken);
        Assert.Equal(5, await UsageAsync(tenant));
        var duplicate = await repository.CommitAsync(Candidate(), Link(tenant), null, TestContext.Current.CancellationToken);
        Assert.Equal(10, await UsageAsync(tenant));
        await repository.CommitAsync(Candidate(), Link(tenant, "document"), null, TestContext.Current.CancellationToken);
        Assert.Equal(10, await UsageAsync(tenant));
        var replacement = Candidate('B'); replacement.FileSize = 7;
        await repository.CommitAsync(replacement, Link(tenant, "document"), null, TestContext.Current.CancellationToken);
        Assert.Equal(12, await UsageAsync(tenant));
        await repository.DeleteTenantFileAsync(tenant, duplicate.TenantFile!.FileGuid, TestContext.Current.CancellationToken);
        Assert.Equal(7, await UsageAsync(tenant));
        var uploadId = await SessionAsync(tenant, MultipartUploadStatus.Completing, fileSize: 9);
        var multipart = Candidate('C'); multipart.FileSize = 9;
        var multipartLink = Link(tenant); multipartLink.FileGuid = uploadId;
        await repository.CommitAsync(multipart, multipartLink, uploadId, TestContext.Current.CancellationToken);
        Assert.Equal(16, await UsageAsync(tenant));
        using (var connection = Open())
            await connection.ExecuteAsync("CREATE TRIGGER reject_usage BEFORE UPDATE OF total_size_bytes ON tenants BEGIN SELECT RAISE(ABORT,'injected usage failure'); END;");
        await Assert.ThrowsAsync<RepositoryException>(() => repository.CommitAsync(Candidate('D'), Link(tenant), null, TestContext.Current.CancellationToken));
        Assert.Equal(16, await UsageAsync(tenant));
        Assert.Null(await repository.FindBySha256Async(new string('D', 64), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<RepositoryException>(() => repository.DeleteTenantFileAsync(tenant, first.TenantFile!.FileGuid, TestContext.Current.CancellationToken));
        Assert.Equal(16, await UsageAsync(tenant));
        Assert.NotNull(await new TenantFileRepository(new Factory(_path)).GetByTenantAndFileGuidAsync(tenant, first.TenantFile!.FileGuid, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Queries the persisted logical usage for a fixture tenant.
    /// </summary>
    /// <param name="tenant">Internal ID of a tenant seeded into the fixture.</param>
    /// <returns>Tenant usage in bytes.</returns>
    private async Task<long> UsageAsync(Guid tenant) => (await new TenantRepository(new Factory(_path)).GetByIdAsync(tenant, TestContext.Current.CancellationToken))!.TotalSizeBytes;

    /// <summary>
    /// Verifies that re-committing the same key and content retains the file GUID and one content reference.
    /// </summary>
    [Fact]
    public async Task Commit_ExternalKeySameContentPreservesOneReferenceAndStableFileGuid()
    {
        var tenant = await InitializeAsync();
        var repository = Repository();
        var first = await repository.CommitAsync(Candidate(), Link(tenant, "document"), null, TestContext.Current.CancellationToken);
        var second = await repository.CommitAsync(Candidate(), Link(tenant, "document"), null, TestContext.Current.CancellationToken);
        Assert.True(second.Deduplicated);
        Assert.Equal(first.TenantFile!.FileGuid, second.TenantFile!.FileGuid);
        Assert.Equal(first.StoredFile.Id, second.StoredFile.Id);
        Assert.Equal(1, second.StoredFile.ReferenceCount);
        using var connection = Open();
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM tenant_files WHERE is_active=1;"));
    }

    /// <summary>
    /// Verifies that replacing content for an existing key moves the reference to the new stored file without losing the logical link.
    /// </summary>
    [Fact]
    public async Task Commit_ExternalKeyReplacementMovesReferenceInOneTransaction()
    {
        var tenant = await InitializeAsync();
        var repository = Repository();
        var first = await repository.CommitAsync(Candidate(), Link(tenant, "document"), null, TestContext.Current.CancellationToken);
        var second = await repository.CommitAsync(Candidate('B'), Link(tenant, "document"), null, TestContext.Current.CancellationToken);
        Assert.Equal(first.TenantFile!.FileGuid, second.TenantFile!.FileGuid);
        Assert.Equal(0, (await repository.FindBySha256Async(first.StoredFile.Sha256, TestContext.Current.CancellationToken))!.ReferenceCount);
        Assert.Equal(1, second.StoredFile.ReferenceCount);
    }

    /// <summary>
    /// Verifies that concurrent commits of identical content share one stored object and retain every logical file link.
    /// </summary>
    [Fact]
    public async Task Commit_ConcurrentIdenticalContentCreatesOneStoredObjectAndAllReferences()
    {
        var tenant = await InitializeAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() => Repository().CommitAsync(
            Candidate(), Link(tenant), null, TestContext.Current.CancellationToken))));
        Assert.Single(results.Select(result => result.StoredFile.Id).Distinct());
        Assert.Equal(6, (await Repository().FindBySha256Async(new string('A', 64), TestContext.Current.CancellationToken))!.ReferenceCount);
        Assert.Single(await Repository().GetAllStoredAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that concurrent commits for the same external key converge on a single logical file.
    /// </summary>
    [Fact]
    public async Task Commit_ConcurrentSameExternalKeyCreatesOneLogicalFile()
    {
        var tenant = await InitializeAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => Repository().CommitAsync(
            Candidate(), Link(tenant, "same-document"), null, TestContext.Current.CancellationToken))));
        Assert.Single(results.Select(result => result.TenantFile!.FileGuid).Distinct());
        Assert.Equal(1, (await Repository().FindBySha256Async(new string('A', 64), TestContext.Current.CancellationToken))!.ReferenceCount);
    }

    /// <summary>
    /// Verifies that a failed database write rolls back both stored content metadata and the tenant link.
    /// </summary>
    [Fact]
    public async Task Commit_DatabaseFailureRollsBackStoredObjectAndTenantLink()
    {
        var tenant = await InitializeAsync();
        using (var connection = Open())
            await connection.ExecuteAsync("CREATE TRIGGER reject_link BEFORE INSERT ON tenant_files BEGIN SELECT RAISE(ABORT,'injected failure'); END;");
        await Assert.ThrowsAsync<RepositoryException>(() => Repository().CommitAsync(Candidate(), Link(tenant), null, TestContext.Current.CancellationToken));
        Assert.Empty(await Repository().GetAllStoredAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that incompatible metadata for an existing stored file causes the commit to fail.
    /// </summary>
    /// <param name="mismatch">Metadata mismatch to introduce before committing.</param>
    [Theory]
    [InlineData("crc")]
    [InlineData("size")]
    [InlineData("path")]
    public async Task Commit_ExistingFingerprintOrPhysicalPathMismatchRejects(string mismatch)
    {
        var tenant = await InitializeAsync();
        var repository = Repository();
        await repository.CommitAsync(Candidate(), Link(tenant), null, TestContext.Current.CancellationToken);
        var candidate = Candidate();
        if (mismatch == "crc") candidate.Crc32 = "FFFFFFFF";
        if (mismatch == "size") candidate.FileSize++;
        if (mismatch == "path") candidate.PhysicalPath = "other.bin";
        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.CommitAsync(candidate, Link(tenant), null, TestContext.Current.CancellationToken));
        Assert.Equal(1, (await repository.FindBySha256Async(candidate.Sha256, TestContext.Current.CancellationToken))!.ReferenceCount);
    }

    /// <summary>
    /// Verifies that no stored content reference is granted to an unavailable tenant.
    /// </summary>
    /// <param name="inactive">Whether to persist the tenant as inactive rather than omit it.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Commit_MissingOrInactiveTenantCannotAcquireContentReference(bool inactive)
    {
        var tenant = await InitializeAsync();
        using (var connection = Open())
            await connection.ExecuteAsync(inactive ? "UPDATE tenants SET is_active=0 WHERE id=@Id;" : "DELETE FROM tenants WHERE id=@Id;", new { Id = tenant });
        await Assert.ThrowsAsync<StorageTenantUnavailableException>(() => Repository().CommitAsync(Candidate(), Link(tenant), null, TestContext.Current.CancellationToken));
        Assert.Empty(await Repository().GetAllStoredAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that the orphaned object's tombstone preserves the inactive file's foreign key and allows reuse of the stored ID.
    /// </summary>
    [Fact]
    public async Task DeleteAndOrphanMark_RetainsTombstoneForInactiveForeignKeyAndCanReuseSameStoredId()
    {
        var tenant = await InitializeAsync();
        var repository = Repository();
        var first = await repository.CommitAsync(Candidate(), Link(tenant), null, TestContext.Current.CancellationToken);
        Assert.Null(await repository.MarkOrphanDeletedAsync(first.StoredFile.Id, TestContext.Current.CancellationToken));
        var deleted = await repository.DeleteTenantFileAsync(tenant, first.TenantFile!.FileGuid, TestContext.Current.CancellationToken);
        Assert.NotNull(deleted);
        Assert.Equal(0, deleted.ReferenceCount);
        Assert.Null(await repository.DeleteTenantFileAsync(tenant, first.TenantFile.FileGuid, TestContext.Current.CancellationToken));
        var orphan = await repository.MarkOrphanDeletedAsync(first.StoredFile.Id, TestContext.Current.CancellationToken);
        Assert.True(orphan!.IsDeleted);
        Assert.Single(await repository.GetAllStoredAsync(TestContext.Current.CancellationToken));
        var replacement = await repository.CommitAsync(Candidate(), Link(tenant), null, TestContext.Current.CancellationToken);
        Assert.Equal(first.StoredFile.Id, replacement.StoredFile.Id);
        Assert.False(replacement.StoredFile.IsDeleted);
        Assert.Equal(1, replacement.StoredFile.ReferenceCount);
    }

    /// <summary>
    /// Verifies that orphan detection checks active links despite an invalid persisted reference count.
    /// </summary>
    [Fact]
    public async Task MarkOrphan_UsesActualLinksEvenWhenPersistedCountIsWrong()
    {
        var tenant = await InitializeAsync();
        var result = await Repository().CommitAsync(Candidate(), Link(tenant), null, TestContext.Current.CancellationToken);
        using (var connection = Open())
            await connection.ExecuteAsync("UPDATE stored_files SET reference_count=0 WHERE id=@Id;", new { result.StoredFile.Id });
        Assert.Null(await Repository().MarkOrphanDeletedAsync(result.StoredFile.Id, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that a multipart commit completes the session together with its tenant link and that a repeat adds no duplicate link.
    /// </summary>
    [Fact]
    public async Task Commit_MultipartCompletionAtomicallyCreatesTenantLinkAndIsIdempotent()
    {
        var tenant = await InitializeAsync();
        var uploadId = await SessionAsync(tenant, MultipartUploadStatus.Completing);
        var repository = Repository();
        var link = Link(tenant); link.FileGuid = uploadId;
        var first = await repository.CommitAsync(Candidate(), link, uploadId, TestContext.Current.CancellationToken);
        var retry = Link(tenant); retry.FileGuid = uploadId;
        var second = await repository.CommitAsync(Candidate(), retry, uploadId, TestContext.Current.CancellationToken);
        Assert.Equal(first.TenantFile!.Id, second.TenantFile!.Id);
        Assert.Equal(1, second.StoredFile.ReferenceCount);
        var session = await new MultipartUploadSessionRepository(new Factory(_path)).GetByUploadIdAsync(uploadId, TestContext.Current.CancellationToken);
        Assert.Equal(MultipartUploadStatus.Completed, session!.Status);
        Assert.Equal(first.StoredFile.Id, session.StoredFileId);
        Assert.Equal(first.StoredFile.Sha256, session.FinalChecksumSha256);
        await repository.DeleteTenantFileAsync(tenant, uploadId, TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.CommitAsync(Candidate(), retry, uploadId, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that committing a session under the wrong tenant leaves the session and content metadata unchanged.
    /// </summary>
    [Fact]
    public async Task Commit_MultipartWrongOwnerRollsBackAllChanges()
    {
        var tenant = await InitializeAsync();
        var owner = await TenantAsync();
        var uploadId = await SessionAsync(owner, MultipartUploadStatus.Completing);
        var link = Link(tenant); link.FileGuid = uploadId;
        await Assert.ThrowsAsync<StorageTenantUnavailableException>(() => Repository().CommitAsync(Candidate(), link, uploadId, TestContext.Current.CancellationToken));
        Assert.Empty(await Repository().GetAllStoredAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that failing to update the multipart session rolls back the stored object and its tenant link.
    /// </summary>
    [Fact]
    public async Task Commit_MultipartSessionWriteFailureRollsBackContentAndLink()
    {
        var tenant = await InitializeAsync();
        var uploadId = await SessionAsync(tenant, MultipartUploadStatus.Completing);
        using (var connection = Open())
            await connection.ExecuteAsync("CREATE TRIGGER reject_completion BEFORE UPDATE ON multipart_upload_sessions WHEN NEW.status=3 BEGIN SELECT RAISE(ABORT,'injected failure'); END;");
        var link = Link(tenant); link.FileGuid = uploadId;
        await Assert.ThrowsAsync<RepositoryException>(() => Repository().CommitAsync(Candidate(), link, uploadId, TestContext.Current.CancellationToken));
        Assert.Empty(await Repository().GetAllStoredAsync(TestContext.Current.CancellationToken));
        using var verification = Open();
        Assert.Equal(0, await verification.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM tenant_files;"));
        Assert.Equal(2, await verification.ExecuteScalarAsync<int>("SELECT status FROM multipart_upload_sessions WHERE upload_id=@UploadId;", new { UploadId = uploadId }));
    }

    /// <summary>
    /// Verifies that a failed reference-count update rolls back deactivation of the tenant file link.
    /// </summary>
    [Fact]
    public async Task DeleteTenantFile_ReferenceWriteFailurePreservesActiveLink()
    {
        var tenant = await InitializeAsync();
        var result = await Repository().CommitAsync(Candidate(), Link(tenant), null, TestContext.Current.CancellationToken);
        using (var connection = Open())
            await connection.ExecuteAsync("CREATE TRIGGER reject_reference BEFORE UPDATE ON stored_files WHEN NEW.reference_count=0 BEGIN SELECT RAISE(ABORT,'injected failure'); END;");
        await Assert.ThrowsAsync<RepositoryException>(() => Repository().DeleteTenantFileAsync(tenant, result.TenantFile!.FileGuid, TestContext.Current.CancellationToken));
        using var verification = Open();
        Assert.Equal(1, await verification.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM tenant_files WHERE is_active=1;"));
        Assert.Equal(1, (await Repository().FindBySha256Async(result.StoredFile.Sha256, TestContext.Current.CancellationToken))!.ReferenceCount);
    }

    /// <summary>
    /// Verifies that tenant deletion updates reference counts from the active links and rolls back when persistence fails.
    /// </summary>
    [Fact]
    public async Task TenantDeletion_RecountsActualReferencesAtomicallyAndRollsBackOnFailure()
    {
        var tenant = await InitializeAsync();
        var other = await TenantAsync();
        await Repository().CommitAsync(Candidate(), Link(tenant), null, TestContext.Current.CancellationToken);
        await Repository().CommitAsync(Candidate(), Link(other), null, TestContext.Current.CancellationToken);
        using (var connection = Open())
            await connection.ExecuteAsync("CREATE TRIGGER reject_tenant_delete BEFORE DELETE ON tenants BEGIN SELECT RAISE(ABORT,'injected failure'); END;");
        var tenants = new TenantRepository(new Factory(_path));
        await Assert.ThrowsAsync<RepositoryException>(() => tenants.DeleteAsync(tenant, TestContext.Current.CancellationToken));
        Assert.Equal(2, (await Repository().FindBySha256Async(new string('A', 64), TestContext.Current.CancellationToken))!.ReferenceCount);
        using (var connection = Open()) await connection.ExecuteAsync("DROP TRIGGER reject_tenant_delete;");
        Assert.True(await tenants.DeleteAsync(tenant, TestContext.Current.CancellationToken));
        Assert.Equal(1, (await Repository().FindBySha256Async(new string('A', 64), TestContext.Current.CancellationToken))!.ReferenceCount);
    }

    /// <summary>
    /// Verifies that the migration restores completed multipart links and repairs reference counts while preserving stored content metadata.
    /// </summary>
    [Fact]
    public async Task Migration_BackfillsCompletedMultipartLinksAndRepairsReferenceCountsWithoutChangingContentMetadata()
    {
        var tenant = await InitializeAsync();
        var candidate = Candidate(); candidate.ReferenceCount = 9;
        await new StoredFileRepository(new Factory(_path)).InsertAsync(candidate, TestContext.Current.CancellationToken);
        var uploadId = await SessionAsync(tenant, MultipartUploadStatus.Completed, candidate.Id);
        using (var connection = Open()) Assert.True(await new DbSchemaV10().ApplyAsync(connection, null, null, TestContext.Current.CancellationToken));
        var stored = await Repository().FindBySha256Async(candidate.Sha256, TestContext.Current.CancellationToken);
        Assert.Equal(candidate.Id, stored!.Id);
        Assert.Equal(candidate.PhysicalPath, stored.PhysicalPath);
        Assert.Equal(1, stored.ReferenceCount);
        var link = await new TenantFileRepository(new Factory(_path)).GetByTenantAndFileGuidAsync(tenant, uploadId, TestContext.Current.CancellationToken);
        Assert.Equal(candidate.Id, link!.StoredFileId);
        using (var connection = Open()) Assert.True(await new DbSchemaV10().ApplyAsync(connection, null, null, TestContext.Current.CancellationToken));
        Assert.Equal(1, (await Repository().FindBySha256Async(candidate.Sha256, TestContext.Current.CancellationToken))!.ReferenceCount);
    }

    /// <summary>
    /// Verifies that conflicting ownership of a file GUID causes migration to fail without leaving partially created links.
    /// </summary>
    [Fact]
    public async Task Migration_CrossTenantFileGuidCollisionFailsWithoutCreatingLinks()
    {
        var tenant = await InitializeAsync();
        var other = await TenantAsync();
        var uploadId = await SessionAsync(tenant, MultipartUploadStatus.Completed);
        var wrongLink = Link(other); wrongLink.FileGuid = uploadId;
        var stored = await Repository().CommitAsync(Candidate(), wrongLink, null, TestContext.Current.CancellationToken);
        using var connection = Open();
        await connection.ExecuteAsync("UPDATE multipart_upload_sessions SET stored_file_id=@Id WHERE upload_id=@UploadId;", new { stored.StoredFile.Id, UploadId = uploadId });
        Assert.False(await new DbSchemaV10().ApplyAsync(connection, null, null, TestContext.Current.CancellationToken));
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM tenant_files;"));
    }

    /// <summary>
    /// Verifies that the migration does not recreate a completed multipart link that was intentionally deleted.
    /// </summary>
    [Fact]
    public async Task Migration_PreservesIntentionalDeletionOfCompletedMultipartLink()
    {
        var tenant = await InitializeAsync();
        var uploadId = await SessionAsync(tenant, MultipartUploadStatus.Completing);
        var link = Link(tenant); link.FileGuid = uploadId;
        var committed = await Repository().CommitAsync(Candidate(), link, uploadId, TestContext.Current.CancellationToken);
        await Repository().DeleteTenantFileAsync(tenant, uploadId, TestContext.Current.CancellationToken);
        using var connection = Open();
        Assert.True(await new DbSchemaV10().ApplyAsync(connection, null, null, TestContext.Current.CancellationToken));
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT is_active FROM tenant_files WHERE file_guid=@UploadId;", new { UploadId = uploadId }));
        Assert.Equal(0, (await Repository().FindBySha256Async(committed.StoredFile.Sha256, TestContext.Current.CancellationToken))!.ReferenceCount);
    }

    /// <summary>
    /// Registers special Dapper type handling and initializes the database schema used by storage commit tests.
    /// </summary>
    /// <returns>Internal ID of the active tenant seeded into the database.</returns>
    private async Task<Guid> InitializeAsync()
    {
        DapperTypeHandlers.Register();
        using var connection = Open();
        Assert.True(await new DbSchemaV1().ApplyAsync(connection, null, null, TestContext.Current.CancellationToken));
        return await TenantAsync();
    }
    /// <summary>
    /// Inserts an active tenant into the fixture database.
    /// </summary>
    /// <returns>Persisted tenant with its generated identity.</returns>
    private async Task<Guid> TenantAsync()
    {
        var tenant = new Tenant { UserId = Guid.CreateVersion7(), ExternalTenantId = Guid.CreateVersion7(), Name = "Tenant", IsActive = true };
        await new TenantRepository(new Factory(_path)).InsertAsync(tenant, TestContext.Current.CancellationToken);
        return tenant.Id;
    }
    /// <summary>
    /// Persists a multipart session with the requested lifecycle state and optional stored-file link.
    /// </summary>
    /// <param name="tenant">Tenant owning the upload.</param>
    /// <param name="status">State assigned to the fixture session.</param>
    /// <param name="storedId">Optional stored-file ID to reference.</param>
    /// <param name="fileSize">Declared file size in bytes.</param>
    /// <returns>The persisted session.</returns>
    private async Task<Guid> SessionAsync(Guid tenant, MultipartUploadStatus status, Guid? storedId = null, long fileSize = 5)
    {
        var session = new MultipartUploadSession
        {
            UploadId = Guid.CreateVersion7(), TenantId = tenant, OriginalFileName = "file.bin", NormalizedFileName = "file.bin", Extension = ".bin",
            TotalFileSize = fileSize, PartSize = fileSize, TotalParts = 1, Status = status, StorageProvider = "Disk", TempStoragePrefix = "unused", StoredFileId = storedId,
            FinalChecksumSha256 = storedId.HasValue ? new string('A', 64) : null
        };
        await new MultipartUploadSessionRepository(new Factory(_path)).InsertAsync(session, TestContext.Current.CancellationToken);
        return session.UploadId;
    }
    /// <summary>
    /// Constructs stored-file metadata with a repeatable fingerprint and managed path.
    /// </summary>
    /// <param name="hash">Character repeated to distinguish candidate fingerprints.</param>
    /// <returns>Metadata ready for a storage commit.</returns>
    private static StoredFile Candidate(char hash = 'A') => new()
    {
        Sha256 = new string(hash, 64), Crc32 = "A1B2C3D4", FileSize = 5, PhysicalPath = $"{hash}{hash}/{hash}{hash}/{new string(hash, 64)}.bin",
        OriginalFileName = "file.bin", ContentType = "application/octet-stream", ReferenceCount = 99
    };
    /// <summary>
    /// Constructs an active logical link with fixture filename and identity.
    /// </summary>
    /// <param name="tenant">Internal tenant ID that owns the link.</param>
    /// <param name="externalKey">Optional key identifying the logical file to replace.</param>
    /// <returns>Tenant file ready to pass to the commit repository.</returns>
    private static TenantFile Link(Guid tenant, string? externalKey = null) => new()
    {
        TenantId = tenant, FileGuid = Guid.CreateVersion7(), FileName = "file.bin", ExternalKey = externalKey, IsActive = true
    };
    /// <summary>
    /// Creates a transaction-backed storage commit repository connected to the fixture database.
    /// </summary>
    /// <returns>Commit repository for the current test.</returns>
    private StorageCommitRepository Repository() => new(new Factory(_path));
    /// <summary>
    /// Opens a SQLite connection to the current test fixture.
    /// </summary>
    /// <returns>An open database connection that the caller must dispose.</returns>
    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={_path};Pooling=False;Foreign Keys=True;Default Timeout=30");
        connection.Open(); return connection;
    }
    /// <summary>
    /// Removes the temporary database used by the fixture.
    /// </summary>
    public void Dispose() => File.Delete(_path);
    /// <summary>
    /// Creates SQLite connections for tests that exercise transactional commits and schema upgrades.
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
}
