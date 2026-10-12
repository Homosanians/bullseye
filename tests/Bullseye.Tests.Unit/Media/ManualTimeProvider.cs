namespace Bullseye.Tests.Unit.Media;

/// <summary>
/// A clock the test moves by hand. <see cref="Advance"/> moves real time forward;
/// <see cref="StepWallClock"/> changes only the wall clock, as an NTP correction does.
/// </summary>
internal sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _utcNow = start;
    private long _timestamp;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public override long GetTimestamp() => _timestamp;

    public void Advance(TimeSpan by)
    {
        _utcNow += by;
        _timestamp += by.Ticks;
    }

    public void StepWallClock(TimeSpan by) => _utcNow += by;
}
