using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.Services;
using Serilog.Core;

namespace SCP.StorageFSC.Tests;

public sealed class TransferMonitoringServiceTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MeasuredRates_CountConsumedBodyBytesAndKeepGrantedBytesSeparate()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Limiter.Update(new(4, 20, 1000, 1000));
        using (var grant = await fixture.Limiter.ReserveUploadAsync(100, Token)) grant.Complete(30);
        using (var grant = await fixture.Limiter.ReserveDownloadAsync(100, Token)) grant.Complete(80);
        fixture.Clock.Advance(TimeSpan.FromSeconds(2));
        fixture.Monitor.SampleOnce();
        var snapshot = fixture.Monitor.GetSnapshot();
        Assert.Equal(15, snapshot.Upload.MeasuredBytesPerSecond);
        Assert.Equal(40, snapshot.Download.MeasuredBytesPerSecond);
        Assert.Equal(100, snapshot.Upload.GrantedBytes);
        Assert.Equal(30, snapshot.Upload.ConsumedBytes);
        Assert.Equal(70, snapshot.Upload.UnusedChargedBytes);
        Assert.Equal(2, snapshot.SampleIntervalSeconds);
        Assert.Equal(DateTimeKind.Utc, snapshot.UpdatedUtc.Kind);
        Assert.Equal("Process", snapshot.Scope);
    }

    [Fact]
    public async Task ThousandSamples_KeepOnlyBoundedRealHistoryWithWeightedRates()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Limiter.Update(new(4, 20, 1000, 1000));
        Assert.Empty(fixture.Monitor.GetSnapshot().History);
        for (var index = 0; index < 1000; index++)
        {
            using var grant = await fixture.Limiter.ReserveUploadAsync(10, Token);
            grant.Complete(10);
            fixture.Clock.Advance(TimeSpan.FromSeconds(1));
            fixture.Monitor.SampleOnce();
        }
        Assert.Equal(900, fixture.Monitor.RetainedSampleCount);
        foreach (var window in new[] { 60, 300, 900 })
        {
            var history = fixture.Monitor.GetSnapshot(window).History;
            Assert.Equal(60, history.Count);
            Assert.All(history, point =>
            {
                Assert.Equal(10, point.UploadBytesPerSecond);
                Assert.Equal(0, point.DownloadBytesPerSecond);
                Assert.Equal(1000, point.UploadLimit);
                Assert.True((fixture.Clock.GetUtcNow().UtcDateTime - point.TimestampUtc).TotalSeconds < window);
            });
        }
    }

    [Fact]
    public async Task UnequalSampleIntervals_AggregateBytesOverElapsedTime()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Limiter.Update(new(4, 20, 1000, 1000));
        using (var grant = await fixture.Limiter.ReserveUploadAsync(10, Token)) grant.Complete(10);
        fixture.Clock.Advance(TimeSpan.FromSeconds(1)); fixture.Monitor.SampleOnce();
        using (var grant = await fixture.Limiter.ReserveUploadAsync(10, Token)) grant.Complete(10);
        fixture.Clock.Advance(TimeSpan.FromSeconds(3)); fixture.Monitor.SampleOnce();
        var point = Assert.Single(fixture.Monitor.GetSnapshot(300).History);
        Assert.Equal(5, point.UploadBytesPerSecond);
    }

    [Fact]
    public async Task ZeroElapsed_DoesNotGenerateSyntheticHistoryOrNonFiniteRate()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Monitor.SampleOnce();
        var snapshot = fixture.Monitor.GetSnapshot();
        Assert.Null(snapshot.SampledUtc);
        Assert.Empty(snapshot.History);
        Assert.Equal(0, snapshot.SampleIntervalSeconds);
        Assert.True(double.IsFinite(snapshot.Upload.MeasuredBytesPerSecond));
        Assert.Throws<ArgumentOutOfRangeException>(() => fixture.Monitor.GetSnapshot(86400));
    }

    [Fact]
    public async Task OccupiedSlotsAndDownsize_AreVisibleWithoutMakingReadinessFail()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var first = await fixture.Limiter.AcquireUploadSlotAsync(Token);
        await using var second = await fixture.Limiter.AcquireUploadSlotAsync(Token);
        fixture.Limiter.Update(fixture.Limiter.CurrentSettings with { MaxConcurrentUploads = 1 });
        fixture.Clock.Advance(TimeSpan.FromSeconds(1)); fixture.Monitor.SampleOnce();
        var snapshot = fixture.Monitor.GetSnapshot();
        Assert.Equal(2, snapshot.Upload.ActiveTransfers);
        Assert.Equal(0, snapshot.Upload.AvailableSlots);
        Assert.Equal(1, snapshot.Upload.ExcessTransfers);
        Assert.Equal("Ready", snapshot.Health.Readiness);
        Assert.Empty(snapshot.Health.ReasonCodes);
    }

    [Fact]
    public async Task PublicationMismatch_DegradesReadinessUntilActualPublicationRecovers()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Publisher.Fail = true;
        var pending = new SystemSettingsSnapshot(2, FileTransferSettingsPolicy.ToSettings(FileTransferSettingsPolicy.Defaults));
        await fixture.Coordinator.ApplyAsync(pending, Token);
        fixture.Clock.Advance(TimeSpan.FromSeconds(1)); fixture.Monitor.SampleOnce();
        var snapshot = fixture.Monitor.GetSnapshot();
        Assert.Equal(2, snapshot.Configuration.PersistedRevision);
        Assert.Equal(1, snapshot.Configuration.AppliedRevision);
        Assert.Equal("Degraded", snapshot.Health.Readiness);
        Assert.Contains("ConfigurationPending", snapshot.Health.ReasonCodes);
        fixture.Publisher.Fail = false;
        await fixture.Coordinator.ApplyAsync(pending, Token);
        Assert.Equal("Ready", fixture.Monitor.GetSnapshot().Health.Readiness);
    }

    [Fact]
    public async Task CleanupBacklog_IsDiagnosticWhileMissingContentBlocksReadiness()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Clock.Advance(TimeSpan.FromSeconds(1)); fixture.Monitor.SampleOnce();
        fixture.Recovery.Update(new(fixture.Clock.GetUtcNow().UtcDateTime, 0, 0, 1));
        var backlog = fixture.Monitor.GetSnapshot().Health;
        Assert.Equal("Ready", backlog.Readiness);
        Assert.True(backlog.DiagnosticsDegraded);
        Assert.Contains("CleanupPending", backlog.ReasonCodes);
        fixture.Integrity.Update(new StorageIntegritySnapshot(fixture.Clock.GetUtcNow().UtcDateTime, false, 1, 0, 0, 0, 0));
        var missing = fixture.Monitor.GetSnapshot().Health;
        Assert.Equal("Degraded", missing.Readiness);
        Assert.Contains("StorageIntegrityFailure", missing.ReasonCodes);
    }

    [Fact]
    public async Task FilesystemProbeFailureAndRecovery_AreCachedWithoutScanningOnPoll()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Clock.Advance(TimeSpan.FromSeconds(1)); fixture.Monitor.SampleOnce();
        Directory.Delete(fixture.Paths.DataPath);
        fixture.Clock.Advance(TimeSpan.FromSeconds(31)); fixture.Monitor.SampleOnce();
        Assert.Contains("StorageUnavailable", fixture.Monitor.GetSnapshot().Health.ReasonCodes);
        Directory.CreateDirectory(fixture.Paths.DataPath);
        Assert.Equal("Degraded", fixture.Monitor.GetSnapshot().Health.Readiness);
        fixture.Clock.Advance(TimeSpan.FromSeconds(31)); fixture.Monitor.SampleOnce();
        Assert.Equal("Ready", fixture.Monitor.GetSnapshot().Health.Readiness);
    }

    [Fact]
    public async Task ShutdownAndStaleSampler_AreDifferentFromCapacitySaturation()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Clock.Advance(TimeSpan.FromSeconds(1)); fixture.Monitor.SampleOnce();
        fixture.Clock.Advance(TimeSpan.FromSeconds(6));
        Assert.Contains("SamplerStale", fixture.Monitor.GetSnapshot().Health.ReasonCodes);
        fixture.Monitor.SampleOnce();
        fixture.Lifetime.StopApplication();
        Assert.Equal("Stopping", fixture.Monitor.GetSnapshot().Health.Readiness);
        Assert.Equal("Healthy", fixture.Monitor.GetSnapshot().Health.Liveness);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "fsc-monitor-" + Guid.NewGuid().ToString("N"));
        internal ManualTransferTimeProvider Clock { get; } = new();
        internal FileTransferLimiter Limiter { get; }
        internal FileTransferSettingsCoordinator Coordinator { get; }
        internal Publisher Publisher { get; }
        internal StorageRecoveryState Recovery { get; } = new();
        internal StorageIntegrityState Integrity { get; } = new();
        internal Lifetime Lifetime { get; } = new();
        internal ApplicationPaths Paths { get; }
        internal TransferMonitoringService Monitor { get; }
        private Fixture()
        {
            Paths = new() { BasePath = _root, DataPath = Path.Combine(_root, "data"), TempPath = Path.Combine(_root, "temp"), LogsPath = Path.Combine(_root, "logs") };
            Directory.CreateDirectory(Paths.DataPath); Directory.CreateDirectory(Paths.TempPath);
            Limiter = new(4, 20, 1000, 1000, Clock);
            Publisher = new(new FileTransferSettingsPublisher(Limiter, new(), new LoggingLevelSwitch()));
            Coordinator = new(Publisher, NullLogger<FileTransferSettingsCoordinator>.Instance);
            Monitor = new(Limiter, Coordinator, Recovery, Integrity, Lifetime, Paths, NullLogger<TransferMonitoringService>.Instance, Clock);
        }
        internal static async Task<Fixture> CreateAsync()
        {
            var fixture = new Fixture();
            await fixture.Coordinator.ApplyAsync(new(1, FileTransferSettingsPolicy.ToSettings(FileTransferSettingsPolicy.Defaults)), Token);
            return fixture;
        }
        public async ValueTask DisposeAsync()
        {
            Monitor.Dispose(); Coordinator.Dispose(); await Limiter.DisposeAsync(); Lifetime.Dispose();
            Directory.Delete(_root, recursive: true);
        }
    }
    private sealed class Publisher(IFileTransferSettingsPublisher inner) : IFileTransferSettingsPublisher
    {
        internal bool Fail { get; set; }
        public void Publish(SCP.StorageFSC.Data.Dto.FileTransferSettingsValues settings, long revision)
        { if (Fail) throw new IOException("Injected publication failure."); inner.Publish(settings, revision); }
    }
    private sealed class Lifetime : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource _stopping = new();
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => _stopping.Token;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() => _stopping.Cancel();
        public void Dispose() => _stopping.Dispose();
    }
}
