using Dapper;
using System.Data;

namespace SCP.StorageFSC.Data.Schema;

/// <summary>Repair the historical multipart registration gap without replacing stored content or identifiers.</summary>
public sealed class DbSchemaV10 : DbSchemaBase
{
    public override int CurrentSchemaVersion => 10;
    public override string Name => "Link completed multipart content to tenants and repair reference counts";
    protected override string Sql => string.Empty;

    public override async Task<bool> ApplyAsync(IDbConnection connection, IDbTransaction? transaction, ILogger? logger,
        CancellationToken cancellationToken = default)
    {
        using var ownedTransaction = transaction is null ? connection.BeginTransaction() : null;
        var activeTransaction = transaction ?? ownedTransaction!;
        try
        {
            var completedCount = await connection.ExecuteScalarAsync<long>(new CommandDefinition(
                "SELECT COUNT(*) FROM multipart_upload_sessions WHERE status=3;", transaction: activeTransaction, cancellationToken: cancellationToken));
            var sessions = (await connection.QueryAsync<CompletedSession>(new CommandDefinition("""
                SELECT s.upload_id AS UploadId,s.tenant_id AS TenantId,s.stored_file_id AS StoredFileId,
                    s.original_file_name AS FileName,s.created_utc AS CreatedUtc,s.completed_at_utc AS CompletedUtc,
                    s.total_file_size AS ExpectedSize,s.final_checksum_sha256 AS ExpectedSha256,
                    f.file_size AS StoredSize,f.sha256 AS StoredSha256
                FROM multipart_upload_sessions s
                INNER JOIN tenants t ON t.id=s.tenant_id
                INNER JOIN stored_files f ON f.id=s.stored_file_id AND f.is_deleted=0
                WHERE s.status=3 ORDER BY s.created_utc,s.id;
                """, transaction: activeTransaction, cancellationToken: cancellationToken))).AsList();
            var inserted = 0;
            foreach (var session in sessions)
            {
                if (session.ExpectedSize != session.StoredSize || !string.IsNullOrWhiteSpace(session.ExpectedSha256) &&
                    !session.ExpectedSha256.Equals(session.StoredSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Completed multipart session {session.UploadId} has inconsistent content metadata.");
                var existing = await connection.QuerySingleOrDefaultAsync<ExistingLink>(new CommandDefinition("""
                    SELECT tenant_id AS TenantId,stored_file_id AS StoredFileId FROM tenant_files WHERE file_guid=@UploadId;
                    """, new { session.UploadId }, activeTransaction, cancellationToken: cancellationToken));
                if (existing is not null)
                {
                    if (existing.TenantId != session.TenantId || existing.StoredFileId != session.StoredFileId)
                        throw new InvalidOperationException($"Completed multipart file GUID {session.UploadId} conflicts with an existing tenant file.");
                    // A matching inactive link records an intentional deletion; never reactivate it.
                    continue;
                }
                inserted += await connection.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO tenant_files(id,tenant_id,stored_file_id,file_guid,file_name,category,external_key,is_active,deleted_utc,
                        created_utc,updated_utc,row_version)
                    VALUES(@Id,@TenantId,@StoredFileId,@UploadId,@FileName,NULL,NULL,1,NULL,@CreatedUtc,NULL,@Version);
                    """, new
                {
                    Id = Guid.CreateVersion7(), session.TenantId, session.StoredFileId, session.UploadId, session.FileName,
                    CreatedUtc = session.CompletedUtc ?? session.CreatedUtc, Version = Guid.NewGuid()
                }, activeTransaction, cancellationToken: cancellationToken));
            }

            var nowUtc = DateTime.UtcNow;
            var repaired = await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE stored_files SET reference_count=(SELECT COUNT(*) FROM tenant_files tf WHERE tf.stored_file_id=stored_files.id AND tf.is_active=1),
                    updated_utc=@NowUtc,row_version=@Version
                WHERE reference_count<>(SELECT COUNT(*) FROM tenant_files tf WHERE tf.stored_file_id=stored_files.id AND tf.is_active=1);

                UPDATE tenants SET total_size_bytes=COALESCE((SELECT SUM(sf.file_size) FROM tenant_files tf
                    INNER JOIN stored_files sf ON sf.id=tf.stored_file_id WHERE tf.tenant_id=tenants.id AND tf.is_active=1 AND sf.is_deleted=0),0);
                """, new { NowUtc = nowUtc, Version = Guid.NewGuid() }, activeTransaction, cancellationToken: cancellationToken));
            cancellationToken.ThrowIfCancellationRequested();
            ownedTransaction?.Commit();
            logger?.LogInformation("Storage migration completed. BackfilledMultipartLinks={BackfilledMultipartLinks}, SkippedMissingTenantOrContent={SkippedMissingTenantOrContent}, UpdatedRows={UpdatedRows}",
                inserted, completedCount - sessions.Count, repaired);
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            if (logger is not null) logger.LogError(ex, "Storage reference migration failed; the migration transaction must be rolled back.");
            else Console.Error.WriteLine($"Storage reference migration failed: {ex.Message}");
            return false;
        }
    }

    private sealed class CompletedSession
    {
        public Guid UploadId { get; init; }
        public Guid TenantId { get; init; }
        public Guid StoredFileId { get; init; }
        public string FileName { get; init; } = string.Empty;
        public DateTime CreatedUtc { get; init; }
        public DateTime? CompletedUtc { get; init; }
        public long ExpectedSize { get; init; }
        public long StoredSize { get; init; }
        public string? ExpectedSha256 { get; init; }
        public string StoredSha256 { get; init; } = string.Empty;
    }
    private sealed class ExistingLink
    {
        public Guid TenantId { get; init; }
        public Guid StoredFileId { get; init; }
    }
}
