using System.Globalization;

namespace Bullseye.Control.Domain.Search;

/// <summary>
/// "Every day from 20:00 to 02:30": a window of the wall clock in the box's zone, repeated each day. <see cref="To"/> before
/// <see cref="From"/> crosses midnight into the next day. An event matches when it overlaps the window of any day, by the rule of a
/// search's range: it started before the window closes and ended at or after it opened.
/// </summary>
/// <remarks>
/// A day the clocks change is read on its wall clock. A time the clocks skip that day is where they land (02:30 on the day 02:00 becomes
/// 03:00 is 03:00). A time they show twice opens the window at its first pass and closes it at its second, so the window holds both.
/// </remarks>
public sealed record TimeOfDayWindow(TimeOnly From, TimeOnly To)
{
    /// <summary>The wire form of a time of day.</summary>
    public const string Format = "HH:mm";

    /// <summary>No day is longer than 25 hours: an event this long always overlaps some day's window.</summary>
    private static readonly TimeSpan LongerThanAnyDay = TimeSpan.FromHours(26);

    /// <summary>The longest gap the clocks skip, in minutes (two hours, as a few zones once did).</summary>
    private const int LongestGapMinutes = 120;

    /// <summary>
    /// Reads <c>timeOfDayFrom</c> and <c>timeOfDayTo</c> ("HH:mm"). Neither: no window (true, null). One without the other, a time
    /// that is not "HH:mm" or two equal times: false, with the parameter that was refused.
    /// </summary>
    public static bool TryParse(string? from, string? to, out TimeOfDayWindow? window, out string? refused)
    {
        window = null;
        refused = null;
        if (string.IsNullOrEmpty(from) && string.IsNullOrEmpty(to))
        {
            return true;
        }

        if (!TryTime(from, out TimeOnly start))
        {
            refused = "timeOfDayFrom";
            return false;
        }

        if (!TryTime(to, out TimeOnly end) || end == start)
        {
            refused = "timeOfDayTo";
            return false;
        }

        window = new TimeOfDayWindow(start, end);
        return true;
    }

    private static bool TryTime(string? text, out TimeOnly time)
    {
        time = default;
        return text is { Length: 5 } && TimeOnly.TryParseExact(text, Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
    }

    /// <summary>Whether an event from <paramref name="start"/> to <paramref name="end"/> overlaps the window of any day in <paramref name="zone"/>.</summary>
    public bool Overlaps(DateTimeOffset start, DateTimeOffset end, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        if (end < start)
        {
            end = start;
        }

        if (end - start >= LongerThanAnyDay)
        {
            return true;
        }

        // The window of the day before the start may still be open (it crosses midnight); the last day is the end's.
        DateOnly first = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, zone).DateTime).AddDays(-1);
        DateOnly last = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(end, zone).DateTime);
        for (DateOnly day = first; day <= last; day = day.AddDays(1))
        {
            DateTimeOffset opens = Instant(day, From, zone, firstPass: true);
            DateTimeOffset closes = Instant(From < To ? day : day.AddDays(1), To, zone, firstPass: false);
            if (start < closes && end >= opens)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The instant the wall clock of <paramref name="zone"/> shows <paramref name="time"/> on <paramref name="day"/>.</summary>
    private static DateTimeOffset Instant(DateOnly day, TimeOnly time, TimeZoneInfo zone, bool firstPass)
    {
        DateTime wall = day.ToDateTime(time, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(wall))
        {
            // Skipped: the first time after the gap is where the clocks land.
            for (int minute = 0; minute < LongestGapMinutes && zone.IsInvalidTime(wall); minute++)
            {
                wall = wall.AddMinutes(1);
            }
        }

        if (zone.IsAmbiguousTime(wall))
        {
            TimeSpan[] offsets = zone.GetAmbiguousTimeOffsets(wall);
            // The larger offset is the earlier instant.
            return new DateTimeOffset(wall, firstPass ? offsets.Max() : offsets.Min());
        }

        return new DateTimeOffset(wall, zone.GetUtcOffset(wall));
    }
}
