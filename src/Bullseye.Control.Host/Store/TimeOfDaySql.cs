using System.Globalization;
using Bullseye.Control.Domain.Search;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>A time-of-day window as a read asks it: the window, the box's zone it is read in, and now, the end of an event still going.</summary>
public sealed record TimeOfDayClause(TimeOfDayWindow Window, TimeZoneInfo Zone, DateTimeOffset Now);

/// <summary>
/// The condition of a time-of-day window in a read of the log. SQLite knows no time zones, so it is two steps. First a cheap prefilter in
/// SQL: the minute of the day of a row's start, under each offset the zone can have, against the window's minutes, which lets through
/// every row the window may hold (and some it does not). Then, for those candidates only, a function of the read's own connection that
/// asks <see cref="TimeOfDayWindow.Overlaps"/>, which reads the box's zone and its daylight saving days in .NET. The read keeps its index,
/// its order and its limit. An event still going ends now.
/// </summary>
public static class TimeOfDaySql
{
    private const string Function = "bullseye_time_of_day";
    private const int MinutesPerDay = 1440;
    private const long MinuteMs = 60_000;

    /// <summary>An event at least this long (26 hours, in minutes) meets some day's window whatever its start.</summary>
    private const int LongerThanAnyDayMinutes = 26 * 60;

    [ThreadStatic]
    private static int s_checked;

    /// <summary>For the scale tests: the rows the exact check saw in the last read on this thread (the prefilter's candidates).</summary>
    internal static int LastChecked => s_checked;

    /// <summary>The condition over the row's start and end columns; the function is made on the command's connection.</summary>
    public static string Condition(SqliteCommand command, TimeOfDayClause clause, string startColumn, string endColumn)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(clause);
        if (command.Connection is not { } connection)
        {
            throw new InvalidOperationException("A time-of-day condition needs the command's connection.");
        }

        s_checked = 0;
        connection.CreateFunction<long, long?, bool>(
            Function,
            (start, end) =>
            {
                s_checked++;
                return clause.Window.Overlaps(
                    DateTimeOffset.FromUnixTimeMilliseconds(start),
                    end is { } ended ? DateTimeOffset.FromUnixTimeMilliseconds(ended) : clause.Now,
                    clause.Zone);
            },
            isDeterministic: true);
        // A CASE, so that the function is asked only for a candidate wherever the condition stands (a WHERE, or a count's column).
        return $"(CASE WHEN {Prefilter(command, clause, startColumn, endColumn)} THEN {Function}({startColumn}, {endColumn}) ELSE 0 END)";
    }

    /// <summary>
    /// The candidates: under an offset, the start's minute of the day counted from the window's opening (<c>rel</c>) is inside the window,
    /// or the event lasts until the next opening. A minute either way is given, so the prefilter never drops a row the window holds.
    /// </summary>
    private static string Prefilter(SqliteCommand command, TimeOfDayClause clause, string start, string end)
    {
        int opens = (clause.Window.From.Hour * 60) + clause.Window.From.Minute;
        int closes = (clause.Window.To.Hour * 60) + clause.Window.To.Minute;
        int length = ((closes - opens) + MinutesPerDay) % MinutesPerDay;
        command.Parameters.AddWithValue("$todOpens", opens);
        command.Parameters.AddWithValue("$todLength", length + 1);
        command.Parameters.AddWithValue("$todNow", clause.Now.ToUnixTimeMilliseconds());
        string minutes = $"((COALESCE({end}, $todNow) - {start}) / {MinuteMs.ToString(CultureInfo.InvariantCulture)})";
        List<string> anyOffset = [$"{minutes} >= {LongerThanAnyDayMinutes.ToString(CultureInfo.InvariantCulture)}"];
        int index = 0;
        foreach (long offset in OffsetsOf(clause.Zone))
        {
            string name = "$todOffset" + index.ToString(CultureInfo.InvariantCulture);
            index++;
            command.Parameters.AddWithValue(name, offset);
            string minuteOfDay = $"((({start} + {name}) / {MinuteMs.ToString(CultureInfo.InvariantCulture)}) % {MinutesPerDay.ToString(CultureInfo.InvariantCulture)})";
            string rel = $"(({minuteOfDay} - $todOpens + {MinutesPerDay.ToString(CultureInfo.InvariantCulture)}) % {MinutesPerDay.ToString(CultureInfo.InvariantCulture)})";
            anyOffset.Add($"{rel} < $todLength OR {rel} + {minutes} + 1 >= {MinutesPerDay.ToString(CultureInfo.InvariantCulture)}");
        }

        return string.Join(" OR ", anyOffset);
    }

    /// <summary>Every offset from UTC the zone has had or will have, in milliseconds: its standard offset and each rule's, with its daylight saving.</summary>
    internal static IReadOnlyList<long> OffsetsOf(TimeZoneInfo zone)
    {
        HashSet<long> offsets = [(long)zone.BaseUtcOffset.TotalMilliseconds];
        foreach (TimeZoneInfo.AdjustmentRule rule in zone.GetAdjustmentRules())
        {
            TimeSpan standard = zone.BaseUtcOffset + rule.BaseUtcOffsetDelta;
            offsets.Add((long)standard.TotalMilliseconds);
            offsets.Add((long)(standard + rule.DaylightDelta).TotalMilliseconds);
        }

        return [.. offsets.Order()];
    }
}
