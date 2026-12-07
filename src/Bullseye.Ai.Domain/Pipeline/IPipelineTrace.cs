using Bullseye.Ai.Domain.Motion;
using Bullseye.Ai.Domain.Tracking;

namespace Bullseye.Ai.Domain.Pipeline;

/// <summary>
/// An observer of one camera's pipeline: each verdict, with its reason as a code, from the code that decides it. Live analysis has
/// none (null), and pays one null check per hook. Called on the pipeline's thread; the spans and memory it is handed are the
/// pipeline's reused buffers, valid only during the call, so an observer that keeps them copies them.
/// </summary>
public interface IPipelineTrace
{
    /// <summary>The driver's decode gate for a unit: decoded, or skipped (nothing needed frames).</summary>
    void Decode(DateTimeOffset at, bool decoded);

    /// <summary>A motion sample (one every <see cref="MotionDetector.SampleEvery"/>), against the wake line.</summary>
    void Motion(DateTimeOffset at, in MotionSample sample);

    /// <summary>Whether a decoded frame was due for the detector, and why or why not.</summary>
    void Gate(DateTimeOffset at, GateCause cause, bool due);

    /// <summary>The detector's boxes for a frame, before the pipeline's own checks.</summary>
    void Detected(DateTimeOffset at, ReadOnlySpan<Detection.Detection> raw);

    /// <summary>A detection the pipeline dropped before the tracker.</summary>
    void Dropped(DateTimeOffset at, in Detection.Detection detection, DropReason reason);

    /// <summary>
    /// What a tracker did with a detection it was given. <paramref name="track"/> is the track's number, 0 when it fed or started a
    /// track not yet confirmed (or none). With <paramref name="weak"/>, the weak tracker's outcome for a detection the camera's
    /// tracker left under its least score: such a detection has one record from each tracker.
    /// </summary>
    void Associated(DateTimeOffset at, in Detection.Detection detection, Association outcome, long track, bool weak);

    /// <summary>A track's change, with what held it back or what ended it.</summary>
    void Track(DateTimeOffset at, long track, TrackEvent change, TrackHold hold, bool weak);

    /// <summary>A track entered or left a zone.</summary>
    void Zone(DateTimeOffset at, long track, string zoneId, bool entered);
}

/// <summary>
/// Why a frame was due for the detector (<see cref="Always"/>, <see cref="Motion"/>, <see cref="Trigger"/>, <see cref="Ptz"/>, the
/// 1 fps <see cref="Floor"/> of a reported track, or <see cref="MotionLookback"/>: a frame from before a server-motion wake, sent at
/// the wake), or why not: awake but too soon for the rate (<see cref="Rate"/>), or nothing awake (<see cref="Asleep"/>). A lookback
/// frame was first said asleep or too soon, at its own time; its verdict is said again at the wake.
/// </summary>
public enum GateCause
{
    Always,
    Motion,
    Trigger,
    Ptz,
    Floor,
    Rate,
    Asleep,
    MotionLookback,
}

/// <summary>Why a detection never reached the tracker: a label not looked for, under the minimum size, or over a remembered parked object.</summary>
public enum DropReason
{
    LabelNotLookedFor,
    TooSmall,
    Stationary,
}

/// <summary>A track's change: confirmed by the tracker, held back from the report, reported, updated, ended, or ended and remembered as parked.</summary>
public enum TrackEvent
{
    Confirmed,
    Held,
    Reported,
    Updated,
    Ended,
    Remembered,
}

/// <summary>
/// What holds a track back or marks it: it has not moved enough, it is in an exclude zone, it was seen with the PTZ camera away from
/// home (reported, but zones do not apply), a PTZ move ended it, or a weak track ended because it lay over a live track of its
/// label, the same object seen less surely. A person or animal track whose label so far is one the camera does not look for is held
/// back (<see cref="LabelNotLookedFor"/>); a reported track whose label a surer box changed ends (<see cref="Relabelled"/>) and the same
/// object goes on as a new track.
/// </summary>
public enum TrackHold
{
    None,
    NotMoved,
    Excluded,
    PtzAway,
    EndedByPtz,
    MergedIntoLive,
    LabelNotLookedFor,
    Relabelled,
}
