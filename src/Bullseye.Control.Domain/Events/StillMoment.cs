namespace Bullseye.Control.Domain.Events;

/// <summary>
/// The one "best picture" rule of an event: which recorded moment its still is of. The web app's <c>stillMomentOf</c>
/// (<c>web/src/search/stills.ts</c>) is the same rule, and both are checked against one table,
/// <c>web/src/search/stillMoment.vectors.json</c>. Phase 1d's best frame replaces it here and there.
/// </summary>
public static class StillMoment
{
    /// <summary>The still is this long after the start, so that it shows what the event is about rather than the instant it began.</summary>
    public const long AfterStartMs = 2_000;

    /// <summary>
    /// The moment, in Unix milliseconds: <see cref="AfterStartMs"/> after the start; the middle of an event shorter than twice
    /// that (rounded down); never past the end. An open event (<paramref name="endMs"/> null) uses the start plus
    /// <see cref="AfterStartMs"/>; an end before the start counts as an instant.
    /// </summary>
    public static long Of(long startMs, long? endMs)
    {
        if (endMs is not { } end)
        {
            return startMs + AfterStartMs;
        }

        long length = Math.Max(0, end - startMs);
        return length < 2 * AfterStartMs ? startMs + (length / 2) : startMs + AfterStartMs;
    }

    /// <summary><see cref="Of(long, long?)"/> for an event's start and end.</summary>
    public static long Of(DateTimeOffset start, DateTimeOffset? end) =>
        Of(start.ToUnixTimeMilliseconds(), end?.ToUnixTimeMilliseconds());
}
