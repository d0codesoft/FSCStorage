// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Diagnostics.Metrics;

namespace SCP.StorageFSC.Services;

/// <summary>Identifies which process-wide admission and bandwidth budget a transfer uses.</summary>
public enum TransferDirection { /** <summary>Incoming request data charged to the upload budget.</summary> */ Upload, /** <summary>Outgoing response data charged to the download budget.</summary> */ Download }
/// <summary>Classifies how a leased transfer ended for the direction counters.</summary>
public enum TransferOutcome { /** <summary>The transfer finished successfully.</summary> */ Completed, /** <summary>The transfer ended because an operation failed.</summary> */ Failed, /** <summary>The transfer stopped because it was cancelled.</summary> */ Cancelled }

/// <summary>Signals that a transfer cannot be admitted under the current process limits.</summary>
public sealed class TransferLimitExceededException : Exception
{
    /// <summary>Initializes the transfer rejection with its direction and limit category.</summary>
    /// <param name="direction">Transfer direction that was rejected.</param>
    /// <param name="reason">Reason code identifying the exhausted limit.</param>
    public TransferLimitExceededException(TransferDirection direction, string reason)
        : base($"The {direction.ToString().ToLowerInvariant()} transfer limit was reached ({reason}).")
    {
        Direction = direction;
        Reason = reason;
    }

    /// <summary>Gets the transfer direction whose limit was reached.</summary>
    public TransferDirection Direction { get; }
    /// <summary>Gets the reason code identifying the exhausted limit.</summary>
    public string Reason { get; }
    /// <summary>Gets the retry delay, which is unspecified for these rejections.</summary>
    public TimeSpan? RetryAfter => null;
}

/// <summary>Defines independent concurrency and throughput limits for upload and download.</summary>
/// <param name="MaxConcurrentUploads">Maximum simultaneously admitted uploads.</param>
/// <param name="MaxConcurrentDownloads">Maximum simultaneously admitted downloads.</param>
/// <param name="UploadBytesPerSecond">Shared sustained upload rate in bytes per second.</param>
/// <param name="DownloadBytesPerSecond">Shared sustained download rate in bytes per second.</param>
public sealed record FileTransferLimitSettings(
    int MaxConcurrentUploads,
    int MaxConcurrentDownloads,
    long UploadBytesPerSecond,
    long DownloadBytesPerSecond)
{
    /// <summary>Requires positive concurrency limits and positive byte rates in both directions.</summary>
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxConcurrentUploads);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxConcurrentDownloads);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(UploadBytesPerSecond);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(DownloadBytesPerSecond);
    }
}

/// <summary>Captures the current policy and counters for both transfer directions.</summary>
/// <param name="Settings">Settings applied to the limiter at snapshot time.</param>
/// <param name="Upload">Upload admission and budget counters.</param>
/// <param name="Download">Download admission and budget counters.</param>
public sealed record FileTransferSnapshot(
    FileTransferLimitSettings Settings,
    TransferDirectionSnapshot Upload,
    TransferDirectionSnapshot Download);

/// <summary>Captures current admission, queued demand, reservations, and totals for one transfer direction.</summary>
/// <param name="ActiveTransfers">Number of transfers holding an admission lease.</param>
/// <param name="ConcurrencyLimit">Maximum simultaneous transfer leases allowed by current policy.</param>
/// <param name="BandwidthLimit">Configured replenishment rate in bytes per second.</param>
/// <param name="BurstCapacityBytes">Maximum number of bytes the budget can hold.</param>
/// <param name="WaitingOperations">Number of operations queued for a bandwidth grant.</param>
/// <param name="OutstandingReservations">Number of issued grants still awaiting completion.</param>
/// <param name="OutstandingBytes">Total granted bytes held by outstanding reservations.</param>
/// <param name="GrantedBytes">Cumulative bytes prepaid by bandwidth grants.</param>
/// <param name="ConsumedBytes">Cumulative bytes reported as consumed by completed grants.</param>
/// <param name="UnusedChargedBytes">Cumulative charges for granted bytes that were unused.</param>
/// <param name="Admitted">Number of admission leases acquired.</param>
/// <param name="Rejected">Number of rejected admissions and bandwidth requests.</param>
/// <param name="Completed">Number of leases released with a completed outcome.</param>
/// <param name="Failed">Number of leases released with a failed outcome.</param>
/// <param name="Cancelled">Number of leases released with a cancelled outcome.</param>
public sealed record TransferDirectionSnapshot(
    int ActiveTransfers, int ConcurrencyLimit, long BandwidthLimit,
    long BurstCapacityBytes, int WaitingOperations, int OutstandingReservations,
    long OutstandingBytes, long GrantedBytes, long ConsumedBytes,
    long UnusedChargedBytes, long Admitted, long Rejected,
    long Completed, long Failed, long Cancelled);

/// <summary>Exactly one admission, released once even when disposal races.</summary>
public sealed class TransferLease : IDisposable, IAsyncDisposable
{
    /// <summary>Callback consumed once to release the lease and record its outcome.</summary>
    private Action<TransferOutcome>? _release;
    /// <summary>Interlocked transfer outcome reported when the lease is released.</summary>
    private int _outcome;

    /// <summary>Initializes a lease around the limiter's release callback.</summary>
    /// <param name="release">Callback that releases one admission and records its outcome.</param>
    internal TransferLease(Action<TransferOutcome> release) => _release = release;

    /// <summary>Records the outcome to report when the transfer lease is released.</summary>
    /// <param name="outcome">Outcome selected by the transfer handler.</param>
    public void SetOutcome(TransferOutcome outcome)
    {
        if (!Enum.IsDefined(outcome))
            throw new ArgumentOutOfRangeException(nameof(outcome));
        Interlocked.Exchange(ref _outcome, (int)outcome);
    }

    /// <summary>Releases the admitted transfer once and reports the last recorded outcome.</summary>
    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke((TransferOutcome)Volatile.Read(ref _outcome));
    /// <summary>Releases the lease through the synchronous completion path.</summary>
    public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
}

/// <summary>
/// A bounded, prepaid byte grant. Unused bytes remain charged, including EOF and failures.
/// Refunding after refill can manufacture a second burst, so completion only accounts actual consumption.
/// </summary>
public sealed class BandwidthReservation : IDisposable
{
    /// <summary>Budget associated with the live reservation until completion consumes this reference.</summary>
    private DynamicBandwidthBudget? _owner;
    /// <summary>Initializes a prepaid byte grant from the owning budget.</summary>
    /// <param name="owner">Budget that tracks outstanding reservations.</param>
    /// <param name="bytes">Number of granted bytes.</param>
    internal BandwidthReservation(DynamicBandwidthBudget owner, int bytes) { _owner = owner; GrantedBytes = bytes; }
    /// <summary>Gets the maximum number of bytes covered by the prepaid grant.</summary>
    public int GrantedBytes { get; }

    /// <summary>Accounts for actual consumption once and releases the outstanding allowance. Unused bytes remain charged.</summary>
    /// <param name="consumedBytes">Number of bytes actually consumed, between zero and the grant size.</param>
    public void Complete(int consumedBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(consumedBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(consumedBytes, GrantedBytes);
        Interlocked.Exchange(ref _owner, null)?.CompleteReservation(GrantedBytes, consumedBytes);
    }

    /// <summary>Closes an outstanding grant with zero consumption.</summary>
    public void Dispose() => Complete(0);
}

/// <summary>Stable process-wide direction budgets and admission state. Updates never replace active state.</summary>
public sealed class FileTransferLimiter : IAsyncDisposable
{
    /// <summary>Lock protecting direction admission counters and the applied settings snapshot.</summary>
    private readonly object _sync = new();
    /// <summary>Stable admission and bandwidth state for uploads.</summary>
    private readonly DirectionState _upload;
    /// <summary>Stable admission and bandwidth state for downloads.</summary>
    private readonly DirectionState _download;
    /// <summary>Meter publishing process-local transfer admission and bandwidth observations.</summary>
    private readonly Meter _meter = new("FSCStorage.FileTransfer", "1.0");
    /// <summary>Current validated limits applied to both directions.</summary>
    private FileTransferLimitSettings _settings;
    /// <summary>Lock-protected flag indicating limiter disposal has started.</summary>
    private bool _disposed;
    /// <summary>Interlocked flag preventing nested or concurrent telemetry flushes.</summary>
    private int _flushingMeasurements;

    /// <summary>Initializes the stable direction budgets and process-local transfer meters.</summary>
    /// <param name="maxConcurrentUploads">Positive maximum number of simultaneously admitted uploads.</param>
    /// <param name="maxConcurrentDownloads">Positive maximum number of simultaneously admitted downloads.</param>
    /// <param name="uploadBytesPerSecond">Positive sustained upload rate in bytes per second.</param>
    /// <param name="downloadBytesPerSecond">Positive sustained download rate in bytes per second.</param>
    /// <param name="timeProvider">Time provider for the bandwidth clocks and timers, or null for the system provider.</param>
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

    /// <summary>Gets the settings currently applied to both direction states.</summary>
    public FileTransferLimitSettings CurrentSettings { get { lock (_sync) return _settings; } }

    /// <summary>Applies new validated limits to the existing direction states. Unchanged settings preserve the existing budget and admission state.</summary>
    /// <param name="settings">New complete transfer limit settings.</param>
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

    /// <summary>Acquires an upload lease immediately when current admission capacity permits.</summary>
    /// <param name="cancellationToken">Token checked before attempting admission.</param>
    /// <returns>Lease that must be disposed when the upload finishes.</returns>
    public ValueTask<IAsyncDisposable> AcquireUploadSlotAsync(CancellationToken cancellationToken) => Acquire(_upload, cancellationToken);
    /// <summary>Acquires a download lease immediately when current admission capacity permits.</summary>
    /// <param name="cancellationToken">Token checked before attempting admission.</param>
    /// <returns>Lease that must be disposed when the download finishes.</returns>
    public ValueTask<IAsyncDisposable> AcquireDownloadSlotAsync(CancellationToken cancellationToken) => Acquire(_download, cancellationToken);
    /// <summary>Requests a prepaid grant from the shared upload budget.</summary>
    /// <param name="maximumBytes">Positive maximum number of upload bytes to reserve.</param>
    /// <param name="cancellationToken">Token used to cancel waiting for a grant.</param>
    /// <returns>A bounded upload byte reservation.</returns>
    public ValueTask<BandwidthReservation> ReserveUploadAsync(int maximumBytes, CancellationToken cancellationToken = default) => _upload.Budget.ReserveAsync(maximumBytes, cancellationToken);
    /// <summary>Requests a prepaid grant from the shared download budget.</summary>
    /// <param name="maximumBytes">Positive maximum number of download bytes to reserve.</param>
    /// <param name="cancellationToken">Token used to cancel waiting for a grant.</param>
    /// <returns>A bounded download byte reservation.</returns>
    public ValueTask<BandwidthReservation> ReserveDownloadAsync(int maximumBytes, CancellationToken cancellationToken = default) => _download.Budget.ReserveAsync(maximumBytes, cancellationToken);
    /// <summary>Waits for enough successive upload grants to charge the requested byte count.</summary>
    /// <param name="bytes">Number of upload bytes to charge.</param>
    /// <param name="cancellationToken">Token used to cancel waiting for remaining grants.</param>
    public ValueTask WaitUploadSpeedAsync(int bytes, CancellationToken cancellationToken) => WaitAsync(_upload.Budget, bytes, cancellationToken);
    /// <summary>Waits for enough successive download grants to charge the requested byte count.</summary>
    /// <param name="bytes">Number of download bytes to charge.</param>
    /// <param name="cancellationToken">Token used to cancel waiting for remaining grants.</param>
    public ValueTask WaitDownloadSpeedAsync(int bytes, CancellationToken cancellationToken) => WaitAsync(_download.Budget, bytes, cancellationToken);

    /// <summary>Flushes pending measurements and captures current settings and counters for both directions.</summary>
    /// <returns>Process-local transfer settings and counters.</returns>
    public FileTransferSnapshot GetSnapshot()
    {
        FlushMeasurements();
        lock (_sync) return new(_settings, Snapshot(_upload), Snapshot(_download));
    }

    /// <summary>Publishes buffered throttle observations from both direction budgets.</summary>
    public void FlushMeasurements()
    {
        if (Interlocked.Exchange(ref _flushingMeasurements, 1) != 0) return;
        try { _upload.Budget.FlushMeasurements(); _download.Budget.FlushMeasurements(); }
        finally { Volatile.Write(ref _flushingMeasurements, 0); }
    }

    /// <summary>Stops both schedulers and releases the process transfer meter once.</summary>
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

    /// <summary>Checks directional admission under the lock and constructs a lease or records a rejection.</summary>
    /// <param name="state">Direction state whose admission limit applies.</param>
    /// <param name="cancellationToken">Token checked before acquiring the admission lock.</param>
    /// <returns>A lease for the newly admitted transfer.</returns>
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

    /// <summary>Decrements active admission and records the released transfer's outcome.</summary>
    /// <param name="state">Direction state owning the lease.</param>
    /// <param name="outcome">Final outcome recorded for the transfer.</param>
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

    /// <summary>Consumes bounded grants until the requested byte charge is satisfied.</summary>
    /// <param name="budget">Direction budget to use.</param>
    /// <param name="bytes">Nonnegative total byte charge.</param>
    /// <param name="cancellationToken">Token used to cancel further reservations.</param>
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

    /// <summary>Combines admission counters with the active bandwidth budget state.</summary>
    /// <param name="state">Direction state to read while the limiter lock is held.</param>
    /// <returns>Snapshot of the specified direction.</returns>
    private static TransferDirectionSnapshot Snapshot(DirectionState state)
    {
        var budget = state.Budget.GetSnapshot();
        return new(state.Active, state.Limit, budget.Rate, budget.Capacity, budget.Waiting, budget.Reservations,
            budget.OutstandingBytes, budget.Granted, budget.Consumed, budget.Unused,
            state.Admitted, Add(state.Rejected, budget.Rejected), state.Completed, state.Failed, state.Cancelled);
    }

    /// <summary>Builds a tagged measurement for each direction from one snapshot.</summary>
    /// <param name="value">Selector for the metric value in each direction snapshot.</param>
    /// <returns>Upload and download measurements labeled by direction.</returns>
    private IEnumerable<Measurement<long>> Observe(Func<TransferDirectionSnapshot, long> value)
    {
        var snapshot = GetSnapshot();
        return [new(value(snapshot.Upload), new KeyValuePair<string, object?>("direction", "upload")),
            new(value(snapshot.Download), new KeyValuePair<string, object?>("direction", "download"))];
    }

    /// <summary>Adds a nonnegative counter increment with saturation at the maximum signed value.</summary>
    /// <param name="value">Current counter value.</param>
    /// <param name="amount">Nonnegative increment to apply.</param>
    /// <returns>The saturated sum.</returns>
    internal static long Add(long value, long amount) => value > long.MaxValue - amount ? long.MaxValue : value + amount;

    /// <summary>Owns the admission counters and the stable bandwidth scheduler for one direction.</summary>
    private sealed class DirectionState
    {
        /// <summary>Initializes admission and bandwidth state for one direction.</summary>
        /// <param name="direction">Direction associated with this state.</param>
        /// <param name="limit">Initial positive concurrency ceiling.</param>
        /// <param name="rate">Initial sustained rate in bytes per second.</param>
        /// <param name="clock">Time provider for replenishment and scheduling.</param>
        /// <param name="waiting">Histogram receiving throttle wait durations.</param>
        public DirectionState(TransferDirection direction, int limit, long rate, TimeProvider clock,
            Histogram<double> waiting)
        {
            Direction = direction;
            Limit = limit;
            Budget = new(direction, rate, clock, waiting);
        }
        /// <summary>Gets the transfer direction represented by this state.</summary>
        public TransferDirection Direction { get; }
        /// <summary>Gets the shared scheduler supplying prepaid byte grants for this direction.</summary>
        public DynamicBandwidthBudget Budget { get; }
        /// <summary>Current admission ceiling and number of active leases, respectively.</summary>
        public int Limit, Active;
        /// <summary>Cumulative directional admission outcomes and released lease outcomes.</summary>
        public long Admitted, Rejected, Completed, Failed, Cancelled;
    }
}
