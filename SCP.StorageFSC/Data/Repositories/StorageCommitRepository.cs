using Dapper;
using Microsoft.Data.Sqlite;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Data.Models;
using System.Data;

namespace SCP.StorageFSC.Data.Repositories;

/// <summary>Database half of the content publication protocol; callers hold the content gate around filesystem work.</summary>
public sealed class StorageCommitRepository(IDbConnectionFactory connections) : IStorageCommitRepository
{
    public async Task<StoredFile?> FindBySha256Async(string sha256, CancellationToken cancellationToken = default)
    {
        using var connection = connections.CreateConnection();
        return await connection.QuerySingleOrDefaultAsync<StoredFile>(new CommandDefinition(StoredSelect + " WHERE sha256=@Sha256;",
            new { Sha256 = sha256 }, cancellationToken: cancellationToken));
    }

    public async Task<IReadOnlyList<StoredFile>> GetAllStoredAsync(CancellationToken cancellationToken = default)
    {
        using var connection = connections.CreateConnection();
        return (await connection.QueryAsync<StoredFile>(new CommandDefinition(StoredSelect + " ORDER BY created_utc,id;",
            cancellationToken: cancellationToken))).AsList();
    }

    public async Task<StorageCommitResult> CommitAsync(StoredFile candidate, TenantFile? link, Guid? multipartUploadId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (candidate.Sha256.Length != 64 || !candidate.Sha256.All(Uri.IsHexDigit) || candidate.Crc32.Length != 8 ||
            !candidate.Crc32.All(Uri.IsHexDigit) || candidate.FileSize < 0 || string.IsNullOrWhiteSpace(candidate.PhysicalPath))
            throw new ArgumentException("A complete verified storage candidate is required.", nameof(candidate));
        if (link is not null && (link.TenantId == Guid.Empty || link.FileGuid == Guid.Empty || string.IsNullOrWhiteSpace(link.FileName)))
            throw new ArgumentException("A tenant file requires a tenant, file GUID and file name.", nameof(link));
        if (multipartUploadId.HasValue && (link is null || link.FileGuid != multipartUploadId.Value))
            throw new ArgumentException("Multipart completion requires a tenant link identified by its upload ID.", nameof(link));
        try
        {
            using var connection = connections.CreateConnection();
            if (connection.State != ConnectionState.Open) connection.Open();
            using var transaction = connection.BeginTransaction();
            var nowUtc = DateTime.UtcNow;
            if (link is not null)
            {
                var activeTenant = await connection.ExecuteScalarAsync<int>(Command("SELECT COUNT(*) FROM tenants WHERE id=@Id AND is_active=1;",
                    new { Id = link.TenantId }, transaction, cancellationToken));
                if (activeTenant != 1) throw new StorageTenantUnavailableException();
            }

            var stored = await connection.QuerySingleOrDefaultAsync<StoredFile>(Command(StoredSelect + " WHERE sha256=@Sha256;",
                new { candidate.Sha256 }, transaction, cancellationToken));
            var deduplicated = stored is not null;
            if (stored is not null)
            {
                if (!string.Equals(stored.Crc32, candidate.Crc32, StringComparison.OrdinalIgnoreCase) || stored.FileSize != candidate.FileSize ||
                    !string.Equals(stored.PhysicalPath.Replace('\\', '/'), candidate.PhysicalPath.Replace('\\', '/'), StringComparison.Ordinal))
                    throw new InvalidOperationException("The stored fingerprint or physical path differs from the verified candidate.");
                if (stored.IsDeleted)
                    await connection.ExecuteAsync(Command("UPDATE stored_files SET is_deleted=0,deleted_utc=NULL,updated_utc=@NowUtc,row_version=@Version WHERE id=@Id;",
                        new { stored.Id, NowUtc = nowUtc, Version = Guid.NewGuid() }, transaction, cancellationToken));
            }
            else
            {
                await connection.ExecuteAsync(Command("""
                    INSERT INTO stored_files(id,sha256,crc32,file_size,physical_path,original_file_name,content_type,state_compress,
                        reference_count,is_deleted,deleted_utc,created_utc,updated_utc,row_version)
                    VALUES(@Id,@Sha256,@Crc32,@FileSize,@PhysicalPath,@OriginalFileName,@ContentType,@StateCompress,0,0,NULL,@CreatedUtc,NULL,@RowVersion);
                    """, new
                {
                    candidate.Id, candidate.Sha256, candidate.Crc32, candidate.FileSize, candidate.PhysicalPath, candidate.OriginalFileName,
                    candidate.ContentType, StateCompress = (short)candidate.StateCompress, candidate.CreatedUtc, candidate.RowVersion
                }, transaction, cancellationToken));
                stored = candidate;
            }

            if (multipartUploadId.HasValue)
                await ValidateMultipartAsync(connection, transaction, multipartUploadId.Value, link!, stored, cancellationToken);

            TenantFile? persistedLink = null;
            Guid? oldStoredId = null;
            if (link is not null)
            {
                persistedLink = await connection.QuerySingleOrDefaultAsync<TenantFile>(Command(LinkSelect + " WHERE file_guid=@FileGuid;",
                    new { link.FileGuid }, transaction, cancellationToken));
                if (persistedLink is not null)
                {
                    if (persistedLink.TenantId != link.TenantId) throw new StorageTenantUnavailableException("The file GUID belongs to another tenant.");
                    if (!persistedLink.IsActive) throw new InvalidOperationException("The existing file GUID was deleted and cannot be resurrected by a retry.");
                    if (persistedLink.StoredFileId != stored.Id) throw new InvalidOperationException("The file GUID already identifies different content.");
                }
                else if (!string.IsNullOrEmpty(link.ExternalKey))
                {
                    persistedLink = await connection.QueryFirstOrDefaultAsync<TenantFile>(Command(LinkSelect + """
                         WHERE tenant_id=@TenantId AND external_key=@ExternalKey AND is_active=1 ORDER BY created_utc,id LIMIT 1;
                        """, new { link.TenantId, link.ExternalKey }, transaction, cancellationToken));
                }

                if (persistedLink is null)
                {
                    await connection.ExecuteAsync(Command("""
                        INSERT INTO tenant_files(id,tenant_id,stored_file_id,file_guid,file_name,category,external_key,is_active,deleted_utc,created_utc,updated_utc,row_version)
                        VALUES(@Id,@TenantId,@StoredFileId,@FileGuid,@FileName,@Category,@ExternalKey,1,NULL,@CreatedUtc,NULL,@RowVersion);
                        """, new { link.Id, link.TenantId, StoredFileId = stored.Id, link.FileGuid, link.FileName, link.Category, link.ExternalKey, link.CreatedUtc, link.RowVersion }, transaction, cancellationToken));
                    persistedLink = link;
                }
                else
                {
                    oldStoredId = persistedLink.StoredFileId;
                    await connection.ExecuteAsync(Command("""
                        UPDATE tenant_files SET stored_file_id=@StoredFileId,file_name=@FileName,category=@Category,external_key=@ExternalKey,
                            updated_utc=@NowUtc,row_version=@Version WHERE id=@Id AND is_active=1;
                        """, new { persistedLink.Id, StoredFileId = stored.Id, link.FileName, link.Category, link.ExternalKey, NowUtc = nowUtc, Version = Guid.NewGuid() }, transaction, cancellationToken));
                }
                persistedLink = await connection.QuerySingleAsync<TenantFile>(Command(LinkSelect + " WHERE id=@Id;", new { persistedLink.Id }, transaction, cancellationToken));
            }

            await RecountAsync(connection, transaction, stored.Id, nowUtc, cancellationToken);
            if (oldStoredId.HasValue && oldStoredId != stored.Id)
                await RecountAsync(connection, transaction, oldStoredId.Value, nowUtc, cancellationToken);
            if (link is not null) await UpdateTenantUsageAsync(connection, transaction, link.TenantId, nowUtc, cancellationToken);
            if (multipartUploadId.HasValue)
                await connection.ExecuteAsync(Command("""
                    UPDATE multipart_upload_sessions SET status=3,stored_file_id=@StoredFileId,final_checksum_sha256=@Sha256,
                        completed_at_utc=COALESCE(completed_at_utc,@NowUtc),updated_utc=@NowUtc,row_version=@Version,
                        error_code=NULL,error_message=NULL,failed_at_utc=NULL WHERE upload_id=@UploadId;
                    """, new { StoredFileId = stored.Id, stored.Sha256, UploadId = multipartUploadId.Value, NowUtc = nowUtc, Version = Guid.NewGuid() }, transaction, cancellationToken));
            stored = await connection.QuerySingleAsync<StoredFile>(Command(StoredSelect + " WHERE id=@Id;", new { stored.Id }, transaction, cancellationToken));
            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
            return new(stored, persistedLink, deduplicated);
        }
        catch (Exception ex) when (ex is SqliteException or DataException)
        {
            throw new RepositoryException("The storage metadata commit failed and was rolled back.", ex);
        }
    }

    public async Task<StoredFile?> DeleteTenantFileAsync(Guid tenantId, Guid fileGuid, CancellationToken cancellationToken = default)
    {
        try
        {
            using var connection = connections.CreateConnection();
            if (connection.State != ConnectionState.Open) connection.Open();
            using var transaction = connection.BeginTransaction();
            var link = await connection.QuerySingleOrDefaultAsync<TenantFile>(Command(LinkSelect + " WHERE tenant_id=@TenantId AND file_guid=@FileGuid AND is_active=1;",
                new { TenantId = tenantId, FileGuid = fileGuid }, transaction, cancellationToken));
            if (link is null) { transaction.Commit(); return null; }
            var nowUtc = DateTime.UtcNow;
            await connection.ExecuteAsync(Command("UPDATE tenant_files SET is_active=0,deleted_utc=@NowUtc,updated_utc=@NowUtc,row_version=@Version WHERE id=@Id;",
                new { link.Id, NowUtc = nowUtc, Version = Guid.NewGuid() }, transaction, cancellationToken));
            await RecountAsync(connection, transaction, link.StoredFileId, nowUtc, cancellationToken);
            await UpdateTenantUsageAsync(connection, transaction, tenantId, nowUtc, cancellationToken);
            var stored = await connection.QuerySingleOrDefaultAsync<StoredFile>(Command(StoredSelect + " WHERE id=@Id;", new { Id = link.StoredFileId }, transaction, cancellationToken));
            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
            return stored;
        }
        catch (Exception ex) when (ex is SqliteException or DataException)
        {
            throw new RepositoryException("Failed to atomically delete the tenant file.", ex);
        }
    }

    public async Task<StoredFile?> MarkOrphanDeletedAsync(Guid storedId, CancellationToken cancellationToken = default)
    {
        try
        {
            using var connection = connections.CreateConnection();
            if (connection.State != ConnectionState.Open) connection.Open();
            using var transaction = connection.BeginTransaction();
            var stored = await connection.QuerySingleOrDefaultAsync<StoredFile>(Command(StoredSelect + """
                 WHERE id=@Id AND reference_count<=0 AND NOT EXISTS(SELECT 1 FROM tenant_files tf WHERE tf.stored_file_id=stored_files.id AND tf.is_active=1);
                """, new { Id = storedId }, transaction, cancellationToken));
            if (stored is null) { transaction.Commit(); return null; }
            await connection.ExecuteAsync(Command("UPDATE stored_files SET reference_count=0,is_deleted=1,deleted_utc=COALESCE(deleted_utc,@NowUtc),updated_utc=@NowUtc,row_version=@Version WHERE id=@Id;",
                new { Id = storedId, NowUtc = DateTime.UtcNow, Version = Guid.NewGuid() }, transaction, cancellationToken));
            stored = await connection.QuerySingleAsync<StoredFile>(Command(StoredSelect + " WHERE id=@Id;", new { Id = storedId }, transaction, cancellationToken));
            transaction.Commit();
            return stored;
        }
        catch (Exception ex) when (ex is SqliteException or DataException)
        {
            throw new RepositoryException("Failed to mark the orphaned content deleted.", ex);
        }
    }

    private static async Task ValidateMultipartAsync(IDbConnection connection, IDbTransaction transaction, Guid uploadId, TenantFile link,
        StoredFile stored, CancellationToken cancellationToken)
    {
        var session = await connection.QuerySingleOrDefaultAsync<MultipartCommitSession>(Command("""
            SELECT tenant_id AS TenantId,status AS Status,total_file_size AS TotalFileSize,stored_file_id AS StoredFileId,
                expected_checksum_sha256 AS ExpectedChecksumSha256,final_checksum_sha256 AS FinalChecksumSha256
            FROM multipart_upload_sessions WHERE upload_id=@UploadId;
            """, new { UploadId = uploadId }, transaction, cancellationToken));
        if (session is null) throw new InvalidOperationException("The multipart session does not exist.");
        if (session.TenantId != link.TenantId) throw new StorageTenantUnavailableException("The multipart session belongs to another tenant.");
        if (session.Status is not (2 or 3)) throw new InvalidOperationException("The multipart session is not completing or completed.");
        if (session.TotalFileSize != stored.FileSize ||
            !string.IsNullOrWhiteSpace(session.ExpectedChecksumSha256) && !session.ExpectedChecksumSha256.Equals(stored.Sha256, StringComparison.OrdinalIgnoreCase) ||
            session.Status == 3 && (session.StoredFileId != stored.Id ||
                !string.IsNullOrWhiteSpace(session.FinalChecksumSha256) && !session.FinalChecksumSha256.Equals(stored.Sha256, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("The multipart completion fingerprint does not match its session.");
    }

    private static Task<int> RecountAsync(IDbConnection connection, IDbTransaction transaction, Guid storedId, DateTime nowUtc, CancellationToken cancellationToken) =>
        connection.ExecuteAsync(Command("""
            UPDATE stored_files SET reference_count=(SELECT COUNT(*) FROM tenant_files WHERE stored_file_id=@Id AND is_active=1),
                updated_utc=@NowUtc,row_version=@Version WHERE id=@Id;
            """, new { Id = storedId, NowUtc = nowUtc, Version = Guid.NewGuid() }, transaction, cancellationToken));

    private static Task<int> UpdateTenantUsageAsync(IDbConnection connection, IDbTransaction transaction, Guid tenantId, DateTime nowUtc, CancellationToken cancellationToken) =>
        connection.ExecuteAsync(Command("""
            UPDATE tenants SET total_size_bytes=COALESCE((SELECT SUM(sf.file_size) FROM tenant_files tf
                INNER JOIN stored_files sf ON sf.id=tf.stored_file_id
                WHERE tf.tenant_id=@TenantId AND tf.is_active=1 AND sf.is_deleted=0),0),
                updated_utc=@NowUtc,row_version=@Version WHERE id=@TenantId;
            """, new { TenantId = tenantId, NowUtc = nowUtc, Version = Guid.NewGuid() }, transaction, cancellationToken));

    private static CommandDefinition Command(string sql, object? parameters, IDbTransaction transaction, CancellationToken ct) => new(sql, parameters, transaction, cancellationToken: ct);
    private const string StoredSelect = """
        SELECT id AS Id,sha256 AS Sha256,crc32 AS Crc32,file_size AS FileSize,physical_path AS PhysicalPath,
            original_file_name AS OriginalFileName,content_type AS ContentType,state_compress AS StateCompress,reference_count AS ReferenceCount,
            is_deleted AS IsDeleted,deleted_utc AS DeletedUtc,created_utc AS CreatedUtc,updated_utc AS UpdatedUtc,row_version AS RowVersion FROM stored_files
        """;
    private const string LinkSelect = """
        SELECT id AS Id,tenant_id AS TenantId,stored_file_id AS StoredFileId,file_guid AS FileGuid,file_name AS FileName,
            category AS Category,external_key AS ExternalKey,is_active AS IsActive,deleted_utc AS DeletedUtc,
            created_utc AS CreatedUtc,updated_utc AS UpdatedUtc,row_version AS RowVersion FROM tenant_files
        """;
    private sealed class MultipartCommitSession
    {
        public Guid TenantId { get; init; }
        public int Status { get; init; }
        public long TotalFileSize { get; init; }
        public Guid? StoredFileId { get; init; }
        public string? ExpectedChecksumSha256 { get; init; }
        public string? FinalChecksumSha256 { get; init; }
    }
}
