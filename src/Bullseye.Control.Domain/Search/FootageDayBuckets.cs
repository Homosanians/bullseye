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
    /// <returns>One instant (UTC) more than there are days: the start of each day and the end of the last.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="last"/> is before <paramref name="first"/>, or there are more than <see cref="MaxDays"/> days.</exception>
    public static IReadOnlyList<DateTimeOffset> Boundaries(DateOnly first, DateOnly last, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        int days = last.DayNumber - first.DayNumber + 1;
        if (days < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(last), "The last day must not be before the first.");
        }

        if (days > MaxDays)
        {
            throw new ArgumentOutOfRangeException(nameof(last), $"At most {MaxDays} days.");
        }

        var boundaries = new DateTimeOffset[days + 1];
        for (int i = 0; i <= days; i++)
        {
            boundaries[i] = MidnightOf(first.AddDays(i), zone);
        }

        return boundaries;
    }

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
