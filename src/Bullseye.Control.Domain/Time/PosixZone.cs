using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Time;

/// <summary>
/// A time zone as the POSIX TZ string ONVIF carries in <c>SetSystemDateAndTime</c>, such as
/// <c>CET-1CEST,M3.5.0,M10.5.0/3</c>. The rules are read from what the zone does in the year of the day asked
/// (when its offset changes), never from the platform's own rule objects, which differ between Windows and Linux.
/// </summary>
public static class PosixZone
{
    private static readonly FrozenDictionary<string, (string Standard, string Daylight)> Names = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
    {
        ["UTC"] = ("UTC", string.Empty),
        ["Etc/UTC"] = ("UTC", string.Empty),
        ["Europe/London"] = ("GMT", "BST"),
        ["Europe/Lisbon"] = ("WET", "WEST"),
        ["Europe/Berlin"] = ("CET", "CEST"),
        ["Europe/Paris"] = ("CET", "CEST"),
        ["Europe/Madrid"] = ("CET", "CEST"),
        ["Europe/Rome"] = ("CET", "CEST"),
        ["Europe/Amsterdam"] = ("CET", "CEST"),
        ["Europe/Brussels"] = ("CET", "CEST"),
        ["Europe/Vienna"] = ("CET", "CEST"),
        ["Europe/Zurich"] = ("CET", "CEST"),
        ["Europe/Stockholm"] = ("CET", "CEST"),
        ["Europe/Oslo"] = ("CET", "CEST"),
        ["Europe/Copenhagen"] = ("CET", "CEST"),
        ["Europe/Prague"] = ("CET", "CEST"),
        ["Europe/Warsaw"] = ("CET", "CEST"),
        ["Europe/Budapest"] = ("CET", "CEST"),
        ["Europe/Athens"] = ("EET", "EEST"),
        ["Europe/Helsinki"] = ("EET", "EEST"),
        ["Europe/Kyiv"] = ("EET", "EEST"),
        ["Europe/Bucharest"] = ("EET", "EEST"),
        ["Europe/Sofia"] = ("EET", "EEST"),
        ["Europe/Riga"] = ("EET", "EEST"),
        ["Europe/Tallinn"] = ("EET", "EEST"),
        ["Europe/Vilnius"] = ("EET", "EEST"),
        ["Europe/Moscow"] = ("MSK", string.Empty),
        ["America/New_York"] = ("EST", "EDT"),
        ["America/Toronto"] = ("EST", "EDT"),
        ["America/Chicago"] = ("CST", "CDT"),
        ["America/Denver"] = ("MST", "MDT"),
        ["America/Phoenix"] = ("MST", string.Empty),
        ["America/Los_Angeles"] = ("PST", "PDT"),
        ["America/Vancouver"] = ("PST", "PDT"),
        ["America/Anchorage"] = ("AKST", "AKDT"),
        ["America/Halifax"] = ("AST", "ADT"),
        ["Pacific/Honolulu"] = ("HST", string.Empty),
        ["Australia/Sydney"] = ("AEST", "AEDT"),
        ["Australia/Melbourne"] = ("AEST", "AEDT"),
        ["Australia/Brisbane"] = ("AEST", string.Empty),
        ["Australia/Adelaide"] = ("ACST", "ACDT"),
        ["Australia/Perth"] = ("AWST", string.Empty),
        ["Pacific/Auckland"] = ("NZST", "NZDT"),
        ["Asia/Kolkata"] = ("IST", string.Empty),
        ["Asia/Tokyo"] = ("JST", string.Empty),
        ["Asia/Seoul"] = ("KST", string.Empty),
        ["Asia/Shanghai"] = ("CST", string.Empty),
        ["Asia/Hong_Kong"] = ("HKT", string.Empty),
        ["Africa/Johannesburg"] = ("SAST", string.Empty),
        ["Africa/Lagos"] = ("WAT", string.Empty),
        ["Africa/Nairobi"] = ("EAT", string.Empty),
        ["Africa/Cairo"] = ("EET", "EEST"),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// The POSIX TZ string ONVIF carries. Names come from a table of common zones; others use the numeric form
    /// (<c>&lt;+0545&gt;-5:45</c>). A zone with no daylight saving gives <c>CET-1</c>. A zone whose rules this form cannot say
    /// (fixed-date transitions, or a rule that changes this year or the next) gives a fixed offset, and the second value says so.
    /// </summary>
    public static (string Value, bool IsRule) For(TimeZoneInfo zone, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(zone);
        string name = SettingTimeZones.NameOf(zone);
        int year = TimeZoneInfo.ConvertTime(now, zone).Year;
        List<Change> changes = ChangesIn(zone, year);
        if (changes.Count == 0)
        {
            TimeSpan offset = zone.GetUtcOffset(new DateTimeOffset(year, 7, 1, 0, 0, 0, TimeSpan.Zero));
            return (Abbreviation(name, offset, daylight: false) + Posix(offset), true);
        }

        if (changes.Count == 2 && changes[0].Forward != changes[1].Forward && TryRule(zone, name, year, changes) is { } rule)
        {
            return (rule, true);
        }

        return (FixedOffset(zone.GetUtcOffset(now)), false);
    }

    /// <summary>
    /// A fixed offset as a POSIX string, such as <c>UTC-3</c> for a zone three hours east of Greenwich: the sign is POSIX's, in which
    /// east is negative. A part of an hour follows a colon (<c>UTC-3:30</c>).
    /// </summary>
    public static string FixedOffset(TimeSpan offset) => "UTC" + Posix(offset);

    /// <summary>One moment at which the zone's offset changes.</summary>
    private readonly record struct Change(DateTimeOffset At, TimeSpan Before, TimeSpan After)
    {
        public bool Forward => After > Before;
    }

    private static List<Change> ChangesIn(TimeZoneInfo zone, int year)
    {
        var changes = new List<Change>();
        DateTimeOffset previous = new(year, 1, 1, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset end = new(year + 1, 1, 1, 0, 0, 0, TimeSpan.Zero);
        TimeSpan previousOffset = zone.GetUtcOffset(previous);
        while (previous < end)
        {
            DateTimeOffset next = previous.AddDays(1) > end ? end : previous.AddDays(1);
            TimeSpan nextOffset = zone.GetUtcOffset(next);
            if (nextOffset != previousOffset)
            {
                changes.Add(Bisect(zone, previous, previousOffset, next, nextOffset));
            }

            previous = next;
            previousOffset = nextOffset;
        }

        return changes;
    }

    /// <summary>The second at which the offset first differs from <paramref name="before"/>, between two moments one day apart.</summary>
    private static Change Bisect(TimeZoneInfo zone, DateTimeOffset low, TimeSpan before, DateTimeOffset high, TimeSpan after)
    {
        while (high - low > TimeSpan.FromSeconds(1))
        {
            DateTimeOffset middle = low + ((high - low) / 2);
            middle = new DateTimeOffset(middle.Ticks - (middle.Ticks % TimeSpan.TicksPerSecond), TimeSpan.Zero);
            if (middle <= low)
            {
                break;
            }

            if (zone.GetUtcOffset(middle) == before)
            {
                low = middle;
            }
            else
            {
                high = middle;
            }
        }

        return new Change(high, before, after);
    }

    private readonly record struct Spot(int Month, int Week, DayOfWeek Day, TimeSpan TimeOfDay);

    private static string? TryRule(TimeZoneInfo zone, string name, int year, List<Change> changes)
    {
        Change start = changes.First(change => change.Forward);
        Change end = changes.First(change => !change.Forward);
        TimeSpan standard = start.Before;
        TimeSpan daylight = start.After;
        if (end.Before != daylight || end.After != standard)
        {
            return null;
        }

        List<Change> next = ChangesIn(zone, year + 1);
        if (next.Count != 2 || next[0].Forward == next[1].Forward)
        {
            return null;
        }

        // The start is read on the standard clock, the end on the daylight clock.
        Spot? startSpot = SpotOf((start.At + standard).DateTime, next.First(change => change.Forward).At, standard);
        Spot? endSpot = SpotOf((end.At + daylight).DateTime, next.First(change => !change.Forward).At, daylight);
        if (startSpot is not { } from || endSpot is not { } to)
        {
            return null;
        }

        return Abbreviation(name, standard, daylight: false) + Posix(standard)
            + Abbreviation(name, daylight, daylight: true) + (daylight - standard == TimeSpan.FromHours(1) ? string.Empty : Posix(daylight))
            + "," + Text(from) + "," + Text(to);
    }

    /// <summary>
    /// The rule that puts a change on <paramref name="local"/> this year and on <paramref name="nextYears"/> the next: the
    /// weekday, counted from the start of the month or from its end. Null when neither does.
    /// </summary>
    private static Spot? SpotOf(DateTime local, DateTimeOffset nextYears, TimeSpan offset)
    {
        if (local.Ticks % TimeSpan.TicksPerMinute != 0)
        {
            return null;
        }

        var candidates = new List<int> { ((local.Day - 1) / 7) + 1 };
        if (local.Day + 7 > DateTime.DaysInMonth(local.Year, local.Month) && candidates[0] != 5)
        {
            candidates.Add(5);
        }

        foreach (int week in candidates)
        {
            var spot = new Spot(local.Month, week, local.DayOfWeek, local.TimeOfDay);
            if (Instant(spot, nextYears.Year, offset) == nextYears)
            {
                return spot;
            }
        }

        return null;
    }

    /// <summary>The moment the rule falls on in <paramref name="year"/>, given the offset in force just before it.</summary>
    private static DateTimeOffset Instant(Spot spot, int year, TimeSpan offset)
    {
        var first = new DateTime(year, spot.Month, 1);
        int ahead = ((int)spot.Day - (int)first.DayOfWeek + 7) % 7;
        int day = 1 + ahead + (7 * (spot.Week - 1));
        if (day > DateTime.DaysInMonth(year, spot.Month))
        {
            day -= 7;
        }

        return new DateTimeOffset(new DateTime(year, spot.Month, day) + spot.TimeOfDay, offset).ToUniversalTime();
    }

    private static string Text(Spot spot)
    {
        string text = string.Create(CultureInfo.InvariantCulture, $"M{spot.Month}.{spot.Week}.{(int)spot.Day}");
        if (spot.TimeOfDay == TimeSpan.FromHours(2))
        {
            return text;
        }

        var builder = new StringBuilder(text).Append('/').Append(spot.TimeOfDay.Hours.ToString(CultureInfo.InvariantCulture));
        if (spot.TimeOfDay.Minutes != 0)
        {
            builder.Append(':').Append(spot.TimeOfDay.Minutes.ToString("00", CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }

    private static string Abbreviation(string zoneName, TimeSpan offset, bool daylight)
    {
        if (Names.TryGetValue(zoneName, out (string Standard, string Daylight) names))
        {
            string chosen = daylight ? names.Daylight : names.Standard;
            if (chosen.Length > 0)
            {
                return chosen;
            }
        }

        // The numeric form: <+0545>. The sign is the real one here, east positive.
        var builder = new StringBuilder("<").Append(offset < TimeSpan.Zero ? '-' : '+');
        TimeSpan size = offset.Duration();
        builder.Append(((int)size.TotalHours).ToString("00", CultureInfo.InvariantCulture));
        if (size.Minutes != 0)
        {
            builder.Append(size.Minutes.ToString("00", CultureInfo.InvariantCulture));
        }

        return builder.Append('>').ToString();
    }

    /// <summary>The offset as POSIX writes it after the name: hours west of Greenwich, so east is negative.</summary>
    private static string Posix(TimeSpan offset)
    {
        TimeSpan west = -offset;
        TimeSpan size = west.Duration();
        var builder = new StringBuilder();
        if (west < TimeSpan.Zero)
        {
            builder.Append('-');
        }

        builder.Append(((int)size.TotalHours).ToString(CultureInfo.InvariantCulture));
        if (size.Minutes != 0 || size.Seconds != 0)
        {
            builder.Append(':').Append(size.Minutes.ToString("00", CultureInfo.InvariantCulture));
        }

        if (size.Seconds != 0)
        {
            builder.Append(':').Append(size.Seconds.ToString("00", CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }
}
