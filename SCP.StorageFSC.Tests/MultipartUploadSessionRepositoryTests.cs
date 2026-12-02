using Dapper;
using Microsoft.Data.Sqlite;
using scp.filestorage.Data.Handlers;
using scp.filestorage.Data.Models;
using scp.filestorage.Data.Repositories;
using SCP.StorageFSC.Data;
using SCP.StorageFSC.Data.Schema;
using System.Data;
using Microsoft.Extensions.Logging.Abstractions;
using SCP.StorageFSC.Services;

namespace SCP.StorageFSC.Tests;

public sealed class MultipartUploadSessionRepositoryTests
{
    [Fact]
    public async Task TerminalPurge_RetainsRetryableFailureAndPartsUntilExpirationCleanup()
    {
        var ct = TestContext.Current.CancellationToken;
        DapperTypeHandlers.Register();
        var root = Path.Combine(Path.GetTempPath(), "fsc-terminal-retention", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var connectionString = $"Data Source={Path.Combine(root, "storage.db")};Pooling=False;Foreign Keys=True";
        var nowUtc = new DateTime(2030, 1, 5, 12, 0, 0, DateTimeKind.Utc);
        try
        {
            using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync(ct);
            Assert.True(await new DbSchemaV1().ApplyAsync(connection, null, null, ct));
            var factory = new TestConnectionFactory(connectionString);
            var sessions = new MultipartUploadSessionRepository(factory);
            var parts = new MultipartUploadPartRepository(factory);
            var session = CreateSession(nowUtc.AddDays(-3), nowUtc.AddDays(1), MultipartUploadStatus.Failed);
            session.FailedAtUtc = nowUtc.AddDays(-2);
            session.ErrorCode = "complete.retryable_storage_failed";
            await sessions.InsertAsync(session, ct);
            var tempRoot = Path.Combine(root, "temp");
            var uploadDirectory = Path.Combine(tempRoot, session.TenantId.ToString("N"), session.UploadId.ToString("N"));
            Directory.CreateDirectory(uploadDirectory);
            var partPath = Path.Combine(uploadDirectory, "part-1.bin");
            await File.WriteAllTextAsync(partPath, "x", ct);
            await parts.InsertAsync(new MultipartUploadPart
            { MultipartUploadSessionId = session.Id, PartNumber = 1, SizeInBytes = 1, StorageKey = partPath, Status = MultipartUploadPartStatus.Uploaded }, ct);
            var expiration = new MultipartUploadExpirationService(sessions, parts,
                new ApplicationPaths { BasePath = root, TempPath = tempRoot, DataPath = Path.Combine(root, "data"), LogsPath = Path.Combine(root, "logs") },
                NullLogger<MultipartUploadExpirationService>.Instance);

            Assert.True(await expiration.ExpireAsync(nowUtc, ct));
            Assert.Equal(0, await sessions.DeleteTerminalOlderThanAsync(nowUtc.AddDays(-1), ct));
            Assert.NotNull(await sessions.GetByUploadIdAsync(session.UploadId, ct));
            Assert.Single(await parts.GetBySessionIdAsync(session.Id, ct));
            Assert.True(File.Exists(partPath));
            var nonretryable = CreateSession(nowUtc.AddDays(-3), nowUtc.AddDays(1), MultipartUploadStatus.Failed);
            nonretryable.FailedAtUtc = nowUtc.AddDays(-2);
            await sessions.InsertAsync(nonretryable, ct);
            Assert.Equal(1, await sessions.DeleteTerminalOlderThanAsync(nowUtc.AddDays(-1), ct));
            Assert.NotNull(await sessions.GetByUploadIdAsync(session.UploadId, ct));

            var expiredAtUtc = nowUtc.AddDays(2);
            Assert.True(await expiration.ExpireAsync(expiredAtUtc, ct));
            Assert.Equal(MultipartUploadStatus.Expired, (await sessions.GetByUploadIdAsync(session.UploadId, ct))!.Status);
            Assert.Empty(await parts.GetBySessionIdAsync(session.Id, ct));
            Assert.False(File.Exists(partPath));
            Assert.Equal(1, await sessions.DeleteTerminalOlderThanAsync(expiredAtUtc.AddDays(1), ct));
            Assert.Null(await sessions.GetByUploadIdAsync(session.UploadId, ct));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task GetExpiredPendingAsync_IncludesLegacySessionsAfter24HoursAndExcludesActiveOrTerminalSessions()
    {
        var ct = TestContext.Current.CancellationToken;
        DapperTypeHandlers.Register();
        var databasePath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={databasePath};Pooling=False";
        var nowUtc = new DateTime(2030, 1, 2, 12, 0, 0, DateTimeKind.Utc);
        try
        {
            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync(ct);
            await new DbSchemaV1().ApplyAsync(connection, null, null, ct);
            var sut = new MultipartUploadSessionRepository(new TestConnectionFactory(connectionString));
            var legacy = CreateSession(nowUtc.AddDays(-2), null, MultipartUploadStatus.Uploading);
            var boundary = CreateSession(nowUtc.AddHours(-24), null, MultipartUploadStatus.Created);
            var explicitExpired = CreateSession(nowUtc.AddHours(-1), nowUtc.AddMinutes(-1), MultipartUploadStatus.Completing);
            var activeLegacy = CreateSession(nowUtc.AddHours(-23), null, MultipartUploadStatus.Created);
            var activeExplicit = CreateSession(nowUtc.AddDays(-2), nowUtc.AddHours(1), MultipartUploadStatus.Uploading);
            var terminal = CreateSession(nowUtc.AddDays(-2), null, MultipartUploadStatus.Completed);
            foreach (var session in new[] { legacy, boundary, explicitExpired, activeLegacy, activeExplicit, terminal })
                await sut.InsertAsync(session, ct);

            var expired = await sut.GetExpiredPendingAsync(nowUtc, ct);

            Assert.Equal(3, expired.Count);
            Assert.Contains(expired, session => session.Id == legacy.Id);
            Assert.Contains(expired, session => session.Id == boundary.Id);
            Assert.Contains(expired, session => session.Id == explicitExpired.Id);
            Assert.All(expired, session => Assert.Equal(DateTimeKind.Utc, session.CreatedUtc.Kind));
            Assert.Equal(16L, await connection.ExecuteScalarAsync<long>("SELECT length(upload_id) FROM multipart_upload_sessions LIMIT 1;"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(databasePath))
                File.Delete(databasePath);
        }
    }

    private static MultipartUploadSession CreateSession(DateTime createdUtc, DateTime? expiresAtUtc, MultipartUploadStatus status) => new()
    {
        UploadId = Guid.CreateVersion7(), TenantId = Guid.CreateVersion7(), CreatedUtc = createdUtc,
        ExpiresAtUtc = expiresAtUtc, Status = status, OriginalFileName = "file.txt", NormalizedFileName = "file",
        Extension = ".txt", StorageProvider = "Disk", TempStoragePrefix = "temp", TotalFileSize = 1, PartSize = 1, TotalParts = 1
    };

    private sealed class TestConnectionFactory(string connectionString) : IDbConnectionFactory
    {
        public IDbConnection CreateConnection() => new SqliteConnection(connectionString);
    }
}
