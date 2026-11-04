using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Alerts;

/// <summary>A zone an object's ground point entered at this step, and when (the visit's in time).</summary>
public sealed record ZoneEntry(string ZoneId, DateTimeOffset At);

/// <summary>What the rules are asked about one step of a tracked object.</summary>
/// <param name="EnteredNow">The zones entered at this step.</param>
/// <param name="FirstSeen">True on the object's first confirmed step.</param>
/// <param name="PtzAway">True while a PTZ camera is away from its home view (D26).</param>
public sealed record ObjectFacts(string CameraId, string Source, string Label, double MaxScore, IReadOnlyList<ZoneEntry> EnteredNow, bool FirstSeen, bool PtzAway);

/// <summary>
/// What the rules need of the object's camera: its zones, by id and by name, and whether its detector is on and what it looks for. A rule
/// without zones matches only a label the detector of a camera with it on looks for (the whole-picture alerts of PR 27).
/// </summary>
public sealed record CameraZones(IReadOnlyList<Zone> Zones, bool DetectorOn, IReadOnlyList<string> DetectorLabels);

/// <summary>How a match came about; the <c>trigger</c> of its <c>alert_matches</c> row.</summary>
public static class MatchTriggers
{
    /// <summary>The object entered the rule's zones.</summary>
    public const string Enters = "enters";

    /// <summary>The object stayed in the rule's zones (1d Task 15c).</summary>
    public const string Stays = "stays";

    /// <summary>A camera's own event matched the built-in camera events rule.</summary>
    public const string Event = "event";

    /// <summary>A PTZ camera away from home: the whole picture stood for the rule's zones.</summary>
    public const string WholeFrame = "whole_frame";

    /// <summary>A rule with no zone matched the object's first confirmed step.</summary>
    public const string NoZone = "no_zone";
}

/// <summary>One rule an object matched at a step: how, in which zones (none for the whole picture), and when.</summary>
public sealed record RuleMatch(AlertRule Rule, string Trigger, IReadOnlyList<Zone> Zones, DateTimeOffset At);

/// <summary>The alert engine: which rules an object or a camera event matches. Pure.</summary>
public static class AlertRules
{
    /// <summary>
    /// The rules this object matches now, in the order to push (urgent first, then position). An object matches a rule when: the rule is
    /// enabled; its camera, zones (entered now; by id or by name on this camera), label, source and kind pass the include and leave-out
    /// lists; its score reaches min_score; the schedule is on at the moment of the match in the box zone; and, for a rule with zones, the
    /// zones are entered at home, or a PTZ camera is away with <see cref="AlertRule.PtzAwayWholeFrame"/> on. A rule with no zone condition
    /// matches on the object's first confirmed step, for a label the camera's detector looks for. Stays is 15c's; until then a stays rule
    /// never matches. Armed decides push only, never the match.
    /// </summary>
    public static IReadOnlyList<RuleMatch> Match(ObjectFacts facts, IReadOnlyList<AlertRule> rules, CameraZones zones, DateTimeOffset at, TimeZoneInfo boxZone)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(zones);
        ArgumentNullException.ThrowIfNull(boxZone);
        var entered = new List<(Zone Zone, DateTimeOffset At)>();
        foreach (ZoneEntry entry in facts.EnteredNow)
        {
            if (zones.Zones.FirstOrDefault(zone => zone.Id == entry.ZoneId) is { } zone && !entered.Any(seen => seen.Zone.Id == zone.Id))
            {
                entered.Add((zone, entry.At));
            }
        }

        var matches = new List<RuleMatch>();
        foreach (AlertRule rule in rules)
        {
            if (Matches(rule, facts, entered, zones, at, boxZone) is { } match)
            {
                matches.Add(match);
            }
        }

        return [.. matches.OrderBy(match => match.Rule.Priority == Priority.Urgent ? 0 : 1).ThenBy(match => match.Rule.Position)];
    }

    /// <summary>
    /// The built-in camera events rule (1d question 6): a camera event of this source and kind is counted for the camera
    /// (<c>events.counted</c>), and our detector's gate lets it alert (<see cref="CameraEventGate.MayAlert"/>): on a camera with our detector
    /// on, the camera's objects and motion do not match.
    /// </summary>
    public static bool MatchesCameraEvent(string source, string kind, EffectiveSettings camera)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(camera);
        return CameraEventGate.MayAlert(source, kind, camera.DetectionEnabled) && CameraEventReach.MayAlert(camera, source, kind);
    }

    private static RuleMatch? Matches(AlertRule rule, ObjectFacts facts, List<(Zone Zone, DateTimeOffset At)> entered, CameraZones camera, DateTimeOffset at, TimeZoneInfo boxZone)
    {
        RuleConditions conditions = rule.Conditions;
        if (!rule.Enabled || rule.Builtin is not null || rule.Trigger.Kind != RuleTriggerKind.Enters
            || !Passes(conditions.Cameras, facts.CameraId, StringComparer.Ordinal)
            || !Passes(conditions.Labels, facts.Label, StringComparer.Ordinal)
            || !Passes(conditions.Sources, facts.Source, StringComparer.Ordinal)
            // An object's event is of the kind its label names.
            || !Passes(conditions.Kinds, facts.Label, StringComparer.Ordinal)
            || rule.MinScore is { } min && facts.MaxScore < min)
        {
            return null;
        }

        bool LeftOut(Zone zone) => conditions.Zones.LeaveOut.Any(pick => pick.Names(zone));
        if (conditions.Zones.Include.Count == 0)
        {
            // No zone condition: the object's first confirmed step, anywhere but a zone left out, for a label the detector looks for.
            if (!facts.FirstSeen || !camera.DetectorOn || !camera.DetectorLabels.Contains(facts.Label, StringComparer.Ordinal)
                || entered.Any(visit => LeftOut(visit.Zone)) || !IsOn(rule, at, boxZone))
            {
                return null;
            }

            return new RuleMatch(rule, MatchTriggers.NoZone, [], at);
        }

        List<(Zone Zone, DateTimeOffset At)> inside =
        [
            .. entered.Where(visit => conditions.Zones.Include.Any(pick => pick.Names(visit.Zone)) && !LeftOut(visit.Zone) && IsOn(rule, visit.At, boxZone)),
        ];
        if (inside.Count > 0)
        {
            return new RuleMatch(rule, MatchTriggers.Enters, [.. inside.Select(visit => visit.Zone)], inside[0].At);
        }

        // D26: away from home the zones pause; with the option on, the whole picture stands for them.
        return facts.PtzAway && rule.PtzAwayWholeFrame && IsOn(rule, at, boxZone) ? new RuleMatch(rule, MatchTriggers.WholeFrame, [], at) : null;
    }

    private static bool IsOn(AlertRule rule, DateTimeOffset at, TimeZoneInfo boxZone) => rule.Schedule is not { } schedule || schedule.IsOn(at, boxZone);

    private static bool Passes(Pick<string> pick, string value, StringComparer comparer) =>
        (pick.Include.Count == 0 || pick.Include.Contains(value, comparer)) && !pick.LeaveOut.Contains(value, comparer);
}
