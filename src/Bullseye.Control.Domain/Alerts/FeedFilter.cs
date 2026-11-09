using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bullseye.Control.Domain.Notifications;

namespace Bullseye.Control.Domain.Alerts;

/// <summary>What a feed row, a search result or a timeline mark is about, for <see cref="ResolvedFilter.Passes"/>.</summary>
/// <param name="ZonesEntered">The zone ids its objects entered; empty for an event without objects.</param>
/// <param name="Label">The object's label; null for an event without objects.</param>
public sealed record FeedFacts(string? CameraId, IReadOnlyList<string> ZonesEntered, string? Label, string Source, string? Kind);

/// <summary>
/// One filter for the Alerts feed, Search and the timeline: the include and leave-out lists of an alert rule's conditions
/// (cameras, zones by id or by name, labels, sources, kinds), plus, for the feed, the rules and the urgency (normal or critical). An empty include list is
/// everything; a value left out never passes. Zones by name are resolved against the zones of the moment (<see cref="Resolve"/>), so a camera
/// given a zone of that name later joins. Pure.
/// </summary>
public sealed record FeedFilter(RuleConditions Conditions, Pick<string> Rules, NoticeLevel? Urgency)
{
    /// <summary>A zone given in a query by its name: <c>name:Street</c>; anything else is a zone id.</summary>
    public const string ZoneNamePrefix = "name:";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Everything.</summary>
    public static FeedFilter Any { get; } = new(RuleConditions.Any, Pick.Any<string>(), null);

    /// <summary>The name of the urgency before a project decision (<c>priority</c>, normal or urgent): read for one release, never written.</summary>
    public const string OldUrgencyName = "priority";

    /// <summary>
    /// The query parameters of the filter, each repeatable: what is included, and with <c>not</c> what is left out. <see cref="OldUrgencyName"/>
    /// is still read from a cached app.
    /// </summary>
    public static IReadOnlyList<string> QueryNames { get; } =
        ["camera", "notCamera", "zone", "notZone", "label", "notLabel", "source", "notSource", "kind", "notKind", "rule", "notRule", "urgency", OldUrgencyName];

    /// <summary>A zone as a query names it: <c>name:&lt;name&gt;</c> or an id.</summary>
    public static ZonePick ZoneOf(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.StartsWith(ZoneNamePrefix, StringComparison.Ordinal) ? ZonePick.ByName(text[ZoneNamePrefix.Length..]) : ZonePick.ById(text);
    }

    /// <summary>
    /// The filter of a query string. <paramref name="values"/> gives every value of a parameter (none when it is absent). Problems name the
    /// parameter; an empty value is one.
    /// </summary>
    public static (FeedFilter Filter, IReadOnlyList<RuleProblem> Problems) FromQuery(Func<string, IReadOnlyList<string>> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var problems = new List<RuleProblem>();
        List<string> Strings(string name)
        {
            List<string> kept = [];
            foreach (string value in values(name))
            {
                if (value.Length == 0 || value.Trim().Length != value.Length)
                {
                    problems.Add(new RuleProblem(name, "Must not be empty or start or end with a space."));
                }
                else if (!kept.Contains(value, StringComparer.Ordinal))
                {
                    kept.Add(value);
                }
            }

            return kept;
        }

        Pick<string> PickOf(string name) => new(Strings(name), Strings("not" + char.ToUpperInvariant(name[0]) + name[1..]));
        Pick<string> zones = PickOf("zone");
        NoticeLevel? urgency = null;
        // A cached app of before a project decision still sends priority; the new name wins when both come.
        string urgencyName = values("urgency").Count > 0 ? "urgency" : OldUrgencyName;
        IReadOnlyList<string> urgencies = values(urgencyName);
        if (urgencies.Count > 1)
        {
            problems.Add(new RuleProblem(urgencyName, "Give one urgency."));
        }
        else if (urgencies.Count == 1)
        {
            urgency = UrgencyOf(urgencies[0]);
            if (urgency is null)
            {
                problems.Add(new RuleProblem(urgencyName, "Choose normal or critical."));
            }
        }

        var filter = new FeedFilter(
            new RuleConditions(
                PickOf("camera"),
                new Pick<ZonePick>([.. zones.Include.Select(ZoneOf)], [.. zones.LeaveOut.Select(ZoneOf)]),
                PickOf("label"),
                PickOf("source"),
                PickOf("kind")),
            PickOf("rule"),
            urgency);
        problems.AddRange(Check(filter).Select(problem => problem with { Path = QueryPath(problem.Path) }));
        return (filter, problems);
    }

    /// <summary>The limits: at most <see cref="AlertRuleRules.MaxEntries"/> entries in each list, and a zone named by its name or its id.</summary>
    public static IReadOnlyList<RuleProblem> Check(FeedFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var problems = new List<RuleProblem>();
        RuleConditions conditions = filter.Conditions;
        Entries(conditions.Cameras, "cameras", problems);
        Entries(conditions.Zones, "zones", problems);
        Entries(conditions.Labels, "labels", problems);
        Entries(conditions.Sources, "sources", problems);
        Entries(conditions.Kinds, "kinds", problems);
        Entries(filter.Rules, "rules", problems);
        for (int i = 0; i < conditions.Zones.Include.Count + conditions.Zones.LeaveOut.Count; i++)
        {
            bool included = i < conditions.Zones.Include.Count;
            ZonePick pick = included ? conditions.Zones.Include[i] : conditions.Zones.LeaveOut[i - conditions.Zones.Include.Count];
            if ((pick.Name is null) == (pick.Id is null) || pick.Name is { Length: 0 } || pick.Id is { Length: 0 })
            {
                int at = included ? i : i - conditions.Zones.Include.Count;
                problems.Add(new RuleProblem(Invariant($"zones.{(included ? "include" : "leaveOut")}[{at}]"), "Name one zone by its name or by its id."));
            }
        }

        return problems;
    }

    /// <summary>
    /// The filter with its zones made ids, against <paramref name="zones"/> (every zone of the box now: its camera, id and name). A name
    /// picks every zone of that name, whatever its case, on every camera.
    /// </summary>
    public ResolvedFilter Resolve(IEnumerable<(string CameraId, string ZoneId, string Name)> zones)
    {
        ArgumentNullException.ThrowIfNull(zones);
        // Read only when a zone is picked by name.
        List<(string CameraId, string ZoneId, string Name)>? all = null;
        List<string> Ids(IReadOnlyList<ZonePick> picks) =>
        [
            .. picks.SelectMany(pick => pick.Id is { } id
                    ? [id]
                    : (all ??= [.. zones]).Where(zone => string.Equals(zone.Name, pick.Name, StringComparison.OrdinalIgnoreCase)).Select(zone => zone.ZoneId))
                .Distinct(StringComparer.Ordinal),
        ];

        Pick<ZonePick> picked = Conditions.Zones;
        return new ResolvedFilter(
            Conditions.Cameras,
            picked.Include.Count == 0 ? null : Ids(picked.Include),
            Ids(picked.LeaveOut),
            Conditions.Labels,
            Conditions.Sources,
            Conditions.Kinds);
    }

    /// <summary>The filter as a view keeps it: the shape of an alert rule's conditions, plus <c>rules</c> and <c>urgency</c>.</summary>
    public string ToJson()
    {
        static PickJson<T>? Of<T>(Pick<T> pick) => pick.Include.Count == 0 && pick.LeaveOut.Count == 0 ? null : new([.. pick.Include], [.. pick.LeaveOut]);
        return JsonSerializer.Serialize(
            new FilterJson(Of(Conditions.Cameras), Of(Conditions.Zones), Of(Conditions.Labels), Of(Conditions.Sources), Of(Conditions.Kinds), Of(Rules), UrgencyName(Urgency), null),
            Json);
    }

    /// <summary>A filter as <see cref="ToJson"/> wrote it; null when the text is not one.</summary>
    public static FeedFilter? FromJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            if (JsonSerializer.Deserialize<FilterJson>(json, Json) is not { } read)
            {
                return null;
            }

            // A view kept before a project decision says priority (normal or urgent).
            string? named = read.Urgency ?? read.Priority;
            NoticeLevel? urgency = named is null ? null : UrgencyOf(named);
            if (named is not null && urgency is null)
            {
                return null;
            }

            return new FeedFilter(new RuleConditions(To(read.Cameras), To(read.Zones), To(read.Labels), To(read.Sources), To(read.Kinds)), To(read.Rules), urgency);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The feed's two urgencies: <c>normal</c> or <c>critical</c>, and <c>urgent</c>, critical's name before, still read for
    /// one release; null for anything else.
    /// </summary>
    public static NoticeLevel? UrgencyOf(string? text) => text switch
    {
        "normal" => NoticeLevel.Normal,
        "critical" or "urgent" => NoticeLevel.Critical,
        _ => null,
    };

    /// <summary>The urgency as the contract spells it: <c>normal</c> or <c>critical</c>.</summary>
    public static string? UrgencyName(NoticeLevel? urgency) => urgency is { } level ? NoticeLevels.Name(level) : null;

    private static string QueryPath(string path)
    {
        // "cameras.include" is the camera parameter, "cameras.leaveOut" notCamera; a zone's index names the zone parameter.
        string[] parts = path.Split('.', 2);
        string list = parts[0] switch
        {
            "cameras" => "camera",
            "zones" => "zone",
            "labels" => "label",
            "sources" => "source",
            "kinds" => "kind",
            "rules" => "rule",
            _ => parts[0],
        };
        return parts.Length > 1 && parts[1].StartsWith("leaveOut", StringComparison.Ordinal) ? "not" + char.ToUpperInvariant(list[0]) + list[1..] : list;
    }

    private static void Entries<T>(Pick<T> pick, string path, List<RuleProblem> problems)
    {
        if (pick.Include.Count > AlertRuleRules.MaxEntries)
        {
            problems.Add(new RuleProblem(path + ".include", Invariant($"At most {AlertRuleRules.MaxEntries} entries.")));
        }

        if (pick.LeaveOut.Count > AlertRuleRules.MaxEntries)
        {
            problems.Add(new RuleProblem(path + ".leaveOut", Invariant($"At most {AlertRuleRules.MaxEntries} entries.")));
        }
    }

    private static Pick<T> To<T>(PickJson<T>? pick) => pick is null ? Pick.Any<T>() : new Pick<T>(pick.Include ?? [], pick.LeaveOut ?? []);

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private sealed record PickJson<T>(T[]? Include, T[]? LeaveOut);

    private sealed record FilterJson(
        PickJson<string>? Cameras, PickJson<ZonePick>? Zones, PickJson<string>? Labels, PickJson<string>? Sources, PickJson<string>? Kinds,
        PickJson<string>? Rules, string? Urgency, string? Priority);
}

/// <summary>
/// A <see cref="FeedFilter"/> with its zones made ids. <paramref name="ZoneIn"/> null is any zone (or none); an empty list is a zone asked
/// for that no zone has, which nothing passes. <paramref name="ZoneOut"/>: what entered one of these zones never passes.
/// </summary>
public sealed record ResolvedFilter(
    Pick<string> Cameras, IReadOnlyList<string>? ZoneIn, IReadOnlyList<string> ZoneOut, Pick<string> Labels, Pick<string> Sources, Pick<string> Kinds)
{
    /// <summary>True when nothing is asked of the zones.</summary>
    public bool AnyZone => ZoneIn is null && ZoneOut.Count == 0;

    /// <summary>
    /// Whether a row passes: its camera, the zones its objects entered (in any one included, in none left out), its label, source and kind.
    /// A row without a label (an event without objects) fails an asked label and passes a label left out; the same for zones and kinds.
    /// </summary>
    public bool Passes(FeedFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return In(Cameras, facts.CameraId)
            && (ZoneIn is null || facts.ZonesEntered.Any(ZoneIn.Contains))
            && !facts.ZonesEntered.Any(ZoneOut.Contains)
            && In(Labels, facts.Label)
            && In(Sources, facts.Source)
            && In(Kinds, facts.Kind);
    }

    private static bool In(Pick<string> pick, string? value) =>
        (pick.Include.Count == 0 || (value is not null && pick.Include.Contains(value, StringComparer.Ordinal)))
        && (value is null || !pick.LeaveOut.Contains(value, StringComparer.Ordinal));
}
