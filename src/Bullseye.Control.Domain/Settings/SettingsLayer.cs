namespace Bullseye.Control.Domain.Settings;

/// <summary>The layers a setting's value can come from, earliest first. A later layer wins.</summary>
public enum SettingLayer
{
    Default,
    Global,
    Camera,
    Mode,
}

/// <summary>
/// The settings stored at one layer: the global layer, one camera's overrides, or a
/// mode's overrides for one camera. Every setting is optional; a setting left out is
/// inherited from the layer before.
/// </summary>
public sealed record SettingsLayer
{
    public static SettingsLayer Empty { get; } = new();

    public RecordingMode? Mode { get; init; }

    public RecordedStreams? Streams { get; init; }

    public bool? Audio { get; init; }

    /// <summary>Seconds per segment file. Global only.</summary>
    public TimeSpan? SegmentLength { get; init; }

    public TimeSpan? PreRoll { get; init; }

    public TimeSpan? PostRoll { get; init; }

    /// <summary>
    /// Which sources and kinds count as events, for event retention and alerts. A layer
    /// that sets the list replaces the inherited list as a whole; lists are not merged.
    /// </summary>
    public IReadOnlyList<CountedEvent>? CountedEvents { get; init; }

    public TimeSpan? HoldWindow { get; init; }

    /// <summary>Overrides per event type. These merge per type and per value across layers.</summary>
    public IReadOnlyDictionary<string, EventTypeSettings>? PerEventType { get; init; }

    /// <summary><c>retention.total_days</c>: how long anything recorded is kept.</summary>
    public int? RetentionTotalDays { get; init; }

    /// <summary><c>retention.tiered</c>: the high/low quality feature.</summary>
    public bool? RetentionTiered { get; init; }

    /// <summary><c>retention.high_quality_days</c>: how long the main stream is kept when tiered.</summary>
    public int? RetentionHighQualityDays { get; init; }

    /// <summary><c>retention.event_days</c>: how long event footage is kept.</summary>
    public int? RetentionEventDays { get; init; }

    public double? SpaceLimitPercent { get; init; }

    public long? SpaceLimitBytes { get; init; }

    public long? WriteQueueBudgetBytes { get; init; }

    public SlowDiskPriority? SlowDiskPriority { get; init; }

    public double? LockedShareWarningPercent { get; init; }

    public TimeSpan? MainSilenceTimeout { get; init; }

    public TimeSpan? SubSilenceTimeout { get; init; }

    /// <summary>Log severity rules. Global only; a layer that sets the list replaces it as a whole.</summary>
    public IReadOnlyList<LogRuleSetting>? LogRules { get; init; }

    /// <summary>
    /// The ids of the alert rules that are active. Mode only: this and the recording
    /// mode are all a mode may change. The list replaces as a whole.
    /// </summary>
    public IReadOnlyList<string>? EnabledAlertRules { get; init; }

    /// <summary>The jurisdiction preset. Global only.</summary>
    public string? Jurisdiction { get; init; }

    public UnknownFaceRetention? UnknownFaceRetention { get; init; }
}

/// <summary>
/// One camera's settings with every layer applied. The built-in defaults have this
/// same shape, so the compiler guarantees they leave nothing unset that needs a value.
/// </summary>
public sealed record EffectiveSettings
{
    public required RecordingMode Mode { get; init; }

    public required RecordedStreams Streams { get; init; }

    public required bool Audio { get; init; }

    public required TimeSpan SegmentLength { get; init; }

    public required TimeSpan PreRoll { get; init; }

    public required TimeSpan PostRoll { get; init; }

    public required IReadOnlyList<CountedEvent> CountedEvents { get; init; }

    public required TimeSpan HoldWindow { get; init; }

    /// <summary>
    /// Only the values that some layer set for an event type. Use <see cref="PreRollFor"/>
    /// and <see cref="PostRollFor"/> to read with the fallback applied.
    /// </summary>
    public IReadOnlyDictionary<string, EventTypeSettings> PerEventType { get; init; } =
        new Dictionary<string, EventTypeSettings>(StringComparer.Ordinal);

    public required int RetentionTotalDays { get; init; }

    public required bool RetentionTiered { get; init; }

    /// <summary>Used only when <see cref="RetentionTiered"/>; never more than <see cref="RetentionTotalDays"/>.</summary>
    public required int RetentionHighQualityDays { get; init; }

    /// <summary>Null when unset: event footage is then kept as long as everything else.</summary>
    public int? RetentionEventDays { get; init; }

    /// <summary>The space limit as a share of the recordings volume, in percent.</summary>
    public required double SpaceLimitPercent { get; init; }

    /// <summary>When set, replaces <see cref="SpaceLimitPercent"/>.</summary>
    public long? SpaceLimitBytes { get; init; }

    /// <summary>Null when unset: 1/16 of RAM, at least 64 MiB, decided by the media host.</summary>
    public long? WriteQueueBudgetBytes { get; init; }

    public required SlowDiskPriority SlowDiskPriority { get; init; }

    /// <summary>Warn when locked clips pass this share of the space limit, in percent.</summary>
    public required double LockedShareWarningPercent { get; init; }

    public required TimeSpan MainSilenceTimeout { get; init; }

    public required TimeSpan SubSilenceTimeout { get; init; }

    public IReadOnlyList<LogRuleSetting> LogRules { get; init; } = [];

    /// <summary>Null when no mode restricts them: every alert rule is active.</summary>
    public IReadOnlyList<string>? EnabledAlertRules { get; init; }

    public required string Jurisdiction { get; init; }

    public required UnknownFaceRetention UnknownFaceRetention { get; init; }

    /// <summary>How long event footage is kept: its own number, or the total age when unset.</summary>
    public int EventRetentionDays => RetentionEventDays ?? RetentionTotalDays;

    /// <summary>How long the main stream is kept: the high-quality days when tiered, else the total age.</summary>
    public int MainRetentionDays => RetentionTiered ? RetentionHighQualityDays : RetentionTotalDays;

    public TimeSpan PreRollFor(string eventType) => Override(eventType)?.PreRoll ?? PreRoll;

    public TimeSpan PostRollFor(string eventType) => Override(eventType)?.PostRoll ?? PostRoll;

    /// <summary>Whether an event of this source and kind protects footage and alerts.</summary>
    public bool Counts(EventSource source, string? kind) =>
        CountedEvents.Any(counted => counted is not null && counted.Matches(source, kind));

    public bool AlertRuleEnabled(string ruleId) =>
        EnabledAlertRules is null || EnabledAlertRules.Contains(ruleId, StringComparer.Ordinal);

    /// <summary>These settings written out as a layer with every setting that has a value set.</summary>
    public SettingsLayer AsLayer() => new()
    {
        Mode = Mode,
        Streams = Streams,
        Audio = Audio,
        SegmentLength = SegmentLength,
        PreRoll = PreRoll,
        PostRoll = PostRoll,
        CountedEvents = CountedEvents,
        HoldWindow = HoldWindow,
        PerEventType = PerEventType,
        RetentionTotalDays = RetentionTotalDays,
        RetentionTiered = RetentionTiered,
        RetentionHighQualityDays = RetentionHighQualityDays,
        RetentionEventDays = RetentionEventDays,
        SpaceLimitPercent = SpaceLimitPercent,
        SpaceLimitBytes = SpaceLimitBytes,
        WriteQueueBudgetBytes = WriteQueueBudgetBytes,
        SlowDiskPriority = SlowDiskPriority,
        LockedShareWarningPercent = LockedShareWarningPercent,
        MainSilenceTimeout = MainSilenceTimeout,
        SubSilenceTimeout = SubSilenceTimeout,
        LogRules = LogRules,
        EnabledAlertRules = EnabledAlertRules,
        Jurisdiction = Jurisdiction,
        UnknownFaceRetention = UnknownFaceRetention,
    };

    private EventTypeSettings? Override(string eventType) =>
        eventType is not null && PerEventType.TryGetValue(eventType, out EventTypeSettings? found) ? found : null;
}

/// <summary>
/// The defaults shipped with the release: layer 1. They are the table the owner
/// accepted on 2026-10-13, with three values that table does not cover: the silence
/// timeouts are the media host's own 20 s, and the hold window is a placeholder that
/// still awaits a ruling.
/// </summary>
public static class BuiltInDefaults
{
    public static EffectiveSettings Settings { get; } = new()
    {
        Mode = RecordingMode.Always,
        Streams = RecordedStreams.Both,
        Audio = false,
        SegmentLength = TimeSpan.FromSeconds(60),
        PreRoll = TimeSpan.FromSeconds(5),
        PostRoll = TimeSpan.FromSeconds(10),

        // Detections count; plain motion (Profile T, server motion) does not.
        CountedEvents = [new CountedEvent(EventSource.OnvifProfileM), new CountedEvent(EventSource.ServerAnalytics)],
        HoldWindow = TimeSpan.FromMinutes(10),
        RetentionTotalDays = 30,
        RetentionTiered = false,
        RetentionHighQualityDays = 14,
        SpaceLimitPercent = 90,
        SlowDiskPriority = SlowDiskPriority.ProtectLowQuality,
        LockedShareWarningPercent = 20,
        MainSilenceTimeout = TimeSpan.FromSeconds(20),
        SubSilenceTimeout = TimeSpan.FromSeconds(20),
        Jurisdiction = "none",
        UnknownFaceRetention = UnknownFaceRetention.OfDays(14),
    };
}
