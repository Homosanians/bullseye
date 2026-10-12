namespace Bullseye.Control.Domain.Settings;

/// <summary>The layers that may set a setting.</summary>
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
/// and change lists, and follow the keys of the YAML export. The retention and storage
/// names are the ones the retention planner's policy uses.
/// </summary>
public static class SettingPaths
{
    public const string Mode = "recording.mode";
    public const string Streams = "recording.streams";
    public const string Audio = "recording.audio";
    public const string SegmentLength = "recording.segment_length";
    public const string PreRoll = "events.pre_roll";
    public const string PostRoll = "events.post_roll";
    public const string CountedEvents = "events.counted";
    public const string HoldWindow = "events.hold_window";
    public const string PerEventType = "events.per_type";
    public const string RetentionTotalDays = "retention.total_days";
    public const string RetentionTiered = "retention.tiered";
    public const string RetentionHighQualityDays = "retention.high_quality_days";
    public const string RetentionEventDays = "retention.event_days";
    public const string SpaceLimitPercent = "storage.space_limit_percent";
    public const string SpaceLimitBytes = "storage.space_limit_bytes";
    public const string WriteQueueBudgetBytes = "storage.write_queue_budget_bytes";
    public const string SlowDiskPriority = "storage.slow_disk_priority";
    public const string LockedShareWarningPercent = "storage.locked_share_warning_percent";
    public const string MainSilenceTimeout = "streams.main.silence_timeout";
    public const string SubSilenceTimeout = "streams.sub.silence_timeout";
    public const string LogRules = "system.log_rules";
    public const string EnabledAlertRules = "alerts.enabled_rules";
    public const string Jurisdiction = "privacy.jurisdiction";
    public const string UnknownFaceDays = "analysis.unknown_face_days";

    /// <summary>The weekly schedule of modes. Not a layered setting; see <see cref="ModeSchedule"/>.</summary>
    public const string ModeSchedule = "modes.schedule";

    /// <summary>Stands for the event type in the catalog's per-type paths.</summary>
    public const string EventTypePlaceholder = "<type>";

    public static string PreRollFor(string eventType) => $"{PerEventType}.{eventType}.pre_roll";

    public static string PostRollFor(string eventType) => $"{PerEventType}.{eventType}.post_roll";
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
/// Every setting the control domain knows. The resolver and the validator both read
/// levels from here, so a setting's levels are stated once.
///
/// Owner ruling, 2026-10-13: a mode changes recording and alerts only. So the mode
/// level holds the recording mode and the set of active alert rules, and nothing else;
/// retention never depends on the mode.
/// </summary>
public static class SettingCatalog
{
    private const SettingLevels GlobalOnly = SettingLevels.Global;
    private const SettingLevels GlobalAndCamera = SettingLevels.Global | SettingLevels.Camera;
    private const SettingLevels AllLevels = GlobalAndCamera | SettingLevels.Mode;

    public static SettingInfo Mode { get; } = new(
        SettingPaths.Mode, AllLevels, "mode", "Always, Events only or Never.");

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
        SettingPaths.CountedEvents, GlobalAndCamera, "sources and kinds", "Which event sources and kinds protect footage and alert.");

    public static SettingInfo HoldWindow { get; } = new(
        SettingPaths.HoldWindow, GlobalAndCamera, "seconds", "How long unprotected segments wait before deletion in Events only.");

    public static SettingInfo PerTypePreRoll { get; } = new(
        SettingPaths.PreRollFor(SettingPaths.EventTypePlaceholder), GlobalAndCamera, "seconds", "Pre-roll for one event type.");

    public static SettingInfo PerTypePostRoll { get; } = new(
        SettingPaths.PostRollFor(SettingPaths.EventTypePlaceholder), GlobalAndCamera, "seconds", "Post-roll for one event type.");

    public static SettingInfo RetentionTotalDays { get; } = new(
        SettingPaths.RetentionTotalDays, GlobalAndCamera, "days", "How long anything recorded is kept.");

    public static SettingInfo RetentionTiered { get; } = new(
        SettingPaths.RetentionTiered, GlobalAndCamera, "on/off", "Keep high quality for fewer days than low quality.");

    public static SettingInfo RetentionHighQualityDays { get; } = new(
        SettingPaths.RetentionHighQualityDays, GlobalAndCamera, "days", "How long the main stream is kept when tiered; at most the total days.");

    public static SettingInfo RetentionEventDays { get; } = new(
        SettingPaths.RetentionEventDays, GlobalAndCamera, "days", "How long event footage is kept; unset means the total days.");

    public static SettingInfo SpaceLimitPercent { get; } = new(
        SettingPaths.SpaceLimitPercent, GlobalOnly, "percent", "Space limit as a share of the recordings volume.");

    public static SettingInfo SpaceLimitBytes { get; } = new(
        SettingPaths.SpaceLimitBytes, GlobalOnly, "bytes", "Space limit in bytes; when set, replaces the percent.");

    public static SettingInfo WriteQueueBudgetBytes { get; } = new(
        SettingPaths.WriteQueueBudgetBytes, GlobalOnly, "bytes", "Memory shared by all write queues; unset means 1/16 of RAM, at least 64 MiB.");

    public static SettingInfo SlowDiskPriority { get; } = new(
        SettingPaths.SlowDiskPriority, GlobalOnly, "priority", "Which stream keeps its queue when the disk is too slow.");

    public static SettingInfo LockedShareWarningPercent { get; } = new(
        SettingPaths.LockedShareWarningPercent, GlobalOnly, "percent", "Warn when locked clips pass this share of the space limit.");

    public static SettingInfo MainSilenceTimeout { get; } = new(
        SettingPaths.MainSilenceTimeout, GlobalAndCamera, "seconds", "Silence on the main stream before its session is restarted.");

    public static SettingInfo SubSilenceTimeout { get; } = new(
        SettingPaths.SubSilenceTimeout, GlobalAndCamera, "seconds", "Silence on the sub stream before its session is restarted.");

    public static SettingInfo LogRules { get; } = new(
        SettingPaths.LogRules, GlobalOnly, "rules", "Minimum log level by component or by attribute.");

    public static SettingInfo EnabledAlertRules { get; } = new(
        SettingPaths.EnabledAlertRules, SettingLevels.Mode, "rule ids", "The alert rules that are active in a mode; unset means all of them.");

    public static SettingInfo Jurisdiction { get; } = new(
        SettingPaths.Jurisdiction, GlobalOnly, "preset", "Jurisdiction preset that suggests starting values; \"none\" for no preset.");

    public static SettingInfo UnknownFaceDays { get; } = new(
        SettingPaths.UnknownFaceDays, GlobalAndCamera, "days", "How long faces of unknown people are kept: 0 discards at once, or indefinitely.");

    public static IReadOnlyList<SettingInfo> All { get; } =
    [
        Mode,
        Streams,
        Audio,
        SegmentLength,
        PreRoll,
        PostRoll,
        CountedEvents,
        HoldWindow,
        PerTypePreRoll,
        PerTypePostRoll,
        RetentionTotalDays,
        RetentionTiered,
        RetentionHighQualityDays,
        RetentionEventDays,
        SpaceLimitPercent,
        SpaceLimitBytes,
        WriteQueueBudgetBytes,
        SlowDiskPriority,
        LockedShareWarningPercent,
        MainSilenceTimeout,
        SubSilenceTimeout,
        LogRules,
        EnabledAlertRules,
        Jurisdiction,
        UnknownFaceDays,
    ];
}
