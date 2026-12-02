// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Provides a deterministic clock and one-shot timers for tests that advance transfer schedules manually.
/// </summary>
internal sealed class ManualTransferTimeProvider : TimeProvider
{
    /// <summary>
    /// Timers created by the scheduler, including disposed instances retained for lifetime assertions.
    /// </summary>
    private readonly List<ManualTimer> _timers = [];
    /// <summary>
    /// Current simulated UTC time measured in ticks since the Unix epoch.
    /// </summary>
    private long _timestamp;
    /// <summary>
    /// Gets the number of simulated clock ticks in one second.
    /// </summary>
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    /// <summary>
    /// Reads the simulated clock used to measure elapsed transfer time.
    /// </summary>
    /// <returns>The current tick count since the Unix epoch.</returns>
    public override long GetTimestamp() => _timestamp;
    /// <summary>
    /// Reads the simulated UTC wall clock.
    /// </summary>
    /// <returns>The Unix epoch advanced by the current tick count.</returns>
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(_timestamp);
    /// <summary>
    /// Gets the count of timer objects allocated by the clock, including disposed timers.
    /// </summary>
    public int CreatedTimers => _timers.Count;
    /// <summary>
    /// Gets the count of timers that have not been disposed.
    /// </summary>
    public int LiveTimers => _timers.Count(timer => !timer.Disposed);

    /// <summary>
    /// Registers a controllable one-shot timer with the manual scheduler.
    /// </summary>
    /// <param name="callback">Callback invoked when simulated time reaches the due time.</param>
    /// <param name="state">Optional state passed to the callback.</param>
    /// <param name="dueTime">Delay from the current simulated time, or infinite to leave the timer unscheduled.</param>
    /// <param name="period">Infinite duration, because the manual scheduler supports one-shot timers only.</param>
    /// <returns>The registered timer, which the caller can reschedule or dispose.</returns>
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        _timers.Add(timer);
        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>
    /// Advances simulated time and fires every due timer in deadline order before reaching the target time.
    /// </summary>
    /// <param name="elapsed">Elapsed time added to the simulated clock.</param>
    public void Advance(TimeSpan elapsed)
    {
        var target = checked(_timestamp + elapsed.Ticks);
        while (true)
        {
            var timer = _timers.Where(timer => !timer.Disposed && timer.Due <= target)
                .OrderBy(timer => timer.Due).FirstOrDefault();
            if (timer is null) break;
            // Expose the scheduled deadline to the callback so a callback that rearms uses its firing time.
            _timestamp = timer.Due;
            timer.Fire();
        }
        _timestamp = target;
    }

    /// <summary>
    /// Registers an individual deadline on the manual transfer scheduler.
    /// </summary>
    /// <param name="clock">Clock used to calculate the absolute firing timestamp.</param>
    /// <param name="callback">Callback invoked when the clock reaches the deadline.</param>
    /// <param name="state">State object passed through to the callback.</param>
    private sealed class ManualTimer(ManualTransferTimeProvider clock, TimerCallback callback, object? state) : ITimer
    {
        /// <summary>
        /// Absolute firing deadline in clock ticks, with the maximum tick value representing an unscheduled timer.
        /// </summary>
        public long Due = long.MaxValue;
        /// <summary>
        /// Whether the timer has been permanently removed from eligibility to fire.
        /// </summary>
        public bool Disposed;
        /// <summary>
        /// Sets the next firing deadline relative to the current simulated time.
        /// </summary>
        /// <param name="dueTime">Delay until firing, or infinite to unschedule the timer.</param>
        /// <param name="period">Infinite duration for a one-shot timer.</param>
        /// <returns>True when the deadline is changed, or false when the timer has been disposed.</returns>
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (Disposed) return false;
            if (period != Timeout.InfiniteTimeSpan) throw new NotSupportedException("Only one-shot scheduler timers are expected.");
            Due = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : checked(clock._timestamp + dueTime.Ticks);
            return true;
        }
        /// <summary>
        /// Clears the one-shot deadline before invoking the callback so it can reschedule itself.
        /// </summary>
        public void Fire() { Due = long.MaxValue; callback(state); }
        /// <summary>
        /// Disables firing and prevents later changes to the deadline.
        /// </summary>
        public void Dispose() { Disposed = true; Due = long.MaxValue; }
        /// <summary>
        /// Disables the timer synchronously and completes immediately.
        /// </summary>
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
