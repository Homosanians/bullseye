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
/// The settings stored at one layer: the global layer, one camera's overrides, or an
/// active mode's overrides for one camera. Every setting is optional; a setting left
/// out is inherited from the layer before.
/// </summary>
public sealed record SettingsLayer
{
    public static SettingsLayer Empty { get; } = new();

    public RecordingMode? Mode { get; init; }

    public WeeklySchedule? Schedule { get; init; }

    public RecordedStreams? Streams { get; init; }

    public bool? Audio { get; init; }

    /// <summary>Seconds per segment file. Global only.</summary>
    public TimeSpan? SegmentLength { get; init; }

    public TimeSpan? PreRoll { get; init; }

    public TimeSpan? PostRoll { get; init; }

    /// <summary>
    /// Which event types protect footage. A layer that sets the list replaces the
    /// inherited list as a whole; lists are not merged.
    /// </summary>
    public IReadOnlyList<string>? CountedEvents { get; init; }

    public TimeSpan? HoldWindow { get; init; }

    /// <summary>Overrides per event type. These merge per type and per value across layers.</summary>
    public IReadOnlyDictionary<string, EventTypeSettings>? PerEventType { get; init; }

    public int? RetentionMainDays { get; init; }

    public int? RetentionSubDays { get; init; }

    public int? CameraSharePercent { get; init; }

    public int? EventCapPercent { get; init; }

    public TimeSpan? MainSilenceTimeout { get; init; }

    public TimeSpan? SubSilenceTimeout { get; init; }

    /// <summary>Log severity rules. Global only; a layer that sets the list replaces it as a whole.</summary>
    public IReadOnlyList<LogRuleSetting>? LogRules { get; init; }
}

/// <summary>
/// One camera's settings with every layer applied. The built-in defaults have this
/// same shape, so the compiler guarantees they leave nothing unset.
/// </summary>
public sealed record EffectiveSettings
{
    public required RecordingMode Mode { get; init; }

    /// <summary>Optional. Its hours override <see cref="Mode"/>.</summary>
    public WeeklySchedule? Schedule { get; init; }

    public required RecordedStreams Streams { get; init; }

    public required bool Audio { get; init; }

    public required TimeSpan SegmentLength { get; init; }

    public required TimeSpan PreRoll { get; init; }

    public required TimeSpan PostRoll { get; init; }

    public required IReadOnlyList<string> CountedEvents { get; init; }

    public required TimeSpan HoldWindow { get; init; }

    /// <summary>
    /// Only the values that some layer set for an event type. Use <see cref="PreRollFor"/>,
    /// <see cref="PostRollFor"/> and <see cref="RetentionDaysFor"/> to read with the fallback applied.
    /// </summary>
    public IReadOnlyDictionary<string, EventTypeSettings> PerEventType { get; init; } =
        new Dictionary<string, EventTypeSettings>(StringComparer.Ordinal);

    public required int RetentionMainDays { get; init; }

    public required int RetentionSubDays { get; init; }

    /// <summary>The share of the volume guaranteed to this camera, in percent. 0 guarantees nothing.</summary>
    public required int CameraSharePercent { get; init; }

    /// <summary>The most event-protected footage the camera may hold, in percent of the volume.</summary>
    public required int EventCapPercent { get; init; }

    public required TimeSpan MainSilenceTimeout { get; init; }

    public required TimeSpan SubSilenceTimeout { get; init; }

    public IReadOnlyList<LogRuleSetting> LogRules { get; init; } = [];

    public TimeSpan PreRollFor(string eventType) => Override(eventType)?.PreRoll ?? PreRoll;

    public TimeSpan PostRollFor(string eventType) => Override(eventType)?.PostRoll ?? PostRoll;

    /// <summary>Null when the event type has no retention of its own.</summary>
    public int? RetentionDaysFor(string eventType) => Override(eventType)?.RetentionDays;

    /// <summary>
    /// The recording mode in one hour of the week: the schedule's cell when it has a
    /// value, otherwise <see cref="Mode"/>. The caller supplies the local day and hour.
    /// </summary>
    public RecordingMode RecordingModeAt(DayOfWeek day, int hour) => Schedule?.ModeAt(day, hour) ?? Mode;

    /// <summary>These settings written out as a layer with every setting set.</summary>
    public SettingsLayer AsLayer() => new()
    {
        Mode = Mode,
        Schedule = Schedule,
        Streams = Streams,
        Audio = Audio,
        SegmentLength = SegmentLength,
        PreRoll = PreRoll,
        PostRoll = PostRoll,
        CountedEvents = CountedEvents,
        HoldWindow = HoldWindow,
        PerEventType = PerEventType,
        RetentionMainDays = RetentionMainDays,
        RetentionSubDays = RetentionSubDays,
        CameraSharePercent = CameraSharePercent,
        EventCapPercent = EventCapPercent,
        MainSilenceTimeout = MainSilenceTimeout,
        SubSilenceTimeout = SubSilenceTimeout,
        LogRules = LogRules,
    };

    private EventTypeSettings? Override(string eventType) =>
        eventType is not null && PerEventType.TryGetValue(eventType, out EventTypeSettings? found) ? found : null;
}

/// <summary>The defaults shipped with the release: layer 1.</summary>
public static class BuiltInDefaults
{
    public static EffectiveSettings Settings { get; } = new()
    {
        Mode = RecordingMode.Always,
        Streams = RecordedStreams.Both,
        Audio = false,
        SegmentLength = TimeSpan.FromSeconds(60),
        PreRoll = TimeSpan.FromSeconds(10),
        PostRoll = TimeSpan.FromSeconds(10),
        CountedEvents = ["person", "vehicle"],
        HoldWindow = TimeSpan.FromMinutes(10),
        RetentionMainDays = 14,
        RetentionSubDays = 30,
        CameraSharePercent = 0,
        EventCapPercent = 50,
        MainSilenceTimeout = TimeSpan.FromSeconds(10),
        SubSilenceTimeout = TimeSpan.FromSeconds(10),
    };
}
