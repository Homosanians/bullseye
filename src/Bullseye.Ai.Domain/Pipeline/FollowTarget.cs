using Bullseye.Ai.Domain.Detection;

namespace Bullseye.Ai.Domain.Pipeline;

/// <summary>A confirmed track autotrack may follow (1k D2): its number, its label and sub-label, and its last box.</summary>
public readonly record struct FollowCandidate(long Number, string Label, string? SubLabel, Box Box);

/// <summary>
/// What a follow request came to: the track picked, with its label and box, or the refusal's code (<see cref="FollowTarget.NothingThere"/>,
/// <see cref="FollowTarget.NotRunning"/>: worded at display).
/// </summary>
public sealed record FollowOutcome(long Number, string Label, string? SubLabel, Box Box, string? Refused)
{
    /// <summary>The track picked has not passed D23's moved test: it stands where it was confirmed.</summary>
    public bool Unmoved { get; init; }

    /// <summary>When the track picked began (a frame's time); null on a refusal.</summary>
    public DateTimeOffset? Start { get; init; }

    public static FollowOutcome Refuse(string code) => new(0, string.Empty, null, default, code);
}

/// <summary>
/// 1k D2: one follow request on its way to the camera's thread, shared by the caller that waits and the thread that takes it. Exactly one
/// of the two wins: the thread takes it (<see cref="TryTake"/>) and picks, or the caller gives up first (<see cref="TryAbandon"/>) and it is
/// never picked. A caller that gives up after it was taken ends its follow by <see cref="Token"/> (<see cref="CameraPipeline.UndoFollow"/>).
/// </summary>
public sealed class FollowTicket(long token)
{
    private const int Waiting = 0, Taken = 1, Abandoned = 2;
    private int _state;

    /// <summary>The request's own number, above 0.</summary>
    public long Token { get; } = token > 0 ? token : throw new ArgumentOutOfRangeException(nameof(token), token, "A follow request's token is above 0.");

    /// <summary>The camera's thread takes the request; false when its caller gave up first.</summary>
    public bool TryTake() => Interlocked.CompareExchange(ref _state, Taken, Waiting) == Waiting;

    /// <summary>The caller gives up; false when the camera's thread took it first (its follow is then to be undone).</summary>
    public bool TryAbandon() => Interlocked.CompareExchange(ref _state, Abandoned, Waiting) == Waiting;
}

/// <summary>
/// 1k D2: the followed track at one detector step of a followed camera. <see cref="Box"/> is its last matched box, shifted by our own motion
/// since (D4); <see cref="Vx"/> and <see cref="Vy"/> its tracker's speed, fractions of the frame per second; <see cref="Matched"/> whether
/// the step's detections fed it; <see cref="Lost"/> that the track ended, which ends the follow (this is then the last one).
/// </summary>
/// <param name="Reason">Why a lost box's follow ended: <see cref="FollowTarget.Ended"/>, <see cref="FollowTarget.Replaced"/>,
/// <see cref="FollowTarget.Stopped"/> or <see cref="FollowTarget.Undone"/>; null on every other box.</param>
public readonly record struct TargetReport(string CameraId, long Number, Box Box, float Vx, float Vy, DateTimeOffset At, bool Matched, bool Lost, string? Reason = null);

/// <summary>
/// 1k D2, the pick by point: among the camera's confirmed tracks of the asked labels, reported or not, the one whose box holds the point
/// (of several, the one whose centre is nearest it), else the one whose box is nearest the point, within <see cref="NearWithin"/>. Of
/// several boxes holding the point, or of several near it, the one whose label comes first in the asked labels wins (a person first,
/// ); a box holding the point still beats one only near it.
/// </summary>
public static class FollowTarget
{
    /// <summary>How far from a box, a fraction of the picture, a point still picks it: a click beside a person (a constant, D2).</summary>
    public const float NearWithin = 0.1f;

    /// <summary>No track of the asked labels at or near the point.</summary>
    public const string NothingThere = "nothing_there";

    /// <summary>The camera's analysis does not run (no detector, no feed, or it did not answer in time).</summary>
    public const string NotRunning = "not_running";

    /// <summary>A lost box's reason: the followed track ended (unseen, a move not ours, new settings, the feed's end).</summary>
    public const string Ended = "ended";

    /// <summary>A lost box's reason: another pick replaced the follow.</summary>
    public const string Replaced = "replaced";

    /// <summary>A lost box's reason: the follow was stopped.</summary>
    public const string Stopped = "stopped";

    /// <summary>A lost box's reason: the request that made the follow was given up by its caller (it never learnt of the follow).</summary>
    public const string Undone = "undone";

    /// <summary>
    /// The index in <paramref name="candidates"/> of the track picked at (<paramref name="x"/>, <paramref name="y"/>), or -1 for none.
    /// <paramref name="labels"/> are the labels or sub-labels a target may have; empty takes any.
    /// </summary>
    public static int Pick(IReadOnlyList<FollowCandidate> candidates, float x, float y, IReadOnlyCollection<string> labels)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(labels);
        int inside = -1, near = -1;
        int insideRank = int.MaxValue, nearRank = int.MaxValue;
        float insideCentre = float.MaxValue, nearDistance = float.MaxValue;
        for (int i = 0; i < candidates.Count; i++)
        {
            FollowCandidate candidate = candidates[i];
            int rank = Rank(candidate, labels);
            if (rank < 0)
            {
                continue;
            }

            Box box = candidate.Box;
            float distance = Distance(box, x, y);
            if (distance == 0f)
            {
                float cx = ((box.X1 + box.X2) / 2f) - x, cy = ((box.Y1 + box.Y2) / 2f) - y;
                float centre = (cx * cx) + (cy * cy);
                if (rank < insideRank || (rank == insideRank && centre < insideCentre))
                {
                    insideRank = rank;
                    insideCentre = centre;
                    inside = i;
                }
            }
            else if (distance <= NearWithin && (rank < nearRank || (rank == nearRank && distance < nearDistance)))
            {
                nearRank = rank;
                nearDistance = distance;
                near = i;
            }
        }

        return inside >= 0 ? inside : near;
    }

    /// <summary>The index in <paramref name="candidates"/> of the track numbered <paramref name="number"/> if it has one of <paramref name="labels"/>, or -1 (1k Task 11).</summary>
    public static int Find(IReadOnlyList<FollowCandidate> candidates, long number, IReadOnlyCollection<string> labels)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(labels);
        for (int i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].Number == number)
            {
                return Asked(candidates[i], labels) ? i : -1;
            }
        }

        return -1;
    }

    private static bool Asked(FollowCandidate candidate, IReadOnlyCollection<string> labels) => Rank(candidate, labels) >= 0;

    /// <summary>
    /// Where the candidate comes in the asked labels' order (a person first): the index of the first asked label it has, 0 for every one
    /// when none are asked, -1 when it has none of them. The order is the request's; the control host keeps it in one place.
    /// </summary>
    private static int Rank(FollowCandidate candidate, IReadOnlyCollection<string> labels)
    {
        if (labels.Count == 0)
        {
            return 0;
        }

        int index = 0;
        foreach (string label in labels)
        {
            if (string.Equals(label, candidate.Label, StringComparison.Ordinal) || string.Equals(label, candidate.SubLabel, StringComparison.Ordinal))
            {
                return index;
            }

            index++;
        }

        return -1;
    }

    // From the point to the nearest point of the box; 0 inside it.
    private static float Distance(Box box, float x, float y)
    {
        float dx = Math.Max(Math.Max(box.X1 - x, 0f), x - box.X2);
        float dy = Math.Max(Math.Max(box.Y1 - y, 0f), y - box.Y2);
        return MathF.Sqrt((dx * dx) + (dy * dy));
    }
}
