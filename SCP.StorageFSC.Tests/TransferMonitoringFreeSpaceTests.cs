using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.Services;
using Serilog.Core;

namespace SCP.StorageFSC.Tests;

public sealed class TransferMonitoringFreeSpaceTests
{
    [Theory]
    [InlineData(512L, "Degraded", true)]
    [InlineData(2097152L, "Ready", false)]
    public async Task ConfiguredNestedPath_IsProbedAndItsActualFreeSpaceControlsReadiness(long available, string readiness, bool lowSpace)
    {
        var root = Path.Combine(Path.GetTempPath(), "fsc-monitor-probe-" + Guid.NewGuid().ToString("N"));
        var paths = new ApplicationPaths
        {
            BasePath = root, DataPath = Path.Combine(root, "data"),
            TempPath = Path.Combine(root, "mount-folder", "nested", "staging-temp"), LogsPath = Path.Combine(root, "logs")
        };
        Directory.CreateDirectory(paths.TempPath);
        Directory.CreateDirectory(paths.DataPath);
        var clock = new ManualTransferTimeProvider();
        await using var limiter = new FileTransferLimiter(4, 20, 1000, 1000, clock);
        using var coordinator = new FileTransferSettingsCoordinator(new FileTransferSettingsPublisher(limiter, new(), new LoggingLevelSwitch()),
            NullLogger<FileTransferSettingsCoordinator>.Instance);
        await coordinator.ApplyAsync(new SystemSettingsSnapshot(1, FileTransferSettingsPolicy.ToSettings(FileTransferSettingsPolicy.Defaults)), TestContext.Current.CancellationToken);
        var probe = new CapturingProbe(available);
        using var monitor = new TransferMonitoringService(limiter, coordinator, new(), new(), new Lifetime(), paths,
            NullLogger<TransferMonitoringService>.Instance, clock, probe);
        try
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            monitor.SampleOnce();
            var health = monitor.GetSnapshot().Health;
            Assert.Equal(paths.TempPath, probe.Path);
            Assert.Equal(1, probe.Calls);
            Assert.True(health.StorageWritable);
            Assert.Equal(available, health.TemporaryStorageFreeBytes);
            Assert.Equal(readiness, health.Readiness);
            Assert.Equal(lowSpace, health.ReasonCodes.Contains("TemporaryStorageLowSpace"));
            clock.Advance(TimeSpan.FromSeconds(1));
            monitor.SampleOnce();
            Assert.Equal(1, probe.Calls); // Cached probe, not per-viewer or every sampling tick.
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private sealed class CapturingProbe(long available) : IStorageFreeSpaceProbe
    {
        public string? Path;
        public int Calls;
        public long? GetAvailableBytes(string path) { Path = path; Calls++; return available; }
    }
    private sealed class Lifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }
}
