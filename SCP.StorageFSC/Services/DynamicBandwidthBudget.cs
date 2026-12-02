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
    internal const int MaximumQuantum = 64 * 1024;
    internal const int MaximumWaiting = 4096;
    internal const int MaximumOutstanding = 1024;
    private readonly object _sync = new();
    private readonly TransferDirection _direction;
    private readonly TimeProvider _clock;
    private readonly ITimer _timer;
    private readonly LinkedList<Waiter> _waiting = new();
    private readonly Histogram<double> _duration;
    private readonly Channel<double> _measurements = Channel.CreateBounded<double>(1024);
    private long _telemetryFailures, _droppedMeasurements;
    private readonly KeyValuePair<string, object?> _tag;
    private long _rate, _capacity, _timestamp;
    private decimal _tokens;
    private int _reservations;
    private long _outstandingBytes, _grantedBytes, _consumedBytes, _unusedBytes, _rejected;
    private bool _disposed;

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

    internal BudgetSnapshot GetSnapshot()
    {
        lock (_sync) return new(_rate, _capacity, _waiting.Count, _reservations, _outstandingBytes,
            _grantedBytes, _consumedBytes, _unusedBytes, _rejected);
    }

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

    private static long Capacity(long rate) => Math.Max(1L, rate / 10L);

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

    private BandwidthReservation Grant(int maximumBytes)
    {
        var bytes = (int)Math.Min(Math.Min(maximumBytes, MaximumQuantum), Math.Min(_tokens, _capacity));
        _tokens -= bytes;
        _reservations++;
        _outstandingBytes += bytes;
        _grantedBytes = FileTransferLimiter.Add(_grantedBytes, bytes);
        return new(this, bytes);
    }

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
    internal void PublishWaits(List<double>? waits)
    {
        if (waits is null) return;
        foreach (var duration in waits)
            if (!_measurements.Writer.TryWrite(duration)) Increment(ref _droppedMeasurements);
    }

    internal long TelemetryFailures => Interlocked.Read(ref _telemetryFailures);
    internal long DroppedMeasurements => Interlocked.Read(ref _droppedMeasurements);

    internal void FlushMeasurements()
    {
        for (var count = 0; count < 1024 && _measurements.Reader.TryRead(out var duration); count++)
        {
            try { _duration.Record(duration, _tag); }
            catch (Exception) { Increment(ref _telemetryFailures); }
        }
    }

    private static void Increment(ref long value)
    {
        long previous;
        do { previous = Interlocked.Read(ref value); }
        while (Interlocked.CompareExchange(ref value, FileTransferLimiter.Add(previous, 1), previous) != previous);
    }

    private sealed class Waiter(DynamicBandwidthBudget owner, int maximumBytes, CancellationToken cancellationToken, long timestamp)
    {
        public DynamicBandwidthBudget Owner { get; } = owner;
        public int MaximumBytes { get; } = maximumBytes;
        public CancellationToken CancellationToken { get; } = cancellationToken;
        public long Timestamp { get; } = timestamp;
        public TaskCompletionSource<BandwidthReservation> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public LinkedListNode<Waiter>? Node;
        public CancellationTokenRegistration Registration;
    }

    internal readonly record struct BudgetSnapshot(long Rate, long Capacity, int Waiting, int Reservations,
        long OutstandingBytes, long Granted, long Consumed, long Unused, long Rejected);
}
