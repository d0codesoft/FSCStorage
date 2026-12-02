using Dapper;
using Microsoft.Data.Sqlite;
using SCP.StorageFSC.Data.Models;
using System.Data;
using SCP.StorageFSC.Services;

namespace SCP.StorageFSC.Data.Repositories
{
    public sealed class SystemSettingRepository : ISystemSettingRepository
    {
        private readonly IDbConnectionFactory _connectionFactory;

        public SystemSettingRepository(IDbConnectionFactory connectionFactory)
        {
            _connectionFactory = connectionFactory;
        }

        public async Task<SystemSettingsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                using var connection = _connectionFactory.CreateConnection();
                if (connection.State != ConnectionState.Open) connection.Open();
                using var transaction = connection.BeginTransaction();
                await EnsureDefaultsAsync(connection, transaction, cancellationToken);
                var snapshot = await ReadSnapshotAsync(connection, transaction, cancellationToken);
                _ = FileTransferSettingsPolicy.Read(snapshot.Settings);
                transaction.Commit();
                return snapshot;
            }
            catch (Exception ex) when (ex is SqliteException or DataException)
            {
                throw new RepositoryException("Failed to load the atomic settings snapshot.", ex);
            }
        }

        public async Task<SystemSettingsSnapshot> SaveSnapshotAsync(long expectedRevision, IReadOnlyList<SystemSetting> settings,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentOutOfRangeException.ThrowIfNegative(expectedRevision);
            if (settings.Count != 12 || settings.Select(setting => setting.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 12 ||
                settings.Any(setting => !FileTransferSettingsPolicy.IsManaged(setting.Name)))
                throw new ArgumentException("A complete managed settings snapshot is required.", nameof(settings));
            _ = FileTransferSettingsPolicy.Read(settings);
            try
            {
                using var connection = _connectionFactory.CreateConnection();
                if (connection.State != ConnectionState.Open) connection.Open();
                using var transaction = connection.BeginTransaction();
                await EnsureDefaultsAsync(connection, transaction, cancellationToken);
                var changed = await connection.ExecuteAsync(new CommandDefinition("""
                    UPDATE system_settings_configuration SET revision = revision + 1
                    WHERE id = 1 AND revision = @ExpectedRevision AND revision < 9223372036854775807;
                    """, new { ExpectedRevision = expectedRevision }, transaction, cancellationToken: cancellationToken));
                if (changed != 1) throw new SettingsRevisionConflictException();
                foreach (var setting in settings)
                    await UpsertCoreAsync(connection, transaction, setting, false, cancellationToken);
                var snapshot = await ReadSnapshotAsync(connection, transaction, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                transaction.Commit();
                return snapshot;
            }
            catch (Exception ex) when (ex is SqliteException or DataException)
            {
                throw new RepositoryException("Failed to save the atomic settings snapshot; the transaction was rolled back.", ex);
            }
        }

        private static async Task EnsureDefaultsAsync(IDbConnection connection, IDbTransaction transaction, CancellationToken cancellationToken)
        {
            var inserted = 0;
            foreach (var setting in FileTransferSettingsPolicy.ToSettings(FileTransferSettingsPolicy.Defaults))
                inserted += await UpsertCoreAsync(connection, transaction, setting, true, cancellationToken);
            if (inserted > 0)
            {
                var changed = await connection.ExecuteAsync(new CommandDefinition("""
                    UPDATE system_settings_configuration SET revision = revision + 1 WHERE id = 1 AND revision < 9223372036854775807;
                    """, transaction: transaction, cancellationToken: cancellationToken));
                if (changed != 1) throw new InvalidOperationException("The settings revision is exhausted or missing.");
            }
        }

        private static async Task<SystemSettingsSnapshot> ReadSnapshotAsync(IDbConnection connection, IDbTransaction transaction, CancellationToken cancellationToken)
        {
            using var results = await connection.QueryMultipleAsync(new CommandDefinition(
                "SELECT revision FROM system_settings_configuration WHERE id=1;" + SelectBaseSql + " ORDER BY name;",
                transaction: transaction, cancellationToken: cancellationToken));
            var revision = await results.ReadSingleAsync<long>();
            return new(revision, (await results.ReadAsync<SystemSetting>()).AsList());
        }

        private static Task<int> UpsertCoreAsync(IDbConnection connection, IDbTransaction? transaction, SystemSetting setting,
            bool insertOnly, CancellationToken cancellationToken)
        {
            var sql = """
                INSERT INTO system_settings(id,name,value,description,created_utc,updated_utc,row_version)
                VALUES(@Id,@Name,@Value,@Description,@CreatedUtc,@UpdatedUtc,@RowVersion)
                ON CONFLICT(name)
                """ + (insertOnly ? " DO NOTHING;" : """
                 DO UPDATE SET value=excluded.value, description=COALESCE(system_settings.description,excluded.description),
                 updated_utc=@NowUtc,row_version=@NewRowVersion;
                """);
            return connection.ExecuteAsync(new CommandDefinition(sql, new
            {
                setting.Id, setting.Name, setting.Value, setting.Description, setting.CreatedUtc, setting.UpdatedUtc,
                setting.RowVersion, NowUtc = DateTime.UtcNow, NewRowVersion = Guid.NewGuid()
            }, transaction, cancellationToken: cancellationToken));
        }

        public async Task<IReadOnlyList<SystemSetting>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            const string sql = SelectBaseSql + """

                ORDER BY name;
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();
                var settings = await connection.QueryAsync<SystemSetting>(new CommandDefinition(
                    sql,
                    cancellationToken: cancellationToken));

                return settings.AsList();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException("Failed to load system settings due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException("Failed to load system settings due to database error.", ex);
            }
        }

        public async Task<SystemSetting?> GetByNameAsync(
            string name,
            CancellationToken cancellationToken = default)
        {
            const string sql = SelectBaseSql + """

                WHERE name = @Name
                LIMIT 1;
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();
                return await connection.QuerySingleOrDefaultAsync<SystemSetting>(new CommandDefinition(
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
                throw new RepositoryException($"Failed to load system setting '{name}' due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to load system setting '{name}' due to database error.", ex);
            }
        }

        public async Task UpsertAsync(SystemSetting setting, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(setting);
            if (FileTransferSettingsPolicy.IsManaged(setting.Name))
                throw new ArgumentException("Managed settings must be saved atomically with an expected revision.", nameof(setting));

            const string sql = """
                INSERT INTO system_settings
                (
                    id,
                    name,
                    value,
                    description,
                    created_utc,
                    updated_utc,
                    row_version
                )
                VALUES
                (
                    @Id,
                    @Name,
                    @Value,
                    @Description,
                    @CreatedUtc,
                    @UpdatedUtc,
                    @RowVersion
                )
                ON CONFLICT(name) DO UPDATE SET
                    value = excluded.value,
                    description = excluded.description,
                    updated_utc = @NowUtc,
                    row_version = @NewRowVersion;
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();
                await connection.ExecuteAsync(new CommandDefinition(
                    sql,
                    new
                    {
                        setting.Id,
                        setting.Name,
                        setting.Value,
                        setting.Description,
                        setting.CreatedUtc,
                        setting.UpdatedUtc,
                        setting.RowVersion,
                        NowUtc = DateTime.UtcNow,
                        NewRowVersion = Guid.NewGuid()
                    },
                    cancellationToken: cancellationToken));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException($"Failed to save system setting '{setting.Name}' due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to save system setting '{setting.Name}' due to database error.", ex);
            }
        }

        private const string SelectBaseSql = """
            SELECT
                id AS Id,
                name AS Name,
                value AS Value,
                description AS Description,
                created_utc AS CreatedUtc,
                updated_utc AS UpdatedUtc,
                row_version AS RowVersion
            FROM system_settings
            """;
    }
}
