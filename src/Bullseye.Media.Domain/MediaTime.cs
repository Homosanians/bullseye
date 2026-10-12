namespace Bullseye.Media.Domain;

/// <summary>
/// A position on the unified timeline: 90 kHz ticks since the Unix epoch, in UTC.
/// Every stream of every camera is mapped onto this one timeline.
/// </summary>
public readonly record struct MediaTime(long Ticks) : IComparable<MediaTime>
{
    public const int ClockRate = 90_000;

    // One .NET tick is 100 ns, so 10,000,000 .NET ticks = 90,000 media ticks: multiply by 9 / 1000.
    public static MediaTime FromUtc(DateTimeOffset utc) =>
        new((utc.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) * 9 / 1000);

    public DateTimeOffset ToUtc() =>
        new(DateTimeOffset.UnixEpoch.UtcTicks + (Ticks * 1000 / 9), TimeSpan.Zero);

    public MediaTime Add(TimeSpan span) => new(Ticks + (span.Ticks * 9 / 1000));

    public TimeSpan Since(MediaTime earlier) => TimeSpan.FromTicks((Ticks - earlier.Ticks) * 1000 / 9);

    public int CompareTo(MediaTime other) => Ticks.CompareTo(other.Ticks);

    public static bool operator <(MediaTime left, MediaTime right) => left.Ticks < right.Ticks;

    public static bool operator >(MediaTime left, MediaTime right) => left.Ticks > right.Ticks;

    public static bool operator <=(MediaTime left, MediaTime right) => left.Ticks <= right.Ticks;

    public static bool operator >=(MediaTime left, MediaTime right) => left.Ticks >= right.Ticks;
}
