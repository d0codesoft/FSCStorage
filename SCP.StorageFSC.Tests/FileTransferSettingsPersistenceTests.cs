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

public sealed class FileTransferSettingsPersistenceTests : IAsyncDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"fsc-settings-{Guid.NewGuid():N}.db");
    private readonly FileTransferLimiter _limiter = new(4, 20, 50L * 1024 * 1024, 100L * 1024 * 1024);
    private readonly SystemSettingsRuntimeOptions _runtime = new();
    private readonly LoggingLevelSwitch _level = new(LogEventLevel.Debug);
    private readonly List<FileTransferSettingsCoordinator> _coordinators = [];

    [Theory]
    [InlineData(true, "00:00:00.0010000")]
    [InlineData(false, "00:00:00")]
    public void CleanupIntervalPolicy_PreservesMinimumEnabledAndDisabledZero(bool enabled, string interval)
    {
        var validated = FileTransferSettingsPolicy.Validate(FileTransferSettingsPolicy.Defaults with
        { CleanupEnabled = enabled, CleanupInterval = interval });
        Assert.Equal(interval, validated.CleanupInterval);
    }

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

    private async Task InitializeAsync(bool includeRevision = true)
    {
        DapperTypeHandlers.Register();
        using var connection = Open();
        Assert.True(await new DbSchemaV1().ApplyAsync(connection, null, null));
        Assert.True(await new DbSchemaV6().ApplyAsync(connection, null, null));
        if (includeRevision)
            Assert.True(await new DbSchemaV9().ApplyAsync(connection, null, null));
    }
    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={_path};Pooling=False;Default Timeout=30");
        connection.Open();
        return connection;
    }
    private SystemSettingRepository Repository() => new(new Factory(_path));
    private FileTransferSettingsCoordinator Coordinator()
    {
        var coordinator = new FileTransferSettingsCoordinator(new FileTransferSettingsPublisher(_limiter, _runtime, _level), NullLogger<FileTransferSettingsCoordinator>.Instance);
        _coordinators.Add(coordinator);
        return coordinator;
    }
    private SystemSettingsService Service(ISystemSettingRepository repository, FileTransferSettingsCoordinator? coordinator = null) => new(repository,
        new Administrator(), coordinator ?? Coordinator());
    public async ValueTask DisposeAsync()
    {
        foreach (var coordinator in _coordinators) coordinator.Dispose();
        await _limiter.DisposeAsync();
        File.Delete(_path);
    }
    private sealed class Factory(string path) : IDbConnectionFactory
    {
        public IDbConnection CreateConnection() => new SqliteConnection($"Data Source={path};Pooling=False;Default Timeout=30");
    }
    private sealed class Administrator : ICurrentTenantAccessor
    {
        public CurrentTenantContext? Current { get; set; } = new() { IsAdmin = true };
        public CurrentTenantContext GetRequired() => Current!;
    }
    private sealed class FailingPublisher(IFileTransferSettingsPublisher inner) : IFileTransferSettingsPublisher
    {
        public bool Fail { get; set; }
        public void Publish(FileTransferSettingsValues settings, long revision)
        {
            if (Fail) throw new IOException("Injected runtime publication failure.");
            inner.Publish(settings, revision);
        }
    }
}
