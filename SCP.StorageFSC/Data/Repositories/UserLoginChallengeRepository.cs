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
    /// Stores login challenges by token digest and guards pending-challenge mutations against stale state.
    /// </summary>
    public sealed class UserLoginChallengeRepository : IUserLoginChallengeRepository
    {
        /// <summary>
        /// Connection factory for login challenge queries and state changes.
        /// </summary>
        private readonly IDbConnectionFactory _connectionFactory;

        /// <summary>
        /// Initializes a new instance of the repository.
        /// </summary>
        /// <param name="connectionFactory">Factory supplying connections for login challenge queries and state changes.</param>
        public UserLoginChallengeRepository(IDbConnectionFactory connectionFactory)
        {
            _connectionFactory = connectionFactory;
        }

        /// <inheritdoc />
        public async Task<bool> InsertAsync(UserLoginChallenge challenge, CancellationToken cancellationToken = default)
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
                throw new RepositoryException($"Failed to insert user login challenge '{challenge.Id}' due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to insert user login challenge '{challenge.Id}' due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public Task<UserLoginChallenge?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            const string sql = SelectSql + """

                WHERE id = @Id
                LIMIT 1;
                """;

            return QuerySingleAsync(sql, new { Id = id }, $"Failed to load user login challenge '{id}'.", cancellationToken);
        }

        /// <inheritdoc />
        public Task<UserLoginChallenge?> GetByTokenHashAsync(string challengeTokenHash, CancellationToken cancellationToken = default)
        {
            const string sql = SelectSql + """

                WHERE challenge_token_hash = @ChallengeTokenHash
                LIMIT 1;
                """;

            return QuerySingleAsync(
                sql,
                new { ChallengeTokenHash = challengeTokenHash },
                "Failed to load user login challenge by token hash.",
                cancellationToken);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<UserLoginChallenge>> GetPendingByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            const string sql = SelectSql + """

                WHERE user_id = @UserId
                  AND status = 0
                  AND completed_utc IS NULL
                  AND expires_utc > @UtcNow
                ORDER BY created_utc DESC;
                """;

            try
            {
                using var connection = _connectionFactory.CreateConnection();

                var rows = await connection.QueryAsync<UserLoginChallenge>(new CommandDefinition(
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
                throw new RepositoryException($"Failed to load pending user login challenges for user '{userId}' due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to load pending user login challenges for user '{userId}' due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public async Task<bool> UpdateAsync(UserLoginChallenge challenge, CancellationToken cancellationToken = default)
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
                throw new RepositoryException($"Failed to update user login challenge '{challenge.Id}' due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException($"Failed to update user login challenge '{challenge.Id}' due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public async Task<bool> DeleteExpiredAsync(DateTime utcNow, CancellationToken cancellationToken = default)
        {
            const string sql = """
                DELETE FROM user_login_challenges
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
                throw new RepositoryException("Failed to delete expired user login challenges due to data mapping error.", ex);
            }
            catch (SqliteException ex)
            {
                throw new RepositoryException("Failed to delete expired user login challenges due to database error.", ex);
            }
        }

        /// <inheritdoc />
        public async Task<bool> RecordFailedAttemptAsync(Guid id, CancellationToken cancellationToken = default)
        {
            const string sql = """
                UPDATE user_login_challenges
                SET failed_attempt_count = failed_attempt_count + 1,
                    status = CASE WHEN failed_attempt_count + 1 >= max_failed_attempt_count THEN 4 ELSE 0 END,
                    updated_utc = @UtcNow,
                    row_version = @RowVersion
                WHERE id = @Id AND status = 0 AND completed_utc IS NULL AND expires_utc > @UtcNow;
                """;
            try
            {
                using var connection = _connectionFactory.CreateConnection();
                return await connection.ExecuteAsync(new CommandDefinition(sql, new { Id = id, UtcNow = DateTime.UtcNow, RowVersion = Guid.NewGuid() }, cancellationToken: cancellationToken)) > 0;
            }
            catch (OperationCanceledException) { throw; }
            catch (DataException ex) { throw new RepositoryException("Failed to record login challenge attempt due to data mapping error.", ex); }
            catch (SqliteException ex) { throw new RepositoryException("Failed to record login challenge attempt due to database error.", ex); }
        }

        /// <summary>
        /// Executes a login challenge lookup and wraps provider errors with operation context.
        /// </summary>
        /// <param name="sql">SQL query projecting login challenge data.</param>
        /// <param name="parameters">Values bound to the lookup.</param>
        /// <param name="errorMessage">Context added to provider or mapping errors.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>The matching login challenge, or null when no row matches.</returns>
        private async Task<UserLoginChallenge?> QuerySingleAsync(
            string sql,
            object parameters,
            string errorMessage,
            CancellationToken cancellationToken)
        {
            try
            {
                using var connection = _connectionFactory.CreateConnection();

                return await connection.QuerySingleOrDefaultAsync<UserLoginChallenge>(new CommandDefinition(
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
        /// Projects a login challenge into SQL bindings, including its status and security stamp.
        /// </summary>
        /// <param name="challenge">Login challenge to persist.</param>
        /// <returns>Named values used by login challenge writes.</returns>
        private static object ToDbParams(UserLoginChallenge challenge) => new
        {
            challenge.Id,
            challenge.UserId,
            challenge.ChallengeTokenHash,
            challenge.SecurityStamp,
            MethodType = (int)challenge.MethodType,
            challenge.TwoFactorChallengeId,
            Status = (int)challenge.Status,
            challenge.FailedAttemptCount,
            challenge.MaxFailedAttemptCount,
            challenge.ExpiresUtc,
            challenge.CompletedUtc,
            challenge.IpAddress,
            challenge.UserAgent,
            challenge.CreatedUtc,
            challenge.UpdatedUtc,
            challenge.RowVersion,
            UtcNow = DateTime.UtcNow
        };

        /// <summary>
        /// Base projection mapping persisted login challenge fields into the model.
        /// </summary>
        private const string SelectSql = """
            SELECT
                id AS Id,
                user_id AS UserId,
                challenge_token_hash AS ChallengeTokenHash,
                security_stamp AS SecurityStamp,
                method_type AS MethodType,
                two_factor_challenge_id AS TwoFactorChallengeId,
                status AS Status,
                failed_attempt_count AS FailedAttemptCount,
                max_failed_attempt_count AS MaxFailedAttemptCount,
                expires_utc AS ExpiresUtc,
                completed_utc AS CompletedUtc,
                ip_address AS IpAddress,
                user_agent AS UserAgent,
                created_utc AS CreatedUtc,
                updated_utc AS UpdatedUtc,
                row_version AS RowVersion
            FROM user_login_challenges
            """;

        /// <summary>
        /// Statement inserting a login challenge and its initial security and timing metadata.
        /// </summary>
        private const string InsertSql = """
            INSERT INTO user_login_challenges
            (
                id,
                user_id,
                challenge_token_hash,
                security_stamp,
                method_type,
                two_factor_challenge_id,
                status,
                failed_attempt_count,
                max_failed_attempt_count,
                expires_utc,
                completed_utc,
                ip_address,
                user_agent,
                created_utc,
                updated_utc,
                row_version
            )
            VALUES
            (
                @Id,
                @UserId,
                @ChallengeTokenHash,
                @SecurityStamp,
                @MethodType,
                @TwoFactorChallengeId,
                @Status,
                @FailedAttemptCount,
                @MaxFailedAttemptCount,
                @ExpiresUtc,
                @CompletedUtc,
                @IpAddress,
                @UserAgent,
                @CreatedUtc,
                @UpdatedUtc,
                @RowVersion
            );
            """;

        /// <summary>
        /// Statement updating a pending login challenge while preserving attempt monotonicity and enforcing completion expiry.
        /// </summary>
        private const string UpdateSql = """
            UPDATE user_login_challenges
            SET
                challenge_token_hash = @ChallengeTokenHash,
                method_type = @MethodType,
                two_factor_challenge_id = @TwoFactorChallengeId,
                status = @Status,
                failed_attempt_count = @FailedAttemptCount,
                max_failed_attempt_count = @MaxFailedAttemptCount,
                expires_utc = @ExpiresUtc,
                completed_utc = @CompletedUtc,
                ip_address = @IpAddress,
                user_agent = @UserAgent,
                updated_utc = @UpdatedUtc,
                row_version = @RowVersion
            WHERE id = @Id
              AND status = 0
              AND completed_utc IS NULL
              AND failed_attempt_count <= @FailedAttemptCount
              AND (@Status <> 1 OR expires_utc > @UtcNow);
            """;
    }
}
