namespace Bullseye.Ai.Host;

/// <summary>
/// The part of a rising count that came in the last hour, for a figure the status shows (<c>shed_frames_hour</c>). The count is
/// sampled at most once a minute, so the hour's edge is a minute wide. Younger than an hour, it is the count since the start.
/// Not thread-safe.
/// </summary>
internal sealed class HourlyCount
{
    public static readonly TimeSpan Window = TimeSpan.FromHours(1);

    public static readonly TimeSpan SampleEvery = TimeSpan.FromMinutes(1);

    private readonly TimeProvider _time;
    private readonly Queue<(long At, long Total)> _samples = new();
    private long _lastAt;

    public HourlyCount(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        _time = time;
        _lastAt = time.GetTimestamp();
        _samples.Enqueue((_lastAt, 0));
    }

    /// <summary>Takes the count's total now and returns how much of it came in the last hour.</summary>
    public long Over(long total)
    {
        long now = _time.GetTimestamp();
        if (_time.GetElapsedTime(_lastAt, now) >= SampleEvery)
        {
            _lastAt = now;
            _samples.Enqueue((now, total));
        }

        // The newest sample at least an hour old is the base; older ones go.
        while (_samples.Count > 1 && _time.GetElapsedTime(_samples.ElementAt(1).At, now) >= Window)
        {
            _samples.Dequeue();
        }

        return Math.Max(0, total - _samples.Peek().Total);
    }
}
