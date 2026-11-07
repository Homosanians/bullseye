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
/// <param name="Moving">True once the ground point travelled <see cref="GroundTravel.MovedDistance"/> since the track was confirmed (1d
/// Task 15c): Enters never matches an object that stands still. True when unknown, as before Task 15c.</param>
public sealed record ObjectFacts(string CameraId, string Source, string Label, double MaxScore, IReadOnlyList<ZoneEntry> EnteredNow, bool FirstSeen, bool PtzAway, bool Moving = true);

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
    /// matches on the object's first confirmed step, for a label the camera's detector looks for. Enters matches a moving object only
    /// (<see cref="ObjectFacts.Moving"/>); a stays rule is <see cref="MatchStays"/>'s.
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
    /// The built-in camera events rule (1d question 6), until the camera alarms conversion (F8 item 7): a camera event of this source and kind
    /// is <paramref name="counted"/> for the camera (the retired <c>events.counted</c>), and our detector's gate lets it alert
    /// (<see cref="CameraEventGate.MayAlert"/>): on a camera with our detector on, the camera's objects and motion do not match.
    /// </summary>
    public static bool MatchesCameraEvent(string source, string kind, EffectiveSettings camera, bool counted)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(camera);
        return CameraEventGate.MayAlert(source, kind, camera.DetectionEnabled) && CameraEventReach.MayAlert(camera, source, kind, counted);
    }

    private static RuleMatch? Matches(AlertRule rule, ObjectFacts facts, List<(Zone Zone, DateTimeOffset At)> entered, CameraZones camera, DateTimeOffset at, TimeZoneInfo boxZone)
    {
        RuleConditions conditions = rule.Conditions;
        if (!rule.Enabled || rule.Builtin is not null || rule.Trigger.Kind != RuleTriggerKind.Enters
            // The Enters is never for standing still (1d Task 15c).
            || !facts.Moving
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

    /// <summary>How long past a Stays rule's N seconds the detector is kept awake for an object inside its zones (1d Task 15c).</summary>
    public static readonly TimeSpan StaysWakeMargin = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The stays rules this object matches now, in the order to push. A stays rule matches once per visit, when the object has
    /// been inside its zones N seconds: inside is a zone visit with no out time, so the zones' enter and leave inertia (D10) keeps a short
    /// occlusion from restarting the clock. Where the object is inside several of the rule's zones, the visit is the one entered first.
    /// A stays rule with no zone counts from the object's start, for a label the camera's detector looks for. The other conditions are
    /// <see cref="Match"/>'s; the schedule is read at the moment of the match (the visit's in time and N). Away from home the zones pause
    /// (D26), and the rule's with them. The caller keeps each visit's match once (<c>visit_ms</c>).
    /// </summary>
    public static IReadOnlyList<StayMatch> MatchStays(StayFacts facts, IReadOnlyList<AlertRule> rules, CameraZones zones, DateTimeOffset at, TimeZoneInfo boxZone)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(zones);
        ArgumentNullException.ThrowIfNull(boxZone);
        var matches = new List<StayMatch>();
        foreach (AlertRule rule in rules)
        {
            if (VisitOf(rule, facts, zones) is { } visit && visit.In + visit.Stay is var moment && moment <= at && IsOn(rule, moment, boxZone))
            {
                matches.Add(new StayMatch(new RuleMatch(rule, MatchTriggers.Stays, visit.Zone is { } zone ? [zone] : [], moment), visit.In));
            }
        }

        return [.. matches.OrderBy(match => match.Match.Rule.Priority == Priority.Urgent ? 0 : 1).ThenBy(match => match.Match.Rule.Position)];
    }

    /// <summary>
    /// Until when the detector must run on the object's camera so that a stays rule's visit can come of age (a person standing
    /// still is not lost): the latest visit's in time, N and <see cref="StaysWakeMargin"/> over the stays rules the object is inside for;
    /// null when none is, or every such moment has passed. Never later than in + N + the margin, however often it is asked.
    /// </summary>
    public static DateTimeOffset? StaysWakeUntil(StayFacts facts, IReadOnlyList<AlertRule> rules, CameraZones zones, DateTimeOffset at, TimeZoneInfo boxZone)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(zones);
        ArgumentNullException.ThrowIfNull(boxZone);
        DateTimeOffset? until = null;
        foreach (AlertRule rule in rules)
        {
            if (VisitOf(rule, facts, zones) is { } visit && visit.In + visit.Stay + StaysWakeMargin is var end && end > at
                && IsOn(rule, visit.In + visit.Stay, boxZone) && (until is not { } latest || end > latest))
            {
                until = end;
            }
        }

        return until;
    }

    /// <summary>The visit a stays rule counts for this object, and its N; null when the rule is no stays rule, or the object passes it not.</summary>
    private static (DateTimeOffset In, Zone? Zone, TimeSpan Stay)? VisitOf(AlertRule rule, StayFacts facts, CameraZones camera)
    {
        RuleConditions conditions = rule.Conditions;
        if (!rule.Enabled || rule.Builtin is not null || rule.Trigger.Kind != RuleTriggerKind.Stays || rule.Trigger.StaysSeconds is not > 0
            || !Passes(conditions.Cameras, facts.CameraId, StringComparer.Ordinal)
            || !Passes(conditions.Labels, facts.Label, StringComparer.Ordinal)
            || !Passes(conditions.Sources, facts.Source, StringComparer.Ordinal)
            || !Passes(conditions.Kinds, facts.Label, StringComparer.Ordinal)
            || rule.MinScore is { } min && facts.MaxScore < min)
        {
            return null;
        }

        TimeSpan stay = TimeSpan.FromSeconds(rule.Trigger.StaysSeconds!.Value);
        List<(Zone Zone, DateTimeOffset In)> inside =
        [
            .. facts.Inside
                .Select(visit => (Zone: camera.Zones.FirstOrDefault(zone => zone.Id == visit.ZoneId), visit.In))
                .Where(visit => visit.Zone is not null)
                .Select(visit => (visit.Zone!, visit.In)),
        ];
        bool LeftOut(Zone zone) => conditions.Zones.LeaveOut.Any(pick => pick.Names(zone));
        if (conditions.Zones.Include.Count == 0)
        {
            // No zone condition: visible anywhere but a zone left out, from the object's start, for a label the detector looks for.
            return camera.DetectorOn && camera.DetectorLabels.Contains(facts.Label, StringComparer.Ordinal) && !inside.Any(visit => LeftOut(visit.Zone))
                ? (facts.Start, null, stay)
                : null;
        }

        if (facts.PtzAway)
        {
            return null;
        }

        (Zone Zone, DateTimeOffset In)[] ours = [.. inside.Where(visit => conditions.Zones.Include.Any(pick => pick.Names(visit.Zone)) && !LeftOut(visit.Zone)).OrderBy(visit => visit.In)];
        return ours.Length > 0 ? (ours[0].In, ours[0].Zone, stay) : null;
    }
}

/// <summary>A zone visit still open (D10): the object's ground point is inside since <paramref name="In"/>.</summary>
public sealed record ZoneStay(string ZoneId, DateTimeOffset In);

/// <summary>What the stays rules are asked about a tracked object that is still open.</summary>
/// <param name="Start">The object's start: what a stays rule without zones counts from.</param>
/// <param name="Inside">The zone visits with no out time.</param>
/// <param name="PtzAway">True while a PTZ camera is away from its home view (D26).</param>
public sealed record StayFacts(string CameraId, string Source, string Label, double MaxScore, DateTimeOffset Start, IReadOnlyList<ZoneStay> Inside, bool PtzAway);

/// <summary>A stays rule's match, and the in time of the visit it is for: one row per visit (<c>visit_ms</c>).</summary>
public sealed record StayMatch(RuleMatch Match, DateTimeOffset VisitIn);
