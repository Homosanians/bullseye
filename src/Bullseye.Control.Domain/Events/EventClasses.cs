namespace Bullseye.Control.Domain.Events;

/// <summary>
/// Whether a kind of event is an alarm or a status report (the log keeps what the camera said; the class only decides
/// where it is shown). An alarm is something happening in the scene or to the camera's integrity: motion, tamper, a line crossed,
/// an input. A status report is monitoring and health telemetry: processor load, a restart, a clock synchronisation, a recording
/// job, the state of a card. The timeline draws alarms only, the search finds detections only (<see cref="IsSearched"/>), and
/// Logs shows everything.
/// </summary>
public static class EventClasses
{
    public const string Alarm = "alarm";
    public const string Status = "status";

    /// <summary>
    /// The topic branches whose messages are alarms, with namespace prefixes dropped and compared without case. A kind of the
    /// vendor's own (<c>vendor.</c> and its topic) is an alarm when its topic is one of these or under one; any other is status.
    /// </summary>
    public static IReadOnlyList<string> AlarmTopics { get; } =
    [
        "RuleEngine",
        "VideoSource/MotionAlarm",
        "VideoSource/ImageTooBlurry",
        "VideoSource/ImageTooDark",
        "VideoSource/ImageTooBright",
        "VideoSource/GlobalSceneChange",
        "VideoSource/SignalLoss",
        "AudioAnalytics",
        "Device/Trigger/DigitalInput",
        "Device/Trigger/Relay",
        "Device/IO",
        "VideoAnalytics",
    ];

    /// <summary>
    /// The class of a kind under its source. The box's own events are status reports about itself. Every kind the topic map
    /// names is an alarm. A vendor kind follows its topic (<see cref="AlarmTopics"/>), and status is the default, so a camera's
    /// telemetry never draws on the timeline by being unknown.
    /// </summary>
    public static string Of(string source, string kind)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(kind);
        if (source == EventSources.System)
        {
            return Status;
        }

        if (!kind.StartsWith(CameraEventKinds.VendorPrefix, StringComparison.Ordinal))
        {
            return Alarm;
        }

        string topic = kind[CameraEventKinds.VendorPrefix.Length..];
        return AlarmTopics.Any(branch => IsUnder(topic, branch)) ? Alarm : Status;
    }

    /// <summary>True for a camera's own status report: a search never finds one, even when an address names it.</summary>
    public static bool IsCameraStatus(string source, string kind) =>
        CameraEventSources.IsKnown(source) && Of(source, kind) == Status;

    /// <summary>
    /// True for a detection, the only thing a search finds: a camera's alarms and analytics, and the detections of a later source
    /// (the box's own motion and analytics). The box's own events (a camera offline, a storage problem) and a camera's status
    /// reports are kept for Logs and the alerts, and never searched.
    /// </summary>
    public static bool IsSearched(string source, string kind) =>
        source != EventSources.System && !IsCameraStatus(source, kind);

    /// <summary>True when a topic is the branch or under it, compared without case.</summary>
    internal static bool IsUnder(string topic, string branch) =>
        topic.StartsWith(branch, StringComparison.OrdinalIgnoreCase)
        && (topic.Length == branch.Length || topic[branch.Length] == '/');
}
