using scp.filestorage.Common;
using SCP.StorageFSC.Data.Dto;

namespace SCP.StorageFSC.Services;

/// <summary>One owned sampler, bounded process history and cached storage probes for every admin viewer.</summary>
public sealed class TransferMonitoringService : BackgroundService
{
    private const int MaximumSamples = 900;
    private readonly FileTransferLimiter _limiter;
    private readonly FileTransferSettingsCoordinator _settings;
    private readonly StorageRecoveryState _recovery;
    private readonly StorageIntegrityState _integrity;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ApplicationPaths _paths;
    private readonly ILogger<TransferMonitoringService> _logger;
    private readonly TimeProvider _clock;
    private readonly IStorageFreeSpaceProbe _freeSpaceProbe;
    private readonly object _sync = new();
    private readonly Queue<Sample> _samples = new(MaximumSamples);
    private long _previousTimestamp, _previousUpload, _previousDownload;
    private DateTime? _sampledUtc;
    private double _interval, _uploadRate, _downloadRate;
    private long? _probeTimestamp;
    private bool _storageWritable, _samplerFailed;
    private long? _temporaryFreeBytes;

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

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        RefreshStorageProbe();
        return base.StartAsync(cancellationToken);
    }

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

    private static TransferDirectionMonitoring Direction(TransferDirectionSnapshot snapshot, double rate) => new(
        snapshot.ActiveTransfers, snapshot.ConcurrencyLimit, snapshot.BandwidthLimit, snapshot.BurstCapacityBytes,
        snapshot.WaitingOperations, snapshot.OutstandingReservations, snapshot.OutstandingBytes, snapshot.GrantedBytes,
        snapshot.ConsumedBytes, snapshot.UnusedChargedBytes, snapshot.Admitted, snapshot.Rejected, snapshot.Completed,
        snapshot.Failed, snapshot.Cancelled, Math.Max(0, snapshot.ConcurrencyLimit - snapshot.ActiveTransfers),
        Math.Max(0, snapshot.ActiveTransfers - snapshot.ConcurrencyLimit), rate);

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

    private sealed record Sample(long Timestamp, DateTime Utc, double Seconds, long UploadBytes, long DownloadBytes, long UploadLimit, long DownloadLimit);
    internal int RetainedSampleCount { get { lock (_sync) return _samples.Count; } }
}
