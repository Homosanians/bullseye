namespace Bullseye.Control.Domain.Search;

/// <summary>
/// A source and a kind, written <c>source.kind</c> as the notification triggers are. They stay two facts: a source never
/// contains a dot, so the first dot splits a pair, and a kind may contain more (a vendor's own topic).
/// </summary>
public readonly record struct EventType(string Source, string Kind)
{
    /// <summary>"onvif_profile_m.person": the first dot splits; a source never contains a dot.</summary>
    public static bool TryParse(string text, out EventType type)
    {
        type = default;
        if (text is null)
        {
            return false;
        }

        int dot = text.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || dot == text.Length - 1)
        {
            return false;
        }

        type = new EventType(text[..dot], text[(dot + 1)..]);
        return true;
    }

    public override string ToString() => Source + "." + Kind;
}

/// <summary>
/// What an event search asks for. An event matches when it overlaps <c>[From, To)</c>, its camera is in
/// <paramref name="Cameras"/> (when any are given), and its source is in <paramref name="Sources"/> or its pair in
/// <paramref name="Types"/> (when either is given: the two are a union).
/// </summary>
/// <param name="From">Events that were still going at or after this.</param>
/// <param name="To">Events that started before this.</param>
/// <param name="Cameras">The cameras asked for; empty for any.</param>
/// <param name="Sources">Sources asked for, each meaning every kind of it; empty for none.</param>
/// <param name="Types">Source-and-kind pairs asked for; empty for none.</param>
/// <param name="BeforeId">The id of the last event of the previous page: the page continues below it.</param>
/// <param name="Limit">The most rows in a page.</param>
public sealed record EventFilter(
    DateTimeOffset? From,
    DateTimeOffset? To,
    IReadOnlyList<string> Cameras,
    IReadOnlyList<string> Sources,
    IReadOnlyList<EventType> Types,
    string? BeforeId,
    int Limit)
{
    public const int MaxCameras = 64;
    public const int MaxTypes = 64;
    public const int MaxSources = 64;
    public const int MaxLimit = 200;
    public const int DefaultLimit = 50;
    public const int CountCap = 1000;

    /// <summary>
    /// With a time-of-day window, the most rows of a lane its count scans: a narrow window may pass few of many rows, so the count stops
    /// here and says "more" rather than read the whole log.
    /// </summary>
    public const int WindowCountScanCap = 20_000;

    /// <summary>The  one filter beyond the lanes: leave-out lists, labels and "In zone" (zones as ids); null for none.</summary>
    public Alerts.ResolvedFilter? Narrow { get; init; }

    /// <summary>A saved filter the events must also pass, as its query form over its own alias; null for none.</summary>
    public Filters.FilterClause? Saved { get; init; }

    /// <summary>"Every day from 20:00 to 02:30", read in <see cref="Zone"/>: the events must overlap it on some day; null for none.</summary>
    public TimeOfDayWindow? TimeOfDay { get; init; }

    /// <summary>The box's zone, the wall clock <see cref="TimeOfDay"/> is read on; UTC when none is given.</summary>
    public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Utc;
}
