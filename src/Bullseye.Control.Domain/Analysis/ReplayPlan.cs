using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;

namespace Bullseye.Control.Domain.Analysis;

/// <summary>
/// The values an admin tries in the replay panel, each null when not tried. They are laid over the camera's settings for one replay and
/// saved nowhere.
/// </summary>
/// <param name="MinScore"><c>detection.min_score</c> (Least score).</param>
/// <param name="MinBoxHeight"><c>detection.min_box_height</c> (Smallest object), percent of the picture's height.</param>
/// <param name="MotionSensitivity"><c>detection.motion_sensitivity</c>.</param>
/// <param name="RateFps"><c>detection.rate_fps</c>.</param>
/// <param name="Labels"><c>detection.labels</c> (Look for).</param>
/// <param name="KeepWeak"><c>detection.keep_weak</c>, a global setting: it goes on the global layer.</param>
public sealed record ReplayValues(
    double? MinScore,
    double? MinBoxHeight,
    int? MotionSensitivity,
    int? RateFps,
    IReadOnlyList<string>? Labels,
    bool? KeepWeak)
{
    /// <summary>Nothing tried: the camera's settings as they are.</summary>
    public static ReplayValues None { get; } = new(null, null, null, null, null, null);

    /// <summary>Whether any value is tried (the panel's <c>values_tried</c> note).</summary>
    public bool AnyTried => MinScore is not null || MinBoxHeight is not null || MotionSensitivity is not null || RateFps is not null
        || Labels is not null || KeepWeak is not null;
}

/// <summary>
/// An analysis replay's request, worked out before the AI host is asked, all of it pure: whether the span may run, the read grant's
/// window, the stream read, the tried values over the camera's settings, and which stored camera events rebuild its wakes. The numbers
/// come from <c>analysis.replay_max_seconds</c> and <c>analysis.replay_preroll_seconds</c>.
/// </summary>
public static class ReplayPlan
{
    /// <summary>Refusal: the span is longer than <c>analysis.replay_max_seconds</c>.</summary>
    public const string TooLong = "replay_too_long";

    /// <summary>Refusal: the span ends at or before its start (the API's <c>validation</c>).</summary>
    public const string Invalid = "validation";

    /// <summary>Asked for: the stream live analysed, or main scaled to its size when it was not recorded.</summary>
    public const string Auto = "auto";

    /// <summary>The sub stream, the one live analysis is fed.</summary>
    public const string Sub = "sub";

    /// <summary>The main stream's clock, as a player's stream: the player shows <c>main</c> or <see cref="Sub"/>.</summary>
    public const string Main = "main";

    /// <summary>The main stream decoded at the size live used for the sub stream: the sub stream was not recorded.</summary>
    public const string MainScaled = "main_scaled";

    /// <summary>The main stream at its own size: a diagnostic, only when asked; live never works this way.</summary>
    public const string MainFull = "main_full";

    /// <summary>No stream was recorded that covers the span.</summary>
    public const string None = "none";

    /// <summary>Whether <paramref name="asked"/> is a stream a request may ask for: <see cref="Auto"/> or <see cref="MainFull"/>.</summary>
    public static bool IsKnownAsk(string? asked) => asked is Auto or MainFull;

    /// <summary>
    /// Null when the span [<paramref name="from"/>, <paramref name="to"/>) may be replayed, else the refusal: <see cref="Invalid"/> when
    /// it is empty or backwards, <see cref="TooLong"/> when it is longer than <paramref name="max"/> (one exactly as long is allowed). Only
    /// the chosen span counts; the pre-roll before it does not.
    /// </summary>
    public static string? Check(DateTimeOffset from, DateTimeOffset to, TimeSpan max) =>
        to <= from ? Invalid
        : to - from > max ? TooLong
        : null;

    /// <summary>Where the replay starts reading and running: <paramref name="preroll"/> before the span, so its tracker is warm.</summary>
    public static DateTimeOffset PrerollFrom(DateTimeOffset from, TimeSpan preroll) => from - preroll;

    /// <summary>
    /// The read grant's window: the pre-roll and the span, padded either way by <see cref="StreamOffsets.GrantPadding"/> as tier 2's
    /// grants are.
    /// </summary>
    public static (DateTimeOffset From, DateTimeOffset To) GrantWindow(DateTimeOffset from, DateTimeOffset to, TimeSpan preroll) =>
        (PrerollFrom(from, preroll) - StreamOffsets.GrantPadding, to + StreamOffsets.GrantPadding);

    /// <summary>
    /// How long the replay's read grant is good for: what it reads (the pre-roll, the span and the padding of <see cref="GrantWindow"/>)
    /// four times over plus five minutes, so a replay at the worker's lowest priority on a busy box still finishes inside it; never
    /// more than a re-index's. Read grants are checked at every read, so a fixed lifetime would cut off a long span.
    /// </summary>
    public static TimeSpan GrantLifetime(DateTimeOffset from, DateTimeOffset to, TimeSpan preroll)
    {
        (DateTimeOffset start, DateTimeOffset end) = GrantWindow(from, to, preroll);
        TimeSpan read = end > start ? end - start : TimeSpan.Zero;
        return (read * GrantLifetimeFactor) + GrantLifetimeMargin;
    }

    /// <summary>How many times its reading time a replay's grant lasts (<see cref="GrantLifetime"/>).</summary>
    public const int GrantLifetimeFactor = 4;

    /// <summary>What a replay's grant lasts beyond <see cref="GrantLifetimeFactor"/> times its reading: the AI host's start and the call's own time.</summary>
    public static readonly TimeSpan GrantLifetimeMargin = TimeSpan.FromMinutes(5);

    /// <summary>
    /// A time on <paramref name="fromStream"/>'s clock as the same moment on <paramref name="toStream"/>'s (main = sub + offset):
    /// <see cref="Sub"/> is the sub stream's clock, any other stream the main stream's. An unmeasured offset (null) moves nothing.
    /// Live compares a camera event's time with sub-stream frames, so the stored events are on <see cref="Sub"/>'s clock.
    /// </summary>
    public static DateTimeOffset OnClockOf(DateTimeOffset at, string fromStream, string toStream, TimeSpan? offset)
    {
        bool fromSub = fromStream == Sub;
        bool toSub = toStream == Sub;
        return fromSub == toSub || offset is not { } shift ? at
            : fromSub ? at + shift
            : at - shift;
    }

    /// <summary>
    /// The stream read, by what was recorded over the span (never by <c>recording.streams</c>, which may have changed since):
    /// <list type="bullet">
    /// <item><see cref="MainFull"/> when asked, if main covers the span;</item>
    /// <item>else <see cref="Sub"/> when it covers the span;</item>
    /// <item>else <see cref="MainScaled"/> when main does;</item>
    /// <item>else <see cref="None"/>.</item>
    /// </list>
    /// The caller refuses an ask that <see cref="IsKnownAsk"/> does not know; here any other is taken as <see cref="Auto"/>.
    /// </summary>
    public static string ChooseStream(string asked, bool subCovers, bool mainCovers) =>
        asked == MainFull ? (mainCovers ? MainFull : None)
        : subCovers ? Sub
        : mainCovers ? MainScaled
        : None;

    /// <summary>
    /// The camera-level values of <paramref name="values"/> as a camera layer, the tried values only. <c>detection.keep_weak</c> is not
    /// in it: it is a global setting, laid on the global layer by <see cref="Apply"/>.
    /// </summary>
    public static SettingsLayer Layer(ReplayValues values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return Over(new SettingsLayer(), values);
    }

    /// <summary>Every problem the settings validator finds with the tried values, by their settings' paths and ranges.</summary>
    public static IReadOnlyList<SettingProblem> Validate(ReplayValues values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return
        [
            .. SettingsValidator.Validate(Layer(values), SettingLayer.Camera),
            .. SettingsValidator.Validate(new SettingsLayer { DetectionKeepWeak = values.KeepWeak }, SettingLayer.Global),
        ];
    }

    /// <summary>
    /// The stored global and camera layers with the tried values laid on top: keep weak on the global layer, the rest on the camera's.
    /// The camera's own overrides that were not tried stay. A mode holds no detection setting, so the active mode cannot undo them.
    /// </summary>
    public static (SettingsLayer Global, SettingsLayer Camera) Apply(SettingsLayer global, SettingsLayer? camera, ReplayValues values)
    {
        ArgumentNullException.ThrowIfNull(global);
        ArgumentNullException.ThrowIfNull(values);
        SettingsLayer triedGlobal = values.KeepWeak is { } keepWeak ? global with { DetectionKeepWeak = keepWeak } : global;
        return (triedGlobal, Over(camera ?? new SettingsLayer(), values));
    }

    /// <summary>
    /// The earliest start of a stored camera event to pull: the replay runs from the pre-roll, so a wake alive there sets the gate as the
    /// span begins. <paramref name="maxDuration"/> is the camera's <c>events.max_duration</c>.
    /// </summary>
    public static DateTimeOffset EventsFrom(DateTimeOffset from, TimeSpan preroll, TimeSpan maxDuration) =>
        CameraWakeSchedule.EventsFrom(PrerollFrom(from, preroll), maxDuration);

    /// <summary>
    /// The wakes the stored events give over the pre-roll and the span, as live sent them (<see cref="CameraWakeSchedule.Wakes"/>). Pass
    /// every event of the camera that starts from <see cref="EventsFrom"/>.
    /// </summary>
    public static IReadOnlyList<(DateTimeOffset At, DateTimeOffset Until)> Wakes(
        IEnumerable<BoxEvent> events, IReadOnlyList<string> detectionWake, TimeSpan maxDuration, DateTimeOffset from, DateTimeOffset to,
        TimeSpan preroll) =>
        CameraWakeSchedule.Wakes(events, detectionWake, maxDuration, PrerollFrom(from, preroll), to);

    private static SettingsLayer Over(SettingsLayer layer, ReplayValues values) => layer with
    {
        DetectionMinScore = values.MinScore ?? layer.DetectionMinScore,
        DetectionMinBoxHeight = values.MinBoxHeight ?? layer.DetectionMinBoxHeight,
        MotionSensitivity = values.MotionSensitivity ?? layer.MotionSensitivity,
        DetectionRateFps = values.RateFps ?? layer.DetectionRateFps,
        DetectionLabels = values.Labels ?? layer.DetectionLabels,
    };
}
