using Bullseye.Ai.Domain.Motion;
using Bullseye.Ai.Domain.Tracking;

namespace Bullseye.Ai.Domain.Pipeline;

/// <summary>
/// The wire codes of the trace's verdicts (record the truth as a code, word it at display): each value's name in
/// snake_case. The web words each code; a code, once sent, is never renamed.
/// </summary>
public static class TraceCodes
{
    /// <summary>The stage a verdict comes from: <c>TraceRecord.stage</c> in <c>ai_host.proto</c>.</summary>
    public static class Stage
    {
        public const string Decode = "decode";
        public const string Motion = "motion";
        public const string Gate = "gate";
        public const string Detector = "detector";
        public const string Filter = "filter";
        public const string Tracker = "tracker";
        public const string WeakTracker = "weak_tracker";
        public const string Track = "track";
        public const string Zone = "zone";

        /// <summary>A span of the replay with no footage (a reboot, or footage removed by retention).</summary>
        public const string Gap = "gap";
    }

    /// <summary>A unit the decode gate let through, or one decoded only for the decoder's references.</summary>
    public static string Decode(bool decoded) => decoded ? "decoded" : "skipped";

    public static string Zone(bool entered) => entered ? "entered" : "left";

    /// <summary>The detector's boxes for a frame, before the pipeline's own checks.</summary>
    public const string Detected = "detected";

    /// <summary>A span with no footage, from the record's time to the next frame (or the batch's end).</summary>
    public const string NoFootage = "no_footage";

    /// <summary>
    /// A motion sample's verdict: the picture is settling after a whole-frame change (a floodlight, the IR cut filter), so a share
    /// over the line wakes nothing; motion is active; or the picture is quiet.
    /// </summary>
    public static string Motion(in MotionSample sample) => sample.Settling ? "settling" : sample.Active ? "active" : "quiet";

    public static string Of(GateCause cause) => cause switch
    {
        GateCause.Always => "always",
        GateCause.Motion => "motion",
        GateCause.Trigger => "trigger",
        GateCause.Ptz => "ptz",
        GateCause.Floor => "floor",
        GateCause.Rate => "rate",
        GateCause.Asleep => "asleep",
        GateCause.MotionLookback => "motion_lookback",
        _ => throw new ArgumentOutOfRangeException(nameof(cause), cause, null),
    };

    public static string Of(DropReason reason) => reason switch
    {
        DropReason.LabelNotLookedFor => "label_not_looked_for",
        DropReason.TooSmall => "too_small",
        DropReason.Stationary => "stationary",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, null),
    };

    public static string Of(Association outcome) => outcome switch
    {
        Association.MatchedHigh => "matched_high",
        Association.MatchedLow => "matched_low",
        Association.Started => "started",
        Association.UnderNewTrack => "under_new_track",
        Association.UnmatchedLow => "unmatched_low",
        Association.BelowFloor => "below_floor",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
    };

    public static string Of(TrackEvent change) => change switch
    {
        TrackEvent.Confirmed => "confirmed",
        TrackEvent.Held => "held",
        TrackEvent.Reported => "reported",
        TrackEvent.Updated => "updated",
        TrackEvent.Ended => "ended",
        TrackEvent.Remembered => "remembered",
        _ => throw new ArgumentOutOfRangeException(nameof(change), change, null),
    };

    public static string Of(TrackHold hold) => hold switch
    {
        TrackHold.None => "none",
        TrackHold.NotMoved => "not_moved",
        TrackHold.Excluded => "excluded",
        TrackHold.PtzAway => "ptz_away",
        TrackHold.EndedByPtz => "ended_by_ptz",
        TrackHold.MergedIntoLive => "merged_into_live",
        TrackHold.LabelNotLookedFor => "label_not_looked_for",
        TrackHold.Relabelled => "relabelled",
        _ => throw new ArgumentOutOfRangeException(nameof(hold), hold, null),
    };
}
