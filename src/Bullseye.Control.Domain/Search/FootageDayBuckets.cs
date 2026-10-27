namespace Bullseye.Control.Domain.Search;

/// <summary>
/// The days of the footage search: the instants that cut time into days of the box's zone, which the media core
/// takes as buckets (it knows no zone). A day is midnight to midnight, so it is 24 hours, or 23 or 25 on a day
/// the clocks change.
/// </summary>
public static class FootageDayBuckets
{
    /// <summary>The most days one answer holds.</summary>
    public const int MaxDays = 31;

    /// <summary>Midnight to midnight in <paramref name="zone"/> for each date from <paramref name="first"/> to <paramref name="last"/> inclusive; a DST day is 23 or 25 h.</summary>
    /// <returns>One instant (UTC) more than there are days: the start of each day and the end of the last. A date the zone skips entirely has no day (see <see cref="Days"/>); when every date is skipped, none.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="last"/> is before <paramref name="first"/>, or there are more than <see cref="MaxDays"/> days.</exception>
    public static IReadOnlyList<DateTimeOffset> Boundaries(DateOnly first, DateOnly last, TimeZoneInfo zone)
    {
        IReadOnlyList<FootageDayBucket> days = Days(first, last, zone);
        return days.Count == 0 ? [] : [.. days.Select(day => day.Start), days[^1].End];
    }

    /// <summary>
    /// The days from <paramref name="first"/> to <paramref name="last"/> inclusive, each with its date and its two midnights.
    /// A date that the zone skips entirely (Pacific/Apia lost 2011-12-30) has no day, so that no two boundaries are equal and
    /// the days follow each other without a gap.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="last"/> is before <paramref name="first"/>, or there are more than <see cref="MaxDays"/> days.</exception>
    public static IReadOnlyList<FootageDayBucket> Days(DateOnly first, DateOnly last, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        int count = last.DayNumber - first.DayNumber + 1;
        if (count < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(last), "The last day must not be before the first.");
        }

        if (count > MaxDays)
        {
            throw new ArgumentOutOfRangeException(nameof(last), $"At most {MaxDays} days.");
        }

        var starts = new DateTimeOffset[count + 1];
        for (int i = 0; i <= count; i++)
        {
            starts[i] = MidnightOf(first.AddDays(i), zone);
        }

        // A date the zone skips has no midnight. Windows and Linux answer the local-time probes differently for it
        // (Linux calls only an hour of Pacific/Apia 2011-12-30 invalid, so MidnightOf lands on a moment of another
        // date), so a start counts only when the instant, read back in the zone, is on the date it was asked for.
        var days = new List<FootageDayBucket>(count);
        int open = -1;
        for (int i = 0; i <= count; i++)
        {
            if (i < count && !IsOnDate(starts[i], first.AddDays(i), zone))
            {
                continue;
            }

            if (open >= 0 && starts[i] > starts[open])
            {
                days.Add(new FootageDayBucket(first.AddDays(open), starts[open], starts[i]));
            }

            open = i < count ? i : -1;
        }

        return days;
    }

    private static bool IsOnDate(DateTimeOffset instant, DateOnly date, TimeZoneInfo zone)
        => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(instant.UtcDateTime, zone)) == date;

    /// <summary>
    /// The first instant of a date. Where the clocks skip midnight (some zones change at midnight), the day starts at
    /// the first moment that exists; where midnight happens twice, at the first time.
    /// </summary>
    public static DateTimeOffset MidnightOf(DateOnly date, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        DateTime local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(30);
        }

        TimeSpan offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}

/// <summary>One day of the box's zone: its date and the instants it starts and ends at (UTC).</summary>
public readonly record struct FootageDayBucket(DateOnly Date, DateTimeOffset Start, DateTimeOffset End);
