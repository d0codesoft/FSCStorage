// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Dapper;
using Microsoft.Data.Sqlite;
using SCP.StorageFSC.Data.Models;
using System.Data;

namespace SCP.StorageFSC.Data.Repositories
{
    /// <summary>
    /// Stores tenant file links in SQLite and filters inactive links from active file queries.
    /// </summary>
    public sealed class TenantFileRepository : ITenantFileRepository
    {
        /// <summary>
        /// Connection factory for tenant file link queries and updates.
        /// </summary>
        private readonly IDbConnectionFactory _connectionFactory;

        /// <summary>
        /// Initializes a new instance of the repository.
        /// </summary>
        /// <param name="connectionFactory">Factory supplying connections for tenant file link queries and updates.</param>
        public TenantFileRepository(IDbConnectionFactory connectionFactory)
        {
            _connectionFactory = connectionFactory;
        }

        /// <inheritdoc />
        public async Task<Guid> InsertAsync(TenantFile tenantFile, CancellationToken cancellationToken = default)
        {
            const string sql = """
                INSERT INTO tenant_files
                (
                    id,
                    tenant_id,
                    stored_file_id,
                    file_guid,
                    file_name,
                    category,
                    external_key,
                    is_active,
                    created_utc,
                    updated_utc,
                    row_version,
                    deleted_utc
                )
                VALUES
                (
                    @Id,
                    @TenantId,
                    @StoredFileId,
                    @FileGuid,
                    @FileName,
                    @Category,
                    @ExternalKey,
                    @IsActive,
                    @CreatedUtc,
                    @UpdatedUtc,
                    @RowVersion,
                    @DeletedUtc
                );
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();

                await connection.ExecuteAsync(new CommandDefinition(
                    sql,
                    new
                    {
                        tenantFile.Id,
                        tenantFile.TenantId,
                        tenantFile.StoredFileId,
                        tenantFile.FileGuid,
                        tenantFile.FileName,
                        tenantFile.Category,
                        tenantFile.ExternalKey,
                        IsActive = tenantFile.IsActive ? 1 : 0,
                        tenantFile.CreatedUtc,
                        tenantFile.UpdatedUtc,
                        tenantFile.RowVersion,
                        tenantFile.DeletedUtc
                    },
                    cancellationToken: cancellationToken));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException($"Failed to insert tenant file '{tenantFile.Id}' due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to insert tenant file '{tenantFile.Id}' due to database error.", ex);
            }

            return tenantFile.Id;
        }

        /// <inheritdoc />
        public async Task<TenantFile?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            const string sql = """
                SELECT
                    id AS Id,
                    tenant_id AS TenantId,
                    stored_file_id AS StoredFileId,
                    file_guid AS FileGuid,
                    file_name AS FileName,
                    category AS Category,
                    external_key AS ExternalKey,
                    is_active AS IsActive,
                    created_utc AS CreatedUtc,
                    updated_utc AS UpdatedUtc,
                    row_version AS RowVersion,
                    deleted_utc AS DeletedUtc
                FROM tenant_files
                WHERE id = @Id
                LIMIT 1;
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();
                return await connection.QuerySingleOrDefaultAsync<TenantFile>(new CommandDefinition(
                    sql,
                    new { Id = id },
                    cancellationToken: cancellationToken));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException($"Failed to load tenant file by id '{id}' due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to load tenant file by id '{id}' due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public async Task<TenantFile?> GetByFileGuidAsync(Guid fileGuid, CancellationToken cancellationToken = default)
        {
            const string sql = """
                SELECT
                    id AS Id,
                    tenant_id AS TenantId,
                    stored_file_id AS StoredFileId,
                    file_guid AS FileGuid,
                    file_name AS FileName,
                    category AS Category,
                    external_key AS ExternalKey,
                    is_active AS IsActive,
                    created_utc AS CreatedUtc,
                    updated_utc AS UpdatedUtc,
                    row_version AS RowVersion,
                    deleted_utc AS DeletedUtc
                FROM tenant_files
                WHERE file_guid = @FileGuid
                  AND is_active = 1
                LIMIT 1;
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();
                return await connection.QuerySingleOrDefaultAsync<TenantFile>(new CommandDefinition(
                    sql,
                    new { FileGuid = fileGuid },
                    cancellationToken: cancellationToken));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException($"Failed to load tenant file by file guid '{fileGuid}' due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to load tenant file by file guid '{fileGuid}' due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public async Task<TenantFile?> GetByTenantAndFileGuidAsync(Guid tenantId, Guid fileGuid, CancellationToken cancellationToken = default)
        {
            const string sql = """
                SELECT
                    id AS Id,
                    tenant_id AS TenantId,
                    stored_file_id AS StoredFileId,
                    file_guid AS FileGuid,
                    file_name AS FileName,
                    category AS Category,
                    external_key AS ExternalKey,
                    is_active AS IsActive,
                    created_utc AS CreatedUtc,
                    updated_utc AS UpdatedUtc,
                    row_version AS RowVersion,
                    deleted_utc AS DeletedUtc
                FROM tenant_files
                WHERE tenant_id = @TenantId
                  AND file_guid = @FileGuid
                  AND is_active = 1
                LIMIT 1;
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();
                return await connection.QuerySingleOrDefaultAsync<TenantFile>(new CommandDefinition(
                    sql,
                    new
                    {
                        TenantId = tenantId,
                        FileGuid = fileGuid
                    },
                    cancellationToken: cancellationToken));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException($"Failed to load tenant file for tenant '{tenantId}' and file guid '{fileGuid}' due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to load tenant file for tenant '{tenantId}' and file guid '{fileGuid}' due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public async Task<TenantFile?> GetByNameAsync(string name, CancellationToken cancellationToken = default)
        {
            const string sql = """
                SELECT
                    id AS Id,
                    tenant_id AS TenantId,
                    stored_file_id AS StoredFileId,
                    file_guid AS FileGuid,
                    file_name AS FileName,
                    category AS Category,
                    external_key AS ExternalKey,
                    is_active AS IsActive,
                    created_utc AS CreatedUtc,
                    updated_utc AS UpdatedUtc,
                    row_version AS RowVersion,
                    deleted_utc AS DeletedUtc
                FROM tenant_files
                WHERE file_name = @Name
                  AND is_active = 1
                LIMIT 1;
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();
                return await connection.QuerySingleOrDefaultAsync<TenantFile>(new CommandDefinition(
                    sql,
                    new { Name = name },
                    cancellationToken: cancellationToken));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException($"Failed to load tenant file by name '{name}' due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to load tenant file by name '{name}' due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<TenantFile>> GetByTenantIdAsync(Guid tenantId, CancellationToken cancellationToken = default)
        {
            const string sql = """
                SELECT
                    id AS Id,
                    tenant_id AS TenantId,
                    stored_file_id AS StoredFileId,
                    file_guid AS FileGuid,
                    file_name AS FileName,
                    category AS Category,
                    external_key AS ExternalKey,
                    is_active AS IsActive,
                    created_utc AS CreatedUtc,
                    updated_utc AS UpdatedUtc,
                    row_version AS RowVersion,
                    deleted_utc AS DeletedUtc
                FROM tenant_files
                WHERE tenant_id = @TenantId
                  AND is_active = 1
                ORDER BY id;
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();
                var rows = await connection.QueryAsync<TenantFile>(new CommandDefinition(
                    sql,
                    new { TenantId = tenantId },
                    cancellationToken: cancellationToken));

                return rows.ToList();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException($"Failed to load tenant files for tenant '{tenantId}' due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to load tenant files for tenant '{tenantId}' due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<TenantFile>> GetByStoredFileIdAsync(Guid storedFileId, CancellationToken cancellationToken = default)
        {
            const string sql = """
                SELECT
                    id AS Id,
                    tenant_id AS TenantId,
                    stored_file_id AS StoredFileId,
                    file_guid AS FileGuid,
                    file_name AS FileName,
                    category AS Category,
                    external_key AS ExternalKey,
                    is_active AS IsActive,
                    created_utc AS CreatedUtc,
                    updated_utc AS UpdatedUtc,
                    row_version AS RowVersion,
                    deleted_utc AS DeletedUtc
                FROM tenant_files
                WHERE stored_file_id = @StoredFileId
                  AND is_active = 1
                ORDER BY id;
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();
                var rows = await connection.QueryAsync<TenantFile>(new CommandDefinition(
                    sql,
                    new { StoredFileId = storedFileId },
                    cancellationToken: cancellationToken));

                return rows.ToList();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException($"Failed to load tenant files for stored file '{storedFileId}' due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to load tenant files for stored file '{storedFileId}' due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<TenantFile>> GetByTenantIdsAsync(IReadOnlyCollection<Guid> tenantIds, CancellationToken cancellationToken = default)
        {
            if (tenantIds.Count == 0)
                return [];

            const string sql = """
                SELECT
                    id AS Id,
                    tenant_id AS TenantId,
                    stored_file_id AS StoredFileId,
                    file_guid AS FileGuid,
                    file_name AS FileName,
                    category AS Category,
                    external_key AS ExternalKey,
                    is_active AS IsActive,
                    created_utc AS CreatedUtc,
                    updated_utc AS UpdatedUtc,
                    row_version AS RowVersion,
                    deleted_utc AS DeletedUtc
                FROM tenant_files
                WHERE tenant_id IN @TenantIds
                  AND is_active = 1
                ORDER BY tenant_id, id;
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();
                var rows = await connection.QueryAsync<TenantFile>(new CommandDefinition(
                    sql,
                    new { TenantIds = tenantIds },
                    cancellationToken: cancellationToken));

                return rows.ToList();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException("Failed to load tenant files for multiple tenants due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException("Failed to load tenant files for multiple tenants due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public async Task<TenantFile?> GetByTenantAndExternalKeyAsync(Guid tenantId, string externalKey, CancellationToken cancellationToken = default)
        {
            const string sql = """
                SELECT
                    id AS Id,
                    tenant_id AS TenantId,
                    stored_file_id AS StoredFileId,
                    file_guid AS FileGuid,
                    file_name AS FileName,
                    category AS Category,
                    external_key AS ExternalKey,
                    is_active AS IsActive,
                    created_utc AS CreatedUtc,
                    updated_utc AS UpdatedUtc,
                    row_version AS RowVersion,
                    deleted_utc AS DeletedUtc
                FROM tenant_files
                WHERE tenant_id = @TenantId
                  AND external_key = @ExternalKey
                  AND is_active = 1
                LIMIT 1;
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();
                return await connection.QuerySingleOrDefaultAsync<TenantFile>(new CommandDefinition(
                    sql,
                    new
                    {
                        TenantId = tenantId,
                        ExternalKey = externalKey
                    },
                    cancellationToken: cancellationToken));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException($"Failed to load tenant file for tenant '{tenantId}' and external key '{externalKey}' due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to load tenant file for tenant '{tenantId}' and external key '{externalKey}' due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public async Task<bool> SoftDeleteAsync(Guid id, DateTime deletedUtc, CancellationToken cancellationToken = default)
        {
            const string sql = """
                UPDATE tenant_files
                SET
                    is_active = 0,
                    deleted_utc = @DeletedUtc
                WHERE id = @Id
                  AND is_active = 1;
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();
                var affected = await connection.ExecuteAsync(new CommandDefinition(
                    sql,
                    new
                    {
                        Id = id,
                        DeletedUtc = deletedUtc
                    },
                    cancellationToken: cancellationToken));

                return affected > 0;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException($"Failed to soft-delete tenant file '{id}' due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to soft-delete tenant file '{id}' due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        {
            const string sql = "DELETE FROM tenant_files WHERE id = @Id;";

            try
            {
                using var connection = _connectionFactory.CreateConnection();
                var affected = await connection.ExecuteAsync(new CommandDefinition(
                    sql,
                    new { Id = id },
                    cancellationToken: cancellationToken));

                return affected > 0;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException($"Failed to delete tenant file '{id}' due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to delete tenant file '{id}' due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public async Task<TenantFile?> GetByExternalKeyAsync(Guid tenantId, string externalKey, CancellationToken cancellationToken = default)
        {
            const string sql = """
                SELECT
                    id AS Id,
                    tenant_id AS TenantId,
                    stored_file_id AS StoredFileId,
                    file_guid AS FileGuid,
                    file_name AS FileName,
                    category AS Category,
                    external_key AS ExternalKey,
                    is_active AS IsActive,
                    created_utc AS CreatedUtc,
                    updated_utc AS UpdatedUtc,
                    row_version AS RowVersion,
                    deleted_utc AS DeletedUtc
                FROM tenant_files
                WHERE tenant_id = @TenantId
                  AND external_key = @ExternalKey
                  AND is_active = 1
                LIMIT 1;
                """;
            try
            {
                using var connection = _connectionFactory.CreateConnection();
                return await connection.QuerySingleOrDefaultAsync<TenantFile>(new CommandDefinition(
                    sql,
                    new { TenantId = tenantId, ExternalKey = externalKey },
                    cancellationToken: cancellationToken));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException($"Failed to load tenant file by external key '{externalKey}' due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to load tenant file by external key '{externalKey}' due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public async Task<bool> UpdateAsync(TenantFile tenantFile, CancellationToken cancellationToken = default)
        {
            const string sql = """
                UPDATE tenant_files
                SET
                    tenant_id = @TenantId,
                    stored_file_id = @StoredFileId,
                    file_guid = @FileGuid,
                    file_name = @FileName,
                    category = @Category,
                    external_key = @ExternalKey,
                    is_active = @IsActive,
                    updated_utc = @UpdatedUtc,
                    row_version = @RowVersion
                WHERE id = @Id
                  AND is_active = 1;
                """;
            try
            {
                tenantFile.MarkUpdated();
                using var connection = _connectionFactory.CreateConnection();
                var affected = await connection.ExecuteAsync(new CommandDefinition(
                    sql,
                    new
                    {
                        tenantFile.Id,
                        tenantFile.TenantId,
                        tenantFile.StoredFileId,
                        tenantFile.FileGuid,
                        tenantFile.FileName,
                        tenantFile.Category,
                        tenantFile.ExternalKey,
                        IsActive = tenantFile.IsActive ? 1 : 0,
                        tenantFile.UpdatedUtc,
                        tenantFile.RowVersion
                    },
                    cancellationToken: cancellationToken));
                return affected > 0;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException($"Failed to update tenant file '{tenantFile.Id}' due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to update tenant file '{tenantFile.Id}' due to database error.", ex);
            }
        }
    }
}
