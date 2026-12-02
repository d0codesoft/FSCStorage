// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Dapper;
using System.Data;

namespace SCP.StorageFSC.Data.Schema;

/// <summary>Repair the historical multipart registration gap without replacing stored content or identifiers.</summary>
public sealed class DbSchemaV10 : DbSchemaBase
{
    /// <inheritdoc />
    public override int CurrentSchemaVersion => 10;
    /// <inheritdoc />
    public override string Name => "Link completed multipart content to tenants and repair reference counts";
    /// <summary>
    /// Gets an empty SQL batch because this migration runs its repair in the overridden application method.
    /// </summary>
    protected override string Sql => string.Empty;

    /// <summary>
    /// Backfills missing tenant links for completed uploads, validates existing links, and recalculates stored reference counts and usage.
    /// </summary>
    /// <param name="connection">Database connection used for the schema operation.</param>
    /// <param name="transaction">Existing migration transaction, or null to start and own one.</param>
    /// <param name="logger">Optional logger for repair totals and migration failures.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>True when the repair completes. False if a caught failure requires transaction rollback.</returns>
    /// <remarks>Completed sessions without a tenant or undeleted backing object are skipped. Matching inactive links are preserved.</remarks>
    /// <exception cref="OperationCanceledException">The operation is canceled.</exception>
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

    /// <summary>
    /// Projects the completed upload and backing object fields used to validate and create its tenant link.
    /// </summary>
    private sealed class CompletedSession
    {
        /// <summary>
        /// Gets or initializes the upload identifier reused for the repaired file link.
        /// </summary>
        public Guid UploadId { get; init; }
        /// <summary>
        /// Gets or initializes the internal identifier of the tenant that owns the upload.
        /// </summary>
        public Guid TenantId { get; init; }
        /// <summary>
        /// Gets or initializes the identifier of the registered backing object.
        /// </summary>
        public Guid StoredFileId { get; init; }
        /// <summary>
        /// Gets or initializes the original filename assigned to the tenant link.
        /// </summary>
        public string FileName { get; init; } = string.Empty;
        /// <summary>
        /// Gets or initializes the session creation time used when completion time is missing.
        /// </summary>
        public DateTime CreatedUtc { get; init; }
        /// <summary>
        /// Gets or initializes the recorded UTC completion time used for the backfilled file link.
        /// </summary>
        public DateTime? CompletedUtc { get; init; }
        /// <summary>
        /// Gets or initializes the session's recorded total size in bytes.
        /// </summary>
        public long ExpectedSize { get; init; }
        /// <summary>
        /// Gets or initializes the registered backing object size in bytes.
        /// </summary>
        public long StoredSize { get; init; }
        /// <summary>
        /// Gets or initializes the session's final digest, or null when no digest was recorded.
        /// </summary>
        public string? ExpectedSha256 { get; init; }
        /// <summary>
        /// Gets or initializes the digest recorded on the backing object.
        /// </summary>
        public string StoredSha256 { get; init; } = string.Empty;
    }
    /// <summary>
    /// Projects the owner and underlying object of a link already identified by the upload GUID.
    /// </summary>
    private sealed class ExistingLink
    {
        /// <summary>
        /// Gets or initializes the existing file link's tenant identifier.
        /// </summary>
        public Guid TenantId { get; init; }
        /// <summary>
        /// Gets or initializes the existing file link's backing object identifier.
        /// </summary>
        public Guid StoredFileId { get; init; }
    }
}
