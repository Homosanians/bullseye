using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Motion;
using Bullseye.Ai.Domain.Zones;

namespace Bullseye.Ai.Domain.Pipeline;

/// <summary>What wakes tier 1 besides <see cref="CameraSettings.Always"/>: server motion, the camera's own events or sound (a trigger), or both.</summary>
public enum MotionSource
{
    Server,
    Camera,
    Both,
}

/// <summary>
/// One camera's analysis settings, checked where they enter (the AI host's <c>Apply</c>): fractions, not percents, and every
/// value in its range.
/// </summary>
/// <param name="MotionSensitivity">What wakes the detector, 1 to 100.</param>
/// <param name="MotionEventSensitivity">What is kept as a motion event, 1 to 100, on the same motion measure.</param>
/// <param name="RateFps">D11's cap, 1 to 10 detections a second.</param>
/// <param name="Labels">The labels kept; empty keeps every label.</param>
/// <param name="MinScore">0.3 to 0.85; the tracker's thresholds derive from it (D13).</param>
/// <param name="MinBoxHeight">D27's minimum box height, a fraction of the frame height.</param>
/// <param name="Zones">Alert, exclude and motion-mask zones, drawn on the home view of a PTZ camera.</param>
/// <param name="Ptz">The camera has PTZ: its zones apply only at home and still (D26).</param>
/// <param name="Always">The detector runs at <paramref name="RateFps"/> all the time, with no motion gate (<c>detection.wake</c> always).
/// <paramref name="MotionSource"/> then says only whether the box measures its motion, for its events: server if it does, camera if not.</param>
/// <param name="WeakFloor">F7, <c>detection.keep_weak</c>: a second tracker keeps the detections below <paramref name="MinScore"/> that the
/// camera's tracker did not take, down to this score (0.1 to 0.3), as weak tracks; 0 keeps none. The camera's tracks are the same either way.</param>
/// <param name="MotionLookbackSeconds"><c>detection.motion_lookback_seconds</c>, 0 to 3: when server motion wakes the detector, it also sees
/// the frames of this many seconds before the wake (<see cref="LookbackRing"/>); 0 is off.</param>
public sealed record CameraSettings(
    string CameraId,
    MotionSource MotionSource,
    int MotionSensitivity,
    int MotionEventSensitivity,
    int RateFps,
    IReadOnlyList<string> Labels,
    float MinScore,
    float MinBoxHeight,
    IReadOnlyList<ZoneSpec> Zones,
    bool Ptz,
    bool Always = false,
    float WeakFloor = 0f,
    double MotionLookbackSeconds = 0);

/// <summary>The model that found a frame's detections, recorded on every track it made (the model-and-version rule).</summary>
public readonly record struct DetectorIdentity(string Model, string Version);

/// <summary>
/// D11's order: the worker serves a camera with a track in an alert zone first, then one with a confirmed track, then one where only
/// tier 0 fired. An analysis replay's frame comes after all of them (its own value below zero, so a default priority stays tier 0), and a
/// second look at skipped frames (<c>detection.recheck_skipped</c>) after that.
/// </summary>
public enum DetectionPriority
{
    Recheck = -2,
    Replay = -1,
    TierZero = 0,
    ConfirmedTrack = 1,
    AlertZoneTrack = 2,
}

/// <summary>
/// Whether a decoded frame is due for the detector, and its place in the worker's order. <see cref="RateCapped"/>: not due only
/// because the camera's rate cap is not due yet (AI load counts these as skipped); a sleeping camera's frames are not.
/// </summary>
public readonly record struct FrameVerdict(bool Due, DetectionPriority Priority)
{
    public static FrameVerdict NotDue { get; } = new(false, DetectionPriority.TierZero);

    public static FrameVerdict Capped { get; } = new(false, DetectionPriority.TierZero) { RateCapped = true };

    public bool RateCapped { get; init; }
}

/// <summary>The phases a reported track goes through. A tentative or unmoved track is never reported.</summary>
public enum TrackReportPhase
{
    Confirmed,
    Updated,
    Ended,
}

/// <summary>
/// One change of a reported track, as the control host gets it.
/// </summary>
/// <param name="Number">The track's number in this run of the AI host (D30's <c>n</c>).</param>
/// <param name="End">The time it was last matched, on <see cref="TrackReportPhase.Ended"/>; null while open.</param>
/// <param name="BoxPath">D8's box path: the whole path on confirmed and ended, the records since the previous change on updated.</param>
/// <param name="GroundPath">D8's ground-point path, the same records.</param>
/// <param name="Zones">Every visit of the track (D10); empty while a PTZ camera is away (D26).</param>
/// <param name="EnteredNow">The zones entered since the previous change.</param>
/// <param name="BestFrameAt">The exact time of the best frame so far (D15).</param>
/// <param name="BestFrameJpeg">The best frame's JPEG when it changed since the previous change; empty otherwise.</param>
/// <param name="PtzAway">The track was seen while its PTZ camera was moving or away from home (D26), and the camera still is at this change; a late-kept
/// report says whether it ever was.</param>
/// <param name="Weak">F7: a track of the weak tracker, every detection of it below the camera's least score.</param>
/// <param name="LateKept">
/// Reported only as it ended, short of D23's moved test: a track autotrack followed, or a person a PTZ move ended. Its object and event are kept, but its path
/// was never read live (autotrack's own moves are in it), so it alerts no one.
/// </param>
public sealed record TrackReport(
    string CameraId,
    long Number,
    TrackReportPhase Phase,
    string Label,
    string? SubLabel,
    float MaxScore,
    DateTimeOffset Start,
    DateTimeOffset? End,
    byte[] BoxPath,
    byte[] GroundPath,
    IReadOnlyList<ZoneVisit> Zones,
    IReadOnlyList<string> EnteredNow,
    DateTimeOffset? BestFrameAt,
    byte[] BestFrameJpeg,
    DetectorIdentity Model,
    bool PtzAway,
    bool Weak = false,
    bool LateKept = false);

/// <summary>Where a camera's pipeline hands its results, and the one thing it asks of the host: a JPEG of the frame it holds now.</summary>
public interface IPipelineSink
{
    void Motion(string cameraId, MotionChange change);

    void Track(TrackReport report);

    /// <summary>D15: the frame as a JPEG of at most about 40 KB, encoded during the call; empty when it cannot be encoded.</summary>
    byte[] EncodeBestFrame(DecodedFrame frame);

    /// <summary>1k D2: the followed track at a detector step of a followed camera. A sink that follows nothing leaves it.</summary>
    void Target(TargetReport report)
    {
    }
}
