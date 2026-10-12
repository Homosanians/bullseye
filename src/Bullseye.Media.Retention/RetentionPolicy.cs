namespace Bullseye.Media.Retention;

/// <summary>What a camera records. The planner only reads it to tell Events only from the rest.</summary>
public enum RecordingMode
{
    Always,
    EventsOnly,
    Never,
}

/// <summary>
/// Settings of one event type. A value left null falls back to the camera's own:
/// no <see cref="Retention"/> means the event protects footage (which matters in Events only
/// and under space pressure) but keeps it no longer than the quality tier does.
/// </summary>
public sealed record EventTypeRetention(TimeSpan? Retention = null, TimeSpan? PreRoll = null, TimeSpan? PostRoll = null);

/// <summary>
/// The retention settings of one camera, already resolved from the setting layers.
/// <para>
/// Choices the spec leaves open:
/// <list type="bullet">
/// <item><see cref="SubRetention"/> (M) is the sub stream's total age limit, not N + M.</item>
/// <item>An event type's retention applies to the main and the sub segments that overlap the event alike.</item>
/// <item><see cref="VolumeShare"/> and <see cref="EventCap"/> are fractions (0 to 1) of the volume's capacity.
/// The shares need not add up to 1, and a camera with share 0 is over its share by all it holds.</item>
/// <item>In <see cref="RecordingMode.Never"/> the footage already on disk follows the same rules as in
/// <see cref="RecordingMode.Always"/>: the mode stops recording, it does not delete.</item>
/// <item>A weekly schedule of modes is not the planner's concern: it sees one mode per camera.</item>
/// </list>
/// </para>
/// </summary>
public sealed record CameraRetention
{
    public RecordingMode Mode { get; init; } = RecordingMode.Always;

    /// <summary>N: how long main segments are kept.</summary>
    public TimeSpan MainRetention { get; init; }

    /// <summary>M: how long sub segments are kept.</summary>
    public TimeSpan SubRetention { get; init; }

    /// <summary>Events only: how long a segment that no event protects waits for a late event.</summary>
    public TimeSpan HoldWindow { get; init; }

    /// <summary>Kept before an event starts, unless the event type sets its own.</summary>
    public TimeSpan PreRoll { get; init; }

    /// <summary>Kept after an event ends, unless the event type sets its own.</summary>
    public TimeSpan PostRoll { get; init; }

    /// <summary>The event types that protect footage. Any other event is ignored.</summary>
    public IReadOnlySet<string> CountedEvents { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Per event type settings, by type name. A counted type without an entry uses the camera's values.</summary>
    public IReadOnlyDictionary<string, EventTypeRetention> EventTypes { get; init; } =
        new Dictionary<string, EventTypeRetention>(StringComparer.Ordinal);

    /// <summary>The camera's guaranteed share of the volume, as a fraction of its capacity.</summary>
    public double VolumeShare { get; init; }

    /// <summary>The most event-protected footage the camera may hold, as a fraction of the volume's capacity.</summary>
    public double EventCap { get; init; } = 1.0;
}

/// <summary>
/// The retention policy of one volume. A camera listed in <see cref="Cameras"/> uses that entry whole;
/// every other camera uses <see cref="Global"/>. Merging single settings across layers is the config
/// resolver's work, so an override here is written as <c>Global with { ... }</c>.
/// </summary>
public sealed record RetentionPolicy
{
    public required CameraRetention Global { get; init; }

    public IReadOnlyDictionary<string, CameraRetention> Cameras { get; init; } =
        new Dictionary<string, CameraRetention>(StringComparer.Ordinal);

    /// <summary>The volume's size in bytes. Camera shares and event caps are fractions of it.</summary>
    public long CapacityBytes { get; init; }

    /// <summary>
    /// The limit in bytes for all segments together. The volume is under pressure while the
    /// segments in the snapshot add up to more than this; exactly this much is allowed.
    /// Bytes on the volume that are not segments are not counted.
    /// </summary>
    public long HighWaterMarkBytes { get; init; }
}
