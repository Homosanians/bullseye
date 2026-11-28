namespace Bullseye.Control.Domain.Settings;

/// <summary>A setting that the pushed configuration carries, and the contract field it feeds ("Message.field").</summary>
public sealed record RecorderBinding(string Path, string ContractField);

/// <summary>
/// The settings the media core is told of: the ones that feed a field of <c>DesiredConfiguration</c>
/// or of its camera, stream and retention messages (<c>media_core.proto</c>). A change to any other
/// setting (jurisdiction, alert rules, log rules, counted events, post-roll …) is the
/// control plane's own and takes no configuration version. This domain
/// project cannot read the contract; a test in the unit project checks every entry against the proto
/// and fails when a contract field has no entry here and is not listed there as fed by no setting.
/// </summary>
public static class RecorderBoundSettings
{
    public static IReadOnlyList<RecorderBinding> All { get; } =
    [
        new(SettingPaths.SegmentLength, "DesiredConfiguration.segment_seconds"),
        new(SettingPaths.WriteQueueBudgetBytes, "DesiredConfiguration.write_queue_budget_bytes"),
        new(SettingPaths.SlowDiskPriority, "DesiredConfiguration.slow_disk_priority"),
        new(SettingPaths.SpaceLimitPercent, "DesiredConfiguration.space_limit_percent"),
        new(SettingPaths.SpaceLimitBytes, "DesiredConfiguration.space_limit_bytes"),
        new(SettingPaths.RetentionTotalDays, "RetentionSettings.total_days"),
        new(SettingPaths.RetentionTiered, "RetentionSettings.tiered"),
        new(SettingPaths.RetentionHighQualityDays, "RetentionSettings.high_quality_days"),
        new(SettingPaths.RetentionStrategy, "DesiredConfiguration.retention_strategy"),
        new(SettingPaths.RetentionHighQualityShare, "RetentionSettings.high_quality_percent"),
        new(SettingPaths.RetentionMaxDays, "RetentionSettings.max_days"),
        new(SettingPaths.RetentionCapRegularHq, "RetentionSettings.cap_regular_hq_hours"),
        new(SettingPaths.RetentionCapRegularLq, "RetentionSettings.cap_regular_lq_hours"),
        new(SettingPaths.RetentionCapEventHq, "RetentionSettings.cap_event_hq_hours"),
        new(SettingPaths.RetentionCapEventLq, "RetentionSettings.cap_event_lq_hours"),
        new(SettingPaths.RetentionEventMode, "RetentionSettings.event_mode"),
        new(SettingPaths.RetentionEventHqDays, "RetentionSettings.event_hq_days"),
        new(SettingPaths.RetentionEventLqDays, "RetentionSettings.event_lq_days"),
        new(SettingPaths.RetentionEventSpacePercent, "RetentionSettings.event_space_percent"),
        new(SettingPaths.RetentionEventQuality, "RetentionSettings.event_quality"),
        new(SettingPaths.RetentionEventQualityOwn, "RetentionSettings.event_quality_own"),
        new(SettingPaths.RetentionEventHqShare, "RetentionSettings.event_hq_percent"),
        new(SettingPaths.AudioRetentionDays, "RetentionSettings.audio_retention_days"),
        new(SettingPaths.RetentionCameraSharing, "DesiredConfiguration.camera_sharing"),
        new(SettingPaths.RetentionQualitySplit, "RetentionSettings.quality_split"),
        new(SettingPaths.MainSilenceTimeout, "StreamSettings.silence_seconds"),
        new(SettingPaths.SubSilenceTimeout, "StreamSettings.silence_seconds"),
        new(SettingPaths.Timestamps, "StreamSettings.timestamps"),

        // Which streams are recorded, and whether the camera records at all (mode never), is the stream's flag.
        new(SettingPaths.Streams, "StreamSettings.recorded"),
        new(SettingPaths.Mode, "StreamSettings.recorded"),

        // Events only (the mode, above, says whether it is sent): the hold window, never shorter than the pre-roll.
        new(SettingPaths.HoldWindow, "RetentionSettings.hold_seconds"),
        new(SettingPaths.PreRoll, "RetentionSettings.hold_seconds"),

        // Whether a recorded stream writes its audio into its segments (D3).
        new(SettingPaths.Audio, "StreamSettings.record_audio"),

        // How loud a talk reaches the camera's speaker; read at the start of each talk.
        new(SettingPaths.TalkVolume, "TalkTarget.volume_percent"),

        // Any job that reads recordings on for the camera lets the media core serve its recorded reads (Phase 1f, interim scope): every
        // setting RecordedReadScope reads, the tier-2 modules' switches and the second look's (RecordedReadScopeTests holds the two lists together).
        new(SettingPaths.Plates, "CameraSettings.tier2_reads"),
        new(SettingPaths.SmartSearch, "CameraSettings.tier2_reads"),
        new(SettingPaths.FaceRecognition, "CameraSettings.tier2_reads"),
        new(SettingPaths.DetectionEnabled, "CameraSettings.tier2_reads"),
        new(SettingPaths.DetectionRecheckSkipped, "CameraSettings.tier2_reads"),
    ];

    private static HashSet<string> BoundPaths { get; } = [.. All.Select(binding => binding.Path)];

    public static bool IsBound(string path) => BoundPaths.Contains(path);
}
