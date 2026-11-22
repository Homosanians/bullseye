using System.Globalization;

namespace Bullseye.Control.Host.Time;

/// <summary>
/// A camera clock's offset in plain words, as the alerts say it. The web panel says it the same way (<c>web/src/screens/devices/clockWords.ts</c>):
/// seconds under 2 minutes, then whole minutes under 2 hours, hours under 2 days, and days. An offset of more than a year is no drift: the
/// clock was never set (a camera with no clock battery restarts at 1970), and the date the camera reads is said instead, in UTC.
/// </summary>
public static class ClockWords
{
    /// <summary>Beyond this, the camera's clock is taken as not set rather than off.</summary>
    public static readonly TimeSpan NotSetBeyond = TimeSpan.FromDays(365);

    /// <summary>True when the offset is too large to be drift: the camera's clock is not set.</summary>
    public static bool IsNotSet(TimeSpan offset) => offset.Duration() > NotSetBeyond;

    /// <summary>The size of the offset, without its sign: "12 seconds", "3 minutes", "5 hours", "2 days".</summary>
    public static string Amount(TimeSpan offset)
    {
        long seconds = (long)Math.Round(offset.Duration().TotalSeconds, MidpointRounding.AwayFromZero);
        (long count, string unit) = seconds switch
        {
            < 120 => (seconds, "second"),
            < 2 * 3600 => (seconds / 60, "minute"),
            < 48 * 3600 => (seconds / 3600, "hour"),
            _ => (seconds / 86400, "day"),
        };
        return string.Create(CultureInfo.InvariantCulture, $"{count} {unit}{(count == 1 ? "" : "s")}");
    }

    /// <summary>"not set (it reads 1 January 1970)", from the camera's time when it was measured; "not set" when that is not known.</summary>
    public static string NotSet(TimeSpan offset, DateTimeOffset? measuredAt) =>
        measuredAt is { } at && Reading(at, offset) is { } reads ? $"not set (it reads {reads})" : "not set";

    /// <summary>The drift alert for a camera: the offset in words, or that its clock is not set with what to do about it.</summary>
    public static string DriftAlert(string cameraName, TimeSpan offset, DateTimeOffset? measuredAt) =>
        IsNotSet(offset)
            ? $"The clock of {cameraName} is {NotSet(offset, measuredAt)}. {ClockProblems.ClockResetsHint}"
            : $"The clock of {cameraName} is {Amount(offset)} {(offset >= TimeSpan.Zero ? "ahead of" : "behind")} the server's. Set the camera's clock from its panel.";

    private static string? Reading(DateTimeOffset measuredAt, TimeSpan offset)
    {
        long ticks = measuredAt.UtcTicks + offset.Ticks;
        if (ticks < DateTimeOffset.MinValue.UtcTicks || ticks > DateTimeOffset.MaxValue.UtcTicks)
        {
            return null;
        }

        return new DateTimeOffset(ticks, TimeSpan.Zero).ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
    }
}
