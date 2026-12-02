// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using scp.filestorage.Data.Handlers;
using SCP.StorageFSC.Data;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.Data.Schema;
using SCP.StorageFSC.Security;
using SCP.StorageFSC.Services;
using Serilog.Core;
using Serilog.Events;
using System.Data;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises versioned transfer settings persistence, runtime publication, recovery, and restart.
/// </summary>
public sealed class FileTransferSettingsPersistenceTests : IAsyncDisposable
{
    /// <summary>
    /// Unique temporary SQLite database path owned by this fixture.
    /// </summary>
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"fsc-settings-{Guid.NewGuid():N}.db");
    /// <summary>
    /// Runtime transfer limiter used to check settings publication.
    /// </summary>
    private readonly FileTransferLimiter _limiter = new(4, 20, 50L * 1024 * 1024, 100L * 1024 * 1024);
    /// <summary>
    /// Runtime settings observed separately from the persisted configuration.
    /// </summary>
    private readonly SystemSettingsRuntimeOptions _runtime = new();
    /// <summary>
    /// Logging switch passed to the system settings service.
    /// </summary>
    private readonly LoggingLevelSwitch _level = new(LogEventLevel.Debug);
    /// <summary>
    /// Publication coordinators owned by the test and disposed at teardown.
    /// </summary>
    private readonly List<FileTransferSettingsCoordinator> _coordinators = [];

    /// <summary>
    /// Verifies that the cleanup interval policy enforces the enabled minimum and permits zero for disabled cleanup.
    /// </summary>
    /// <param name="enabled">Whether periodic cleanup is enabled.</param>
    /// <param name="interval">Input interval stored in the settings record.</param>
    [Theory]
    [InlineData(true, "00:00:00.0010000")]
    [InlineData(false, "00:00:00")]
    public void CleanupIntervalPolicy_PreservesMinimumEnabledAndDisabledZero(bool enabled, string interval)
    {
        var validated = FileTransferSettingsPolicy.Validate(FileTransferSettingsPolicy.Defaults with
        { CleanupEnabled = enabled, CleanupInterval = interval });
        Assert.Equal(interval, validated.CleanupInterval);
    }

    /// <summary>
    /// Verifies that applying the settings migration leaves an existing value byte-for-byte equivalent.
    /// </summary>
    [Fact]
    public async Task Migration_PreservesExistingSettingValueExactly()
    {
        await InitializeAsync(includeRevision: false);
        using (var connection = Open())
        {
            await connection.ExecuteAsync("INSERT INTO system_settings(id,name,value,row_version) VALUES(@Id,@Name,@Value,@Version)",
                new { Id = Guid.CreateVersion7(), Name = SystemSettingsService.UploadBytesPerSecondName, Value = "000524289", Version = Guid.NewGuid() });
            Assert.True(await new DbSchemaV9().ApplyAsync(connection, null, null, TestContext.Current.CancellationToken));
        }
        var repository = Repository();
        var snapshot = await repository.GetSnapshotAsync(TestContext.Current.CancellationToken);
        Assert.Equal("000524289", snapshot.Settings.Single(s => s.Name == SystemSettingsService.UploadBytesPerSecondName).Value);
        var response = await Service(repository).GetFileTransferSettingsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(524289, response.Settings.UploadBytesPerSecond);
    }

    /// <summary>
    /// Verifies that settings round-trip full-width rate values and reject an update based on an old revision.
    /// </summary>
    [Fact]
    public async Task AtomicUpdate_RoundTripsLongRatesAndRejectsStaleRevision()
    {
        await InitializeAsync();
        var repository = Repository();
        var service = Service(repository);
        var before = await service.GetFileTransferSettingsAsync(TestContext.Current.CancellationToken);
        var update = before.Settings with { UploadBytesPerSecond = long.MaxValue, DownloadBytesPerSecond = 1048577, MaxConcurrentUploads = 9 };
        var saved = await service.UpdateFileTransferSettingsAsync(new() { ExpectedRevision = before.PersistedRevision, Settings = update }, TestContext.Current.CancellationToken);
        Assert.Equal(before.PersistedRevision + 1, saved.AppliedRevision);
        Assert.Equal(saved.PersistedRevision, saved.AppliedRevision);
        Assert.Equal(update, saved.Settings);
        Assert.Equal(long.MaxValue, _limiter.CurrentSettings.UploadBytesPerSecond);
        await Assert.ThrowsAsync<SettingsRevisionConflictException>(() => service.UpdateFileTransferSettingsAsync(
            new() { ExpectedRevision = before.PersistedRevision, Settings = before.Settings }, TestContext.Current.CancellationToken));
        Assert.Equal(update, (await service.GetFileTransferSettingsAsync(TestContext.Current.CancellationToken)).Settings);
    }

    /// <summary>
    /// Verifies that a persistence failure rolls back the snapshot and revision while leaving the runtime settings intact.
    /// </summary>
    [Fact]
    public async Task DatabaseFailure_RollsBackAllValuesAndRevisionWithoutChangingRuntime()
    {
        await InitializeAsync();
        var repository = Repository();
        var service = Service(repository);
        var before = await service.GetFileTransferSettingsAsync(TestContext.Current.CancellationToken);
        using (var connection = Open())
            await connection.ExecuteAsync("CREATE TRIGGER fail_settings BEFORE UPDATE ON system_settings WHEN NEW.name='FileTransferLimiter.DownloadBytesPerSecond' BEGIN SELECT RAISE(ABORT,'injected database failure'); END;");
        await Assert.ThrowsAsync<RepositoryException>(() => service.UpdateFileTransferSettingsAsync(new()
        {
            ExpectedRevision = before.PersistedRevision,
            Settings = before.Settings with { MaxConcurrentUploads = 8, UploadBytesPerSecond = 1234567 }
        }, TestContext.Current.CancellationToken));
        var actual = await service.GetFileTransferSettingsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(before.Settings, actual.Settings);
        Assert.Equal(before.PersistedRevision, actual.PersistedRevision);
        Assert.Equal(4, _limiter.CurrentSettings.MaxConcurrentUploads);
    }

    /// <summary>
    /// Verifies that concurrent updates based on the same revision allow a single commit.
    /// </summary>
    [Fact]
    public async Task ConcurrentUpdates_ExactlyOneExpectedRevisionWins()
    {
        await InitializeAsync();
        var repository = Repository();
        var initial = await repository.GetSnapshotAsync(TestContext.Current.CancellationToken);
        var values = FileTransferSettingsPolicy.Read(initial.Settings);
        async Task<bool> WriteAsync(int uploads)
        {
            try
            {
                await Task.Run(() => Repository().SaveSnapshotAsync(initial.Revision,
                    FileTransferSettingsPolicy.ToSettings(values with { MaxConcurrentUploads = uploads }), TestContext.Current.CancellationToken));
                return true;
            }
            catch (SettingsRevisionConflictException) { return false; }
        }
        var results = await Task.WhenAll(WriteAsync(7), WriteAsync(8));
        Assert.Single(results, value => value);
        Assert.Equal(initial.Revision + 1, (await repository.GetSnapshotAsync(TestContext.Current.CancellationToken)).Revision);
    }

    /// <summary>
    /// Verifies that an unsuccessful publication is surfaced and a subsequent read can apply the committed snapshot.
    /// </summary>
    [Fact]
    public async Task PublicationFailure_IsObservableAndGetReconcilesCommittedSnapshot()
    {
        await InitializeAsync();
        var publisher = new FailingPublisher(new FileTransferSettingsPublisher(_limiter, _runtime, _level));
        using var coordinator = new FileTransferSettingsCoordinator(publisher, NullLogger<FileTransferSettingsCoordinator>.Instance);
        var service = Service(Repository(), coordinator);
        var before = await service.GetFileTransferSettingsAsync(TestContext.Current.CancellationToken);
        publisher.Fail = true;
        var failure = await Assert.ThrowsAsync<SettingsPublicationException>(() => service.UpdateFileTransferSettingsAsync(new()
        {
            ExpectedRevision = before.PersistedRevision, Settings = before.Settings with { MaxConcurrentUploads = 12 }
        }, TestContext.Current.CancellationToken));
        Assert.Equal("Pending", failure.Response.Status);
        Assert.Equal(before.PersistedRevision + 1, failure.Response.PersistedRevision);
        Assert.Equal(before.AppliedRevision, failure.Response.AppliedRevision);
        Assert.Equal(4, _limiter.CurrentSettings.MaxConcurrentUploads);
        publisher.Fail = false;
        var recovered = await service.GetFileTransferSettingsAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Applied", recovered.Status);
        Assert.Null(recovered.PublicationError);
        Assert.Equal(12, _limiter.CurrentSettings.MaxConcurrentUploads);
        Assert.Equal(recovered.PersistedRevision, recovered.AppliedRevision);
    }

    /// <summary>
    /// Verifies that startup rejects invalid persisted settings without changing saved values or the runtime configuration.
    /// </summary>
    [Fact]
    public async Task InvalidPersistedSnapshot_FailsStartupWithoutRewritingValuesOrRuntime()
    {
        await InitializeAsync();
        await Repository().GetSnapshotAsync(TestContext.Current.CancellationToken);
        using (var connection = Open())
            await connection.ExecuteAsync("UPDATE system_settings SET value='0' WHERE name='FileTransferLimiter.UploadBytesPerSecond';");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(Repository()).LoadFileTransferLimiterSettingsAsync(TestContext.Current.CancellationToken));
        Assert.Equal(50L * 1024 * 1024, _limiter.CurrentSettings.UploadBytesPerSecond);
        Assert.Equal("0", (await Repository().GetByNameAsync(SystemSettingsService.UploadBytesPerSecondName, TestContext.Current.CancellationToken))!.Value);
    }

    /// <summary>
    /// Verifies that an invalid snapshot leaves the stored and runtime values intact.
    /// </summary>
    /// <param name="field">Settings field selected for the invalid value.</param>
    [Theory]
    [InlineData("multipart")]
    [InlineData("cleanup")]
    [InlineData("logging")]
    [InlineData("bandwidth")]
    [InlineData("delay")]
    [InlineData("submillisecond")]
    public async Task InvalidCompleteSnapshot_ChangesNeitherPersistenceNorRuntime(string field)
    {
        await InitializeAsync();
        var service = Service(Repository());
        var before = await service.GetFileTransferSettingsAsync(TestContext.Current.CancellationToken);
        var invalid = field switch
        {
            "multipart" => before.Settings with { MinPartSizeBytes = before.Settings.MaxPartSizeBytes + 1 },
            "cleanup" => before.Settings with { CleanupEnabled = true, CleanupInterval = "00:00:00" },
            "logging" => before.Settings with { LogLevelDefault = "999" },
            "delay" => before.Settings with { CleanupInitialDelay = "999.00:00:00" },
            "submillisecond" => before.Settings with { CleanupEnabled = true, CleanupInterval = "00:00:00.0000001" },
            _ => before.Settings with { UploadBytesPerSecond = 0 }
        };
        await Assert.ThrowsAnyAsync<ArgumentException>(() => service.UpdateFileTransferSettingsAsync(new()
        { ExpectedRevision = before.PersistedRevision, Settings = invalid }, TestContext.Current.CancellationToken));
        var after = await service.GetFileTransferSettingsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(before.PersistedRevision, after.PersistedRevision);
        Assert.Equal(before.Settings, after.Settings);
    }

    /// <summary>
    /// Verifies that the publication coordinator ignores an older revision when a newer configuration is already active.
    /// </summary>
    [Fact]
    public async Task Coordinator_OlderCommittedRevisionCannotOverwriteNewerAppliedRevision()
    {
        await InitializeAsync();
        var repository = Repository();
        var older = await repository.GetSnapshotAsync(TestContext.Current.CancellationToken);
        var settings = FileTransferSettingsPolicy.Read(older.Settings) with { MaxConcurrentUploads = 15 };
        var newer = await repository.SaveSnapshotAsync(older.Revision, FileTransferSettingsPolicy.ToSettings(settings), TestContext.Current.CancellationToken);
        using var coordinator = Coordinator();
        await coordinator.ApplyAsync(newer, TestContext.Current.CancellationToken);
        var response = await coordinator.ApplyAsync(older, TestContext.Current.CancellationToken);
        Assert.Equal(newer.Revision, response.AppliedRevision);
        Assert.Equal(newer.Revision, response.PersistedRevision);
        Assert.Equal(15, _limiter.CurrentSettings.MaxConcurrentUploads);
    }

    /// <summary>
    /// Verifies that initialization after a restart reloads the persisted settings and their exact revision.
    /// </summary>
    [Fact]
    public async Task Restart_RestoresExactConfigurationAndRevision()
    {
        await InitializeAsync();
        var service = Service(Repository());
        var initial = await service.GetFileTransferSettingsAsync(TestContext.Current.CancellationToken);
        var saved = await service.UpdateFileTransferSettingsAsync(new()
        {
            ExpectedRevision = initial.PersistedRevision,
            Settings = initial.Settings with { UploadBytesPerSecond = 524289, CleanupEnabled = false, CleanupInterval = "00:00:00" }
        }, TestContext.Current.CancellationToken);
        await using var restartedLimiter = new FileTransferLimiter(1, 1, 1, 1);
        var restartedOptions = new SystemSettingsRuntimeOptions();
        using var coordinator = new FileTransferSettingsCoordinator(
            new FileTransferSettingsPublisher(restartedLimiter, restartedOptions, new LoggingLevelSwitch()), NullLogger<FileTransferSettingsCoordinator>.Instance);
        var restartedService = Service(Repository(), coordinator);
        await restartedService.LoadFileTransferLimiterSettingsAsync(TestContext.Current.CancellationToken);
        var restored = await restartedService.GetFileTransferSettingsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(saved.Settings, restored.Settings);
        Assert.Equal(saved.PersistedRevision, restored.AppliedRevision);
        Assert.Equal(524289, restartedLimiter.CurrentSettings.UploadBytesPerSecond);
        Assert.False(restartedOptions.Cleanup.Enabled);
    }

    /// <summary>
    /// Verifies that saving an equivalent snapshot keeps held slots and existing byte charges.
    /// </summary>
    [Fact]
    public async Task SavingUnchangedSnapshot_PreservesActiveAdmissionAndGrantedAccounting()
    {
        await InitializeAsync();
        var service = Service(Repository());
        var initial = await service.GetFileTransferSettingsAsync(TestContext.Current.CancellationToken);
        await using var active = await _limiter.AcquireUploadSlotAsync(TestContext.Current.CancellationToken);
        using (var reservation = await _limiter.ReserveUploadAsync(8, TestContext.Current.CancellationToken))
            reservation.Complete(8);
        var before = _limiter.GetSnapshot().Upload;
        var saved = await service.UpdateFileTransferSettingsAsync(new() { ExpectedRevision = initial.PersistedRevision, Settings = initial.Settings }, TestContext.Current.CancellationToken);
        var after = _limiter.GetSnapshot().Upload;
        Assert.Equal(before.ActiveTransfers, after.ActiveTransfers);
        Assert.Equal(before.GrantedBytes, after.GrantedBytes);
        Assert.Equal(before.ConsumedBytes, after.ConsumedBytes);
        Assert.Equal(saved.PersistedRevision, saved.AppliedRevision);
    }

    /// <summary>
    /// Verifies that filling a missing setting advances the revision once and repeating initialization performs no further write.
    /// </summary>
    [Fact]
    public async Task DefaultInitialization_IsIdempotentAndRevisionedWhenAFieldIsMissing()
    {
        await InitializeAsync();
        var repository = Repository();
        var initial = await repository.GetSnapshotAsync(TestContext.Current.CancellationToken);
        var unchanged = await repository.GetSnapshotAsync(TestContext.Current.CancellationToken);
        Assert.Equal(initial.Revision, unchanged.Revision);
        Assert.Equal(initial.Settings.Select(setting => setting.Id), unchanged.Settings.Select(setting => setting.Id));
        using (var connection = Open())
            await connection.ExecuteAsync("DELETE FROM system_settings WHERE name='FileTransferLimiter.MaxConcurrentUploads';");
        var repaired = await repository.GetSnapshotAsync(TestContext.Current.CancellationToken);
        Assert.Equal(initial.Revision + 1, repaired.Revision);
        Assert.Equal("4", repaired.Settings.Single(setting => setting.Name == SystemSettingsService.MaxConcurrentUploadsName).Value);
    }

    /// <summary>
    /// Verifies that direct upsert of a managed key cannot update it outside the versioned snapshot operation.
    /// </summary>
    [Fact]
    public async Task ManagedRepositoryUpsert_CannotBypassRevisionChecking()
    {
        await InitializeAsync();
        var repository = Repository();
        var initial = await repository.GetSnapshotAsync(TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<ArgumentException>(() => repository.UpsertAsync(new SystemSetting
        { Name = SystemSettingsService.UploadBytesPerSecondName, Value = "1" }, TestContext.Current.CancellationToken));
        Assert.Equal(initial.Revision, (await repository.GetSnapshotAsync(TestContext.Current.CancellationToken)).Revision);
    }

    /// <summary>
    /// Creates the base SQLite schema and optionally applies the transfer revision schema.
    /// </summary>
    /// <param name="includeRevision">Whether to include the schema version that persists the settings revision.</param>
    private async Task InitializeAsync(bool includeRevision = true)
    {
        DapperTypeHandlers.Register();
        using var connection = Open();
        Assert.True(await new DbSchemaV1().ApplyAsync(connection, null, null));
        Assert.True(await new DbSchemaV6().ApplyAsync(connection, null, null));
        if (includeRevision)
            Assert.True(await new DbSchemaV9().ApplyAsync(connection, null, null));
    }
    /// <summary>
    /// Opens a SQLite connection to the current test fixture.
    /// </summary>
    /// <returns>An open database connection that the caller must dispose.</returns>
    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={_path};Pooling=False;Default Timeout=30");
        connection.Open();
        return connection;
    }
    /// <summary>
    /// Creates the settings repository using the fixture's SQLite database.
    /// </summary>
    /// <returns>Settings repository for the persistence assertions.</returns>
    private SystemSettingRepository Repository() => new(new Factory(_path));
    /// <summary>
    /// Creates a coordinator for applying persisted settings and retains it for disposal.
    /// </summary>
    /// <returns>Coordinator connected to the fixture's limiter and runtime options.</returns>
    private FileTransferSettingsCoordinator Coordinator()
    {
        var coordinator = new FileTransferSettingsCoordinator(new FileTransferSettingsPublisher(_limiter, _runtime, _level), NullLogger<FileTransferSettingsCoordinator>.Instance);
        _coordinators.Add(coordinator);
        return coordinator;
    }
    /// <summary>
    /// Creates an administrator settings service for the selected repository and coordinator.
    /// </summary>
    /// <param name="repository">Repository used for persistence during the test.</param>
    /// <param name="coordinator">Publication coordinator to use, or null to create one for the fixture.</param>
    /// <returns>Service wired to the selected persistence and publication path.</returns>
    private SystemSettingsService Service(ISystemSettingRepository repository, FileTransferSettingsCoordinator? coordinator = null) => new(repository,
        new Administrator(), coordinator ?? Coordinator());
    /// <summary>
    /// Disposes the settings coordinators and limiter before removing the database.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        foreach (var coordinator in _coordinators) coordinator.Dispose();
        await _limiter.DisposeAsync();
        File.Delete(_path);
    }
    /// <summary>
    /// Creates SQLite connections for versioned settings tests.
    /// </summary>
    /// <param name="path">Database file path.</param>
    private sealed class Factory(string path) : IDbConnectionFactory
    {
        /// <summary>
        /// Creates a SQLite connection configured for the fixture database.
        /// </summary>
        /// <returns>An unopened connection for the caller to manage.</returns>
        public IDbConnection CreateConnection() => new SqliteConnection($"Data Source={path};Pooling=False;Default Timeout=30");
    }
    /// <summary>
    /// Supplies an administrative tenant context for settings operations.
    /// </summary>
    private sealed class Administrator : ICurrentTenantAccessor
    {
        /// <summary>
        /// Gets or sets the identity exposed by the fixture's tenant accessor.
        /// </summary>
        public CurrentTenantContext? Current { get; set; } = new() { IsAdmin = true };
        /// <summary>
        /// Reads the tenant context installed by the fixture.
        /// </summary>
        /// <returns>The selected test tenant context.</returns>
        public CurrentTenantContext GetRequired() => Current!;
    }
    /// <summary>
    /// Wraps the settings publisher with an injectable error for testing committed values when publication is pending.
    /// </summary>
    /// <param name="inner">Publisher used when the injected failure is disabled.</param>
    private sealed class FailingPublisher(IFileTransferSettingsPublisher inner) : IFileTransferSettingsPublisher
    {
        /// <summary>
        /// Gets or sets whether publication throws the injected I/O error.
        /// </summary>
        public bool Fail { get; set; }
        /// <summary>
        /// Publishes through the real runtime publisher unless the fixture has enabled a failure.
        /// </summary>
        /// <param name="settings">Settings values to apply through the underlying publisher.</param>
        /// <param name="revision">Revision of the settings to apply.</param>
        /// <exception cref="IOException">When the test enables the publication failure flag.</exception>
        public void Publish(FileTransferSettingsValues settings, long revision)
        {
            if (Fail) throw new IOException("Injected runtime publication failure.");
            inner.Publish(settings, revision);
        }
    }
}
