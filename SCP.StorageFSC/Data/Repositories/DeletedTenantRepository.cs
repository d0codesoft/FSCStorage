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
    /// Persists tombstone records for deleted tenants and queries work pending storage cleanup.
    /// </summary>
    public sealed class DeletedTenantRepository : IDeletedTenantRepository
    {
        /// <summary>
        /// Factory used to open connections for tenant cleanup metadata.
        /// </summary>
        private readonly IDbConnectionFactory _connectionFactory;

        /// <summary>
        /// Initializes a new instance of the deleted tenant repository.
        /// </summary>
        /// <param name="connectionFactory">Factory supplying the SQLite database connections used by the repository.</param>
        public DeletedTenantRepository(IDbConnectionFactory connectionFactory)
        {
            _connectionFactory = connectionFactory;
        }

        /// <inheritdoc />
        public async Task<bool> InsertAsync(DeletedTenant deletedTenant, CancellationToken cancellationToken = default)
        {
            const string sql = """
                INSERT INTO deleted_tenants
                (
                    id,
                    tenant_id,
                    user_id,
                    tenant_guid,
                    tenant_name,
                    deleted_utc,
                    cleanup_completed_utc,
                    created_utc,
                    updated_utc,
                    row_version
                )
                VALUES
                (
                    @Id,
                    @TenantId,
                    @UserId,
                    @TenantGuid,
                    @TenantName,
                    @DeletedUtc,
                    @CleanupCompletedUtc,
                    @CreatedUtc,
                    @UpdatedUtc,
                    @RowVersion
                );
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();
                var affected = await connection.ExecuteAsync(new CommandDefinition(
                    sql,
                    deletedTenant,
                    cancellationToken: cancellationToken));

                return affected > 0;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException($"Failed to insert deleted tenant '{deletedTenant.TenantId}' due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to insert deleted tenant '{deletedTenant.TenantId}' due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<DeletedTenant>> GetPendingCleanupAsync(CancellationToken cancellationToken = default)
        {
            const string sql = """
                SELECT
                    id AS Id,
                    tenant_id AS TenantId,
                    user_id AS UserId,
                    tenant_guid AS TenantGuid,
                    tenant_name AS TenantName,
                    deleted_utc AS DeletedUtc,
                    cleanup_completed_utc AS CleanupCompletedUtc,
                    created_utc AS CreatedUtc,
                    updated_utc AS UpdatedUtc,
                    row_version AS RowVersion
                FROM deleted_tenants
                WHERE cleanup_completed_utc IS NULL
                ORDER BY deleted_utc, id;
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();
                var rows = await connection.QueryAsync<DeletedTenant>(new CommandDefinition(
                    sql,
                    cancellationToken: cancellationToken));

                return rows.ToList();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException("Failed to load pending deleted tenants due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException("Failed to load pending deleted tenants due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public async Task<int> MarkCleanupCompletedAsync(
            IReadOnlyCollection<Guid> ids,
            DateTime completedUtc,
            CancellationToken cancellationToken = default)
        {
            if (ids.Count == 0)
                return 0;

            const string sql = """
                UPDATE deleted_tenants
                SET
                    cleanup_completed_utc = @CompletedUtc,
                    updated_utc = @CompletedUtc,
                    row_version = @RowVersion
                WHERE id = @Id
                  AND cleanup_completed_utc IS NULL;
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();
                if (connection.State != ConnectionState.Open) connection.Open();
                using var transaction = connection.BeginTransaction();
                var updated = 0;
                // Dapper's list expansion does not apply our Guid scalar handler. Bind
                // each identifier normally so SQLite comparisons remain BLOB(16).
                foreach (var id in ids.Distinct())
                    updated += await connection.ExecuteAsync(new CommandDefinition(sql,
                        new { Id = id, CompletedUtc = completedUtc, RowVersion = Guid.NewGuid() }, transaction,
                        cancellationToken: cancellationToken));
                cancellationToken.ThrowIfCancellationRequested();
                transaction.Commit();
                return updated;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException("Failed to mark deleted tenant cleanup as completed due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException("Failed to mark deleted tenant cleanup as completed due to database error.", ex);
            }
        }
    }
}
