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
/// Exercises free-space readiness calculation using the configured storage location.
/// </summary>
public sealed class TransferMonitoringFreeSpaceTests
{
    /// <summary>
    /// Verifies that monitoring probes the configured nested directory and bases readiness on its available space.
    /// </summary>
    /// <param name="available">Available bytes reported by the probe.</param>
    /// <param name="readiness">Expected readiness label.</param>
    /// <param name="lowSpace">Whether the available space is below the readiness threshold.</param>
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

    /// <summary>
    /// Returns fixed free space and records which storage directory monitoring probes.
    /// </summary>
    /// <param name="available">Bytes available at the simulated storage location.</param>
    private sealed class CapturingProbe(long available) : IStorageFreeSpaceProbe
    {
        /// <summary>
        /// Most recent path passed to the simulated free-space probe.
        /// </summary>
        public string? Path;
        /// <summary>
        /// Number of queries made to the simulated probe.
        /// </summary>
        public int Calls;
        /// <summary>
        /// Records the probed directory and returns the fixed free-space reading for the test.
        /// </summary>
        /// <param name="path">Storage directory selected by the monitoring service.</param>
        /// <returns>Available byte count supplied when the probe was created.</returns>
        public long? GetAvailableBytes(string path) { Path = path; Calls++; return available; }
    }
    /// <summary>
    /// Provides an application that remains running for the duration of the free-space test.
    /// </summary>
    private sealed class Lifetime : IHostApplicationLifetime
    {
        /// <summary>
        /// Gets an inert token because this fixture does not simulate startup.
        /// </summary>
        public CancellationToken ApplicationStarted => CancellationToken.None;
        /// <summary>
        /// Gets an inert token because this fixture does not simulate shutdown.
        /// </summary>
        public CancellationToken ApplicationStopping => CancellationToken.None;
        /// <summary>
        /// Gets an inert token because this fixture does not simulate completed shutdown.
        /// </summary>
        public CancellationToken ApplicationStopped => CancellationToken.None;
        /// <summary>
        /// Leaves the simulated application active when shutdown is requested.
        /// </summary>
        public void StopApplication() { }
    }
}
