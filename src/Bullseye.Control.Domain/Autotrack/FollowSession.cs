namespace Bullseye.Control.Domain.Autotrack;

/// <summary>Where a follow is (1k D9).</summary>
public enum FollowState
{
    /// <summary>The target is seen; the controller moves the camera.</summary>
    Following,

    /// <summary>The target has not been matched for <see cref="AutotrackFigures.MissedForLost"/>: the camera stops and holds, and a new track near the prediction may be taken.</summary>
    Lost,

    /// <summary>The follow is over; <see cref="FollowSession.End"/> says why.</summary>
    Ended,
}

/// <summary>Why a follow ended. Each is a reason code for the log and for Live.</summary>
public enum FollowEnd
{
    /// <summary>It has not ended.</summary>
    None,

    /// <summary>The target was lost for <c>autotrack.lost_after</c>.</summary>
    Lost,

    /// <summary><c>autotrack.max_duration</c> passed.</summary>
    Timeout,

    /// <summary>An operator pressed Stop.</summary>
    Stopped,

    /// <summary>A person or a rule took the camera.</summary>
    TakenOver,

    /// <summary>Detection went off on the camera.</summary>
    DetectionOff,

    /// <summary>The AI host went away.</summary>
    AiGone,

    /// <summary>The camera went offline or its PTZ loop ended.</summary>
    CameraGone,

    /// <summary>Nothing turns the camera: its steps and short timed turns were seen not to (2026-11-15).</summary>
    CannotTurn,
}

/// <summary>How long a follow may be lost (<c>autotrack.lost_after</c>) and last (<c>autotrack.max_duration</c>, zero is no limit).</summary>
public sealed record FollowLimits(TimeSpan LostAfter, TimeSpan MaxDuration)
{
    public static FollowLimits Default { get; } = new(AutotrackFigures.LostAfter, AutotrackFigures.MaxDuration);
}

/// <summary>
/// The target's lifecycle in one follow (1k D9). It is fed each detector step with the sighting of the target, if the tracker matched it, and the other tracks
/// in the picture.
/// <list type="bullet">
/// <item>Not matched for <see cref="AutotrackFigures.MissedForLost"/>, the target is <see cref="FollowState.Lost"/>. While lost, a different confirmed track of
/// the same label within <see cref="AutotrackFigures.RetakeRadius"/> of the lost target's path is taken as the target (the tracker broke the track), when it
/// has moved or began after the target was last seen: one that was already there and stands is not. The path
/// runs from where the target was last seen to where its velocity carries it in <see cref="AutotrackFigures.LostLead"/>, both moved by the camera's own
/// motion since, so a step or a catch-up under way when the target went missing does not throw the search off.</item>
/// <item>Not matched for the limits' <c>LostAfter</c>, counted from the last match, the follow ends as <see cref="FollowEnd.Lost"/>; once the longest follow has
/// passed, as <see cref="FollowEnd.Timeout"/>. Other ends come from outside through <see cref="Stop"/>.</item>
/// </list>
/// Pure: the caller gives the time.
/// </summary>
public sealed class FollowSession
{
    private readonly FollowLimits _limits;

    public FollowSession(TargetSighting target, DateTimeOffset startedAt, FollowLimits limits)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(limits);
        Target = target;
        StartedAt = startedAt;
        LastMatchedAt = startedAt;
        _limits = limits;
    }

    public DateTimeOffset StartedAt { get; }

    public FollowState State { get; private set; } = FollowState.Following;

    /// <summary>The target's last matched sighting; after a retake, the new track's.</summary>
    public TargetSighting Target { get; private set; }

    /// <summary>When the target was last matched.</summary>
    public DateTimeOffset LastMatchedAt { get; private set; }

    public FollowEnd End { get; private set; }

    public DateTimeOffset? EndedAt { get; private set; }

    /// <summary>How many times a new track was taken as the target.</summary>
    public int Retakes { get; private set; }

    /// <summary>The camera goes back to its return point after this end: a loss, a timeout, or detection or the AI host going away. After Stop or a take-over it stays put.</summary>
    public bool ReturnsToPoint => End is FollowEnd.Lost or FollowEnd.Timeout or FollowEnd.DetectionOff or FollowEnd.AiGone;

    /// <summary>
    /// The lost target's path in the picture at <paramref name="at"/>: from where it was last seen to where its velocity carries it, at most
    /// <see cref="AutotrackFigures.LostLead"/> ahead, both moved by the camera's own motion since (<paramref name="own"/>). Aim points, as
    /// <see cref="MotionPredictor.Aim"/>.
    /// </summary>
    public ((double X, double Y) Seen, (double X, double Y) Ahead) Path(DateTimeOffset at, IReadOnlyList<ImageMotion>? own = null)
    {
        (double x, double y) = MotionPredictor.Aim(Target);
        return (MotionPredictor.Carry(x, y, Target.At, at, own), MotionPredictor.Predict(Target, at, own, AutotrackFigures.LostLead));
    }

    /// <summary>
    /// One detector step at <paramref name="now"/>: <paramref name="target"/> is the target's sighting when the tracker has it (it counts as a match unless it is
    /// unmatched or lost), <paramref name="others"/> the other tracks in the picture, and <paramref name="own"/> the camera's own motion the controller commanded
    /// (<see cref="AutotrackController.OwnMotion"/>). Returns the state after it.
    /// </summary>
    public FollowState Observe(DateTimeOffset now, TargetSighting? target, IReadOnlyList<TargetSighting> others, IReadOnlyList<ImageMotion>? own = null)
    {
        ArgumentNullException.ThrowIfNull(others);
        if (State == FollowState.Ended)
        {
            return State;
        }

        if (target is { Matched: true, Lost: false } && target.TrackId == Target.TrackId)
        {
            Target = target;
            LastMatchedAt = now;
            State = FollowState.Following;
        }

        if (_limits.MaxDuration > TimeSpan.Zero && now - StartedAt >= _limits.MaxDuration)
        {
            return Finish(FollowEnd.Timeout, now);
        }

        if (LastMatchedAt == now)
        {
            return State;
        }

        if (now - LastMatchedAt >= _limits.LostAfter)
        {
            return Finish(FollowEnd.Lost, now);
        }

        if (now - LastMatchedAt >= AutotrackFigures.MissedForLost)
        {
            State = FollowState.Lost;
            TargetSighting? near = others
                .Where(other => other.TrackId != Target.TrackId && other.Confirmed && other.Matched && !other.Lost && other.Label == Target.Label && MayPickUp(other))
                .Select(other => (Other: other, Distance: FromPath(other, own)))
                .Where(pair => pair.Distance <= AutotrackFigures.RetakeRadius)
                .OrderBy(pair => pair.Distance)
                .Select(pair => pair.Other)
                .FirstOrDefault();
            if (near is not null)
            {
                Target = near;
                LastMatchedAt = now;
                Retakes++;
                State = FollowState.Following;
            }
        }

        return State;
    }

    /// <summary>Ends the follow from outside (Stop, a take-over, detection or the AI host or the camera gone). An ended follow stays as it ended.</summary>
    public void Stop(FollowEnd reason, DateTimeOffset now)
    {
        if (State != FollowState.Ended && reason != FollowEnd.None)
        {
            Finish(reason, now);
        }
    }

    /// <summary>
    /// Whether <paramref name="other"/> may be the lost target: it has moved (D23's moved test), or it began after the target was last seen (as
    /// <see cref="AutotrackTargets.MayTakeOverLost"/> asks). A track that was already there and stands (a parked car, a seated person) is not.
    /// </summary>
    private bool MayPickUp(TargetSighting other) => !other.Unmoved || other.Start > Target.At;

    /// <summary>How far <paramref name="other"/>'s aim point is from the lost target's path at the time it was seen.</summary>
    private double FromPath(TargetSighting other, IReadOnlyList<ImageMotion>? own)
    {
        ((double ax, double ay), (double bx, double by)) = Path(other.At, own);
        (double px, double py) = MotionPredictor.Aim(other);
        double dx = bx - ax;
        double dy = by - ay;
        double length = (dx * dx) + (dy * dy);
        double along = length > 0 ? Math.Clamp((((px - ax) * dx) + ((py - ay) * dy)) / length, 0, 1) : 0;
        return Math.Sqrt(Math.Pow(px - (ax + (along * dx)), 2) + Math.Pow(py - (ay + (along * dy)), 2));
    }

    private FollowState Finish(FollowEnd reason, DateTimeOffset now)
    {
        State = FollowState.Ended;
        End = reason;
        EndedAt = now;
        return State;
    }
}

/// <summary>
/// The pause after a follow before a filter may start the next one on the camera (1k D13, <c>autotrack.cooldown</c>): once a follow has ended, no automatic
/// start until the camera is back at its return point and the cooldown has passed since. A follow's own return brings it back; a camera a person stopped or
/// took over stays where it is until it is sent home. A click to follow never waits for it. Pure: the caller gives the time; not thread-safe.
/// </summary>
public sealed class AutoStartCooldown
{
    private DateTimeOffset? _endedAt;
    private DateTimeOffset? _backAt;

    /// <summary>A follow ended at <paramref name="at"/>: the camera is not back until told so.</summary>
    public void Ended(DateTimeOffset at)
    {
        _endedAt = at;
        _backAt = null;
    }

    /// <summary>The camera is back at its return point at <paramref name="at"/> (the follow's return reached it, or it went home): the cooldown counts from here.</summary>
    public void Back(DateTimeOffset at)
    {
        if (_endedAt is { } ended && _backAt is null)
        {
            _backAt = at < ended ? ended : at;
        }
    }

    /// <summary>Whether the camera is back since the last follow ended (true before any follow).</summary>
    public bool IsBack => _endedAt is null || _backAt is not null;

    /// <summary>Whether a filter may start a follow at <paramref name="now"/>: no follow has ended yet, or the camera is back and <paramref name="cooldown"/> has passed since.</summary>
    public bool MayStart(DateTimeOffset now, TimeSpan cooldown) => _endedAt is null || _backAt is { } back && now >= back + cooldown;
}
