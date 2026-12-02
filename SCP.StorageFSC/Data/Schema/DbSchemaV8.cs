namespace SCP.StorageFSC.Data.Schema;

public sealed class DbSchemaV8 : DbSchemaBase
{
    public override int CurrentSchemaVersion => 8;
    public override string Name => "Bind pending logins to security stamps and prevent authenticator replay";
    protected override string Sql => """
        ALTER TABLE user_login_challenges ADD COLUMN security_stamp TEXT NULL;
        ALTER TABLE user_two_factor_methods ADD COLUMN last_used_time_step INTEGER NULL;

        UPDATE user_login_challenges
        SET status = 3
        WHERE status = 0;
        """;
}
