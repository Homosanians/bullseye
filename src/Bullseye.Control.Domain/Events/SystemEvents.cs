using System.Globalization;
using System.Security.Cryptography;

namespace Bullseye.Control.Domain.Events;

/// <summary>
/// Where an event comes from. An event has a source and a kind, and sources are never merged into
/// one category: camera events arrive under their own sources in later tasks.
/// </summary>
public static class EventSources
{
    /// <summary>The box itself: a camera that stopped sending, the recorder, the storage.</summary>
    public const string System = "system";
}

/// <summary>The kinds of the <see cref="EventSources.System"/> source.</summary>
public static class SystemEventKinds
{
    public const string CameraOffline = "camera_offline";
    public const string RecorderUnreachable = "recorder_unreachable";
    public const string StorageProblem = "storage_problem";

    /// <summary>The recorder was not running: one finished event per outage the media core reports (<see cref="OutageData"/>).</summary>
    public const string BullseyeOffline = "bullseye_offline";
}

/// <summary>The names in <see cref="BoxEvent.Data"/> of a <see cref="SystemEventKinds.BullseyeOffline"/> event.</summary>
public static class OutageData
{
    /// <summary>Why the recorder was down: <c>stopped</c>, <c>updated</c>, <c>lost_power</c> or <c>stopped_unexpectedly</c>.</summary>
    public const string Reason = "reason";

    /// <summary>"true" when a <c>recorder_unreachable</c> event already told users of this outage, so it notifies no one again.</summary>
    public const string Quiet = "quiet";

    /// <summary>"true" once the outage has settled and its <see cref="EventPhase.Ended"/> change was published.</summary>
    public const string Notified = "notified";

    /// <summary>The version an <c>updated</c> outage ended on.</summary>
    public const string ToVersion = "to_version";

    public const string Stopped = "stopped";
    public const string Updated = "updated";
    public const string LostPower = "lost_power";
    public const string StoppedUnexpectedly = "stopped_unexpectedly";
}

/// <summary>How bad an event is. Written to the log as the lower-case name.</summary>
public enum EventSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>What happened to an event: it started, it changed while it was open, or it ended.</summary>
public enum EventPhase
{
    Started,
    Updated,
    Ended,

    /// <summary>
    /// Only ever a notice's: told because what a module added to the event made a filter pass. Its own phase in the delivery log, so a notice
    /// the track's own updates already sent (a zone's alert) never takes its place. No change on the bus has it.
    /// </summary>
    Enriched,
}

/// <summary>
/// One event of the log. <paramref name="Data"/> holds facts for the source's own use; an event the box
/// opens and closes itself keeps its identity there under <c>key</c>. A message names cameras by their
/// names and never holds an address.
/// </summary>
/// <param name="Id">Sorts by the time the event started (<see cref="EventIds"/>).</param>
/// <param name="Source">Where it comes from (<see cref="EventSources"/>).</param>
/// <param name="Kind">What it is, within the source.</param>
/// <param name="CameraId">The camera it is about; null for an event about the whole box.</param>
/// <param name="Severity">How bad it is.</param>
/// <param name="StartUtc">When it began.</param>
/// <param name="EndUtc">When it ended; null while it is open.</param>
/// <param name="Message">One plain sentence.</param>
/// <param name="Data">Facts for the source's own use.</param>
public sealed record BoxEvent(
    string Id,
    string Source,
    string Kind,
    string? CameraId,
    EventSeverity Severity,
    DateTimeOffset StartUtc,
    DateTimeOffset? EndUtc,
    string Message,
    IReadOnlyDictionary<string, string> Data);

/// <summary>An event as it is after a start, an update or an end.</summary>
public sealed record EventChange(BoxEvent Event, EventPhase Phase)
{
    /// <summary>
    /// For an update, the names of the facts in <see cref="BoxEvent.Data"/> that this update added or changed; empty when it changed none
    /// (a message, a severity, an end moved out). A listener that acts on a fact acts once, on the update that brought it.
    /// </summary>
    public IReadOnlyCollection<string> NewFacts { get; init; } = [];

    /// <summary>
    /// True for an update that only changed what a module added to the event (<see cref="EventEnrichment"/>). Nothing of the event itself
    /// moved: it is no sign that the track lives or changed, so a listener that acts on those lets it pass.
    /// </summary>
    public bool Enrichment { get; init; }
}

/// <summary>Event ids: they sort by the time the event started.</summary>
public static class EventIds
{
    private const int RandomBytes = 8;

    /// <summary>The start in milliseconds as 12 hex digits, then 16 random hex digits, all lower case.</summary>
    public static string New(DateTimeOffset start, RandomNumberGenerator random)
    {
        ArgumentNullException.ThrowIfNull(random);
        Span<byte> bytes = stackalloc byte[RandomBytes];
        random.GetBytes(bytes);
        return Prefix(start) + Convert.ToHexStringLower(bytes);
    }

    /// <summary>The first 12 characters of an id of an event that started at <paramref name="start"/>: every id of that millisecond or later sorts at or after it.</summary>
    public static string Prefix(DateTimeOffset start)
    {
        long ms = Math.Max(0, start.ToUnixTimeMilliseconds()) & 0xFFFF_FFFF_FFFFL;
        return string.Create(CultureInfo.InvariantCulture, $"{ms:x12}");
    }
}
