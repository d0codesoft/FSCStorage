namespace SCP.StorageFSC.Tests;

internal sealed class ManualTransferTimeProvider : TimeProvider
{
    private readonly List<ManualTimer> _timers = [];
    private long _timestamp;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => _timestamp;
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(_timestamp);
    public int CreatedTimers => _timers.Count;
    public int LiveTimers => _timers.Count(timer => !timer.Disposed);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        _timers.Add(timer);
        timer.Change(dueTime, period);
        return timer;
    }

    public void Advance(TimeSpan elapsed)
    {
        var target = checked(_timestamp + elapsed.Ticks);
        while (true)
        {
            var timer = _timers.Where(timer => !timer.Disposed && timer.Due <= target)
                .OrderBy(timer => timer.Due).FirstOrDefault();
            if (timer is null) break;
            _timestamp = timer.Due;
            timer.Fire();
        }
        _timestamp = target;
    }

    private sealed class ManualTimer(ManualTransferTimeProvider clock, TimerCallback callback, object? state) : ITimer
    {
        public long Due = long.MaxValue;
        public bool Disposed;
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (Disposed) return false;
            if (period != Timeout.InfiniteTimeSpan) throw new NotSupportedException("Only one-shot scheduler timers are expected.");
            Due = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : checked(clock._timestamp + dueTime.Ticks);
            return true;
        }
        public void Fire() { Due = long.MaxValue; callback(state); }
        public void Dispose() { Disposed = true; Due = long.MaxValue; }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
