// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Diagnostics.Metrics;
using System.Threading.Channels;

namespace SCP.StorageFSC.Services;

/// <summary>
/// One FIFO scheduler and one monotonic timer per direction. At most 4096 queued requests and
/// 1024 outstanding grants (64 MiB); network I/O never holds the scheduler lock.
/// Gross grants satisfy rate integral plus initial burst. Actual body bytes additionally lag
/// grants by at most the outstanding allowance; transport buffers are outside this accounting.
/// </summary>
internal sealed class DynamicBandwidthBudget : IAsyncDisposable
{
    /// <summary>Largest prepaid grant issued by the scheduler in bytes.</summary>
    internal const int MaximumQuantum = 64 * 1024;
    /// <summary>Maximum number of FIFO waiters admitted to the scheduler.</summary>
    internal const int MaximumWaiting = 4096;
    /// <summary>Maximum concurrent grants awaiting completion.</summary>
    internal const int MaximumOutstanding = 1024;
    /// <summary>Lock protecting scheduler tokens, queue state, timers, and reservation counters.</summary>
    private readonly object _sync = new();
    /// <summary>Direction associated with this scheduler and its limit errors.</summary>
    private readonly TransferDirection _direction;
    /// <summary>Monotonic timestamp source and timer provider.</summary>
    private readonly TimeProvider _clock;
    /// <summary>Single timer that wakes the queue when enough allowance can accrue.</summary>
    private readonly ITimer _timer;
    /// <summary>FIFO list of requests awaiting a grant.</summary>
    private readonly LinkedList<Waiter> _waiting = new();
    /// <summary>Histogram receiving elapsed reservation wait times in seconds.</summary>
    private readonly Histogram<double> _duration;
    /// <summary>Bounded buffer that keeps observability callbacks outside scheduler locks.</summary>
    private readonly Channel<double> _measurements = Channel.CreateBounded<double>(1024);
    /// <summary>Counts of failed telemetry callbacks and wait observations dropped from the bounded buffer.</summary>
    private long _telemetryFailures, _droppedMeasurements;
    /// <summary>Direction tag attached to published wait durations.</summary>
    private readonly KeyValuePair<string, object?> _tag;
    /// <summary>Current byte replenishment rate, maximum burst balance, and last refill timestamp, respectively.</summary>
    private long _rate, _capacity, _timestamp;
    /// <summary>Current budget balance in bytes, retaining fractional refill credits.</summary>
    private decimal _tokens;
    /// <summary>Number of issued reservations that have not completed.</summary>
    private int _reservations;
    /// <summary>Outstanding grant bytes and cumulative granted, consumed, unused charged bytes and rejected reservation requests.</summary>
    private long _outstandingBytes, _grantedBytes, _consumedBytes, _unusedBytes, _rejected;
    /// <summary>Lock-protected marker that stops future grants and queue pumping.</summary>
    private bool _disposed;

    /// <summary>Initializes the direction scheduler with a full initial burst and an idle timer.</summary>
    /// <param name="direction">Direction to associate with reservations and telemetry.</param>
    /// <param name="rate">Positive rate in bytes per second.</param>
    /// <param name="clock">Time provider for accrual and timer scheduling.</param>
    /// <param name="duration">Histogram receiving wait durations.</param>
    internal DynamicBandwidthBudget(TransferDirection direction, long rate, TimeProvider clock,
        Histogram<double> duration)
    {
        _direction = direction;
        _rate = rate;
        _capacity = Capacity(rate);
        _tokens = _capacity;
        _clock = clock;
        _timestamp = clock.GetTimestamp();
        _duration = duration;
        _tag = new("direction", direction == TransferDirection.Upload ? "upload" : "download");
        _timer = clock.CreateTimer(_ => OnTimer(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Issues an available grant immediately or queues the request behind existing waiters.</summary>
    /// <param name="maximumBytes">Positive maximum bytes desired for this grant.</param>
    /// <param name="cancellationToken">Token used to cancel a queued request.</param>
    /// <returns>A prepaid reservation bounded by currently available capacity.</returns>
    internal ValueTask<BandwidthReservation> ReserveAsync(int maximumBytes, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumBytes);
        cancellationToken.ThrowIfCancellationRequested();
        ValueTask<BandwidthReservation> result;
        List<double>? waits;
        Waiter waiter;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Refill();
            if (_waiting.Count == 0 && _reservations < MaximumOutstanding && _tokens >= 1)
                return ValueTask.FromResult(Grant(maximumBytes));
            if (_waiting.Count >= MaximumWaiting)
            {
                _rejected = FileTransferLimiter.Add(_rejected, 1);
                throw new TransferLimitExceededException(_direction, "bandwidth_queue");
            }
            waiter = new Waiter(this, maximumBytes, cancellationToken, _clock.GetTimestamp());
            waiter.Node = _waiting.AddLast(waiter);
            waits = Pump();
            result = new(waiter.Completion.Task);
        }
        // Register outside the budget lock: registration invokes synchronously when a token
        // was cancelled during admission. Cancel may itself publish listener measurements.
        var registration = cancellationToken.UnsafeRegister(static state =>
        {
            var waiting = (Waiter)state!;
            waiting.Owner.Cancel(waiting);
        }, waiter);
        lock (_sync)
        {
            waiter.Registration = registration;
            // A timer, cancellation or shutdown may already have removed this request.
            if (waiter.Node is null) registration.Unregister();
        }
        PublishWaits(waits);
        return result;
    }

    /// <summary>Accrues elapsed credits at the old rate, applies the new ceiling, and pumps queued requests.</summary>
    /// <param name="rate">New positive rate in bytes per second.</param>
    /// <returns>Wait durations collected while pumping, or null when none were recorded.</returns>
    internal List<double>? UpdateRate(long rate)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_rate == rate) return null;
            Refill(); // elapsed time is always valued at the OLD rate
            _rate = rate;
            _capacity = Capacity(rate);
            _tokens = Math.Min(_tokens, _capacity);
            return Pump();
        }
    }

    /// <summary>Reads a consistent snapshot of budget configuration, outstanding requests, and cumulative byte charges.</summary>
    /// <returns>Current state of the direction budget.</returns>
    internal BudgetSnapshot GetSnapshot()
    {
        lock (_sync) return new(_rate, _capacity, _waiting.Count, _reservations, _outstandingBytes,
            _grantedBytes, _consumedBytes, _unusedBytes, _rejected);
    }

    /// <summary>Closes the live grant, records actual consumption, and resumes waiting work without refunding unused allowance.</summary>
    /// <param name="granted">Total bytes prepaid by the grant.</param>
    /// <param name="consumed">Bytes reported consumed by the holder.</param>
    internal void CompleteReservation(int granted, int consumed)
    {
        List<double>? waits = null;
        lock (_sync)
        {
            _reservations--;
            _outstandingBytes -= granted;
            _consumedBytes = FileTransferLimiter.Add(_consumedBytes, consumed);
            _unusedBytes = FileTransferLimiter.Add(_unusedBytes, granted - consumed);
            if (!_disposed) { Refill(); waits = Pump(); }
        }
        PublishWaits(waits);
    }

    /// <summary>Fails queued reservation requests and releases the scheduler timer.</summary>
    public async ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var waiter in _waiting)
            {
                waiter.Node = null;
                waiter.Registration.Unregister();
                waiter.Completion.TrySetException(new ObjectDisposedException(nameof(FileTransferLimiter)));
            }
            _waiting.Clear();
        }
        await _timer.DisposeAsync();
    }

    /// <summary>Computes the permitted burst from the sustained rate.</summary>
    /// <param name="rate">Positive sustained allowance in bytes per second.</param>
    /// <returns>One tenth of the sustained rate in bytes, with a one-byte minimum.</returns>
    private static long Capacity(long rate) => Math.Max(1L, rate / 10L);

    /// <summary>Accrues credits for elapsed monotonic time up to the current burst ceiling.</summary>
    private void Refill()
    {
        var now = _clock.GetTimestamp();
        var elapsed = _clock.GetElapsedTime(_timestamp, now).Ticks;
        if (elapsed <= 0) return;
        _timestamp = now;
        var missing = _capacity - _tokens;
        // Compare before multiplication: long.MaxValue rates and long idle periods cannot overflow.
        if ((decimal)elapsed >= missing * TimeSpan.TicksPerSecond / _rate) _tokens = _capacity;
        else _tokens += (decimal)_rate * elapsed / TimeSpan.TicksPerSecond;
    }

    /// <summary>Debits the current balance and records a new outstanding reservation.</summary>
    /// <param name="maximumBytes">Largest grant size requested by the caller.</param>
    /// <returns>A prepaid grant bounded by the balance, burst ceiling, and maximum quantum.</returns>
    private BandwidthReservation Grant(int maximumBytes)
    {
        var bytes = (int)Math.Min(Math.Min(maximumBytes, MaximumQuantum), Math.Min(_tokens, _capacity));
        _tokens -= bytes;
        _reservations++;
        _outstandingBytes += bytes;
        _grantedBytes = FileTransferLimiter.Add(_grantedBytes, bytes);
        return new(this, bytes);
    }

    /// <summary>Issues grants to FIFO waiters while resources are available and schedules the next required wake-up.</summary>
    /// <returns>Elapsed wait durations in seconds for newly granted requests, or null if no grants were issued.</returns>
    private List<double>? Pump()
    {
        List<double>? waits = null;
        while (_waiting.First is { } node && _tokens >= 1 && _reservations < MaximumOutstanding)
        {
            var waiter = node.Value;
            _waiting.RemoveFirst();
            waiter.Node = null;
            waiter.Registration.Unregister();
            (waits ??= []).Add(_clock.GetElapsedTime(waiter.Timestamp, _clock.GetTimestamp()).TotalSeconds);
            waiter.Completion.TrySetResult(Grant(waiter.MaximumBytes));
        }
        if (_waiting.First is not { } next || _reservations >= MaximumOutstanding)
        {
            _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return waits;
        }
        var target = Math.Min(Math.Min(next.Value.MaximumBytes, MaximumQuantum), _capacity);
        var ticks = (long)Math.Ceiling((target - _tokens) * TimeSpan.TicksPerSecond / _rate);
        // A shared timer, never a polling loop. A minimum 1 ms avoids hot spinning at high rates.
        _timer.Change(TimeSpan.FromTicks(Math.Max(TimeSpan.TicksPerMillisecond, ticks)), Timeout.InfiniteTimeSpan);
        return waits;
    }

    /// <summary>Refills the budget and services waiting requests after the scheduler timer fires.</summary>
    private void OnTimer()
    {
        List<double>? waits;
        lock (_sync)
        {
            if (_disposed) return;
            Refill();
            waits = Pump();
        }
        PublishWaits(waits);
    }

    /// <summary>Removes a cancelled request and lets the next FIFO waiter progress.</summary>
    /// <param name="waiter">Queued reservation request whose cancellation token fired.</param>
    private void Cancel(Waiter waiter)
    {
        List<double>? waits = null;
        lock (_sync)
        {
            if (waiter.Node is null) return;
            _waiting.Remove(waiter.Node);
            waiter.Node = null;
            waiter.Registration.Unregister();
            waiter.Completion.TrySetCanceled(waiter.CancellationToken);
            if (!_disposed) { Refill(); waits = Pump(); }
        }
        PublishWaits(waits);
    }

    // Only queue bounded telemetry here. A diagnostic listener must never execute on a timer,
    // reservation, cancellation or settings-publication path, even outside their locks.
    /// <summary>Queues collected wait durations for later telemetry publication.</summary>
    /// <param name="waits">Wait durations in seconds to record, or null when none were collected.</param>
    internal void PublishWaits(List<double>? waits)
    {
        if (waits is null) return;
        foreach (var duration in waits)
            if (!_measurements.Writer.TryWrite(duration)) Increment(ref _droppedMeasurements);
    }

    /// <summary>Gets the cumulative count of failures from telemetry listeners.</summary>
    internal long TelemetryFailures => Interlocked.Read(ref _telemetryFailures);
    /// <summary>Gets the cumulative count of wait durations dropped from the telemetry buffer.</summary>
    internal long DroppedMeasurements => Interlocked.Read(ref _droppedMeasurements);

    /// <summary>Drains buffered wait durations into the histogram while isolating listener failures.</summary>
    internal void FlushMeasurements()
    {
        for (var count = 0; count < 1024 && _measurements.Reader.TryRead(out var duration); count++)
        {
            try { _duration.Record(duration, _tag); }
            catch (Exception) { Increment(ref _telemetryFailures); }
        }
    }

    /// <summary>Saturates a diagnostic counter using an interlocked update.</summary>
    /// <param name="value">Counter storage to increment.</param>
    private static void Increment(ref long value)
    {
        long previous;
        do { previous = Interlocked.Read(ref value); }
        while (Interlocked.CompareExchange(ref value, FileTransferLimiter.Add(previous, 1), previous) != previous);
    }

    /// <summary>Represents a cancellable request waiting in the direction's FIFO queue.</summary>
    /// <param name="owner">Budget that can cancel or grant the request.</param>
    /// <param name="maximumBytes">Maximum grant size requested by the operation.</param>
    /// <param name="cancellationToken">Token used to cancel the request.</param>
    /// <param name="timestamp">Monotonic timestamp when the request entered the queue.</param>
    private sealed class Waiter(DynamicBandwidthBudget owner, int maximumBytes, CancellationToken cancellationToken, long timestamp)
    {
        /// <summary>Gets the budget that owns this reservation request.</summary>
        public DynamicBandwidthBudget Owner { get; } = owner;
        /// <summary>Gets the request's upper bound in bytes for its grant.</summary>
        public int MaximumBytes { get; } = maximumBytes;
        /// <summary>Gets the token associated with the queued request.</summary>
        public CancellationToken CancellationToken { get; } = cancellationToken;
        /// <summary>Gets the request's enqueue timestamp for calculating wait duration.</summary>
        public long Timestamp { get; } = timestamp;
        /// <summary>Gets the asynchronous completion that delivers the grant or observes failure.</summary>
        public TaskCompletionSource<BandwidthReservation> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Gets or sets the linked-list node while the request is queued.</summary>
        public LinkedListNode<Waiter>? Node;
        /// <summary>Gets or sets the callback registration used to remove a cancelled request.</summary>
        public CancellationTokenRegistration Registration;
    }

    /// <summary>Captures point-in-time allowance state and cumulative budget observations.</summary>
    /// <param name="Rate">Current refill rate in bytes per second.</param>
    /// <param name="Capacity">Maximum burst balance in bytes.</param>
    /// <param name="Waiting">Number of queued requests.</param>
    /// <param name="Reservations">Number of issued grants awaiting completion.</param>
    /// <param name="OutstandingBytes">Bytes held by outstanding grants.</param>
    /// <param name="Granted">Cumulative bytes charged for all grants.</param>
    /// <param name="Consumed">Cumulative bytes reported consumed.</param>
    /// <param name="Unused">Cumulative unused charged bytes.</param>
    /// <param name="Rejected">Cumulative rejected reservation requests.</param>
    internal readonly record struct BudgetSnapshot(long Rate, long Capacity, int Waiting, int Reservations,
        long OutstandingBytes, long Granted, long Consumed, long Unused, long Rejected);
}
