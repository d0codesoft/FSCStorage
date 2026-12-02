// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Common;
using SCP.StorageFSC.Data.Dto;

namespace SCP.StorageFSC.Services;

/// <summary>One owned sampler, bounded process history and cached storage probes for every admin viewer.</summary>
public sealed class TransferMonitoringService : BackgroundService
{
    /// <summary>Maximum number of process samples retained in memory.</summary>
    private const int MaximumSamples = 900;
    /// <summary>Source of directional counters, limits, and reservations.</summary>
    private readonly FileTransferLimiter _limiter;
    /// <summary>Source of the latest persisted and applied settings revisions.</summary>
    private readonly FileTransferSettingsCoordinator _settings;
    /// <summary>Cache of the latest recovery pass results.</summary>
    private readonly StorageRecoveryState _recovery;
    /// <summary>Cache of the latest completed integrity check.</summary>
    private readonly StorageIntegrityState _integrity;
    /// <summary>Application stopping signal used in readiness reporting.</summary>
    private readonly IHostApplicationLifetime _lifetime;
    /// <summary>Configured data and temporary directories used for storage probes.</summary>
    private readonly ApplicationPaths _paths;
    /// <summary>Logger for retryable sampling failures.</summary>
    private readonly ILogger<TransferMonitoringService> _logger;
    /// <summary>Time provider for monotonic measurements, UTC sample times, and periodic ticks.</summary>
    private readonly TimeProvider _clock;
    /// <summary>Probe supplying available space on the temporary filesystem.</summary>
    private readonly IStorageFreeSpaceProbe _freeSpaceProbe;
    /// <summary>Lock protecting samples, derived rates, and cached probe observations.</summary>
    private readonly object _sync = new();
    /// <summary>Bounded queue of interval samples used to build process history.</summary>
    private readonly Queue<Sample> _samples = new(MaximumSamples);
    /// <summary>Monotonic timestamp and cumulative upload and download byte counts used as the previous sample baseline.</summary>
    private long _previousTimestamp, _previousUpload, _previousDownload;
    /// <summary>UTC observation time of the latest successful throughput sample, if available.</summary>
    private DateTime? _sampledUtc;
    /// <summary>Latest sample duration in seconds and measured directional throughput in bytes per second.</summary>
    private double _interval, _uploadRate, _downloadRate;
    /// <summary>Monotonic timestamp of the most recent storage probe.</summary>
    private long? _probeTimestamp;
    /// <summary>Cached directory writability and failure state of the most recent scheduled sampling attempt.</summary>
    private bool _storageWritable, _samplerFailed;
    /// <summary>Free bytes observed on the temporary filesystem, or null if unavailable.</summary>
    private long? _temporaryFreeBytes;

    /// <summary>Initializes the process sampler using the limiter's current counters as its throughput baseline.</summary>
    /// <param name="limiter">Limiter supplying directional counters and settings.</param>
    /// <param name="settings">Coordinator supplying persisted and applied revision state.</param>
    /// <param name="recovery">Latest recovery diagnostics.</param>
    /// <param name="integrity">Latest completed integrity diagnostics.</param>
    /// <param name="lifetime">Application lifetime used to detect shutdown.</param>
    /// <param name="paths">Configured storage and staging paths.</param>
    /// <param name="logger">Logger for sampling failures.</param>
    /// <param name="timeProvider">Time and timer provider, or null for the system provider.</param>
    /// <param name="freeSpaceProbe">Temporary filesystem space probe, or null for the default probe.</param>
    public TransferMonitoringService(FileTransferLimiter limiter, FileTransferSettingsCoordinator settings,
        StorageRecoveryState recovery, StorageIntegrityState integrity, IHostApplicationLifetime lifetime,
        ApplicationPaths paths, ILogger<TransferMonitoringService> logger, TimeProvider? timeProvider = null,
        IStorageFreeSpaceProbe? freeSpaceProbe = null)
    {
        _limiter = limiter; _settings = settings; _recovery = recovery; _integrity = integrity;
        _lifetime = lifetime; _paths = paths; _logger = logger; _clock = timeProvider ?? TimeProvider.System;
        _freeSpaceProbe = freeSpaceProbe ?? new StorageFreeSpaceProbe();
        _previousTimestamp = _clock.GetTimestamp();
        var initial = limiter.GetSnapshot();
        _previousUpload = initial.Upload.ConsumedBytes; _previousDownload = initial.Download.ConsumedBytes;
    }

    /// <summary>Probes the configured storage directories before starting the hosted sampler.</summary>
    /// <param name="cancellationToken">Token used to cancel startup.</param>
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        RefreshStorageProbe();
        return base.StartAsync(cancellationToken);
    }

    /// <summary>Samples transfer activity once per second and retries after individual sampling failures.</summary>
    /// <param name="stoppingToken">Token that signals application shutdown.</param>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), _clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { SampleOnce(); }
                catch (Exception ex)
                {
                    lock (_sync) _samplerFailed = true;
                    _logger.LogError(ex, "Transfer monitoring sampling failed; the next process-wide tick will retry.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    /// <summary>Records interval throughput from counter deltas, updates bounded history, and refreshes stale storage probes.</summary>
    internal void SampleOnce()
    {
        var now = _clock.GetTimestamp();
        var utcNow = _clock.GetUtcNow().UtcDateTime;
        var transfer = _limiter.GetSnapshot();
        StorageTransferMetrics.FlushMeasurements();
        if (!_probeTimestamp.HasValue || _clock.GetElapsedTime(_probeTimestamp.Value, now) >= TimeSpan.FromSeconds(30)) RefreshStorageProbe();
        lock (_sync)
        {
            var seconds = _clock.GetElapsedTime(_previousTimestamp, now).TotalSeconds;
            if (seconds <= 0) return;
            var upload = Math.Max(0, transfer.Upload.ConsumedBytes - _previousUpload);
            var download = Math.Max(0, transfer.Download.ConsumedBytes - _previousDownload);
            _uploadRate = upload / seconds; _downloadRate = download / seconds;
            _sampledUtc = utcNow; _interval = seconds;
            _samples.Enqueue(new(now, utcNow, seconds, upload, download,
                transfer.Settings.UploadBytesPerSecond, transfer.Settings.DownloadBytesPerSecond));
            while (_samples.Count > MaximumSamples) _samples.Dequeue();
            _previousTimestamp = now; _previousUpload = transfer.Upload.ConsumedBytes; _previousDownload = transfer.Download.ConsumedBytes;
            _samplerFailed = false;
        }
    }

    /// <summary>Combines current limiter state and cached diagnostics with aggregated throughput history.</summary>
    /// <param name="windowSeconds">History window in seconds. Supported values are 60, 300, and 900.</param>
    /// <returns>A process-scoped monitoring report with direction, health, configuration, and storage observations.</returns>
    public TransferMonitoringResponse GetSnapshot(int windowSeconds = 60)
    {
        if (windowSeconds is not (60 or 300 or 900)) throw new ArgumentOutOfRangeException(nameof(windowSeconds), "Choose a 60, 300, or 900 second history window.");
        var now = _clock.GetTimestamp();
        var transfer = _limiter.GetSnapshot();
        var persisted = _settings.PersistedRevision;
        var applied = _settings.AppliedRevision;
        var configuration = new TransferConfigurationMonitoring(persisted, applied, applied >= 0 && persisted == applied ? "Applied" : "Pending");
        var recovery = _recovery.Current;
        var integrity = _integrity.Current;
        var storage = StorageTransferMetrics.GetSnapshot();
        lock (_sync)
        {
            var reasons = new List<string>();
            var stopping = _lifetime.ApplicationStopping.IsCancellationRequested;
            if (stopping) reasons.Add("ApplicationStopping");
            if (configuration.Status != "Applied") reasons.Add("ConfigurationPending");
            if (_samplerFailed) reasons.Add("SamplerFailure");
            if (_clock.GetElapsedTime(_previousTimestamp, now) > TimeSpan.FromSeconds(5)) reasons.Add("SamplerStale");
            if (!_storageWritable) reasons.Add("StorageUnavailable");
            if (_temporaryFreeBytes is < 1024 * 1024) reasons.Add("TemporaryStorageLowSpace");
            var criticalIntegrity = integrity.MissingFiles > 0 || integrity.HashMismatches > 0 || integrity.SizeMismatches > 0;
            if (criticalIntegrity) reasons.Add("StorageIntegrityFailure");
            var notReady = reasons.Count > 0;
            if (recovery.Failures > 0) reasons.Add("CleanupPending");
            if (integrity.ReferenceCountMismatches > 0 || integrity.OrphanFiles > 0) reasons.Add("StorageDiagnosticsPending");
            var health = new TransferHealthSnapshot("Healthy", stopping ? "Stopping" : notReady ? "Degraded" : "Ready",
                reasons.Count > 0, reasons, _storageWritable, _temporaryFreeBytes);
            return new("Process", _clock.GetUtcNow().UtcDateTime, _sampledUtc, _interval, configuration,
                Direction(transfer.Upload, _uploadRate), Direction(transfer.Download, _downloadRate),
                storage, recovery, integrity, health, History(windowSeconds, now));
        }
    }

    /// <summary>Aggregates retained byte deltas into up to sixty elapsed-time buckets ordered by observation time.</summary>
    /// <param name="windowSeconds">Requested seconds of process history.</param>
    /// <param name="now">Current monotonic timestamp used to calculate each sample's age.</param>
    /// <returns>Time-ordered throughput points with configured limits.</returns>
    private IReadOnlyList<TransferHistoryPoint> History(int windowSeconds, long now)
    {
        var width = windowSeconds / 60d;
        return _samples.Select(sample => (Sample: sample, Age: _clock.GetElapsedTime(sample.Timestamp, now).TotalSeconds))
            .Where(item => item.Age >= 0 && item.Age < windowSeconds)
            .GroupBy(item => (int)(item.Age / width))
            .Select(group =>
            {
                var latest = group.OrderByDescending(item => item.Sample.Timestamp).First().Sample;
                var seconds = group.Sum(item => item.Sample.Seconds);
                return new TransferHistoryPoint(latest.Utc, group.Sum(item => (double)item.Sample.UploadBytes) / seconds,
                    group.Sum(item => (double)item.Sample.DownloadBytes) / seconds, latest.UploadLimit, latest.DownloadLimit);
            }).OrderBy(point => point.TimestampUtc).ToArray();
    }

    /// <summary>Adds sampled throughput and currently available admission slots to the directional snapshot.</summary>
    /// <param name="snapshot">Limiter state to expose for this direction.</param>
    /// <param name="rate">Latest measured throughput in bytes per second.</param>
    /// <returns>Directional monitoring values.</returns>
    private static TransferDirectionMonitoring Direction(TransferDirectionSnapshot snapshot, double rate) => new(
        snapshot.ActiveTransfers, snapshot.ConcurrencyLimit, snapshot.BandwidthLimit, snapshot.BurstCapacityBytes,
        snapshot.WaitingOperations, snapshot.OutstandingReservations, snapshot.OutstandingBytes, snapshot.GrantedBytes,
        snapshot.ConsumedBytes, snapshot.UnusedChargedBytes, snapshot.Admitted, snapshot.Rejected, snapshot.Completed,
        snapshot.Failed, snapshot.Cancelled, Math.Max(0, snapshot.ConcurrencyLimit - snapshot.ActiveTransfers),
        Math.Max(0, snapshot.ActiveTransfers - snapshot.ConcurrencyLimit), rate);

    /// <summary>Checks directory writability and available temporary space, then publishes the cached observations together.</summary>
    private void RefreshStorageProbe()
    {
        var writable = CanWrite(_paths.TempPath) && CanWrite(_paths.DataPath);
        foreach (var child in new[] { "staging", "http-staging" })
        {
            var path = FileStoragePathBuilder.ResolveUnderRoot(_paths.TempPath, child);
            if (File.Exists(path) || Directory.Exists(path) && !CanWrite(path)) writable = false;
        }
        long? available = null;
        try { available = _freeSpaceProbe.GetAvailableBytes(_paths.TempPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        lock (_sync) { _storageWritable = writable; _temporaryFreeBytes = available; _probeTimestamp = _clock.GetTimestamp(); }
    }

    /// <summary>Tests whether a new throwaway probe file can be written under the specified directory.</summary>
    /// <param name="root">Storage directory to probe.</param>
    /// <returns>True if a new file could be created and written.</returns>
    private static bool CanWrite(string root)
    {
        if (!Directory.Exists(root)) return false;
        try
        {
            var path = FileStoragePathBuilder.ResolveUnderRoot(root, $".health-{Guid.CreateVersion7():N}.tmp");
            using var probe = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            probe.WriteByte(0);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { return false; }
    }

    /// <summary>Records deltas and policy for one throughput observation interval.</summary>
    /// <param name="Timestamp">Monotonic timestamp at the end of the interval.</param>
    /// <param name="Utc">UTC observation timestamp.</param>
    /// <param name="Seconds">Measured interval duration in seconds.</param>
    /// <param name="UploadBytes">Upload bytes consumed during the interval.</param>
    /// <param name="DownloadBytes">Download bytes consumed during the interval.</param>
    /// <param name="UploadLimit">Configured upload limit in bytes per second at the observation.</param>
    /// <param name="DownloadLimit">Configured download limit in bytes per second at the observation.</param>
    private sealed record Sample(long Timestamp, DateTime Utc, double Seconds, long UploadBytes, long DownloadBytes, long UploadLimit, long DownloadLimit);
    /// <summary>Gets the number of process samples currently retained.</summary>
    internal int RetainedSampleCount { get { lock (_sync) return _samples.Count; } }
}
