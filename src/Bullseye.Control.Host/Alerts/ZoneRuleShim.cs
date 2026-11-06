using System.Security.Cryptography;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Data.Sqlite;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;

namespace Bullseye.Control.Host.Alerts;

/// <summary>What a save of a camera's zones did to the alert rules.</summary>
public sealed record ZoneRuleChanges(int Made, int Changed, int Removed);

/// <summary>
/// The zone editor's write-through to the alert rules (1d Task 15a), until the Rules tab ships: narrowed in 15f, removed in 15g. It runs in
/// the zones' own transaction, so the zones and their rules are saved together or not at all.
/// <list type="bullet">
/// <item>Since the Rules tab (15f) the rule is the one place of its labels, schedule and away option: a save of an alert zone that has a
/// rule made from it (<see cref="Rule.FromZoneId"/>, still naming exactly that zone and that camera, <see cref="RulesOf"/>) leaves the rule
/// as it is. The zones route answers the rule's labels and schedule and refuses others.</item>
/// <item>A new alert zone makes rules the way day one does: push on, each user's detector row copied, its labels, schedule and the
/// camera's <c>detection.ptz_away_alerts</c>.</item>
/// <item>Removing the zone, or making it another kind, removes such rules with their matrix rows.</item>
/// <item>A camera with the detector on that is left with no alert zone joins "Objects anywhere", which is made if there is none. A camera
/// in it stays there when it is given a zone (1d question 2).</item>
/// </list>
/// </summary>
public sealed class ZoneRuleShim(AlertRuleStore rules, AlertRuleInputs inputs, TimeProvider time, ILogger logger)
{
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    /// <summary>Follows one save of a camera's zones, inside the zones' transaction.</summary>
    public ZoneRuleChanges Follow(SqliteConnection connection, SqliteTransaction transaction, string cameraId, IReadOnlyList<Zone> before, IReadOnlyList<Zone> after)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        List<Rule> all = [.. AlertRuleStore.List(connection, transaction)];
        var names = new HashSet<string>(all.Select(rule => rule.Name), StringComparer.OrdinalIgnoreCase);
        DayOneCamera camera = inputs.Camera(cameraId, after);
        IReadOnlyList<DayOneUser>? users = null;
        IReadOnlyList<DayOneUser> Users() => users ??= inputs.Users();
        Func<string> newId = () => GlobalIds.New(time.GetUtcNow(), Random);
        int made = 0, changed = 0, removed = 0;
        int next = all.Count == 0 ? 0 : all.Max(rule => rule.Position) + 1;

        void Make(DayOneResult result)
        {
            foreach (Rule rule in result.Rules)
            {
                if (all.Count >= AlertRuleRules.MaxRules)
                {
                    // The 65th rule is refused (1d question 13): the zone is kept, without a rule of its own.
                    break;
                }

                rules.Insert(connection, transaction, rule);
                FilterSync.Rule(connection, transaction, rule, null, time.GetUtcNow());
                all.Add(rule);
                made++;
                next++;
            }

            AlertRuleInputs.WriteRows(connection, transaction, [.. result.Rows.Where(row => all.Any(rule => rule.MatrixTrigger == row.Row.Trigger))]);

            // F5b: once switched, the new rules' matrix rows just written are their subscriptions too.
            if (Notifications.SubscriptionSync.Switched(connection, transaction))
            {
                foreach (Rule rule in all.TakeLast(made))
                {
                    Notifications.SubscriptionSync.Everyone(connection, transaction, time.GetUtcNow(), rule.Id);
                }
            }
        }

        void Update(Rule was, Rule now)
        {
            if (!Same(was, now))
            {
                rules.Update(connection, transaction, now);
                FilterSync.Rule(connection, transaction, now, null, time.GetUtcNow(), was);
                all[all.FindIndex(rule => rule.Id == was.Id)] = now;
                changed++;
            }
        }

        var beforeAlert = before.Where(zone => zone.Kind == ZoneKind.Alert).ToDictionary(zone => zone.Id, StringComparer.Ordinal);
        foreach (Zone zone in after.Where(zone => zone.Kind == ZoneKind.Alert))
        {
            // A saved alert zone's rules are edited in Rules alone (15f): its save leaves them as they are.
            if (!beforeAlert.ContainsKey(zone.Id) && !all.Any(rule => rule.FromZoneId == zone.Id))
            {
                Make(DayOneRules.ForZone(camera, zone, zone.Labels, Users(), newId, names, next));
            }
        }

        foreach (string gone in beforeAlert.Keys.Where(id => !after.Any(zone => zone.Id == id && zone.Kind == ZoneKind.Alert)))
        {
            foreach (Rule rule in all.Where(rule => rule.FromZoneId == gone && NamesExactly(rule, cameraId, gone)).ToList())
            {
                AlertRuleStore.Delete(connection, transaction, rule);
                FilterSync.RuleGone(connection, transaction, rule.Id);
                all.RemoveAll(other => other.Id == rule.Id);
                removed++;
            }
        }

        // PR 27 for a camera that has no alert zone now: the whole picture alerts, through Objects anywhere.
        if (camera.DetectorOn && !camera.HasAlertZone)
        {
            List<Rule> anywhere = [.. all.Where(IsObjectsAnywhere)];
            if (anywhere.Count == 0)
            {
                Make(DayOneRules.ObjectsAnywhere([cameraId], Users(), newId, names, next));
            }

            foreach (Rule rule in anywhere.Where(rule => !rule.Conditions.Cameras.Include.Contains(cameraId, StringComparer.Ordinal)))
            {
                Pick<string> cameras = rule.Conditions.Cameras;
                Update(rule, rule with { Conditions = rule.Conditions with { Cameras = new Pick<string>([.. cameras.Include, cameraId], [.. cameras.LeaveOut.Where(id => id != cameraId)]) } });
            }
        }

        if (made + changed + removed > 0)
        {
            ControlLog.AlertRulesFollowedZones(logger, cameraId, made, changed, removed);
        }

        return new ZoneRuleChanges(made, changed, removed);
    }

    /// <summary>"Objects anywhere" as day one or this write-through made it: no zone, no built-in, its pushes taken from the detector rows.</summary>
    public static bool IsObjectsAnywhere(Rule rule) => DayOneRules.IsMadeAnywhere(rule);

    /// <summary>
    /// The rules made from this alert zone that still name exactly it on this camera, in their order: one, or several where day one split
    /// the zone by label (1d question 1). Their labels and schedule are the zone's as the zones route answers them.
    /// </summary>
    public static IReadOnlyList<Rule> RulesOf(IEnumerable<Rule> rules, string cameraId, string zoneId) =>
        [.. rules.Where(rule => rule.FromZoneId == zoneId && NamesExactly(rule, cameraId, zoneId)).OrderBy(rule => rule.Position)];

    /// <summary>True while the rule names exactly this one zone of this one camera, as day one made it.</summary>
    private static bool NamesExactly(Rule rule, string cameraId, string zoneId) =>
        rule.Builtin is null
        && rule.Conditions.Cameras is { Include: [string camera], LeaveOut.Count: 0 } && camera == cameraId
        && rule.Conditions.Zones is { Include: [ZonePick { Id: string zone, Name: null }], LeaveOut.Count: 0 } && zone == zoneId;

    private static bool Same(Rule a, Rule b) =>
        AlertRuleStore.ConditionsText(a.Conditions) == AlertRuleStore.ConditionsText(b.Conditions)
        && a.Enabled == b.Enabled && a.PtzAwayWholeFrame == b.PtzAwayWholeFrame && a.MatrixFrom.SequenceEqual(b.MatrixFrom)
        && (a.Schedule?.Days ?? []).SequenceEqual(b.Schedule?.Days ?? []) && (a.Schedule is null) == (b.Schedule is null);
}
