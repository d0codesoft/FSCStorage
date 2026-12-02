using Dapper;
using Microsoft.Data.Sqlite;
using scp.filestorage.Data.Handlers;
using scp.filestorage.Data.Models;
using scp.filestorage.Data.Repositories;
using SCP.StorageFSC.Data;
using SCP.StorageFSC.Data.Schema;
using System.Data;

namespace SCP.StorageFSC.Tests;

public sealed class MultipartUploadSessionRepositoryTests
{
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
