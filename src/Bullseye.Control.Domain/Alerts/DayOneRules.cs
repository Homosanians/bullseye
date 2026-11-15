using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Notifications;

namespace Bullseye.Control.Domain.Alerts;

/// <summary>A camera as day one reads it: its zones in their order, its detector's switch and labels, and <c>detection.ptz_away_alerts</c>.</summary>
public sealed record DayOneCamera(string Id, string Name, IReadOnlyList<Zone> Zones, bool DetectorOn, IReadOnlyList<string> DetectorLabels, bool PtzAwayAlerts)
{
    /// <summary>True when the camera has an alert zone.</summary>
    public bool HasAlertZone => Zones.Any(zone => zone.Kind == ZoneKind.Zone);
}

/// <summary>A user as day one reads them: their effective matrix (stored rows and defaults), by trigger.</summary>
public sealed record DayOneUser(string Id, IReadOnlyDictionary<string, RuleSetting> Rows);

/// <summary>One explicit matrix row day one writes for a user.</summary>
public sealed record DayOneRow(string UserId, RuleSetting Row);

/// <summary>The rules day one makes and the matrix rows that keep each user's pushes as they were.</summary>
public sealed record DayOneResult(IReadOnlyList<AlertRule> Rules, IReadOnlyList<DayOneRow> Rows);

/// <summary>
/// Day one of alert rules (1d Task 15a): today's alert zones, settings and matrix rows in, rules and matrix rows out, so that
/// nothing pushes that did not and nothing stops that did.
/// <list type="bullet">
/// <item>Each alert zone becomes a rule named as the zone: that camera, that zone by id, its labels and schedule, Enters, normal, push on, the
/// camera's <c>detection.ptz_away_alerts</c>. Where some user's detector rows differ across its labels, it is one rule per label
/// ("Gate: people", "Gate: vehicles"; 1d question 1). An alert zone with no label never alerted: its rule is made switched off.</item>
/// <item>Every camera with the detector on and no alert zone goes into one rule "Objects anywhere", split by label the same way.</item>
/// <item>One built-in rule "Camera events ticked Alert".</item>
/// <item>Each user's effective <c>server_analytics.&lt;label&gt;</c> row becomes an explicit row of each rule made from it.</item>
/// </list>
/// Positions: zone rules in camera then zone order, then Objects anywhere, then the built-in rule. Names are unique whatever the case: a
/// name taken already gets the camera's name after it, then a number.
/// </summary>
public static class DayOneRules
{
    public const string ObjectsAnywhereName = "Objects anywhere";
    public const string CameraEventsName = "Camera events ticked Alert";

    /// <summary>
    /// The whole day one. <paramref name="existing"/> are rules already kept (the zone editor's old write-through (gone since a project decision) made them while a failed day
    /// one waited for the next start): their names are taken, their zones, Objects anywhere and the built-in rule are not made again, and
    /// the new rules come after them.
    /// </summary>
    public static DayOneResult Make(IReadOnlyList<DayOneCamera> cameras, IReadOnlyList<DayOneUser> users, Func<string> newId, IReadOnlyList<AlertRule>? existing = null)
    {
        ArgumentNullException.ThrowIfNull(cameras);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(newId);
        existing ??= [];
        var names = new HashSet<string>(existing.Select(rule => rule.Name), StringComparer.OrdinalIgnoreCase);
        int first = existing.Count == 0 ? 0 : existing.Max(rule => rule.Position) + 1;
        var rules = new List<AlertRule>();
        var rows = new List<DayOneRow>();
        foreach (DayOneCamera camera in cameras)
        {
            foreach (Zone zone in camera.Zones.Where(zone => zone.Kind == ZoneKind.Zone && !existing.Any(rule => rule.FromZoneId == zone.Id)))
            {
                Add(ForZone(camera, zone, zone.Labels, users, newId, names, first + rules.Count), rules, rows);
            }
        }

        string[] anywhere = [.. cameras.Where(camera => camera.DetectorOn && !camera.HasAlertZone).Select(camera => camera.Id)];
        if (anywhere.Length > 0 && !existing.Any(IsMadeAnywhere))
        {
            Add(ObjectsAnywhere(anywhere, users, newId, names, first + rules.Count), rules, rows);
        }

        if (!existing.Any(rule => rule.Builtin == BuiltinRules.CameraEvents))
        {
            rules.Add(CameraEventsRule(newId(), first + rules.Count));
        }

        return new DayOneResult(rules, rows);
    }

    /// <summary>"Objects anywhere" as day one or the zone editor's old write-through (gone since a project decision) made it: no zone, not built in, its pushes from the detector rows.</summary>
    public static bool IsMadeAnywhere(AlertRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return rule.Builtin is null && rule.FromZoneId is null && rule.MatrixFrom.Count > 0 && rule.Conditions.Zones.IsAny && rule.Conditions.Cameras.Include.Count > 0;
    }

    /// <summary>
    /// The rules of one alert zone, for <paramref name="labels"/> of it (all of them on day one; the zone editor's old write-through (gone since a project decision) may ask for
    /// labels newly added), from <paramref name="position"/> on. <paramref name="names"/> holds the names taken and takes the new ones.
    /// </summary>
    public static DayOneResult ForZone(DayOneCamera camera, Zone zone, IReadOnlyList<string> labels, IReadOnlyList<DayOneUser> users, Func<string> newId, ISet<string> names, int position)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(labels);
        RuleConditions conditions(IReadOnlyList<string> some) => RuleConditions.Any with
        {
            Cameras = Pick.Only(camera.Id),
            Zones = Pick.Only(ZonePick.ById(zone.Id)),
            Labels = new Pick<string>(some, []),
        };

        // An alert zone with no label never alerted: kept as a rule switched off, for every label the camera's detector looks for.
        bool silent = labels.Count == 0;
        IReadOnlyList<string> covered = silent ? camera.DetectorLabels : labels;
        return Split(zone.Name, covered, users, newId, names, position, camera.Name, (name, some, id, at) => new AlertRule(
            id, name, !silent, null, conditions(some), RuleTrigger.Enters, zone.Schedule, null, NoticeLevel.Normal, Push: true, null, false,
            camera.PtzAwayAlerts, zone.Id, Triggers(some), at));
    }

    /// <summary>The rule "Objects anywhere" for these cameras, split by label where users' rows differ, from <paramref name="position"/> on.</summary>
    public static DayOneResult ObjectsAnywhere(IReadOnlyList<string> cameraIds, IReadOnlyList<DayOneUser> users, Func<string> newId, ISet<string> names, int position)
    {
        ArgumentNullException.ThrowIfNull(cameraIds);
        return Split(ObjectsAnywhereName, DetectorLabels.All, users, newId, names, position, null, (name, some, id, at) => new AlertRule(
            id, name, true, null,
            RuleConditions.Any with
            {
                Cameras = new Pick<string>([.. cameraIds], []),
                // One rule for every label says nothing of labels: the camera's own detector labels decide.
                Labels = some.Count == DetectorLabels.All.Count ? Pick.Any<string>() : new Pick<string>(some, []),
            },
            RuleTrigger.Enters, null, null, NoticeLevel.Normal, Push: true, null, false, false, null, Triggers(some), at));
    }

    /// <summary>The built-in rule "Camera events ticked Alert" (1d question 6): its conditions are the Event types tree's Alert column.</summary>
    public static AlertRule CameraEventsRule(string id, int position) => new(
        id, CameraEventsName, true, BuiltinRules.CameraEvents, RuleConditions.Any, RuleTrigger.Enters, null, null, NoticeLevel.Normal, Push: true,
        null, false, false, null, [], position);

    /// <summary>The detector's matrix row of a label: <c>server_analytics.&lt;label&gt;</c>.</summary>
    public static string DetectorTrigger(string label) => AnalysisSources.ServerAnalytics + "." + label;

    /// <summary>The plain words of a label's objects, for a split rule's name: people, vehicles, animals.</summary>
    public static string Plural(string label) => label switch
    {
        DetectorLabels.Person => "people",
        _ => label + "s",
    };

    /// <summary>The name, unique whatever the case among <paramref name="names"/>, at most <see cref="AlertRuleRules.MaxNameLength"/> characters; taken as well.</summary>
    public static string UniqueName(string wanted, string? cameraName, ISet<string> names)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        ArgumentNullException.ThrowIfNull(names);
        string name = Cut(wanted);
        if (names.Contains(name) && cameraName is { Length: > 0 })
        {
            name = Cut($"{wanted} ({cameraName})");
        }

        string stem = name;
        for (int n = 2; names.Contains(name); n++)
        {
            string tail = " " + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            name = Cut(stem, AlertRuleRules.MaxNameLength - tail.Length) + tail;
        }

        names.Add(name);
        return name;
    }

    private static string Cut(string name, int length = AlertRuleRules.MaxNameLength) => name.Length <= length ? name : name[..length].TrimEnd();

    private static string[] Triggers(IReadOnlyList<string> labels) => [.. labels.Select(DetectorTrigger)];

    /// <summary>
    /// One rule for the labels, or one per label when some user's rows of them differ; with each user's explicit row of each rule, the row
    /// they had for its labels.
    /// </summary>
    private static DayOneResult Split(
        string name, IReadOnlyList<string> labels, IReadOnlyList<DayOneUser> users, Func<string> newId, ISet<string> names, int position, string? cameraName,
        Func<string, IReadOnlyList<string>, string, int, AlertRule> make)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(newId);
        ArgumentNullException.ThrowIfNull(names);
        bool same = users.All(user => labels.Select(label => Row(user, label)).Distinct().Count() <= 1);
        IReadOnlyList<IReadOnlyList<string>> parts = same || labels.Count <= 1 ? [labels] : [.. labels.Select(label => (IReadOnlyList<string>)[label])];
        var rules = new List<AlertRule>();
        var rows = new List<DayOneRow>();
        foreach (IReadOnlyList<string> part in parts)
        {
            string wanted = parts.Count == 1 ? name : $"{name}: {Plural(part[0])}";
            AlertRule rule = make(UniqueName(wanted, cameraName, names), part, newId(), position + rules.Count);
            rules.Add(rule);
            foreach (DayOneUser user in users)
            {
                (bool push, bool email) = part.Count == 0 ? (false, false) : Row(user, part[0]);
                rows.Add(new DayOneRow(user.Id, new RuleSetting(rule.MatrixTrigger, push, email)));
            }
        }

        return new DayOneResult(rules, rows);
    }

    private static (bool Push, bool Email) Row(DayOneUser user, string label) =>
        user.Rows.TryGetValue(DetectorTrigger(label), out RuleSetting? row) ? (row.Push, row.Email) : (false, false);

    private static void Add(DayOneResult made, List<AlertRule> rules, List<DayOneRow> rows)
    {
        rules.AddRange(made.Rules);
        rows.AddRange(made.Rows);
    }
}
