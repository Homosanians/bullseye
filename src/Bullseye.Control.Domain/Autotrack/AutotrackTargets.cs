using Bullseye.Control.Domain.Analysis;

namespace Bullseye.Control.Domain.Autotrack;

/// <summary>
/// Which target a filter's follow takes when several match (<c>autotrack.prefer_people</c>): a person before a vehicle before anything else,
/// in the order of <see cref="DetectorLabels.All"/>, the one place it is kept. A follow of a lower rank moves to a person who comes into view, once it has
/// followed for <see cref="MinOnTarget"/> and the person's track has matched the filter <see cref="SightingsToSwitch"/> times; one person is never left for
/// another, so a switch happens at most once a follow.
/// </summary>
public static class AutotrackTargets
{
    /// <summary>The least a follow keeps its target before a person takes its place (a plain constant): no switch on a car the camera has only just reached.</summary>
    public static readonly TimeSpan MinOnTarget = TimeSpan.FromSeconds(3);

    /// <summary>
    /// How many changes of a person's track must have passed the filter before a follow moves to them (a plain constant). The first is its confirmation, itself
    /// several detector frames; the next comes at the AI host's next update, so one passing glimpse never takes the camera.
    /// </summary>
    public const int SightingsToSwitch = 2;

    /// <summary>Where a label comes: 0 for a person, 1 for a vehicle, then the rest of <see cref="DetectorLabels.All"/>, and a label it lacks last.</summary>
    public static int Rank(string? label)
    {
        for (int i = 0; i < DetectorLabels.All.Count; i++)
        {
            if (string.Equals(DetectorLabels.All[i], label, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return DetectorLabels.All.Count;
    }

    /// <summary>True when <paramref name="candidate"/> comes strictly before <paramref name="current"/>.</summary>
    public static bool Outranks(string? candidate, string? current) => Rank(candidate) < Rank(current);

    /// <summary>
    /// Whether a follow of <paramref name="followed"/> that started at <paramref name="startedAt"/> moves to a <paramref name="candidate"/> seen
    /// <paramref name="sightings"/> times: only to a person, from a target of a lower rank, after <see cref="MinOnTarget"/> and <see cref="SightingsToSwitch"/>.
    /// </summary>
    public static bool MaySwitch(string? followed, DateTimeOffset startedAt, string? candidate, int sightings, DateTimeOffset now) =>
        string.Equals(candidate, DetectorLabels.Person, StringComparison.Ordinal)
        && Outranks(candidate, followed)
        && sightings >= SightingsToSwitch
        && now - startedAt >= MinOnTarget;

    /// <summary>
    /// Whether a filter's follow whose target is lost moves at once to a <paramref name="candidate"/> the filter matched (2026-11-22, Dune: a new person
    /// skipped for a follow unseen for 8 s). Lost is the session's own test: not matched for <see cref="AutotrackFigures.MissedForLost"/> since
    /// <paramref name="lastMatchedAt"/> (both on the control host's clock). The candidate is of the followed label or one that outranks it (a vehicle or an
    /// animal never takes a lost person's follow), has passed the filter <see cref="SightingsToSwitch"/> times as a switch asks, and is new: its track began
    /// (<paramref name="candidateStart"/>, a frame's time) after the target's last sighting (<paramref name="lastSeenAt"/>, a frame's time too, the pick's
    /// before any). A track that was there all along, standing or walking, never takes it this way (the session's own retake near the lost path is the way
    /// back to the same object), so the retake's standing-track trouble is not widened.
    /// </summary>
    public static bool MayTakeOverLost(
        string? followed, DateTimeOffset lastMatchedAt, DateTimeOffset lastSeenAt, string? candidate, DateTimeOffset? candidateStart, int sightings, DateTimeOffset now) =>
        candidate is not null
        && now - lastMatchedAt >= AutotrackFigures.MissedForLost
        && !Outranks(followed, candidate)
        && sightings >= SightingsToSwitch
        && candidateStart is { } start && start > lastSeenAt;
}
