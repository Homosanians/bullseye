namespace Bullseye.Control.Domain.Settings;

/// <summary>The layers that may set a setting, from the "Levels" column of the spec's tables.</summary>
[Flags]
public enum SettingLevels
{
    None = 0,
    Global = 1,
    Camera = 2,
    Mode = 4,
}

/// <summary>
/// The path of every setting. Paths name a setting in provenance, validation problems
/// and change lists, and follow the keys of the YAML export.
/// </summary>
public static class SettingPaths
{
    public const string Mode = "recording.mode";
    public const string Schedule = "recording.schedule";
    public const string Streams = "recording.streams";
    public const string Audio = "recording.audio";
    public const string SegmentLength = "recording.segment_length";
    public const string PreRoll = "events.pre_roll";
    public const string PostRoll = "events.post_roll";
    public const string CountedEvents = "events.counted";
    public const string HoldWindow = "events.hold_window";
    public const string PerEventType = "events.per_type";
    public const string RetentionMain = "retention.main";
    public const string RetentionSub = "retention.sub";
    public const string RetentionPerEventType = "retention.per_type";
    public const string CameraShare = "retention.camera_share";
    public const string EventCap = "retention.event_cap";
    public const string MainSilenceTimeout = "streams.main.silence_timeout";
    public const string SubSilenceTimeout = "streams.sub.silence_timeout";
    public const string LogRules = "system.log_rules";

    /// <summary>Stands for the event type in the catalog's per-type paths.</summary>
    public const string EventTypePlaceholder = "<type>";

    public static string PreRollFor(string eventType) => $"{PerEventType}.{eventType}.pre_roll";

    public static string PostRollFor(string eventType) => $"{PerEventType}.{eventType}.post_roll";

    public static string RetentionFor(string eventType) => $"{RetentionPerEventType}.{eventType}";
}

/// <summary>One setting: where it may be set, its unit and what it does.</summary>
public sealed record SettingInfo(string Path, SettingLevels Levels, string Unit, string Description)
{
    public bool AllowedAt(SettingLayer layer) => layer switch
    {
        SettingLayer.Default => true,
        SettingLayer.Global => Levels.HasFlag(SettingLevels.Global),
        SettingLayer.Camera => Levels.HasFlag(SettingLevels.Camera),
        SettingLayer.Mode => Levels.HasFlag(SettingLevels.Mode),
        _ => false,
    };
}

/// <summary>
/// Every Phase 1 setting. The resolver and the validator both read levels from here,
/// so a setting's levels are stated once.
///
/// Spec choice: the levels are taken from the spec's tables as written, so an active
/// mode may override the recording mode and nothing else in Phase 1.
/// </summary>
public static class SettingCatalog
{
    private const SettingLevels GlobalOnly = SettingLevels.Global;
    private const SettingLevels GlobalAndCamera = SettingLevels.Global | SettingLevels.Camera;
    private const SettingLevels AllLevels = GlobalAndCamera | SettingLevels.Mode;

    public static SettingInfo Mode { get; } = new(
        SettingPaths.Mode, AllLevels, "mode", "Always, Events only or Never.");

    public static SettingInfo Schedule { get; } = new(
        SettingPaths.Schedule, GlobalAndCamera, "mode per hour", "Weekly grid; its hours override the recording mode.");

    public static SettingInfo Streams { get; } = new(
        SettingPaths.Streams, GlobalAndCamera, "streams", "Record main, sub or both.");

    public static SettingInfo Audio { get; } = new(
        SettingPaths.Audio, GlobalAndCamera, "on/off", "Record audio.");

    public static SettingInfo SegmentLength { get; } = new(
        SettingPaths.SegmentLength, GlobalOnly, "seconds", "Seconds per segment file.");

    public static SettingInfo PreRoll { get; } = new(
        SettingPaths.PreRoll, GlobalAndCamera, "seconds", "Kept before an event starts.");

    public static SettingInfo PostRoll { get; } = new(
        SettingPaths.PostRoll, GlobalAndCamera, "seconds", "Kept after an event ends.");

    public static SettingInfo CountedEvents { get; } = new(
        SettingPaths.CountedEvents, GlobalAndCamera, "event types", "Event types that protect footage.");

    public static SettingInfo HoldWindow { get; } = new(
        SettingPaths.HoldWindow, GlobalAndCamera, "seconds", "How long unprotected segments wait before deletion in Events only.");

    public static SettingInfo PerTypePreRoll { get; } = new(
        SettingPaths.PreRollFor(SettingPaths.EventTypePlaceholder), GlobalAndCamera, "seconds", "Pre-roll for one event type.");

    public static SettingInfo PerTypePostRoll { get; } = new(
        SettingPaths.PostRollFor(SettingPaths.EventTypePlaceholder), GlobalAndCamera, "seconds", "Post-roll for one event type.");

    public static SettingInfo RetentionMain { get; } = new(
        SettingPaths.RetentionMain, GlobalAndCamera, "days", "Days the main stream is kept.");

    public static SettingInfo RetentionSub { get; } = new(
        SettingPaths.RetentionSub, GlobalAndCamera, "days", "Days the sub stream is kept.");

    public static SettingInfo PerTypeRetention { get; } = new(
        SettingPaths.RetentionFor(SettingPaths.EventTypePlaceholder), GlobalAndCamera, "days", "Days footage protected by one event type is kept.");

    public static SettingInfo CameraShare { get; } = new(
        SettingPaths.CameraShare, GlobalAndCamera, "percent", "Share of the volume guaranteed to a camera.");

    public static SettingInfo EventCap { get; } = new(
        SettingPaths.EventCap, GlobalAndCamera, "percent", "Cap on a camera's event-protected footage, as a share of the volume.");

    public static SettingInfo MainSilenceTimeout { get; } = new(
        SettingPaths.MainSilenceTimeout, GlobalAndCamera, "seconds", "Silence on the main stream before its session is restarted.");

    public static SettingInfo SubSilenceTimeout { get; } = new(
        SettingPaths.SubSilenceTimeout, GlobalAndCamera, "seconds", "Silence on the sub stream before its session is restarted.");

    public static SettingInfo LogRules { get; } = new(
        SettingPaths.LogRules, GlobalOnly, "rules", "Minimum log level by component or by attribute.");

    public static IReadOnlyList<SettingInfo> All { get; } =
    [
        Mode,
        Schedule,
        Streams,
        Audio,
        SegmentLength,
        PreRoll,
        PostRoll,
        CountedEvents,
        HoldWindow,
        PerTypePreRoll,
        PerTypePostRoll,
        RetentionMain,
        RetentionSub,
        PerTypeRetention,
        CameraShare,
        EventCap,
        MainSilenceTimeout,
        SubSilenceTimeout,
        LogRules,
    ];
}
