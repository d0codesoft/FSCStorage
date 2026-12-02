using System.Diagnostics.Metrics;

namespace SCP.StorageFSC.Services;

public enum TransferDirection { Upload, Download }
public enum TransferOutcome { Completed, Failed, Cancelled }

public sealed class TransferLimitExceededException : Exception
{
    public TransferLimitExceededException(TransferDirection direction, string reason)
        : base($"The {direction.ToString().ToLowerInvariant()} transfer limit was reached ({reason}).")
    {
        Direction = direction;
        Reason = reason;
    }

    public TransferDirection Direction { get; }
    public string Reason { get; }
    public TimeSpan? RetryAfter => null;
}

public sealed record FileTransferLimitSettings(
    int MaxConcurrentUploads,
    int MaxConcurrentDownloads,
    long UploadBytesPerSecond,
    long DownloadBytesPerSecond)
{
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxConcurrentUploads);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxConcurrentDownloads);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(UploadBytesPerSecond);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(DownloadBytesPerSecond);
    }
}

public sealed record FileTransferSnapshot(
    FileTransferLimitSettings Settings,
    TransferDirectionSnapshot Upload,
    TransferDirectionSnapshot Download);

public sealed record TransferDirectionSnapshot(
    int ActiveTransfers, int ConcurrencyLimit, long BandwidthLimit,
    long BurstCapacityBytes, int WaitingOperations, int OutstandingReservations,
    long OutstandingBytes, long GrantedBytes, long ConsumedBytes,
    long UnusedChargedBytes, long Admitted, long Rejected,
    long Completed, long Failed, long Cancelled);

/// <summary>Exactly one admission, released once even when disposal races.</summary>
public sealed class TransferLease : IDisposable, IAsyncDisposable
{
    private Action<TransferOutcome>? _release;
    private int _outcome;

    internal TransferLease(Action<TransferOutcome> release) => _release = release;

    public void SetOutcome(TransferOutcome outcome)
    {
        if (!Enum.IsDefined(outcome))
            throw new ArgumentOutOfRangeException(nameof(outcome));
        Interlocked.Exchange(ref _outcome, (int)outcome);
    }

    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke((TransferOutcome)Volatile.Read(ref _outcome));
    public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
}

/// <summary>
/// A bounded, prepaid byte grant. Unused bytes remain charged, including EOF and failures.
/// Refunding after refill can manufacture a second burst, so completion only accounts actual consumption.
/// </summary>
public sealed class BandwidthReservation : IDisposable
{
    private DynamicBandwidthBudget? _owner;
    internal BandwidthReservation(DynamicBandwidthBudget owner, int bytes) { _owner = owner; GrantedBytes = bytes; }
    public int GrantedBytes { get; }

    public void Complete(int consumedBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(consumedBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(consumedBytes, GrantedBytes);
        Interlocked.Exchange(ref _owner, null)?.CompleteReservation(GrantedBytes, consumedBytes);
    }

    public void Dispose() => Complete(0);
}

/// <summary>Stable process-wide direction budgets and admission state. Updates never replace active state.</summary>
public sealed class FileTransferLimiter : IAsyncDisposable
{
    private readonly object _sync = new();
    private readonly DirectionState _upload;
    private readonly DirectionState _download;
    private readonly Meter _meter = new("FSCStorage.FileTransfer", "1.0");
    private FileTransferLimitSettings _settings;
    private bool _disposed;
    private int _flushingMeasurements;

    public FileTransferLimiter(int maxConcurrentUploads, int maxConcurrentDownloads,
        long uploadBytesPerSecond, long downloadBytesPerSecond, TimeProvider? timeProvider = null)
    {
        _settings = new(maxConcurrentUploads, maxConcurrentDownloads, uploadBytesPerSecond, downloadBytesPerSecond);
        _settings.Validate();
        var clock = timeProvider ?? TimeProvider.System;
        var waiting = _meter.CreateHistogram<double>("fsc.transfer.throttle.duration", "s");
        _upload = new(TransferDirection.Upload, maxConcurrentUploads, uploadBytesPerSecond, clock, waiting);
        _download = new(TransferDirection.Download, maxConcurrentDownloads, downloadBytesPerSecond, clock, waiting);
        _meter.CreateObservableCounter("fsc.transfer.bytes", () => Observe(s => s.ConsumedBytes), "By", "Application body bytes actually consumed or produced.");
        _meter.CreateObservableCounter("fsc.transfer.granted.bytes", () => Observe(s => s.GrantedBytes), "By", "Prepaid grants, including unused charged bytes.");
        _meter.CreateObservableCounter("fsc.transfer.unused.bytes", () => Observe(s => s.UnusedChargedBytes), "By");
        _meter.CreateObservableGauge("fsc.transfer.active", () => Observe(s => s.ActiveTransfers));
        _meter.CreateObservableGauge("fsc.transfer.concurrency.limit", () => Observe(s => s.ConcurrencyLimit));
        _meter.CreateObservableGauge("fsc.transfer.bandwidth.limit", () => Observe(s => s.BandwidthLimit), "By/s");
        _meter.CreateObservableGauge("fsc.transfer.waiting", () => Observe(s => s.WaitingOperations));
        _meter.CreateObservableGauge("fsc.transfer.reservations", () => Observe(s => s.OutstandingReservations));
        _meter.CreateObservableCounter("fsc.transfer.admitted", () => Observe(s => s.Admitted));
        _meter.CreateObservableCounter("fsc.transfer.rejected", () => Observe(s => s.Rejected));
        _meter.CreateObservableCounter("fsc.transfer.completed", () => Observe(s => s.Completed));
        _meter.CreateObservableCounter("fsc.transfer.failed", () => Observe(s => s.Failed));
        _meter.CreateObservableCounter("fsc.transfer.cancelled", () => Observe(s => s.Cancelled));
        _meter.CreateObservableCounter<long>("fsc.transfer.telemetry.failures", () => new Measurement<long>[]
        {
            new(_upload.Budget.TelemetryFailures, new KeyValuePair<string, object?>("direction", "upload")),
            new(_download.Budget.TelemetryFailures, new KeyValuePair<string, object?>("direction", "download"))
        });
        _meter.CreateObservableCounter<long>("fsc.transfer.telemetry.dropped", () => new Measurement<long>[]
        {
            new(_upload.Budget.DroppedMeasurements, new KeyValuePair<string, object?>("direction", "upload")),
            new(_download.Budget.DroppedMeasurements, new KeyValuePair<string, object?>("direction", "download"))
        });
    }

    public FileTransferLimitSettings CurrentSettings { get { lock (_sync) return _settings; } }

    public void Update(FileTransferLimitSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        List<double>? uploadWaits;
        List<double>? downloadWaits;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_settings == settings) return;
            uploadWaits = _upload.Budget.UpdateRate(settings.UploadBytesPerSecond);
            downloadWaits = _download.Budget.UpdateRate(settings.DownloadBytesPerSecond);
            _upload.Limit = settings.MaxConcurrentUploads;
            _download.Limit = settings.MaxConcurrentDownloads;
            _settings = settings;
        }
        _upload.Budget.PublishWaits(uploadWaits);
        _download.Budget.PublishWaits(downloadWaits);
    }

    public ValueTask<IAsyncDisposable> AcquireUploadSlotAsync(CancellationToken cancellationToken) => Acquire(_upload, cancellationToken);
    public ValueTask<IAsyncDisposable> AcquireDownloadSlotAsync(CancellationToken cancellationToken) => Acquire(_download, cancellationToken);
    public ValueTask<BandwidthReservation> ReserveUploadAsync(int maximumBytes, CancellationToken cancellationToken = default) => _upload.Budget.ReserveAsync(maximumBytes, cancellationToken);
    public ValueTask<BandwidthReservation> ReserveDownloadAsync(int maximumBytes, CancellationToken cancellationToken = default) => _download.Budget.ReserveAsync(maximumBytes, cancellationToken);
    public ValueTask WaitUploadSpeedAsync(int bytes, CancellationToken cancellationToken) => WaitAsync(_upload.Budget, bytes, cancellationToken);
    public ValueTask WaitDownloadSpeedAsync(int bytes, CancellationToken cancellationToken) => WaitAsync(_download.Budget, bytes, cancellationToken);

    public FileTransferSnapshot GetSnapshot()
    {
        FlushMeasurements();
        lock (_sync) return new(_settings, Snapshot(_upload), Snapshot(_download));
    }

    public void FlushMeasurements()
    {
        if (Interlocked.Exchange(ref _flushingMeasurements, 1) != 0) return;
        try { _upload.Budget.FlushMeasurements(); _download.Budget.FlushMeasurements(); }
        finally { Volatile.Write(ref _flushingMeasurements, 0); }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
        }
        await _upload.Budget.DisposeAsync();
        await _download.Budget.DisposeAsync();
        _meter.Dispose();
    }

    private ValueTask<IAsyncDisposable> Acquire(DirectionState state, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (state.Active >= state.Limit)
            {
                state.Rejected = Add(state.Rejected, 1);
                throw new TransferLimitExceededException(state.Direction, "concurrency");
            }
            state.Active++;
            state.Admitted = Add(state.Admitted, 1);
            return ValueTask.FromResult<IAsyncDisposable>(new TransferLease(outcome => Release(state, outcome)));
        }
    }

    private void Release(DirectionState state, TransferOutcome outcome)
    {
        lock (_sync)
        {
            state.Active--;
            if (outcome == TransferOutcome.Cancelled) state.Cancelled = Add(state.Cancelled, 1);
            else if (outcome == TransferOutcome.Failed) state.Failed = Add(state.Failed, 1);
            else state.Completed = Add(state.Completed, 1);
        }
    }

    private static async ValueTask WaitAsync(DynamicBandwidthBudget budget, int bytes, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        while (bytes > 0)
        {
            using var reservation = await budget.ReserveAsync(bytes, cancellationToken);
            bytes -= reservation.GrantedBytes;
            reservation.Complete(reservation.GrantedBytes);
        }
    }

    private static TransferDirectionSnapshot Snapshot(DirectionState state)
    {
        var budget = state.Budget.GetSnapshot();
        return new(state.Active, state.Limit, budget.Rate, budget.Capacity, budget.Waiting, budget.Reservations,
            budget.OutstandingBytes, budget.Granted, budget.Consumed, budget.Unused,
            state.Admitted, Add(state.Rejected, budget.Rejected), state.Completed, state.Failed, state.Cancelled);
    }

    private IEnumerable<Measurement<long>> Observe(Func<TransferDirectionSnapshot, long> value)
    {
        var snapshot = GetSnapshot();
        return [new(value(snapshot.Upload), new KeyValuePair<string, object?>("direction", "upload")),
            new(value(snapshot.Download), new KeyValuePair<string, object?>("direction", "download"))];
    }

    internal static long Add(long value, long amount) => value > long.MaxValue - amount ? long.MaxValue : value + amount;

    private sealed class DirectionState
    {
        public DirectionState(TransferDirection direction, int limit, long rate, TimeProvider clock,
            Histogram<double> waiting)
        {
            Direction = direction;
            Limit = limit;
            Budget = new(direction, rate, clock, waiting);
        }
        public TransferDirection Direction { get; }
        public DynamicBandwidthBudget Budget { get; }
        public int Limit, Active;
        public long Admitted, Rejected, Completed, Failed, Cancelled;
    }
}
