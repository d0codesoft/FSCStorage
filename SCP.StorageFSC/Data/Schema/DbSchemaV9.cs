// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Data.Schema;

/// <summary>
/// Adds singleton revision metadata for atomically updating managed runtime settings.
/// </summary>
public sealed class DbSchemaV9 : DbSchemaBase
{
    /// <inheritdoc />
    public override int CurrentSchemaVersion => 9;
    /// <inheritdoc />
    public override string Name => "Add revision metadata for atomic runtime settings";
    /// <summary>
    /// Gets the migration SQL. DDL and seeding SQL for the single managed settings revision row.
    /// </summary>
    protected override string Sql => """
        CREATE TABLE system_settings_configuration
        (
            id INTEGER NOT NULL PRIMARY KEY CHECK(id = 1),
            revision INTEGER NOT NULL CHECK(revision >= 0)
        );
        INSERT INTO system_settings_configuration(id, revision) VALUES(1, 0);
        """;
}
