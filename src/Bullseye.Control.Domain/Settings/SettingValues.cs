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
/// A weekly grid of recording modes, one cell per hour: 168 cells, Monday 00:00 first,
/// in the installation's local time. A cell without a value leaves that hour to the
/// recording mode, so a grid with no values at all is how a camera switches off a
/// schedule it would otherwise inherit.
/// </summary>
public sealed record WeeklySchedule(IReadOnlyList<RecordingMode?> Hours)
{
    public const int HoursPerDay = 24;
    public const int HoursPerWeek = 7 * HoursPerDay;

    public bool IsFullWeek => Hours is not null && Hours.Count == HoursPerWeek;

    /// <summary>One mode for every hour of the week.</summary>
    public static WeeklySchedule Filled(RecordingMode? mode) =>
        new([.. Enumerable.Repeat(mode, HoursPerWeek)]);

    /// <summary>
    /// The mode the grid sets for this hour, or null when it sets none. The caller
    /// supplies the local day and hour, so this never reads a clock.
    /// </summary>
    public RecordingMode? ModeAt(DayOfWeek day, int hour)
    {
        if (!IsFullWeek || hour < 0 || hour >= HoursPerDay || !Enum.IsDefined(day))
        {
            return null;
        }

        // DayOfWeek starts on Sunday; the grid starts on Monday.
        int dayIndex = ((int)day + 6) % 7;
        return Hours[(dayIndex * HoursPerDay) + hour];
    }

    public bool Equals(WeeklySchedule? other) =>
        other is not null
        && (ReferenceEquals(Hours, other.Hours)
            || (Hours is not null && other.Hours is not null && Hours.SequenceEqual(other.Hours)));

    public override int GetHashCode()
    {
        var hash = default(HashCode);
        foreach (RecordingMode? hour in Hours ?? [])
        {
            hash.Add(hour);
        }

        return hash.ToHashCode();
    }
}

/// <summary>The values one event type may override. Each is optional.</summary>
/// <param name="RetentionDays">
/// How long footage protected by this event type is kept. Without a value the type
/// gets no retention beyond the camera's main and sub days.
/// </param>
public sealed record EventTypeSettings(
    TimeSpan? PreRoll = null,
    TimeSpan? PostRoll = null,
    int? RetentionDays = null);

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
/// The event types settings may name: the fixed normalized set, plus vendor topics
/// that pass through as <c>vendor.&lt;topic&gt;</c>.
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
