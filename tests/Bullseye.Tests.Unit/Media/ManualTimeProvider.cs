using System.Threading.Channels;

namespace Bullseye.Tests.Unit.Media;

/// <summary>
/// A clock the test moves by hand. <see cref="Advance"/> moves real time forward and
/// fires the timers that fall due, so code that waits with <c>Task.Delay(span, time)</c>
/// runs in virtual time. <see cref="StepWallClock"/> changes only the wall clock, as an
/// NTP correction does.
/// </summary>
internal sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    private readonly Lock _gate = new();
    private readonly List<ManualTimer> _timers = [];
    private readonly Channel<TimeSpan> _armed = Channel.CreateUnbounded<TimeSpan>();
    private DateTimeOffset _utcNow = start;
    private long _timestamp;
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _utcNow;
        }
    }

    public override long GetTimestamp()
    {
        lock (_gate)
        {
            return _timestamp;
        }
    }

    /// <summary>How many timers are running now (set, not yet fired for good, not disposed).</summary>
    public int ActiveTimers
    {
        get
        {
            lock (_gate)
            {
                return _timers.Count;
            }
        }
    }

    /// <summary>
    /// Completes when <paramref name="condition"/> holds, checked again each time a timer is set or ends. Lets a test wait for the code under test to
    /// reach a point where it waits on the clock, without sleeping.
    /// </summary>
    public async Task UntilAsync(Func<ManualTimeProvider, bool> condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        while (true)
        {
            Task changed;
            lock (_gate)
            {
                changed = _changed.Task;
            }

            if (condition(this))
            {
                return;
            }

            await changed.WaitAsync(TimeSpan.FromSeconds(30));
        }
    }

    private void Changed()
    {
        TaskCompletionSource old;
        lock (_gate)
        {
            old = _changed;
            _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        old.TrySetResult();
    }

    public void Advance(TimeSpan by)
    {
        long target;
        lock (_gate)
        {
            target = _timestamp + by.Ticks;
        }

        // Fire due timers in order, each at its own due time, as a real clock would.
        while (true)
        {
            ManualTimer? next;
            lock (_gate)
            {
                next = _timers.Where(timer => timer.DueAt <= target).MinBy(timer => timer.DueAt);
                long moveTo = next is null ? target : Math.Max(next.DueAt, _timestamp);
                _utcNow += TimeSpan.FromTicks(moveTo - _timestamp);
                _timestamp = moveTo;
                if (next is null)
                {
                    return;
                }

                next.Rearm(_timestamp);
                if (next.DueAt == long.MaxValue)
                {
                    _timers.Remove(next);
                }
            }

            next.Fire();
            Changed();
        }
    }

    public void StepWallClock(TimeSpan by)
    {
        lock (_gate)
        {
            _utcNow += by;
        }
    }

    /// <summary>
    /// Completes when the code under test next starts a timer (each <c>Task.Delay</c> starts
    /// one) and returns how long it asked to wait. Lets a test advance time only once the
    /// code is actually waiting, without sleeping.
    /// </summary>
    public async Task<TimeSpan> NextDelayAsync() =>
        await _armed.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var timer = new ManualTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        private long _period = long.MaxValue;

        public long DueAt { get; private set; } = long.MaxValue;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._gate)
            {
                owner._timers.Remove(this);
                _period = period == Timeout.InfiniteTimeSpan || period == TimeSpan.Zero ? long.MaxValue : period.Ticks;
                if (dueTime == Timeout.InfiniteTimeSpan)
                {
                    DueAt = long.MaxValue;
                    return true;
                }

                DueAt = owner._timestamp + dueTime.Ticks;
                owner._timers.Add(this);
            }

            owner._armed.Writer.TryWrite(dueTime);
            owner.Changed();
            return true;
        }

        /// <summary>Called under the owner's lock when the timer fires at <paramref name="now"/>.</summary>
        public void Rearm(long now) => DueAt = _period == long.MaxValue ? long.MaxValue : now + _period;

        public void Fire() => callback(state);

        public void Dispose()
        {
            lock (owner._gate)
            {
                owner._timers.Remove(this);
                DueAt = long.MaxValue;
            }

            owner.Changed();
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
