namespace SCP.StorageFSC.Data.Schema;

public sealed class DbSchemaV9 : DbSchemaBase
{
    public override int CurrentSchemaVersion => 9;
    public override string Name => "Add revision metadata for atomic runtime settings";
    protected override string Sql => """
        CREATE TABLE system_settings_configuration
        (
            id INTEGER NOT NULL PRIMARY KEY CHECK(id = 1),
            revision INTEGER NOT NULL CHECK(revision >= 0)
        );
        INSERT INTO system_settings_configuration(id, revision) VALUES(1, 0);
        """;
}
