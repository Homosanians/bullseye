using System.Security.Cryptography;
using System.Text;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;

namespace Bullseye.Control.Domain.Notifications;

/// <summary>
/// How loud a notice is: the user picks it for their own subscription; an admin's urgency rule sets where it starts. Critical
/// sounds through silent mode only where the platform allows it, and goes out as important elsewhere (<see cref="NoticeLevels.ForChannel"/>).
/// </summary>
public enum NoticeLevel
{
    Normal,
    Important,
    Critical,
}

/// <summary>Whether the user may leave a subscription an admin set: may leave by default; the enterprise package adds mandatory.</summary>
public enum SubscriptionPolicy
{
    MayLeave,
    Mandatory,
}

/// <summary>Who set a subscription: the user for themselves, or an admin for them.</summary>
public static class SubscriptionSetBy
{
    public const string Self = "self";
    public const string Admin = "admin";
}

/// <summary>
/// One user's "notify me about this filter": a record of its own pointing at a filter. Its channels, its level, the break
/// between its notices (null: the camera's break, <c>notifications.break_time</c>), who set it and whether they may leave it, and until when it
/// is paused. <see cref="QuietHours"/> is deprecated: the user's delivery settings (<see cref="DeliverySettings"/>) hold the quiet hours now,
/// taken over once by <c>QuietHoursMigration</c>; it is kept only as stored, read by nothing that sends. There is no "only while armed": Armed was removed.
/// </summary>
public sealed record Subscription(
    string Id,
    string UserId,
    string FilterId,
    IReadOnlyList<string> Channels,
    NoticeLevel Level,
    TimeSpan? Break,
    WeekSchedule? QuietHours,
    string SetBy,
    string? SetByUserId,
    SubscriptionPolicy Policy,
    DateTimeOffset? PausedUntil)
{
    /// <summary>
    /// True when the subscription goes by the channels its user's Settings give its level; false when its
    /// <see cref="Channels"/> are a visible override of its own.
    /// </summary>
    public bool FollowsLevel { get; init; }

    /// <summary>
    /// The user's own nudge of the filter's urgency: 0 follows the filter, +1 one level louder, -1 one level quieter; ±2 only as
    /// <c>UrgencyMigration</c> kept a level that differed by two. Null: written before urgency moved to the filter (or by a route of the old rules before
    /// the migration), so <see cref="Level"/> is the level it goes at, as before. Read through <see cref="Urgencies.LevelOf"/>.
    /// </summary>
    public int? Nudge { get; init; }

    /// <summary>True when <see cref="Nudge"/> is the one <c>UrgencyMigration</c> kept from a level of before, not the user's own choice.</summary>
    public bool NudgeKept { get; init; }

    /// <summary>
    /// Not stored: set by <see cref="Urgencies.Effective"/> when the filter is critical and the user's own nudge made it quieter. The
    /// notice goes by the quieter level's channels, but keeps the critical guarantee (never held or paused); a level with no channel sends nothing.
    /// </summary>
    public bool Guaranteed { get; init; }

    /// <summary>The channels the old routes know: what <see cref="Resolved"/> reads a following subscription's level by.</summary>
    public static IReadOnlyList<string> MatrixChannels { get; } = ["push", "email"];

    /// <summary>
    /// The channels it goes by: its own (an override), or, while it follows its level, the channels the user's settings give that level.
    /// A following subscription's stored channels are not data: only this reads it.
    /// </summary>
    public IReadOnlyList<string> Resolved(DeliverySettings settings, IEnumerable<string>? channels = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return FollowsLevel ? [.. (channels ?? MatrixChannels).Where(channel => settings.Delivers(Level, channel))] : Channels;
    }

    /// <summary>True when the subscription's own channels (its override) hold this channel.</summary>
    public bool On(string channel) => Channels.Contains(channel, StringComparer.Ordinal);

    /// <summary>True while the user's pause lasts.</summary>
    public bool Paused(DateTimeOffset now) => PausedUntil is { } until && now < until;

    /// <summary>
    /// Whether its user may leave it: always when they set it themselves; one an admin set, while its policy is "may leave" (mandatory exists in
    /// the model, and no route sets it yet).
    /// </summary>
    public bool MayLeave => SetBy == SubscriptionSetBy.Self || Policy == SubscriptionPolicy.MayLeave;
}

/// <summary>The levels' names as stored, and how each channel carries them.</summary>
public static class NoticeLevels
{
    /// <summary>The channels that have a critical mode of their own. Web push and e-mail have none; the native app (later) will.</summary>
    public static IReadOnlySet<string> WithCritical { get; } = new HashSet<string>(StringComparer.Ordinal);

    public static string Name(NoticeLevel level) => level switch
    {
        NoticeLevel.Important => "important",
        NoticeLevel.Critical => "critical",
        _ => "normal",
    };

    public static NoticeLevel? Parse(string? text) => text switch
    {
        "normal" => NoticeLevel.Normal,
        "important" => NoticeLevel.Important,
        "critical" => NoticeLevel.Critical,
        _ => null,
    };

    /// <summary>The level a channel sends: critical goes out as important where the channel has no critical mode.</summary>
    public static NoticeLevel ForChannel(NoticeLevel level, string channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return level == NoticeLevel.Critical && !WithCritical.Contains(channel) ? NoticeLevel.Important : level;
    }

    /// <summary>The level a migrated alert rule's subscriptions start at: a critical rule's (the old urgent) are important.</summary>
    public static NoticeLevel ForRule(NoticeLevel urgency) => urgency == NoticeLevel.Critical ? NoticeLevel.Important : NoticeLevel.Normal;
}

/// <summary>One urgency scale: the filter's urgency, moved by each user's nudge, is the level a notice goes at. Pure.</summary>
public static class Urgencies
{
    /// <summary>The largest nudge stored: two levels, kept only by the migration so that no one's delivery changed.</summary>
    public const int MaxNudge = 2;

    /// <summary>The filter's urgency moved by <paramref name="nudge"/>, within normal and critical.</summary>
    public static NoticeLevel Nudged(NoticeLevel urgency, int nudge) =>
        (NoticeLevel)Math.Clamp((int)urgency + nudge, (int)NoticeLevel.Normal, (int)NoticeLevel.Critical);

    /// <summary>The level a subscription's notice goes at: the filter's urgency with its nudge; its own stored level while it has none (one written before urgency moved to the filter).</summary>
    public static NoticeLevel LevelOf(Subscription subscription, NoticeLevel urgency)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        return subscription.Nudge is { } nudge ? Nudged(urgency, nudge) : subscription.Level;
    }

    /// <summary>The nudge that keeps <paramref name="level"/> under a filter at <paramref name="urgency"/>: what the migration and an old client's level write.</summary>
    public static int NudgeFor(NoticeLevel level, NoticeLevel urgency) => (int)level - (int)urgency;

    /// <summary>
    /// The subscription as it goes now: its <see cref="Subscription.Level"/> the level of <see cref="LevelOf"/>, and
    /// <see cref="Subscription.Guaranteed"/> when a critical filter's guarantee holds below critical: the user's own quieter nudge lowers
    /// the channels, never the guarantee (owner to confirm). A nudge the migration kept goes as its level went before.
    /// </summary>
    public static Subscription Effective(Subscription subscription, NoticeLevel urgency)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        NoticeLevel level = LevelOf(subscription, urgency);
        bool guaranteed = urgency == NoticeLevel.Critical && level != NoticeLevel.Critical && subscription.Nudge is not null && !subscription.NudgeKept;
        return level == subscription.Level && guaranteed == subscription.Guaranteed ? subscription : subscription with { Level = level, Guaranteed = guaranteed };
    }

    /// <summary>The level whose rules of time a notice follows (quiet hours, pause, the guarantee): critical while guaranteed.</summary>
    public static NoticeLevel TimingLevel(Subscription subscription, NoticeLevel level)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        return subscription.Guaranteed ? NoticeLevel.Critical : level;
    }
}

/// <summary>
/// The system filters: built-in filters over the box's own notices, one per row of today's matrix, so that every notice has a
/// filter to subscribe to. Their <c>built_in</c> is <c>system:&lt;trigger&gt;</c>: the five system notices (a camera offline and back online, the
/// recorder not answering, Bullseye offline, storage), and each camera event's own row (never pooled). A system filter notifies at
/// the change its trigger names (<see cref="NotificationRules.TriggerOf"/>: a camera back online is the end of its offline event); its
/// conditions are what it shows as a list. Their ids are made of the trigger, so every box names them alike. Pure.
/// </summary>
public static class SystemFilters
{
    /// <summary>
    /// Every system filter's trigger, in the matrix's order, but our detector's rows (<c>server_analytics.&lt;label&gt;</c>): every alert of
    /// the detector names its rule and is told through the rule's filter, so a filter of those rows could never fire.
    /// </summary>
    public static IReadOnlyList<string> Triggers { get; } = [.. NotificationTriggers.All.Where(trigger => !IsDetectorRow(trigger))];

    /// <summary>True for a retired system filter's <c>built_in</c>, <c>system:server_analytics.&lt;label&gt;</c>: never made again, removed at start.</summary>
    public static bool IsRetired(string? builtIn) => TriggerOf(builtIn) is { } trigger && IsDetectorRow(trigger);

    private static bool IsDetectorRow(string trigger) => trigger.StartsWith(AnalysisSources.ServerAnalytics + ".", StringComparison.Ordinal);

    public static string BuiltInOf(string trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        return BuiltInFilters.SystemPrefix + trigger;
    }

    /// <summary>The trigger of a system filter's <c>built_in</c>; null for any other filter.</summary>
    public static string? TriggerOf(string? builtIn) =>
        builtIn is not null && builtIn.StartsWith(BuiltInFilters.SystemPrefix, StringComparison.Ordinal) && builtIn.Length > BuiltInFilters.SystemPrefix.Length
            ? builtIn[BuiltInFilters.SystemPrefix.Length..]
            : null;

    /// <summary>The fixed id of a trigger's system filter: the first 32 hex digits of the SHA-256 of its <c>built_in</c>.</summary>
    public static string IdOf(string trigger)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(BuiltInOf(trigger)));
        return Convert.ToHexStringLower(hash)[..32];
    }

    /// <summary>The system filter's name, as Settings › Notifications lists it.</summary>
    public static string NameOf(string trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        return trigger switch
        {
            NotificationTriggers.CameraOffline => "Camera offline",
            NotificationTriggers.CameraOnline => "Camera back online",
            NotificationTriggers.RecorderUnreachable => "Recorder not answering",
            NotificationTriggers.BullseyeOffline => "Bullseye offline",
            NotificationTriggers.StorageProblem => "Storage problem",
            NotificationTriggers.CameraStreamDown => "Camera stream down",
            NotificationTriggers.CameraStreamDownEnded => "Camera stream back",
            NotificationTriggers.CameraStreamFlapping => "Camera stream keeps dropping",
            NotificationTriggers.CameraStreamFlappingEnded => "Camera stream steady again",
            NotificationTriggers.RecordingDegraded => "Recording low quality only",
            NotificationTriggers.RecordingDegradedEnded => "Recording full quality again",
            NotificationTriggers.RecordingGaps => "Recording has gaps",
            NotificationTriggers.RecordingGapsEnded => "Recording without gaps again",
            NotificationTriggers.CamerasDownTogether => "Cameras down together",
            NotificationTriggers.CamerasDownTogetherEnded => "Cameras back together",
            NotificationTriggers.ModeChanged => "Mode changed",
            NotificationTriggers.UpdateEnded => "Automatic update ended",
            NotificationTriggers.AccessTokenExpiring => "Access token expiring",
            _ => trigger,
        };
    }

    /// <summary>What the system filter shows as a list: the events of its source and kind (a camera back online: the ended offline events).</summary>
    public static FilterConditions ConditionsOf(string trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        (string source, string kind) = trigger switch
        {
            NotificationTriggers.CameraOffline or NotificationTriggers.CameraOnline => (EventSources.System, SystemEventKinds.CameraOffline),
            NotificationTriggers.RecorderUnreachable => (EventSources.System, SystemEventKinds.RecorderUnreachable),
            NotificationTriggers.BullseyeOffline => (EventSources.System, SystemEventKinds.BullseyeOffline),
            NotificationTriggers.StorageProblem => (EventSources.System, SystemEventKinds.StorageProblem),
            NotificationTriggers.CameraStreamDown or NotificationTriggers.CameraStreamDownEnded => (EventSources.System, SystemEventKinds.CameraStreamDown),
            NotificationTriggers.CameraStreamFlapping or NotificationTriggers.CameraStreamFlappingEnded => (EventSources.System, SystemEventKinds.CameraStreamFlapping),
            NotificationTriggers.RecordingDegraded or NotificationTriggers.RecordingDegradedEnded => (EventSources.System, SystemEventKinds.RecordingDegraded),
            NotificationTriggers.RecordingGaps or NotificationTriggers.RecordingGapsEnded => (EventSources.System, SystemEventKinds.RecordingGaps),
            NotificationTriggers.CamerasDownTogether or NotificationTriggers.CamerasDownTogetherEnded => (EventSources.System, SystemEventKinds.CamerasDownTogether),
            NotificationTriggers.ModeChanged => (EventSources.System, SystemEventKinds.ModeChanged),
            NotificationTriggers.UpdateEnded => (EventSources.System, SystemEventKinds.UpdateEnded),
            NotificationTriggers.AccessTokenExpiring => (EventSources.System, SystemEventKinds.AccessTokenExpiring),
            _ => (trigger[..trigger.IndexOf('.', StringComparison.Ordinal)], trigger[(trigger.IndexOf('.', StringComparison.Ordinal) + 1)..]),
        };
        return new FilterConditions([new SourceCondition(Pick.Only(source)), new KindCondition(Pick.Only(kind))]);
    }

    /// <summary>True for the trigger of a camera event's own system filter (a camera's, never our detector's retired rows).</summary>
    public static bool IsCameraEvent(string trigger) => NotificationTriggers.IsCameraEvent(trigger) && !IsDetectorRow(trigger);
}
