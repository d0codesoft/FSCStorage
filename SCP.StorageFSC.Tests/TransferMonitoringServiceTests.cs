// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.Services;
using Serilog.Core;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises transfer monitoring history, rate accounting, operational readiness, and sampler lifecycle.
/// </summary>
public sealed class TransferMonitoringServiceTests
{
    /// <summary>
    /// Gets the xUnit cancellation token for the current test case.
    /// </summary>
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// Verifies that measured throughput uses consumed body bytes and tracks granted bytes independently.
    /// </summary>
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

    /// <summary>
    /// Verifies that long sampling retains a bounded history of actual observations and weights rates by elapsed time.
    /// </summary>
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

    /// <summary>
    /// Verifies that rate aggregation divides bytes by elapsed time across intervals of different length.
    /// </summary>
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

    /// <summary>
    /// Verifies that sampling without elapsed time does not add synthetic history or produce a nonfinite rate.
    /// </summary>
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

    /// <summary>
    /// Verifies that monitoring exposes occupied slots and limit reductions without classifying saturation as a readiness failure.
    /// </summary>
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

    /// <summary>
    /// Verifies that runtime settings lag degrades readiness until the committed configuration is applied.
    /// </summary>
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

    /// <summary>
    /// Verifies that cleanup backlog appears in diagnostics and that missing stored content causes readiness to fail.
    /// </summary>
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

    /// <summary>
    /// Verifies that the sampler caches probe failure and recovery while status polling leaves the filesystem untouched.
    /// </summary>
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

    /// <summary>
    /// Verifies that readiness diagnoses shutdown and stale sampling separately from fully occupied transfer capacity.
    /// </summary>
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

    /// <summary>
    /// Owns a monitoring service, transfer limiter, and manual clock with controllable operational state.
    /// </summary>
    private sealed class Fixture : IAsyncDisposable
    {
        /// <summary>
        /// Unique temporary directory containing files created by this test fixture.
        /// </summary>
        private readonly string _root = Path.Combine(Path.GetTempPath(), "fsc-monitor-" + Guid.NewGuid().ToString("N"));
        /// <summary>
        /// Gets the controllable time used by the monitoring sampler and limiter.
        /// </summary>
        internal ManualTransferTimeProvider Clock { get; } = new();
        /// <summary>
        /// Gets the live transfer limiter observed by the monitoring service.
        /// </summary>
        internal FileTransferLimiter Limiter { get; }
        /// <summary>
        /// Gets the coordinator that tracks the committed and published settings revisions.
        /// </summary>
        internal FileTransferSettingsCoordinator Coordinator { get; }
        /// <summary>
        /// Gets the publisher that can inject a runtime settings failure.
        /// </summary>
        internal Publisher Publisher { get; }
        /// <summary>
        /// Gets the shared storage recovery status reported by monitoring.
        /// </summary>
        internal StorageRecoveryState Recovery { get; } = new();
        /// <summary>
        /// Gets the cached integrity status reported by monitoring.
        /// </summary>
        internal StorageIntegrityState Integrity { get; } = new();
        /// <summary>
        /// Gets the simulated application lifetime that signals shutdown to monitoring.
        /// </summary>
        internal Lifetime Lifetime { get; } = new();
        /// <summary>
        /// Gets the isolated application paths queried by monitoring.
        /// </summary>
        internal ApplicationPaths Paths { get; }
        /// <summary>
        /// Gets the service under test, backed by the controlled operational state.
        /// </summary>
        internal TransferMonitoringService Monitor { get; }
        /// <summary>
        /// Initializes the transfer limiter and monitoring service with the test clock and controllable dependencies.
        /// </summary>
        private Fixture()
        {
            Paths = new() { BasePath = _root, DataPath = Path.Combine(_root, "data"), TempPath = Path.Combine(_root, "temp"), LogsPath = Path.Combine(_root, "logs") };
            Directory.CreateDirectory(Paths.DataPath); Directory.CreateDirectory(Paths.TempPath);
            Limiter = new(4, 20, 1000, 1000, Clock);
            Publisher = new(new FileTransferSettingsPublisher(Limiter, new(), new LoggingLevelSwitch()));
            Coordinator = new(Publisher, NullLogger<FileTransferSettingsCoordinator>.Instance);
            Monitor = new(Limiter, Coordinator, Recovery, Integrity, Lifetime, Paths, NullLogger<TransferMonitoringService>.Instance, Clock);
        }
        /// <summary>
        /// Creates the monitoring fixture and applies its initial revision before sampling begins.
        /// </summary>
        /// <returns>Initialized fixture, which the caller must dispose.</returns>
        internal static async Task<Fixture> CreateAsync()
        {
            var fixture = new Fixture();
            await fixture.Coordinator.ApplyAsync(new(1, FileTransferSettingsPolicy.ToSettings(FileTransferSettingsPolicy.Defaults)), Token);
            return fixture;
        }
        /// <summary>
        /// Releases the fixture's transfer resources and removes its temporary files.
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            Monitor.Dispose(); Coordinator.Dispose(); await Limiter.DisposeAsync(); Lifetime.Dispose();
            Directory.Delete(_root, recursive: true);
        }
    }
    /// <summary>
    /// Delegates settings updates to the real publisher unless the test enables the injected error.
    /// </summary>
    /// <param name="inner">Publisher used to apply settings when failure injection is disabled.</param>
    private sealed class Publisher(IFileTransferSettingsPublisher inner) : IFileTransferSettingsPublisher
    {
        /// <summary>
        /// Gets or sets whether publication throws the injected I/O error.
        /// </summary>
        internal bool Fail { get; set; }
        /// <summary>
        /// Publishes through the real runtime publisher unless the fixture has enabled a failure.
        /// </summary>
        /// <param name="settings">Settings values to apply through the underlying publisher.</param>
        /// <param name="revision">Revision of the settings to apply.</param>
        /// <exception cref="IOException">When the test enables the publication failure flag.</exception>
        public void Publish(SCP.StorageFSC.Data.Dto.FileTransferSettingsValues settings, long revision)
        { if (Fail) throw new IOException("Injected publication failure."); inner.Publish(settings, revision); }
    }
    /// <summary>
    /// Exposes a cancelable stopping token so monitoring can observe a host shutdown.
    /// </summary>
    private sealed class Lifetime : IHostApplicationLifetime, IDisposable
    {
        /// <summary>
        /// Cancellation source owned by the fake host for the application stopping token.
        /// </summary>
        private readonly CancellationTokenSource _stopping = new();
        /// <summary>
        /// Gets an inert token because this fixture does not simulate startup.
        /// </summary>
        public CancellationToken ApplicationStarted => CancellationToken.None;
        /// <summary>
        /// Gets the token canceled when the test simulates host shutdown.
        /// </summary>
        public CancellationToken ApplicationStopping => _stopping.Token;
        /// <summary>
        /// Gets an inert token because this fixture does not simulate completed shutdown.
        /// </summary>
        public CancellationToken ApplicationStopped => CancellationToken.None;
        /// <summary>
        /// Signals simulated host shutdown by canceling the stopping token.
        /// </summary>
        public void StopApplication() => _stopping.Cancel();
        /// <summary>
        /// Releases the cancellation source used to signal host shutdown.
        /// </summary>
        public void Dispose() => _stopping.Dispose();
    }
}
