using Bullseye.Media.Domain;

namespace Bullseye.Control.Domain.Settings;

/// <summary>What a camera records.</summary>
public enum RecordingMode
{
    Always,
    EventsOnly,
    Never,
}

/// <summary>Which of a camera's streams are recorded. Tiered retention needs both.</summary>
public enum RecordedStreams
{
    Main,
    Sub,
    Both,
}

public static class RecordedStreamsExtensions
{
    public static bool Includes(this RecordedStreams streams, StreamRole role) => streams switch
    {
        RecordedStreams.Both => role is StreamRole.Main or StreamRole.Sub,
        RecordedStreams.Main => role == StreamRole.Main,
        RecordedStreams.Sub => role == StreamRole.Sub,
        _ => false,
    };
}

/// <summary>
/// Where an event comes from. Source and kind stay separate facts on every event, and
/// events from different sources are never merged.
/// </summary>
public enum EventSource
{
    /// <summary><c>onvif_profile_t</c>: the camera's basic motion and tamper events.</summary>
    OnvifProfileT,

    /// <summary><c>onvif_profile_m</c>: the camera's analytics, with metadata.</summary>
    OnvifProfileM,

    /// <summary><c>server_motion</c>: motion detected on the server.</summary>
    ServerMotion,

    /// <summary><c>server_analytics</c>: every server-side analysis kind.</summary>
    ServerAnalytics,
}

/// <summary>
/// One entry of the counted-events list: a source, and one kind from it or all of them.
/// </summary>
/// <param name="Source">Where the event comes from.</param>
/// <param name="Kind">
/// A kind as the source names it (<c>person</c>, <c>vehicle</c>, <c>face</c>, <c>plate</c>, …),
/// compared by ordinal, or null for every kind of the source.
/// </param>
public sealed record CountedEvent(EventSource Source, string? Kind = null)
{
    public bool Matches(EventSource source, string? kind) =>
        Source == source && (Kind is null || string.Equals(Kind, kind, StringComparison.Ordinal));
}

/// <summary>Which stream keeps its write queue when a slow disk exhausts the shared budget.</summary>
public enum SlowDiskPriority
{
    ProtectLowQuality,
    ProtectHighQuality,
    Equal,
}

/// <summary>
/// How long the faces of unknown people are kept: a number of days, where 0 discards
/// them at once, or indefinitely.
/// </summary>
public readonly record struct UnknownFaceRetention
{
    private UnknownFaceRetention(int days, bool isIndefinite)
    {
        Days = days;
        IsIndefinite = isIndefinite;
    }

    public static UnknownFaceRetention Indefinite { get; } = new(0, true);

    /// <summary>The number of days. Meaningless when <see cref="IsIndefinite"/>.</summary>
    public int Days { get; }

    public bool IsIndefinite { get; }

    /// <summary>Any number is accepted here; the validator reports a negative one.</summary>
    public static UnknownFaceRetention OfDays(int days) => new(days, false);
}

/// <summary>The pre-roll and post-roll one event type may override. Each is optional.</summary>
public sealed record EventTypeSettings(TimeSpan? PreRoll = null, TimeSpan? PostRoll = null);

/// <summary>
/// Log severities in rising order, with the same names and order as
/// Microsoft.Extensions.Logging.LogLevel. Kept separate so this project needs no logging package.
/// </summary>
public enum LogSeverity
{
    Trace,
    Debug,
    Information,
    Warning,
    Error,
    Critical,
    None,
}

/// <summary>
/// One severity rule as a setting. The host maps it one to one onto
/// Bullseye.Diagnostics.LogRule: a category prefix makes a scope rule, an attribute
/// name and value make an attribute rule.
/// </summary>
public sealed record LogRuleSetting(
    LogSeverity MinimumLevel,
    string? CategoryPrefix = null,
    string? AttributeName = null,
    string? AttributeValue = null);

/// <summary>
/// The event types that may have a pre-roll and post-roll of their own: the fixed
/// normalized set, plus vendor topics that pass through as <c>vendor.&lt;topic&gt;</c>.
/// </summary>
public static class EventTypes
{
    private const string VendorPrefix = "vendor.";

    public static IReadOnlySet<string> Normalized { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "motion",
        "person",
        "vehicle",
        "line_cross",
        "intrusion",
        "tamper",
        "audio_alarm",
        "io_input",
        "face_detected",
    };

    public static bool IsKnown(string? eventType) =>
        eventType is not null
        && (Normalized.Contains(eventType)
            || (eventType.Length > VendorPrefix.Length && eventType.StartsWith(VendorPrefix, StringComparison.Ordinal)));
}
