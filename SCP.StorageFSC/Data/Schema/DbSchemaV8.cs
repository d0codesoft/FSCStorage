// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Data.Schema;

/// <summary>
/// Binds login challenges to an account security stamp and stores the last accepted authenticator step.
/// </summary>
public sealed class DbSchemaV8 : DbSchemaBase
{
    /// <inheritdoc />
    public override int CurrentSchemaVersion => 8;
    /// <inheritdoc />
    public override string Name => "Bind pending logins to security stamps and prevent authenticator replay";
    /// <summary>
    /// Gets the migration SQL. Migration SQL that adds the security-state columns and invalidates preexisting pending challenges.
    /// </summary>
    protected override string Sql => """
        ALTER TABLE user_login_challenges ADD COLUMN security_stamp TEXT NULL;
        ALTER TABLE user_two_factor_methods ADD COLUMN last_used_time_step INTEGER NULL;

        UPDATE user_login_challenges
        SET status = 3
        WHERE status = 0;
        """;
}
