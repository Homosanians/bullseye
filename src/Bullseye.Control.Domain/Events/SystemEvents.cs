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

    /// <summary>One of a camera's streams sends no video: an error when nothing of the camera is recorded any more, a warning for a stream that is not recorded.</summary>
    public const string CameraStreamDown = "camera_stream_down";

    /// <summary>One of a camera's streams keeps dropping its connection, though each session got some video.</summary>
    public const string CameraStreamFlapping = "camera_stream_flapping";

    /// <summary>The main stream is down or flapping while the sub stream carries the recording: low quality only.</summary>
    public const string RecordingDegraded = "recording_degraded";

    /// <summary>More of the expected recording is missing within a rolling hour than <c>health.lost_minutes_per_hour</c>.</summary>
    public const string RecordingGaps = "recording_gaps";

    /// <summary>Several cameras lost their streams at once: the network between the box and the cameras is the likely cause.</summary>
    public const string CamerasDownTogether = "cameras_down_together";

    /// <summary>
    /// The active mode changed (Home or Away): by the schedule, by a switch, or because a switch's hold ended. Information, about no camera, and
    /// a finished event: it starts and ends at the change. Everyone may see it, as everyone sees the mode.
    /// </summary>
    public const string ModeChanged = "mode_changed";

    /// <summary>
    /// A camera's media clock runs at the wrong rate, and the media core corrects its timestamps. Information, and a
    /// finished event: one entry per camera and stream when the correction is first seen, and one more only when the rate changes by
    /// <c>ClockRateEntries.MaterialChange</c> or more, or the frames come to be stamped by their arrival. It is no problem with a
    /// duration and is never in the feed (<see cref="NotInFeed"/>); the camera's health keeps the live alert, and Logs the entries.
    /// </summary>
    public const string CameraClockRateCorrected = "camera_clock_rate_corrected";

    /// <summary>
    /// An update automatic updates asked for ended: installed, rolled back or failed. About no camera, so for admins
    /// only; a finished event, one per update (<see cref="UpdateData"/>), told to admins as <c>update_ended</c>.
    /// </summary>
    public const string UpdateEnded = "update_ended";

    /// <summary>
    /// An access token stops working within 14 days: one per token, open until it is given more time, revoked, replaced or has expired.
    /// Information, about no camera, so for admins only: its words name the token.
    /// </summary>
    public const string AccessTokenExpiring = "access_token_expiring";

    /// <summary>Kinds kept for the camera's log only: never a row of the feed, whoever may see them (kept as they are, left out where shown).</summary>
    public static IReadOnlyList<string> NotInFeed { get; } = [CameraClockRateCorrected];

    /// <summary>The kinds of camera and recording health, kept as system events with <see cref="HealthData"/>.</summary>
    public static IReadOnlyList<string> Health { get; } =
        [CameraOffline, CameraStreamDown, CameraStreamFlapping, RecordingDegraded, RecordingGaps, CamerasDownTogether];

    /// <summary>The system event kind a health alert is kept under: its kind with underscores (<c>camera-not-recorded</c> is <c>camera_not_recorded</c>).</summary>
    public static string OfHealthAlert(string alertKind)
    {
        ArgumentNullException.ThrowIfNull(alertKind);
        return alertKind.Replace('-', '_');
    }
}

/// <summary>The names in <see cref="BoxEvent.Data"/> of a health event (<see cref="SystemEventKinds.Health"/>).</summary>
public static class HealthData
{
    /// <summary>How many episodes the event stands for: one when it opens, one more each time it comes back within <c>health.merge_within</c>.</summary>
    public const string Count = "count";

    /// <summary>Seconds the recorded stream had no video while the problem was open.</summary>
    public const string LostSeconds = "lost_seconds";

    /// <summary>When the problem last cleared, in unix milliseconds; empty while it holds. The event ends there once it stays clear for <c>health.merge_within</c>.</summary>
    public const string ClearedAt = "cleared_at";

    /// <summary>"true" once the problem was told, or <see cref="Before"/> for an event older than the health rules, which is never told again.</summary>
    public const string Told = "told";

    /// <summary>The stream it is about: <c>main</c> or <c>sub</c>.</summary>
    public const string Role = "role";

    /// <summary>The <c>cameras_down_together</c> event a camera's problem folded into.</summary>
    public const string Group = "group";

    /// <summary>The cameras of a <c>cameras_down_together</c> event.</summary>
    public const string Members = "cameras";

    /// <summary>What each camera of a group lost.</summary>
    public const string MemberLost = "member_lost";

    /// <summary>Why the event ended without recovering: <see cref="NotExpected"/> or <see cref="Superseded"/>.</summary>
    public const string EndedBecause = "ended_because";

    /// <summary>The camera was set to record nothing, or deleted: nothing was expected of it any more.</summary>
    public const string NotExpected = "not_expected";

    /// <summary>A wider problem of the same camera took its place.</summary>
    public const string Superseded = "superseded";

    /// <summary>Who dismissed a warning.</summary>
    public const string DismissedBy = "dismissed_by";

    /// <summary>When a warning was dismissed.</summary>
    public const string DismissedAt = "dismissed_at";

    /// <summary>The value of <see cref="Told"/> for an event opened before the health rules.</summary>
    public const string Before = "before";

    /// <summary>The value of <see cref="Told"/> for a problem told on its own.</summary>
    public const string Yes = "true";

    /// <summary>The value of <see cref="Told"/> for a group's member still down when its group ended: told on its own from then.</summary>
    public const string AfterGroup = "after_group";

    /// <summary>"true" for a stream that only feeds detection and is not recorded: its words are "detection", not its role.</summary>
    public const string DetectionOnly = "detection_only";

    /// <summary>The stream whose footage a camera's problem loses: <c>main</c> or <c>sub</c>; the first recorded stream when it opened.</summary>
    public const string Recorded = "recorded";

    /// <summary>"true" for <c>recording_degraded</c> while the main stream receives but keeps dropping, rather than sending nothing.</summary>
    public const string Dropping = "dropping";

    /// <summary>How many times the stream dropped within the flapping window when <c>camera_stream_flapping</c> opened.</summary>
    public const string Drops = "drops";

    /// <summary>The flapping window, in seconds, those drops were counted in.</summary>
    public const string FlapWindow = "flap_window";

    /// <summary>
    /// True when a user dismissed the open event and it is still a warning (or less). An error is never dismissed, so a dismissed warning that
    /// grows into an error on the same event shows again, and its dismissal is cleared then (<c>OpenEvents.Ensure</c>), so it still shows if it drops back to a warning. A dismissal holds through a relapse within <c>health.merge_within</c> (the same
    /// event); a problem that opens anew after the old one ended is a new event and shows again.
    /// </summary>
    public static bool IsDismissed(BoxEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return e.Severity != EventSeverity.Error && e.Data.GetValueOrDefault(DismissedBy, string.Empty).Length > 0;
    }

    /// <summary>True while a health problem has cleared and waits out <c>health.merge_within</c>: it is shown as ended where it cleared.</summary>
    public static bool IsCleared(BoxEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return e.Data.GetValueOrDefault(ClearedAt, string.Empty).Length > 0;
    }
}

/// <summary>The names in <see cref="BoxEvent.Data"/> of a <see cref="SystemEventKinds.UpdateEnded"/> event: versions and ids, never a name.</summary>
public static class UpdateData
{
    /// <summary>The updater's request id (a ULID): one event per update.</summary>
    public const string Request = "request";

    /// <summary><c>updated</c>, <c>rolled-back</c> or <c>failed</c>.</summary>
    public const string Outcome = "outcome";

    public const string From = "from";

    public const string To = "to";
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

    /// <summary>For a revision of a recorded event, the names of the facts it took away: a mark that is gone may be the whole news.</summary>
    public IReadOnlyCollection<string> GoneFacts { get; init; } = [];

    /// <summary>
    /// True for an update that only changed what a module added to the event (<see cref="EventEnrichment"/>). Nothing of the event itself
    /// moved: it is no sign that the track lives or changed, so a listener that acts on those lets it pass.
    /// </summary>
    public bool Enrichment { get; init; }

    /// <summary>
    /// True for a correction of the past (a group of unknown faces named later, its old face events revised): written and shown, but no
    /// notice, e-mail or rule acts on it, whatever facts it brings.
    /// </summary>
    public bool Quiet { get; init; }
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

    /// <summary>
    /// How far an id's time may be from the start of what it is the id of. Nothing has an index on its start, so a time that is asked for is
    /// also a range of the ids, this much wider on either side, and the start stays the exact test. Ids are made from the start (of events,
    /// objects and alert rows alike), so the margin is spare; an hour of rows costs little to read past.
    /// </summary>
    public static readonly TimeSpan TimeSlack = TimeSpan.FromHours(1);

    /// <summary>What started at <paramref name="from"/> or later has no id below this. Good for any time that can be written.</summary>
    public static string NoneBelow(DateTimeOffset from) => Prefix(from.ToUnixTimeMilliseconds() - (long)TimeSlack.TotalMilliseconds);

    /// <summary>
    /// What started before <paramref name="to"/> has an id below this. Good for any time that can be written, and never as low as the ids of
    /// what started before 1970: those begin with zeros alone, whenever it was.
    /// </summary>
    public static string AllBelow(DateTimeOffset to) => Prefix(Math.Max(1, to.ToUnixTimeMilliseconds() + (long)TimeSlack.TotalMilliseconds));

    /// <summary>The first 12 characters of an id of an event that started at <paramref name="start"/>: every id of that millisecond or later sorts at or after it.</summary>
    public static string Prefix(DateTimeOffset start) => Prefix(start.ToUnixTimeMilliseconds());

    private static string Prefix(long ms) => string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0, ms) & 0xFFFF_FFFF_FFFFL:x12}");
}
