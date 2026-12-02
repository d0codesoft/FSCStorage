using Dapper;
using Microsoft.Data.Sqlite;
using scp.filestorage.Data.Models;
using SCP.StorageFSC.Data;
using System.Data;

namespace scp.filestorage.Data.Repositories
{
    public sealed class UserTwoFactorMethodRepository : IUserTwoFactorMethodRepository
    {
        private readonly IDbConnectionFactory _connectionFactory;

        public UserTwoFactorMethodRepository(IDbConnectionFactory connectionFactory)
        {
            _connectionFactory = connectionFactory;
        }

        public async Task<bool> InsertAsync(UserTwoFactorMethod method, CancellationToken cancellationToken = default)
        {
            const string sql = """
                INSERT INTO user_two_factor_methods
                (
                    id, user_id, method_type, is_enabled, is_confirmed, is_default,
                    secret_encrypted, destination, masked_destination,
                    confirmed_utc, last_used_utc, last_used_time_step,
                    failed_attempt_count, last_failed_attempt_utc, locked_until_utc,
                    created_utc, updated_utc, row_version
                )
                VALUES
                (
                    @Id, @UserId, @MethodType, @IsEnabled, @IsConfirmed, @IsDefault,
                    @SecretEncrypted, @Destination, @MaskedDestination,
                    @ConfirmedUtc, @LastUsedUtc, @LastUsedTimeStep,
                    @FailedAttemptCount, @LastFailedAttemptUtc, @LockedUntilUtc,
                    @CreatedUtc, @UpdatedUtc, @RowVersion
                );
                """;

            return await ExecuteAsync(sql, ToDbParams(method), $"Failed to insert 2FA method '{method.Id}'.", cancellationToken);
        }

        public Task<UserTwoFactorMethod?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            const string sql = SelectSql + """

                WHERE id = @Id
                LIMIT 1;
                """;

            return QuerySingleAsync(sql, new { Id = id }, $"Failed to load 2FA method '{id}'.", cancellationToken);
        }

        public async Task<IReadOnlyList<UserTwoFactorMethod>> GetByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            const string sql = SelectSql + """

                WHERE user_id = @UserId
                ORDER BY is_default DESC, method_type;
                """;

            return await QueryListAsync(sql, new { UserId = userId }, $"Failed to load 2FA methods for user '{userId}'.", cancellationToken);
        }

        public Task<UserTwoFactorMethod?> GetDefaultAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            const string sql = SelectSql + """

                WHERE user_id = @UserId
                  AND is_default = 1
                  AND is_enabled = 1
                  AND is_confirmed = 1
                LIMIT 1;
                """;

            return QuerySingleAsync(sql, new { UserId = userId }, $"Failed to load default 2FA method for user '{userId}'.", cancellationToken);
        }

        public Task<UserTwoFactorMethod?> GetByUserAndTypeAsync(Guid userId, TwoFactorMethodType methodType, CancellationToken cancellationToken = default)
        {
            const string sql = SelectSql + """

                WHERE user_id = @UserId
                  AND method_type = @MethodType
                LIMIT 1;
                """;

            return QuerySingleAsync(sql, new { UserId = userId, MethodType = (int)methodType }, $"Failed to load 2FA method for user '{userId}'.", cancellationToken);
        }

        public Task<bool> UpdateAsync(UserTwoFactorMethod method, CancellationToken cancellationToken = default)
        {
            const string sql = """
                UPDATE user_two_factor_methods
                SET
                    method_type = @MethodType,
                    is_enabled = @IsEnabled,
                    is_confirmed = @IsConfirmed,
                    is_default = @IsDefault,
                    secret_encrypted = @SecretEncrypted,
                    destination = @Destination,
                    masked_destination = @MaskedDestination,
                    confirmed_utc = @ConfirmedUtc,
                    last_used_utc = @LastUsedUtc,
                    last_used_time_step = CASE
                        WHEN secret_encrypted IS NOT @SecretEncrypted THEN @LastUsedTimeStep
                        WHEN @LastUsedTimeStep IS NULL THEN last_used_time_step
                        ELSE MAX(COALESCE(last_used_time_step, @LastUsedTimeStep), @LastUsedTimeStep) END,
                    failed_attempt_count = @FailedAttemptCount,
                    last_failed_attempt_utc = @LastFailedAttemptUtc,
                    locked_until_utc = @LockedUntilUtc,
                    updated_utc = @UpdatedUtc,
                    row_version = @RowVersion
                WHERE id = @Id;
                """;

            return ExecuteAsync(sql, ToDbParams(method), $"Failed to update 2FA method '{method.Id}'.", cancellationToken);
        }

        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        {
            const string sql = "DELETE FROM user_two_factor_methods WHERE id = @Id;";
            return ExecuteAsync(sql, new { Id = id }, $"Failed to delete 2FA method '{id}'.", cancellationToken);
        }

        public Task<bool> TryUseTimeStepAsync(Guid id, string secretEncrypted, long timeStep, CancellationToken cancellationToken = default)
        {
            const string sql = """
                UPDATE user_two_factor_methods
                SET last_used_time_step = @TimeStep, last_used_utc = @UtcNow,
                    failed_attempt_count = 0, last_failed_attempt_utc = NULL,
                    updated_utc = @UtcNow, row_version = @RowVersion
                WHERE id = @Id AND secret_encrypted = @SecretEncrypted
                  AND is_enabled = 1 AND is_confirmed = 1
                  AND (locked_until_utc IS NULL OR locked_until_utc <= @UtcNow)
                  AND (last_used_time_step IS NULL OR last_used_time_step < @TimeStep);
                """;
            return ExecuteAsync(sql, new { Id = id, SecretEncrypted = secretEncrypted, TimeStep = timeStep, UtcNow = DateTime.UtcNow, RowVersion = Guid.NewGuid() }, "Failed to consume authenticator time step.", cancellationToken);
        }

        public Task<bool> RecordFailedAttemptAsync(Guid id, CancellationToken cancellationToken = default)
        {
            const string sql = """
                UPDATE user_two_factor_methods
                SET failed_attempt_count = failed_attempt_count + 1,
                    last_failed_attempt_utc = @UtcNow,
                    locked_until_utc = CASE WHEN failed_attempt_count + 1 >= 5 THEN @LockedUntilUtc ELSE locked_until_utc END,
                    updated_utc = @UtcNow, row_version = @RowVersion
                WHERE id = @Id AND is_enabled = 1 AND is_confirmed = 1
                  AND (locked_until_utc IS NULL OR locked_until_utc <= @UtcNow);
                """;
            return ExecuteAsync(sql, new { Id = id, UtcNow = DateTime.UtcNow, LockedUntilUtc = DateTime.UtcNow.AddMinutes(15), RowVersion = Guid.NewGuid() }, "Failed to record authenticator attempt.", cancellationToken);
        }

        private async Task<bool> ExecuteAsync(string sql, object parameters, string message, CancellationToken cancellationToken)
        {
            try
            {
                using var connection = _connectionFactory.CreateConnection();
                var affected = await connection.ExecuteAsync(new CommandDefinition(sql, parameters, cancellationToken: cancellationToken));
                return affected > 0;
            }
            catch (OperationCanceledException) { throw; }
            catch (DataException ex) { throw new RepositoryException($"{message} Data mapping error.", ex); }
            catch (SqliteException ex) { throw new RepositoryException($"{message} Database error.", ex); }
        }

        public Task<bool> TryConfirmAuthenticatorAsync(Guid userId, string securityStamp, Guid methodId, Guid methodRowVersion, long timeStep, string newSecurityStamp, CancellationToken cancellationToken = default)
        {
            const string userSql = """
                UPDATE users
                SET two_factor_enabled = 1, two_factor_required_for_every_login = 1,
                    preferred_two_factor_method = @MethodType, two_factor_enabled_utc = @UtcNow,
                    security_stamp = @NewSecurityStamp, updated_utc = @UtcNow, row_version = @RowVersion
                WHERE id = @UserId AND security_stamp = @SecurityStamp AND is_active = 1
                  AND (is_locked = 0 OR locked_until_utc <= @UtcNow);
                """;
            const string methodSql = """
                UPDATE user_two_factor_methods
                SET is_enabled = 1, is_confirmed = 1, is_default = 1, confirmed_utc = @UtcNow,
                    failed_attempt_count = 0, locked_until_utc = NULL,
                    last_used_time_step = MAX(COALESCE(last_used_time_step, @TimeStep), @TimeStep),
                    updated_utc = @UtcNow, row_version = @RowVersion
                WHERE id = @MethodId AND user_id = @UserId AND row_version = @ExpectedRowVersion
                  AND method_type = @MethodType AND secret_encrypted IS NOT NULL;
                """;
            return UpdateUserAndMethodsAsync(userSql, methodSql, new { UserId = userId, SecurityStamp = securityStamp, NewSecurityStamp = newSecurityStamp, MethodId = methodId, ExpectedRowVersion = methodRowVersion, TimeStep = timeStep, MethodType = (int)TwoFactorMethodType.AuthenticatorApp, UtcNow = DateTime.UtcNow, RowVersion = Guid.NewGuid() }, requireMethodUpdate: true, cancellationToken);
        }

        public Task<bool> TryDisableForUserAsync(Guid userId, string securityStamp, string newSecurityStamp, CancellationToken cancellationToken = default)
        {
            const string userSql = """
                UPDATE users
                SET two_factor_enabled = 0, two_factor_last_used_utc = NULL,
                    security_stamp = @NewSecurityStamp, updated_utc = @UtcNow, row_version = @RowVersion
                WHERE id = @UserId AND security_stamp = @SecurityStamp AND is_active = 1
                  AND (is_locked = 0 OR locked_until_utc <= @UtcNow);
                """;
            const string methodSql = """
                UPDATE user_two_factor_methods
                SET is_enabled = 0, is_default = 0, updated_utc = @UtcNow, row_version = @RowVersion
                WHERE user_id = @UserId;
                """;
            return UpdateUserAndMethodsAsync(userSql, methodSql, new { UserId = userId, SecurityStamp = securityStamp, NewSecurityStamp = newSecurityStamp, UtcNow = DateTime.UtcNow, RowVersion = Guid.NewGuid() }, requireMethodUpdate: false, cancellationToken);
        }

        private async Task<bool> UpdateUserAndMethodsAsync(string userSql, string methodSql, object parameters, bool requireMethodUpdate, CancellationToken cancellationToken)
        {
            try
            {
                using var connection = _connectionFactory.CreateConnection();
                connection.Open();
                using var transaction = connection.BeginTransaction();
                if (await connection.ExecuteAsync(new CommandDefinition(userSql, parameters, transaction, cancellationToken: cancellationToken)) != 1)
                    return false;
                var affected = await connection.ExecuteAsync(new CommandDefinition(methodSql, parameters, transaction, cancellationToken: cancellationToken));
                if (requireMethodUpdate && affected != 1)
                    return false;
                transaction.Commit();
                return true;
            }
            catch (OperationCanceledException) { throw; }
            catch (DataException ex) { throw new RepositoryException("Failed to update two-factor security state due to data mapping error.", ex); }
            catch (SqliteException ex) { throw new RepositoryException("Failed to update two-factor security state due to database error.", ex); }
        }

        private async Task<UserTwoFactorMethod?> QuerySingleAsync(string sql, object parameters, string message, CancellationToken cancellationToken)
        {
            try
            {
                using var connection = _connectionFactory.CreateConnection();
                return await connection.QuerySingleOrDefaultAsync<UserTwoFactorMethod>(new CommandDefinition(sql, parameters, cancellationToken: cancellationToken));
            }
            catch (OperationCanceledException) { throw; }
            catch (DataException ex) { throw new RepositoryException($"{message} Data mapping error.", ex); }
            catch (SqliteException ex) { throw new RepositoryException($"{message} Database error.", ex); }
        }

        private async Task<IReadOnlyList<UserTwoFactorMethod>> QueryListAsync(string sql, object parameters, string message, CancellationToken cancellationToken)
        {
            try
            {
                using var connection = _connectionFactory.CreateConnection();
                var rows = await connection.QueryAsync<UserTwoFactorMethod>(new CommandDefinition(sql, parameters, cancellationToken: cancellationToken));
                return rows.ToList();
            }
            catch (OperationCanceledException) { throw; }
            catch (DataException ex) { throw new RepositoryException($"{message} Data mapping error.", ex); }
            catch (SqliteException ex) { throw new RepositoryException($"{message} Database error.", ex); }
        }

        private static object ToDbParams(UserTwoFactorMethod method) => new
        {
            method.Id,
            method.UserId,
            MethodType = (int)method.MethodType,
            IsEnabled = method.IsEnabled ? 1 : 0,
            IsConfirmed = method.IsConfirmed ? 1 : 0,
            IsDefault = method.IsDefault ? 1 : 0,
            method.SecretEncrypted,
            method.Destination,
            method.MaskedDestination,
            method.ConfirmedUtc,
            method.LastUsedUtc,
            method.LastUsedTimeStep,
            method.FailedAttemptCount,
            method.LastFailedAttemptUtc,
            method.LockedUntilUtc,
            method.CreatedUtc,
            method.UpdatedUtc,
            method.RowVersion
        };

        private const string SelectSql = """
            SELECT
                id AS Id,
                user_id AS UserId,
                method_type AS MethodType,
                is_enabled AS IsEnabled,
                is_confirmed AS IsConfirmed,
                is_default AS IsDefault,
                secret_encrypted AS SecretEncrypted,
                destination AS Destination,
                masked_destination AS MaskedDestination,
                confirmed_utc AS ConfirmedUtc,
                last_used_utc AS LastUsedUtc,
                last_used_time_step AS LastUsedTimeStep,
                failed_attempt_count AS FailedAttemptCount,
                last_failed_attempt_utc AS LastFailedAttemptUtc,
                locked_until_utc AS LockedUntilUtc,
                created_utc AS CreatedUtc,
                updated_utc AS UpdatedUtc,
                row_version AS RowVersion
            FROM user_two_factor_methods
            """;
    }
}
