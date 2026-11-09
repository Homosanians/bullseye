using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Notifications;

namespace Bullseye.Control.Domain.Alerts;

/// <summary>When a rule fires on an object: when it enters the rule's zones, or once it has stayed in them a while.</summary>
public enum RuleTriggerKind
{
    Enters,
    Stays,
}

/// <summary>A rule's trigger; <paramref name="StaysSeconds"/> is the stay of a <see cref="RuleTriggerKind.Stays"/> rule (5 to 600), null for Enters.</summary>
public sealed record RuleTrigger(RuleTriggerKind Kind, int? StaysSeconds = null)
{
    public static RuleTrigger Enters { get; } = new(RuleTriggerKind.Enters);
}

/// <summary>
/// One condition of a rule: what it includes and what it leaves out. An empty include list is everything; a value left out never passes,
/// whatever the include list says.
/// </summary>
public sealed record Pick<T>(IReadOnlyList<T> Include, IReadOnlyList<T> LeaveOut)
{
    /// <summary>True when nothing is included or left out: the condition says nothing.</summary>
    public bool IsAny => Include.Count == 0 && LeaveOut.Count == 0;
}

/// <summary>Picks made simply.</summary>
public static class Pick
{
    /// <summary>Everything: nothing included, nothing left out.</summary>
    public static Pick<T> Any<T>() => new([], []);

    /// <summary>Only these.</summary>
    public static Pick<T> Only<T>(params T[] values) => new(values, []);
}

/// <summary>A zone a rule names: by name (every zone of that name, whatever its case, on every camera the rule covers) or one zone by id.</summary>
public sealed record ZonePick(string? Name, string? Id)
{
    public static ZonePick ByName(string name) => new(name, null);

    public static ZonePick ById(string id) => new(null, id);

    /// <summary>True when the pick names this zone.</summary>
    public bool Names(Zone zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return Id is { } id ? id == zone.Id : Name is { } name && string.Equals(name, zone.Name, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>What an alert rule matches. Camera groups join <see cref="Cameras"/> when they exist (1d question 16).</summary>
public sealed record RuleConditions(Pick<string> Cameras, Pick<ZonePick> Zones, Pick<string> Labels, Pick<string> Sources, Pick<string> Kinds)
{
    public static RuleConditions Any { get; } = new(Pick.Any<string>(), Pick.Any<ZonePick>(), Pick.Any<string>(), Pick.Any<string>(), Pick.Any<string>());
}

/// <summary>The built-in rules, which can be switched off but not deleted.</summary>
public static class BuiltinRules
{
    /// <summary>"Camera events ticked Alert" (1d question 6): a camera's own event that counts in <c>events.counted</c>.</summary>
    public const string CameraEvents = "camera_events";
}

/// <summary>
/// An alert rule: a named, shared filter an admin makes, with its actions. Every match is a row of the Alerts feed; with
/// <see cref="Push"/> on, it pushes to whoever opted in on its row of the notification matrix (<c>alert_rule.&lt;id&gt;</c>).
/// </summary>
/// <param name="Id">A global id (D30).</param>
/// <param name="Name">1 to 60 characters, unique whatever the case.</param>
/// <param name="Builtin">Null, or one of <see cref="BuiltinRules"/>.</param>
/// <param name="Schedule">When the rule is on, in the box's time zone; null is always.</param>
/// <param name="MinScore">The lowest score that matches, 0 to 1; null is any.</param>
/// <param name="Cooldown">After a push of this rule about a camera, how long the next waits, per user; null is the camera's break
/// (<c>notifications.break_time</c>), zero is none.</param>
/// <param name="ArmedOnly">Pushed only while the box was armed (1d Task 15b). Armed was removed: the stored flag decides nothing; the switch-over counts it for the admins' notice.</param>
/// <param name="PtzAwayWholeFrame">On a PTZ camera away from its home view, the whole picture stands for the rule's zones.</param>
/// <param name="FromZoneId">The alert zone the rule was made from, by day one or the zone editor's write-through; null for every other.</param>
/// <param name="MatrixFrom">The detector rows (<c>server_analytics.&lt;label&gt;</c>) a user without a row of this rule takes their push and
/// e-mail from: the rows the rule's alerts were sent by before it existed. Empty for a rule made new: no row, no push.</param>
/// <param name="Urgency">How much the rule's matches matter (named by a project decision): the louder push first.</param>
/// <param name="Position">The rule's place in the list; the louder rules push first, then by place.</param>
public sealed record AlertRule(
    string Id,
    string Name,
    bool Enabled,
    string? Builtin,
    RuleConditions Conditions,
    RuleTrigger Trigger,
    WeekSchedule? Schedule,
    double? MinScore,
    NoticeLevel Urgency,
    bool Push,
    TimeSpan? Cooldown,
    bool ArmedOnly,
    bool PtzAwayWholeFrame,
    string? FromZoneId,
    IReadOnlyList<string> MatrixFrom,
    int Position)
{
    /// <summary>The prefix of a rule's row in the notification matrix: <c>alert_rule.&lt;id&gt;</c>.</summary>
    public const string TriggerPrefix = "alert_rule.";

    /// <summary>The rule's row in the notification matrix.</summary>
    public string MatrixTrigger => TriggerPrefix + Id;
}
