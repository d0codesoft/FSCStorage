// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Dapper;
using Microsoft.Data.Sqlite;
using scp.filestorage.Data.Models;
using SCP.StorageFSC.Data;
using System.Data;

namespace scp.filestorage.Data.Repositories
{
    /// <summary>
    /// Stores and queries SQLite second-factor challenges issued for a user account.
    /// </summary>
    public sealed class UserTwoFactorChallengeRepository : IUserTwoFactorChallengeRepository
    {
        /// <summary>
        /// Connection factory for second-factor challenge queries and state changes.
        /// </summary>
        private readonly IDbConnectionFactory _connectionFactory;

        /// <summary>
        /// Initializes a new instance of the repository.
        /// </summary>
        /// <param name="connectionFactory">Factory supplying connections for second-factor challenge queries and state changes.</param>
        public UserTwoFactorChallengeRepository(IDbConnectionFactory connectionFactory)
        {
            _connectionFactory = connectionFactory;
        }

        /// <inheritdoc />
        public async Task<bool> InsertAsync(UserTwoFactorChallenge challenge, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(challenge);

            try
            {
                using var connection = _connectionFactory.CreateConnection();

                var affected = await connection.ExecuteAsync(new CommandDefinition(
                    InsertSql,
                    ToDbParams(challenge),
                    cancellationToken: cancellationToken));

                return affected > 0;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException($"Failed to insert 2FA challenge '{challenge.Id}' due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to insert 2FA challenge '{challenge.Id}' due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public Task<UserTwoFactorChallenge?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            const string sql = SelectSql + """

                WHERE id = @Id
                LIMIT 1;
                """;

            return QuerySingleAsync(sql, new { Id = id }, $"Failed to load 2FA challenge '{id}'.", cancellationToken);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<UserTwoFactorChallenge>> GetPendingByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            const string sql = SelectSql + """

                WHERE user_id = @UserId
                  AND verified_utc IS NULL
                  AND expires_utc > @UtcNow
                ORDER BY created_utc DESC;
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();

                var rows = await connection.QueryAsync<UserTwoFactorChallenge>(new CommandDefinition(
                    sql,
                    new
                    {
                        UserId = userId,
                        UtcNow = DateTime.UtcNow
                    },
                    cancellationToken: cancellationToken));

                return rows.ToList();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException($"Failed to load pending 2FA challenges for user '{userId}' due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to load pending 2FA challenges for user '{userId}' due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public async Task<bool> UpdateAsync(UserTwoFactorChallenge challenge, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(challenge);

            try
            {
                using var connection = _connectionFactory.CreateConnection();

                var affected = await connection.ExecuteAsync(new CommandDefinition(
                    UpdateSql,
                    ToDbParams(challenge),
                    cancellationToken: cancellationToken));

                return affected > 0;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException($"Failed to update 2FA challenge '{challenge.Id}' due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to update 2FA challenge '{challenge.Id}' due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public async Task<bool> DeleteExpiredAsync(DateTime utcNow, CancellationToken cancellationToken = default)
        {
            const string sql = """
                DELETE FROM user_two_factor_challenges
                WHERE expires_utc <= @UtcNow;
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();

                var affected = await connection.ExecuteAsync(new CommandDefinition(
                    sql,
                    new { UtcNow = utcNow },
                    cancellationToken: cancellationToken));

                return affected > 0;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException("Failed to delete expired 2FA challenges due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException("Failed to delete expired 2FA challenges due to database error.", ex);
            }
        }

        /// <summary>
        /// Runs a second-factor challenge lookup and wraps data errors with operation context.
        /// </summary>
        /// <param name="sql">SQL query projecting challenge fields.</param>
        /// <param name="parameters">Values bound to the lookup.</param>
        /// <param name="errorMessage">Operation context for persistence failures.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching challenge, or null when absent.</returns>
        private async Task<UserTwoFactorChallenge?> QuerySingleAsync(
            string sql,
            object parameters,
            string errorMessage,
            CancellationToken cancellationToken)
        {
            try
            {
                using var connection = _connectionFactory.CreateConnection();

                return await connection.QuerySingleOrDefaultAsync<UserTwoFactorChallenge>(new CommandDefinition(
                    sql,
                    parameters,
                    cancellationToken: cancellationToken));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DataException ex)
            {
                throw new RepositoryException($"{errorMessage} Data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"{errorMessage} Database error.", ex);
            }
        }

        /// <summary>
        /// Projects a second-factor challenge and its current verification state into SQL bindings.
        /// </summary>
        /// <param name="challenge">Second-factor challenge record carrying the values to persist.</param>
        /// <returns>Named values for challenge inserts and updates.</returns>
        private static object ToDbParams(UserTwoFactorChallenge challenge) => new
        {
            challenge.Id,
            challenge.UserId,
            challenge.UserTwoFactorMethodId,
            MethodType = (int)challenge.MethodType,
            challenge.CodeHash,
            challenge.Destination,
            Status = (int)challenge.Status,
            challenge.ExpiresUtc,
            challenge.VerifiedUtc,
            challenge.FailedAttemptCount,
            challenge.MaxFailedAttemptCount,
            challenge.CreatedIpAddress,
            challenge.VerifiedIpAddress,
            challenge.UserAgent,
            challenge.CreatedUtc,
            challenge.UpdatedUtc,
            challenge.RowVersion
        };

        /// <summary>
        /// Base SQL projection mapping stored second-factor challenge fields to the model.
        /// </summary>
        private const string SelectSql = """
            SELECT
                id AS Id,
                user_id AS UserId,
                user_two_factor_method_id AS UserTwoFactorMethodId,
                method_type AS MethodType,
                code_hash AS CodeHash,
                destination AS Destination,
                status AS Status,
                expires_utc AS ExpiresUtc,
                verified_utc AS VerifiedUtc,
                failed_attempt_count AS FailedAttemptCount,
                max_failed_attempt_count AS MaxFailedAttemptCount,
                created_ip_address AS CreatedIpAddress,
                verified_ip_address AS VerifiedIpAddress,
                user_agent AS UserAgent,
                created_utc AS CreatedUtc,
                updated_utc AS UpdatedUtc,
                row_version AS RowVersion
            FROM user_two_factor_challenges
            """;

        /// <summary>
        /// Statement persisting an issued challenge and its current delivery and verification metadata.
        /// </summary>
        private const string InsertSql = """
            INSERT INTO user_two_factor_challenges
            (
                id,
                user_id,
                user_two_factor_method_id,
                method_type,
                code_hash,
                destination,
                status,
                expires_utc,
                verified_utc,
                failed_attempt_count,
                max_failed_attempt_count,
                created_ip_address,
                verified_ip_address,
                user_agent,
                created_utc,
                updated_utc,
                row_version
            )
            VALUES
            (
                @Id,
                @UserId,
                @UserTwoFactorMethodId,
                @MethodType,
                @CodeHash,
                @Destination,
                @Status,
                @ExpiresUtc,
                @VerifiedUtc,
                @FailedAttemptCount,
                @MaxFailedAttemptCount,
                @CreatedIpAddress,
                @VerifiedIpAddress,
                @UserAgent,
                @CreatedUtc,
                @UpdatedUtc,
                @RowVersion
            );
            """;

        /// <summary>
        /// Statement replacing mutable challenge fields by record identifier.
        /// </summary>
        private const string UpdateSql = """
            UPDATE user_two_factor_challenges
            SET
                method_type = @MethodType,
                code_hash = @CodeHash,
                destination = @Destination,
                status = @Status,
                expires_utc = @ExpiresUtc,
                verified_utc = @VerifiedUtc,
                failed_attempt_count = @FailedAttemptCount,
                max_failed_attempt_count = @MaxFailedAttemptCount,
                created_ip_address = @CreatedIpAddress,
                verified_ip_address = @VerifiedIpAddress,
                user_agent = @UserAgent,
                updated_utc = @UpdatedUtc,
                row_version = @RowVersion
            WHERE id = @Id;
            """;
    }
}
