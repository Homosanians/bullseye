using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;

namespace Bullseye.Control.Domain.Notifications;

/// <summary>
/// What a user can be told about. Each trigger is one row of the user's matrix. Triggers are by source and kind and are never
/// pooled: camera events of later tasks add their own rows, named <c>&lt;source&gt;.&lt;kind&gt;</c>.
/// </summary>
public static class NotificationTriggers
{
    public const string CameraOffline = "camera_offline";
    public const string CameraOnline = "camera_online";
    public const string RecorderUnreachable = "recorder_unreachable";
    public const string BullseyeOffline = "bullseye_offline";
    public const string StorageProblem = "storage_problem";

    /// <summary>One of a camera's streams sends no video (told once the group window has passed), and its recovery.</summary>
    public const string CameraStreamDown = "camera_stream_down";
    public const string CameraStreamDownEnded = "camera_stream_down_ended";

    /// <summary>One of a camera's streams keeps dropping, and its recovery.</summary>
    public const string CameraStreamFlapping = "camera_stream_flapping";
    public const string CameraStreamFlappingEnded = "camera_stream_flapping_ended";

    /// <summary>A camera records low quality only, and its recovery.</summary>
    public const string RecordingDegraded = "recording_degraded";
    public const string RecordingDegradedEnded = "recording_degraded_ended";

    /// <summary>A camera's recording has gaps, and its recovery.</summary>
    public const string RecordingGaps = "recording_gaps";
    public const string RecordingGapsEnded = "recording_gaps_ended";

    /// <summary>Several cameras lost their streams at once (about the box, not one camera), and their return.</summary>
    public const string CamerasDownTogether = "cameras_down_together";
    public const string CamerasDownTogetherEnded = "cameras_down_together_ended";

    /// <summary>The active mode changed (Home or Away). Off for everyone until they turn it on.</summary>
    public const string ModeChanged = "mode_changed";

    /// <summary>An update automatic updates asked for ended: installed, rolled back or failed. Admins only.</summary>
    public const string UpdateEnded = "update_ended";

    /// <summary>An access token stops working within 14 days. Admins only.</summary>
    public const string AccessTokenExpiring = "access_token_expiring";

    public const string SystemGroup = "system";
    public const string CamerasGroup = "cameras";

    /// <summary>The health triggers of one camera, each problem followed by its recovery.</summary>
    private static readonly string[] CameraHealthTriggers =
    [
        CameraStreamDown,
        CameraStreamDownEnded,
        CameraStreamFlapping,
        CameraStreamFlappingEnded,
        RecordingDegraded,
        RecordingDegradedEnded,
        RecordingGaps,
        RecordingGapsEnded,
    ];

    private static readonly string[] ProfileTKinds =
    [
        CameraEventKinds.Motion,
        CameraEventKinds.Tamper,
        CameraEventKinds.AudioAlarm,
        CameraEventKinds.IoInput,
    ];

    private static readonly string[] ProfileMKinds =
    [
        CameraEventKinds.Person,
        CameraEventKinds.Vehicle,
        CameraEventKinds.Face,
        CameraEventKinds.Plate,
        CameraEventKinds.LineCross,
        CameraEventKinds.Intrusion,
    ];

    private static readonly HashSet<string> CameraEventTriggers = new(
        ProfileTKinds.Select(kind => Join(CameraEventSources.ProfileT, kind))
            .Concat(ProfileMKinds.Select(kind => Join(CameraEventSources.ProfileM, kind)))
            .Concat(DetectorLabels.All.Select(label => Join(AnalysisSources.ServerAnalytics, label))),
        StringComparer.Ordinal);

    /// <summary>
    /// Every trigger, in the order the matrix lists them: the box, then Profile T in its listed order, then Profile M, then our detector's alerts by
    /// label (<c>server_analytics.person</c>: rows of their own, never pooled with the camera's person).
    /// </summary>
    public static IReadOnlyList<string> All { get; } =
    [
        CameraOffline,
        CameraOnline,
        RecorderUnreachable,
        BullseyeOffline,
        StorageProblem,
        .. CameraHealthTriggers,
        CamerasDownTogether,
        CamerasDownTogetherEnded,
        ModeChanged,
        UpdateEnded,
        AccessTokenExpiring,
        .. ProfileTKinds.Select(kind => Join(CameraEventSources.ProfileT, kind)),
        .. ProfileMKinds.Select(kind => Join(CameraEventSources.ProfileM, kind)),
        .. DetectorLabels.All.Select(label => Join(AnalysisSources.ServerAnalytics, label)),
    ];

    /// <summary>The group of the alert rules' rows.</summary>
    public const string AlertRulesGroup = "alert_rules";

    /// <summary>The group of the list matches' notices.</summary>
    public const string ListMatchesGroup = "list_matches";

    /// <summary>
    /// The start of a list match's trigger, <c>list_match.&lt;list id&gt;</c>: a read on a module's list, told through a filter
    /// with that list's <c>list_match</c> condition.
    /// </summary>
    public const string ListMatchPrefix = Filters.ListMatchCondition.Name + ".";

    /// <summary>
    /// True for a trigger about one camera: the first two, a camera's health problems and their recoveries, every camera-event trigger,
    /// every alert rule's row and every list match.
    /// </summary>
    public static bool IsAboutACamera(string trigger) =>
        trigger is CameraOffline or CameraOnline || IsCameraHealth(trigger) || CameraEventTriggers.Contains(trigger) || IsAlertRule(trigger) || IsListMatch(trigger);

    /// <summary>True for one camera's health problem or its recovery (<c>camera_stream_down</c> and the rest; not a camera offline).</summary>
    public static bool IsCameraHealth(string trigger) => Array.IndexOf(CameraHealthTriggers, trigger) >= 0;

    /// <summary>True for a list match's trigger, <c>list_match.&lt;list id&gt;</c>.</summary>
    public static bool IsListMatch(string? trigger) =>
        trigger is not null && trigger.Length > ListMatchPrefix.Length && trigger.StartsWith(ListMatchPrefix, StringComparison.Ordinal);

    /// <summary>The trigger of a match of the list of this id.</summary>
    public static string ForListMatch(string listId)
    {
        ArgumentException.ThrowIfNullOrEmpty(listId);
        return ListMatchPrefix + listId;
    }

    /// <summary>The id of the list a list match's trigger is of; null for any other trigger.</summary>
    public static string? ListOf(string trigger) => IsListMatch(trigger) ? trigger[ListMatchPrefix.Length..] : null;

    /// <summary>True for an alert rule's row, <c>alert_rule.&lt;id&gt;</c>.</summary>
    public static bool IsAlertRule(string? trigger) =>
        trigger is not null && trigger.Length > Alerts.AlertRule.TriggerPrefix.Length && trigger.StartsWith(Alerts.AlertRule.TriggerPrefix, StringComparison.Ordinal);

    /// <summary>The row of the alert rule of this id.</summary>
    public static string ForAlertRule(string ruleId) => Alerts.AlertRule.TriggerPrefix + ruleId;

    /// <summary>The id of the alert rule a row is of; null for any other row.</summary>
    public static string? AlertRuleOf(string trigger) => IsAlertRule(trigger) ? trigger[Alerts.AlertRule.TriggerPrefix.Length..] : null;

    /// <summary>True for a camera-event trigger, <c>&lt;source&gt;.&lt;kind&gt;</c>, our detector's alerts included.</summary>
    public static bool IsCameraEvent(string trigger) => CameraEventTriggers.Contains(trigger);

    /// <summary>True for the camera's tamper (covered, moved or blurred), <c>onvif_profile_t.tamper</c>.</summary>
    public static bool IsTamper(string trigger) => trigger == Join(CameraEventSources.ProfileT, CameraEventKinds.Tamper);

    /// <summary>
    /// True for a trigger the break between pushes about one camera holds (<c>notifications.break_time</c>): every camera event, our
    /// detector's alerts included, except tamper. The box's own notices (a camera offline, storage, the recorder) are never held, nor is a
    /// list match, which its list's own cooldown holds.
    /// </summary>
    public static bool IsHeldByTheBreak(string trigger) => (IsCameraEvent(trigger) || IsAlertRule(trigger)) && !IsTamper(trigger);

    /// <summary>
    /// True for an alert of our detector: an alert rule's row, or the detector's own row of an event alerted before the rules,
    /// <c>server_analytics.&lt;label&gt;</c>. Made by the alert rules, never by a camera.
    /// </summary>
    public static bool IsDetectorAlert(string trigger) =>
        IsAlertRule(trigger) || CameraEventTriggers.Contains(trigger) && trigger.StartsWith(AnalysisSources.ServerAnalytics + ".", StringComparison.Ordinal);

    /// <summary>
    /// The group a trigger is listed under: <c>system</c>, <c>cameras</c>, or the event source (<c>onvif_profile_t</c>, <c>onvif_profile_m</c>,
    /// <c>server_analytics</c>).
    /// </summary>
    public static string GroupOf(string trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        if (IsAlertRule(trigger))
        {
            return AlertRulesGroup;
        }

        if (IsListMatch(trigger))
        {
            return ListMatchesGroup;
        }

        if (IsDetectorAlert(trigger))
        {
            return AnalysisSources.ServerAnalytics;
        }

        if (trigger.StartsWith(CameraEventSources.ProfileT + ".", StringComparison.Ordinal))
        {
            return CameraEventSources.ProfileT;
        }

        if (trigger.StartsWith(CameraEventSources.ProfileM + ".", StringComparison.Ordinal))
        {
            return CameraEventSources.ProfileM;
        }

        return trigger is CameraOffline or CameraOnline || IsCameraHealth(trigger) ? CamerasGroup : SystemGroup;
    }

    /// <summary>The trigger of a camera event of <paramref name="source"/> and <paramref name="kind"/> (<c>onvif_profile_t.motion</c>), or null when no row exists for the pair (another source, a vendor kind).</summary>
    public static string? ForCameraEvent(string? source, string? kind)
    {
        if (source is null || kind is null)
        {
            return null;
        }

        string trigger = Join(source, kind);
        return CameraEventTriggers.Contains(trigger) ? trigger : null;
    }

    private static string Join(string source, string kind) => source + "." + kind;
}

/// <summary>One row of a user's matrix: whether the trigger is sent by push, and by e-mail.</summary>
public sealed record RuleSetting(string Trigger, bool Push, bool Email);

/// <summary>Which events become notices, what the matrix starts as, and who may be told.</summary>
public static class NotificationRules
{
    /// <summary>
    /// The matrix a user has until they change it. Admins: a camera offline by push and e-mail, back online by push,
    /// the recorder not answering and storage by push and e-mail. Everyone else: a camera offline by push. One row per trigger.
    /// The other health problems are for admins only: the errors (a stream down, cameras down together) by push and e-mail, the other
    /// warnings that lose or risk footage by push. A camera recording its sub stream only keeps recording, at less detail, and a camera's own recovery is
    /// no news but from offline: those stay in Events and the health panel. Cameras back together are pushed; nothing for anyone else.
    /// An access token about to expire is no fault and there are days to act: a push to admins, no e-mail.
    /// </summary>
    public static IReadOnlyList<RuleSetting> Defaults(bool isAdmin) =>
    [
        new(NotificationTriggers.CameraOffline, Push: true, Email: isAdmin),
        new(NotificationTriggers.CameraOnline, Push: isAdmin, Email: false),
        new(NotificationTriggers.RecorderUnreachable, Push: isAdmin, Email: isAdmin),
        new(NotificationTriggers.BullseyeOffline, Push: isAdmin, Email: isAdmin),
        new(NotificationTriggers.StorageProblem, Push: isAdmin, Email: isAdmin),
        new(NotificationTriggers.CameraStreamDown, Push: isAdmin, Email: isAdmin),
        new(NotificationTriggers.CameraStreamDownEnded, Push: false, Email: false),
        new(NotificationTriggers.CameraStreamFlapping, Push: isAdmin, Email: false),
        new(NotificationTriggers.CameraStreamFlappingEnded, Push: false, Email: false),
        new(NotificationTriggers.RecordingDegraded, Push: false, Email: false),
        new(NotificationTriggers.RecordingDegradedEnded, Push: false, Email: false),
        new(NotificationTriggers.RecordingGaps, Push: isAdmin, Email: false),
        new(NotificationTriggers.RecordingGapsEnded, Push: false, Email: false),
        new(NotificationTriggers.CamerasDownTogether, Push: isAdmin, Email: isAdmin),
        new(NotificationTriggers.CamerasDownTogetherEnded, Push: isAdmin, Email: false),
        new(NotificationTriggers.ModeChanged, Push: false, Email: false),
        new(NotificationTriggers.UpdateEnded, Push: isAdmin, Email: isAdmin),
        new(NotificationTriggers.AccessTokenExpiring, Push: isAdmin, Email: false),
        .. NotificationTriggers.All.Where(NotificationTriggers.IsCameraEvent).Select(trigger => new RuleSetting(trigger, Push: CameraEventPushByDefault(trigger), Email: false)),
    ];

    // Tamper and every Profile M kind push by default; plain motion, loud sounds and wired inputs are off. Our detector's alerts
    // push too: each one comes from a zone, a label and a schedule the user chose.
    private static bool CameraEventPushByDefault(string trigger) =>
        NotificationTriggers.IsTamper(trigger)
        || NotificationTriggers.GroupOf(trigger) == CameraEventSources.ProfileM
        || NotificationTriggers.IsDetectorAlert(trigger);

    /// <summary>
    /// A health problem gives what <see cref="HealthTriggerOf"/> says (<c>camera_offline</c> once told, <c>camera_online</c> as it ends);
    /// <c>recorder_unreachable</c> Started gives its own name unless it is quiet (a planned restart of our own processes); <c>storage_problem</c> and <c>access_token_expiring</c> Started give their own names; <c>bullseye_offline</c> Ended gives its own unless the
    /// outage is quiet or planned (a clean stop or an update); a camera event's start gives its <c>&lt;source&gt;.&lt;kind&gt;</c> row. A <c>server_analytics</c> event gives its alert rule's
    /// row, <c>alert_rule.&lt;id&gt;</c>, only on the update that brings the rule's match (<see cref="AlertData.Match"/> among <see cref="EventChange.NewFacts"/>). Anything else (another update,
    /// another source, an event about a camera that names none, an old <c>server_analytics</c> event whose alert names no rule) gives null. Whether a camera event may alert on its camera is
    /// <see cref="CameraEventGate"/>'s, asked by the dispatcher, which knows the camera's settings.
    /// </summary>
    public static string? TriggerOf(EventChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        BoxEvent e = change.Event;
        if (e.Source == AnalysisSources.ServerAnalytics)
        {
            // Our detector's events notify only through the alert rules: each update that brings a push-on rule's match. An
            // event alerted before the rules existed holds only its zone's alert: it is read, never told.
            return e.Data.TryGetValue(AlertData.Rule, out string? rule) && change.Phase == EventPhase.Updated && e.CameraId is not null
                && rule.Length > 0 && change.NewFacts.Contains(AlertData.Match)
                ? NotificationTriggers.ForAlertRule(rule)
                : null;
        }

        if (CameraEventSources.IsKnown(e.Source))
        {
            // A camera event is a trigger once, at its start; an update or the end is not told again.
            return change.Phase == EventPhase.Started && e.CameraId is not null ? NotificationTriggers.ForCameraEvent(e.Source, e.Kind) : null;
        }

        if (e.Source != EventSources.System)
        {
            return null;
        }

        if (SystemEventKinds.Health.Contains(e.Kind))
        {
            return HealthTriggerOf(change);
        }

        return (e.Kind, change.Phase) switch
        {
            (SystemEventKinds.RecorderUnreachable, EventPhase.Started) when e.Data.GetValueOrDefault(OutageData.Quiet) != "true" => NotificationTriggers.RecorderUnreachable,
            (SystemEventKinds.StorageProblem, EventPhase.Started) => NotificationTriggers.StorageProblem,
            (SystemEventKinds.ModeChanged, EventPhase.Started) => NotificationTriggers.ModeChanged,
            (SystemEventKinds.UpdateEnded, EventPhase.Started) => NotificationTriggers.UpdateEnded,
            (SystemEventKinds.AccessTokenExpiring, EventPhase.Started) => NotificationTriggers.AccessTokenExpiring,
            // Only an outage nobody planned is told: a stop or an update is recorded in Events, never pushed.
            (SystemEventKinds.BullseyeOffline, EventPhase.Ended) when e.Data.GetValueOrDefault(OutageData.Quiet) != "true" && !IsPlanned(e) => NotificationTriggers.BullseyeOffline,
            _ => null,
        };
    }

    /// <summary>
    /// The trigger of a change of a health problem.
    /// <list type="bullet">
    /// <item><b>A camera's problem</b> is told once, on the update that marks it told (<see cref="HealthData.Told"/> <c>true</c>, which the health
    /// pass sets once the group window has passed with no group), never at its start. One folded into a group (<see cref="HealthData.Group"/>)
    /// is not told, unless the group ended while it still held (<see cref="HealthData.AfterGroup"/>). An event older than the health rules
    /// (<see cref="HealthData.Before"/>) is never told again.</item>
    /// <item><b>Its recovery</b> is told as it ends, when it was told and ended by recovering: not one that ended because nothing was expected
    /// of the camera any more, or because a wider problem took its place (<see cref="HealthData.EndedBecause"/>).</item>
    /// <item><b>Cameras down together</b> is told at its start and at its end.</item>
    /// </list>
    /// </summary>
    private static string? HealthTriggerOf(EventChange change)
    {
        BoxEvent e = change.Event;
        if (e.Kind == SystemEventKinds.CamerasDownTogether)
        {
            return change.Phase switch
            {
                EventPhase.Started => NotificationTriggers.CamerasDownTogether,
                EventPhase.Ended when !e.Data.ContainsKey(HealthData.EndedBecause) => NotificationTriggers.CamerasDownTogetherEnded,
                _ => null,
            };
        }

        if (e.CameraId is null || HealthTriggersOf(e.Kind) is not { } triggers)
        {
            return null;
        }

        string told = e.Data.GetValueOrDefault(HealthData.Told) ?? string.Empty;
        bool grouped = e.Data.GetValueOrDefault(HealthData.Group) is { Length: > 0 };
        return change.Phase switch
        {
            EventPhase.Updated when change.NewFacts.Contains(HealthData.Told)
                && (told == HealthData.AfterGroup || (told == HealthData.Yes && !grouped)) => triggers.Open,
            EventPhase.Ended when told.Length > 0 && !e.Data.ContainsKey(HealthData.EndedBecause) => triggers.Recovery,
            _ => null,
        };
    }

    /// <summary>The open and recovery triggers of a camera's health kind; null for any other kind.</summary>
    private static (string Open, string Recovery)? HealthTriggersOf(string kind) => kind switch
    {
        SystemEventKinds.CameraOffline => (NotificationTriggers.CameraOffline, NotificationTriggers.CameraOnline),
        SystemEventKinds.CameraStreamDown => (NotificationTriggers.CameraStreamDown, NotificationTriggers.CameraStreamDownEnded),
        SystemEventKinds.CameraStreamFlapping => (NotificationTriggers.CameraStreamFlapping, NotificationTriggers.CameraStreamFlappingEnded),
        SystemEventKinds.RecordingDegraded => (NotificationTriggers.RecordingDegraded, NotificationTriggers.RecordingDegradedEnded),
        SystemEventKinds.RecordingGaps => (NotificationTriggers.RecordingGaps, NotificationTriggers.RecordingGapsEnded),
        _ => null,
    };

    /// <summary>True for an outage someone chose: a clean stop or an update. A reason this release does not know is not planned.</summary>
    private static bool IsPlanned(BoxEvent outage) =>
        outage.Data.GetValueOrDefault(OutageData.Reason) is OutageData.Stopped or OutageData.Updated;

    /// <summary>
    /// Whether the trigger has a row in the user's matrix: the camera triggers (offline, online and
    /// every camera-event row) and the recorder not answering are listed for everyone, the rest for admins.
    /// </summary>
    public static bool IsListedFor(bool isAdmin, string trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        return NotificationTriggers.IsAboutACamera(trigger)
            || trigger is NotificationTriggers.RecorderUnreachable or NotificationTriggers.BullseyeOffline or NotificationTriggers.ModeChanged
            || isAdmin;
    }

    /// <summary>
    /// A camera trigger: the user may see events of the camera (<see cref="AccessAction.ViewEvents"/>: Live, and the camera in
    /// their view scope). The recorder not answering: everyone, because their live view stops too. Every other trigger about the
    /// whole box: admins. Nothing else reaches anyone.
    /// </summary>
    public static bool MayReceive(User user, string trigger, string? cameraId)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(trigger);
        if (NotificationTriggers.IsAboutACamera(trigger))
        {
            return cameraId is not null && AccessControl.Decide(new Principal(user), AccessAction.ViewEvents, cameraId).Allowed;
        }

        return trigger switch
        {
            NotificationTriggers.RecorderUnreachable or NotificationTriggers.BullseyeOffline or NotificationTriggers.ModeChanged => true,
            NotificationTriggers.StorageProblem or NotificationTriggers.CamerasDownTogether or NotificationTriggers.CamerasDownTogetherEnded
                or NotificationTriggers.UpdateEnded
                or NotificationTriggers.AccessTokenExpiring => user.Role == Role.Admin,
            _ => false,
        };
    }
}

/// <summary>What <see cref="NoticeCoalescer.Offer"/> decided.</summary>
/// <param name="Send">True to send a notice now.</param>
/// <param name="Folded">How many held notices this one stands for; 0 when none.</param>
/// <param name="Summarise">True once an hour, when the user's hourly cap first holds a notice back: send one summary in its place.</param>
/// <param name="HeldOverCap">On a send: how many notices the cap held back since the last one that went; for the log.</param>
/// <param name="HeldInBreak">On a send: how many notices about the same camera, of any trigger, the break held since the last push about it.</param>
/// <param name="HeldBy">On a hold: what held it; <see cref="HoldReason.None"/> on a send.</param>
/// <param name="LastSent">On a hold by a break or the window: when the push that started it went; null otherwise.</param>
public readonly record struct CoalesceDecision(
    bool Send, int Folded, bool Summarise = false, int HeldOverCap = 0, int HeldInBreak = 0, HoldReason HeldBy = HoldReason.None, DateTimeOffset? LastSent = null);

/// <summary>What made <see cref="NoticeCoalescer"/> hold a notice back.</summary>
public enum HoldReason
{
    /// <summary>Not held.</summary>
    None,

    /// <summary>The camera's break between pushes (<c>notifications.break_time</c>).</summary>
    Break,

    /// <summary>A break of the notice's own: its subscription's break, or an alert rule's cooldown.</summary>
    OwnBreak,

    /// <summary>One notice per user, trigger and camera in <see cref="NoticeCoalescer.Window"/>.</summary>
    Window,

    /// <summary>The user's <see cref="NoticeCoalescer.MaxPerHour"/> notices in an hour.</summary>
    HourlyCap,
}

/// <summary>
/// Keeps a user's phone from buzzing for every flap. Per (user, trigger, camera) at most one notice in
/// <see cref="Window"/>; what comes between is counted into the next. Over all of a user's notices, at most
/// <see cref="MaxPerHour"/> in an hour, so that many cameras failing at once cannot bury one person.
/// Held notices are not queued: they are only counted. In memory: a restart starts fresh, and the delivery log (not this)
/// is what stops a change being sent twice. Safe from several threads.
/// <para>
/// Checked before both: the break between pushes about one camera (<c>notifications.break_time</c>). After a notice about a camera goes
/// to a user, no notice of a trigger <see cref="NotificationTriggers.IsHeldByTheBreak"/> about that camera goes to them until the break
/// ends, whatever its trigger; those held are counted into the next that goes (<see cref="CoalesceDecision.HeldInBreak"/>). A notice the
/// break holds is not counted again by the window or the cap. Triggers the break never holds neither start it nor carry its count.
/// A held count waits in memory until the next push about that camera goes to the user, or until a restart, which forgets it.
/// </para>
/// <para>
/// A critical notice (critical always goes) is held by none of them: not the break, the window nor the cap. It carries and
/// clears what the break and the window held, so nothing held is lost, but it neither starts the break nor the window nor counts towards the
/// cap: the normal and important notices after it go exactly as they would have without it.
/// </para>
/// <para>
/// A list match is held by neither the break nor the window: its list's own cooldown, per list, identity and camera, holds it before
/// the coalescer is asked, so two cars of one list a minute apart are two pushes. It counts towards the hourly cap with the camera events.
/// </para>
/// <para>
/// A notice about someone or something its filter names has the camera's break and the window to itself, per user, camera and the one it is
/// about: the person or the car asked for by name is not hidden by what else moved there, nor by another one named a minute before.
/// </para>
/// </summary>
public sealed class NoticeCoalescer
{
    /// <summary>
    /// The longest break a camera may have, the validator's own limit; a break slot older than this with nothing held is forgotten, so
    /// raising the limit can never make the sweep forget a break that is still running.
    /// </summary>
    public static TimeSpan LongestBreak => Settings.SettingLimits.MaxNotificationBreak;

    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    /// <summary>The most notices one user is sent in an hour. Camera events count in a bucket of their own and every other trigger in another, so a busy scene cannot hold back a camera offline.</summary>
    public const int MaxPerHour = 60;

    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    private readonly Lock _gate = new();
    private readonly Dictionary<(string User, string Trigger, string Camera), Slot> _slots = [];
    private readonly Dictionary<(string User, string Camera), Slot> _breaks = [];
    private readonly Dictionary<string, Queue<DateTimeOffset>> _sentByUser = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CapState> _caps = new(StringComparer.Ordinal);
    private DateTimeOffset _lastSweep;

    /// <param name="userId">The user the notice is for.</param>
    /// <param name="trigger">One of <see cref="NotificationTriggers"/>.</param>
    /// <param name="cameraId">The camera the notice is about; null for the box's own.</param>
    /// <param name="now">The time of the offer.</param>
    /// <param name="breakTime">The camera's break between pushes; zero (the default) is no break.</param>
    /// <returns>Send with the numbers folded into it, or Hold.</returns>
    /// <param name="breakScope">Null for the camera's break; an alert rule's id for that rule's own cooldown, a break of its own per user,
    /// camera and rule.</param>
    /// <param name="critical">True for a critical notice: always sent, carrying what was held, and leaving the break, the window and the cap as
    /// they were.</param>
    /// <param name="about">The known person or thing the filter names and the notice is about; null for a notice of the camera's events.</param>
    /// <param name="pass">What was seen, when several of a user's filters may each offer a notice of it: held by one break or window it counts
    /// once however many offer it, and not at all once one of them tells the user. Null for a notice that stands alone.</param>
    public CoalesceDecision Offer(
        string userId, string trigger, string? cameraId, DateTimeOffset now, TimeSpan breakTime = default, string? breakScope = null, bool critical = false,
        string? about = null, string? pass = null)
    {
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(trigger);
        lock (_gate)
        {
            Sweep(now);

            // The break first: it holds across triggers, and what it holds is the window's and the cap's to count no more.
            Slot? pause = null;
            if (cameraId is not null && NotificationTriggers.IsHeldByTheBreak(trigger))
            {
                string breakKey = (breakScope ?? about) is { } own ? cameraId + "\u0001" + own : cameraId;
                if (!_breaks.TryGetValue((userId, breakKey), out pause))
                {
                    pause = new Slot();
                    _breaks[(userId, breakKey)] = pause;
                }

                if (!critical && breakTime > TimeSpan.Zero && pause.LastSent is { } started && now - started < breakTime && now >= started)
                {
                    pause.Hold(pass);
                    return new CoalesceDecision(false, 0, HeldBy: breakScope is null ? HoldReason.Break : HoldReason.OwnBreak, LastSent: started);
                }
            }

            (string, string, string) key = (userId, about is null ? trigger : trigger + "\u0001" + about, cameraId ?? string.Empty);
            if (!_slots.TryGetValue(key, out Slot? slot))
            {
                slot = new Slot();
                _slots[key] = slot;
            }

            string bucket = userId + (NotificationTriggers.IsCameraEvent(trigger) || NotificationTriggers.IsAlertRule(trigger) || NotificationTriggers.IsListMatch(trigger)
                ? "\u0001events" : "\u0001box");
            Queue<DateTimeOffset> sent = SentBy(bucket);
            while (sent.Count > 0 && now - sent.Peek() >= Hour)
            {
                sent.Dequeue();
            }

            if (critical)
            {
                ToldOf(userId, pass);

                // Critical always goes: it takes what the break and the window held into its text, and starts neither of them.
                int carried = slot.Held;
                slot.Held = 0;
                int carriedInBreak = 0;
                if (pause is not null)
                {
                    carriedInBreak = pause.Held;
                    pause.Held = 0;
                }

                return new CoalesceDecision(true, carried, HeldInBreak: carriedInBreak);
            }

            bool windowOpen = NotificationTriggers.IsListMatch(trigger) || slot.LastSent is not { } last || now - last >= Window || now < last;
            if (!windowOpen)
            {
                slot.Hold(pass);
                return new CoalesceDecision(false, 0, HeldBy: HoldReason.Window, LastSent: slot.LastSent);
            }

            if (sent.Count >= MaxPerHour)
            {
                // Over the cap: the notice is held, and the first one held in an hour asks for a summary to be sent in its place.
                slot.Hold(pass);
                if (!_caps.TryGetValue(bucket, out CapState? cap))
                {
                    cap = new CapState();
                    _caps[bucket] = cap;
                }

                cap.Held++;
                bool summarise = cap.SummaryAt is not { } at || now - at >= Hour || now < at;
                if (summarise)
                {
                    cap.SummaryAt = now;
                }

                return new CoalesceDecision(false, 0, summarise, HeldBy: HoldReason.HourlyCap);
            }

            ToldOf(userId, pass);
            int folded = slot.Held;
            slot.Held = 0;
            slot.LastSent = now;
            sent.Enqueue(now);
            int overCap = 0;
            if (_caps.TryGetValue(bucket, out CapState? state))
            {
                overCap = state.Held;
                state.Held = 0;
            }

            // Only a notice that goes starts the break, and it carries what the last break held.
            int heldInBreak = 0;
            if (pause is not null)
            {
                heldInBreak = pause.Held;
                pause.Held = 0;
                pause.LastSent = now;
            }

            return new CoalesceDecision(true, folded, false, overCap, heldInBreak);
        }
    }

    // The user is told of this pass now: what held it for another of their filters did not keep it from them.
    private void ToldOf(string userId, string? pass)
    {
        if (pass is null)
        {
            return;
        }

        foreach (Slot slot in _slots.Where(pair => pair.Key.User == userId).Select(pair => pair.Value)
            .Concat(_breaks.Where(pair => pair.Key.User == userId).Select(pair => pair.Value)))
        {
            slot.Told(pass);
        }
    }

    private Queue<DateTimeOffset> SentBy(string userId)
    {
        if (!_sentByUser.TryGetValue(userId, out Queue<DateTimeOffset>? sent))
        {
            sent = new Queue<DateTimeOffset>();
            _sentByUser[userId] = sent;
        }

        return sent;
    }

    // Slots that have nothing held and whose window has passed carry no information; forgetting them bounds the memory.
    private void Sweep(DateTimeOffset now)
    {
        if (now - _lastSweep < Hour && now >= _lastSweep)
        {
            return;
        }

        _lastSweep = now;
        foreach ((string, string, string) key in _slots.Where(pair => pair.Value.Held == 0 && pair.Value.LastSent is { } last && now - last >= Window).Select(pair => pair.Key).ToList())
        {
            _slots.Remove(key);
        }

        foreach ((string, string) key in _breaks.Where(pair => pair.Value.Held == 0 && (pair.Value.LastSent is not { } last || now - last >= LongestBreak)).Select(pair => pair.Key).ToList())
        {
            _breaks.Remove(key);
        }

        foreach (string user in _sentByUser.Where(pair => pair.Value.Count == 0 || now - pair.Value.Peek() >= Hour && now - pair.Value.Last() >= Hour).Select(pair => pair.Key).ToList())
        {
            _sentByUser.Remove(user);
        }
    }

    private sealed class CapState
    {
        public DateTimeOffset? SummaryAt { get; set; }

        public int Held { get; set; }
    }

    private sealed class Slot
    {
        public DateTimeOffset? LastSent { get; set; }

        public int Held { get; set; }

        private string? LastPass { get; set; }

        /// <summary>Counts a held notice, a pass it counted last already not again.</summary>
        public void Hold(string? pass)
        {
            if (pass is null || pass != LastPass)
            {
                Held++;
                LastPass = pass;
            }
        }

        /// <summary>Takes back the count of a pass the user was told of after all.</summary>
        public void Told(string pass)
        {
            if (pass == LastPass)
            {
                Held = Math.Max(0, Held - 1);
                LastPass = null;
            }
        }
    }
}
