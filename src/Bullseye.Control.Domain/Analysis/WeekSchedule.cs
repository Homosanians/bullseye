using System.Diagnostics.CodeAnalysis;

namespace Bullseye.Control.Domain.Analysis;

/// <summary>
/// When an alert zone alerts (1d D9): seven days of 24 hours, Monday first, each hour on or off. Written as seven strings of 24
/// characters <c>0</c> or <c>1</c>; the hours are the wall clock of the box's <c>time.zone</c>, so an hour block follows the
/// clock across a daylight-saving change. A zone with no schedule alerts always.
/// </summary>
public sealed class WeekSchedule
{
    public const int DaysInWeek = 7;
    public const int HoursInDay = 24;

    private readonly bool[] _hours;

    private WeekSchedule(bool[] hours) => _hours = hours;

    /// <summary>The schedule as it is written: seven strings of 24 <c>0</c> or <c>1</c>, Monday first.</summary>
    public IReadOnlyList<string> Days =>
    [
        .. Enumerable.Range(0, DaysInWeek).Select(day => new string([.. _hours.Skip(day * HoursInDay).Take(HoursInDay).Select(on => on ? '1' : '0')])),
    ];

    /// <summary>Reads seven strings of 24 <c>0</c> or <c>1</c>, Monday first. Anything else (another count, another length, another character) is false.</summary>
    public static bool TryParse(IReadOnlyList<string?>? days, [NotNullWhen(true)] out WeekSchedule? schedule)
    {
        schedule = null;
        if (days is not { Count: DaysInWeek })
        {
            return false;
        }

        var hours = new bool[DaysInWeek * HoursInDay];
        for (int day = 0; day < DaysInWeek; day++)
        {
            string? text = days[day];
            if (text is not { Length: HoursInDay })
            {
                return false;
            }

            for (int hour = 0; hour < HoursInDay; hour++)
            {
                switch (text[hour])
                {
                    case '1':
                        hours[(day * HoursInDay) + hour] = true;
                        break;
                    case '0':
                        break;
                    default:
                        return false;
                }
            }
        }

        schedule = new WeekSchedule(hours);
        return true;
    }

    /// <summary>Whether the hour that holds <paramref name="at"/> is on, read on the wall clock of <paramref name="zone"/>.</summary>
    public bool IsOn(DateTimeOffset at, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        DateTimeOffset local = TimeZoneInfo.ConvertTime(at, zone);
        int day = ((int)local.DayOfWeek + 6) % DaysInWeek;
        return _hours[(day * HoursInDay) + local.Hour];
    }
}
