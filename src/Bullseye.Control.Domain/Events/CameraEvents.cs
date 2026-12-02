using System.Collections.Frozen;

namespace Bullseye.Control.Domain.Events;

/// <summary>
/// The sources of the events a camera sends. They are never merged: the same fact told by a camera
/// as a Profile T alarm and as a Profile M analytic is two events, one for each source.
/// </summary>
public static class CameraEventSources
{
    /// <summary>ONVIF Profile T: the camera's own alarms (motion, tamper, audio, inputs) and anything it sends that has no rule.</summary>
    public const string ProfileT = "onvif_profile_t";

    /// <summary>ONVIF Profile M: the camera's analytics (objects, lines, fields).</summary>
    public const string ProfileM = "onvif_profile_m";

    /// <summary>Every source a camera event can have.</summary>
    public static IReadOnlyList<string> All { get; } = [ProfileT, ProfileM];

    /// <summary>True for a source this file names.</summary>
    public static bool IsKnown(string source) => All.Contains(source, StringComparer.Ordinal);
}

/// <summary>The kinds the topic map gives an event, and the words the box uses for them.</summary>
public static class CameraEventKinds
{
    public const string Motion = "motion";
    public const string Tamper = "tamper";
    public const string AudioAlarm = "audio_alarm";
    public const string IoInput = "io_input";
    public const string Person = "person";
    public const string Vehicle = "vehicle";
    public const string Face = "face";
    public const string Plate = "plate";
    public const string LineCross = "line_cross";
    public const string Intrusion = "intrusion";

    /// <summary>The start of the kind of an event the topic map has no rule for: <c>vendor.</c> and the topic.</summary>
    public const string VendorPrefix = "vendor.";

    private static readonly FrozenDictionary<string, string> Words = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Motion] = "motion",
        [Tamper] = "tamper",
        [AudioAlarm] = "audio alarm",
        [IoInput] = "input",
        [Person] = "person",
        [Vehicle] = "vehicle",
        [Face] = "face",
        [Plate] = "plate",
        [LineCross] = "line crossing",
        [Intrusion] = "intrusion",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The kind in plain words, for a message. A kind of the vendor's own is "camera event": the topic string stays out of messages.</summary>
    public static string PlainWords(string kind) => Words.TryGetValue(kind, out string? words) ? words : "camera event";

    /// <summary>True for a kind that names an object class by itself, written to an event's <c>objectClass</c>.</summary>
    public static bool IsObjectClass(string kind) => kind is Person or Vehicle;
}

/// <summary>The names under which a camera event keeps its facts in <see cref="BoxEvent.Data"/>. The event readers read these names.</summary>
public static class CameraEventData
{
    public const string Rule = "rule";
    public const string ObjectClass = "objectClass";
    public const string Confidence = "confidence";
    public const string TimeSource = "timeSource";

    /// <summary>The ONVIF topic the event was heard on, as the topic map writes it.</summary>
    public const string Topic = "topic";

    /// <summary>
    /// While the event is open, the last time the box heard its camera (a pull answered), round-trip ("O") format: an event a restart or a
    /// dropped subscription leaves open ends at this time, not when the box came back. Kept with the event once it has ended.
    /// </summary>
    public const string LastHeard = "lastHeard";

    /// <summary>
    /// Set when the box, not the camera, ended the event: <see cref="EndedByLimit"/> when it had been open for <c>events.max_duration</c> (its
    /// end is then its start plus that). Absent for an event its camera ended.
    /// </summary>
    public const string Ended = "ended";

    /// <summary>The value of <see cref="Ended"/> for an event ended by the longest-event limit.</summary>
    public const string EndedByLimit = "cap";

    /// <summary>The event's time is the camera's own, corrected by its measured offset.</summary>
    public const string FromCamera = "camera";

    /// <summary>The event's time is when the box received it (the camera's clock was unknown or unusable).</summary>
    public const string FromArrival = "arrival";
}

/// <summary>When a camera event happened, by the box's clock, and where that time came from.</summary>
/// <param name="At">The time by the box's clock.</param>
/// <param name="FromCamera">True when it is the camera's stamp corrected by the measured offset; false when it is the arrival.</param>
public readonly record struct CameraEventTime(DateTimeOffset At, bool FromCamera)
{
    /// <summary>The value for <see cref="CameraEventData.TimeSource"/>.</summary>
    public string Source => FromCamera ? CameraEventData.FromCamera : CameraEventData.FromArrival;

    /// <summary>
    /// The time an event happened by the box's clock, by <see cref="Time.ClockRules.CorrectEventTime"/>: the camera's stamp minus the camera's
    /// offset (camera minus box). The arrival is used when the camera sent no stamp, when its offset is not known, or when the corrected time is
    /// more than a day from the arrival.
    /// </summary>
    public static CameraEventTime Resolve(DateTimeOffset? cameraTime, TimeSpan? offset, DateTimeOffset arrival) =>
        cameraTime is { } stamp && Time.ClockRules.CorrectEventTime(stamp, offset, arrival) is { } corrected
            ? new CameraEventTime(corrected, true)
            : new CameraEventTime(arrival, false);
}
