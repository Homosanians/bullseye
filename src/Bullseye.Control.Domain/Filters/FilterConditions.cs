using System.Globalization;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;

namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// What a filter lets through: a list of conditions joined by AND, OR groups among them (<see cref="AnyOfCondition"/>). No
/// conditions is every event. Stored as typed JSON with a <c>version</c> (<see cref="ToJson"/>); kinds are only ever added, and a text this
/// release cannot read is null, which the filter's owner reads as "matches nothing", never as "everything".
/// </summary>
public sealed record FilterConditions(IReadOnlyList<FilterCondition> All)
{
    /// <summary>The version of the stored JSON this release writes and reads.</summary>
    public const int Version = 1;

    /// <summary>Every event.</summary>
    public static FilterConditions Everything { get; } = new([]);

    /// <summary>The in-memory form: whether the event passes.</summary>
    public bool Passes(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(context);
        return FilterGroup.Passes(All, e, context);
    }

    /// <summary>The query form over the events alias <paramref name="e"/> ("1" when it asks nothing).</summary>
    public string Sql(FilterSqlWriter sql, FilterContext context, string e = "e")
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(context);
        return FilterGroup.Sql(All, sql, context, e);
    }

    /// <summary>
    /// The limits (R10): at most <see cref="FilterLimits.MaxConditions"/> conditions, those in OR groups counted; no OR group inside another,
    /// and none empty; at most <see cref="AlertRuleRules.MaxEntries"/> entries in each list, none empty or padded with spaces; a zone named by
    /// its name or by its id; a least confidence from 0 to 1. Problems name the condition by its place: <c>conditions[2].include</c>.
    /// </summary>
    public static IReadOnlyList<RuleProblem> Check(FilterConditions conditions)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        var problems = new List<RuleProblem>();
        int count = 0;
        CheckGroup(conditions.All, "conditions", nested: false, problems, ref count);
        if (count > FilterLimits.MaxConditions)
        {
            problems.Add(new RuleProblem("conditions", Invariant($"At most {FilterLimits.MaxConditions} conditions.")));
        }

        return problems;
    }

    /// <summary>The conditions as the <c>filters.conditions</c> column keeps them.</summary>
    public string ToJson()
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteNumber("version", Version);
            json.WritePropertyName("all");
            WriteGroup(json, All);
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>The conditions <see cref="ToJson"/> wrote; null for a text this release cannot read (another version, an unknown kind).</summary>
    public static FilterConditions? FromJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using var document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("version", out JsonElement version) || version.ValueKind != JsonValueKind.Number || version.GetInt32() != Version
                || !root.TryGetProperty("all", out JsonElement all))
            {
                return null;
            }

            return ReadGroup(all) is { } read ? new FilterConditions(read) : null;
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException)
        {
            return null;
        }
    }

    private static void CheckGroup(IReadOnlyList<FilterCondition> group, string path, bool nested, List<RuleProblem> problems, ref int count)
    {
        for (int i = 0; i < group.Count; i++)
        {
            string at = Invariant($"{path}[{i}]");
            count++;
            switch (group[i])
            {
                case CameraCondition camera:
                    CheckPick(camera.Cameras, at, problems);
                    break;
                case SourceCondition source:
                    CheckPick(source.Sources, at, problems);
                    break;
                case KindCondition kind:
                    CheckPick(kind.Kinds, at, problems);
                    break;
                case LabelCondition label:
                    CheckPick(label.Labels, at, problems);
                    if (label.MinConfidence is { } min && (double.IsNaN(min) || min < 0 || min > 1))
                    {
                        problems.Add(new RuleProblem(at + ".minConfidence", "Give a confidence from 0 to 1."));
                    }

                    break;
                case ZoneCondition zone:
                    CheckEntries(zone.Zones, at, problems);
                    CheckZones(zone.Zones.Include, at + ".include", problems);
                    CheckZones(zone.Zones.LeaveOut, at + ".leaveOut", problems);
                    break;
                case TimeCondition:
                    break;
                case AnyOfCondition anyOf when nested:
                    problems.Add(new RuleProblem(at, "An OR group cannot hold another."));
                    break;
                case AnyOfCondition anyOf:
                    count--; // the group itself is not a condition; what it holds is
                    if (anyOf.Groups.Count == 0)
                    {
                        problems.Add(new RuleProblem(at + ".groups", "Give at least one group."));
                    }

                    for (int g = 0; g < anyOf.Groups.Count; g++)
                    {
                        string groupPath = Invariant($"{at}.groups[{g}]");
                        if (anyOf.Groups[g].Count == 0)
                        {
                            problems.Add(new RuleProblem(groupPath, "Give at least one condition."));
                        }

                        CheckGroup(anyOf.Groups[g], groupPath, nested: true, problems, ref count);
                    }

                    break;
            }
        }
    }

    private static void CheckPick(Pick<string> pick, string at, List<RuleProblem> problems)
    {
        CheckEntries(pick, at, problems);
        foreach ((IReadOnlyList<string> list, string name) in new[] { (pick.Include, "include"), (pick.LeaveOut, "leaveOut") })
        {
            if (list.Any(value => value.Length == 0 || value.Trim().Length != value.Length))
            {
                problems.Add(new RuleProblem($"{at}.{name}", "Must not be empty or start or end with a space."));
            }
        }
    }

    private static void CheckEntries<T>(Pick<T> pick, string at, List<RuleProblem> problems)
    {
        if (pick.Include.Count > AlertRuleRules.MaxEntries)
        {
            problems.Add(new RuleProblem(at + ".include", Invariant($"At most {AlertRuleRules.MaxEntries} entries.")));
        }

        if (pick.LeaveOut.Count > AlertRuleRules.MaxEntries)
        {
            problems.Add(new RuleProblem(at + ".leaveOut", Invariant($"At most {AlertRuleRules.MaxEntries} entries.")));
        }
    }

    private static void CheckZones(IReadOnlyList<ZonePick> zones, string at, List<RuleProblem> problems)
    {
        for (int i = 0; i < zones.Count; i++)
        {
            ZonePick pick = zones[i];
            if ((pick.Name is null) == (pick.Id is null) || pick.Name is { Length: 0 } || pick.Id is { Length: 0 })
            {
                problems.Add(new RuleProblem(Invariant($"{at}[{i}]"), "Name one zone by its name or by its id."));
            }
        }
    }

    private static void WriteGroup(Utf8JsonWriter json, IReadOnlyList<FilterCondition> group)
    {
        json.WriteStartArray();
        foreach (FilterCondition condition in group)
        {
            json.WriteStartObject();
            json.WriteString("kind", condition.Kind);
            switch (condition)
            {
                case CameraCondition camera:
                    WritePick(json, camera.Cameras);
                    break;
                case SourceCondition source:
                    WritePick(json, source.Sources);
                    break;
                case KindCondition kind:
                    WritePick(json, kind.Kinds);
                    break;
                case LabelCondition label:
                    WritePick(json, label.Labels);
                    if (label.MinConfidence is { } min)
                    {
                        json.WriteNumber("minConfidence", min);
                    }

                    break;
                case ZoneCondition zone:
                    WriteZones(json, "include", zone.Zones.Include);
                    WriteZones(json, "leaveOut", zone.Zones.LeaveOut);
                    if (zone.WholeFrameWhenPtzAway)
                    {
                        json.WriteBoolean("wholeFrameWhenPtzAway", true);
                    }

                    break;
                case TimeCondition time:
                    json.WriteStartArray("days");
                    foreach (string day in time.Hours.Days)
                    {
                        json.WriteStringValue(day);
                    }

                    json.WriteEndArray();
                    break;
                case AnyOfCondition anyOf:
                    json.WriteStartArray("groups");
                    foreach (IReadOnlyList<FilterCondition> inner in anyOf.Groups)
                    {
                        WriteGroup(json, inner);
                    }

                    json.WriteEndArray();
                    break;
                default:
                    throw new InvalidOperationException($"No JSON form for the condition kind {condition.Kind}.");
            }

            json.WriteEndObject();
        }

        json.WriteEndArray();
    }

    private static void WritePick(Utf8JsonWriter json, Pick<string> pick)
    {
        json.WriteStartArray("include");
        foreach (string value in pick.Include)
        {
            json.WriteStringValue(value);
        }

        json.WriteEndArray();
        json.WriteStartArray("leaveOut");
        foreach (string value in pick.LeaveOut)
        {
            json.WriteStringValue(value);
        }

        json.WriteEndArray();
    }

    private static void WriteZones(Utf8JsonWriter json, string name, IReadOnlyList<ZonePick> zones)
    {
        json.WriteStartArray(name);
        foreach (ZonePick zone in zones)
        {
            json.WriteStartObject();
            if (zone.Id is { } id)
            {
                json.WriteString("id", id);
            }
            else
            {
                json.WriteString("name", zone.Name);
            }

            json.WriteEndObject();
        }

        json.WriteEndArray();
    }

    private static List<FilterCondition>? ReadGroup(JsonElement group)
    {
        if (group.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var read = new List<FilterCondition>();
        foreach (JsonElement item in group.EnumerateArray())
        {
            if (ReadCondition(item) is not { } condition)
            {
                return null;
            }

            read.Add(condition);
        }

        return read;
    }

    private static FilterCondition? ReadCondition(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("kind", out JsonElement kind) || kind.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        switch (kind.GetString())
        {
            case CameraCondition.Name:
                return ReadPick(item) is { } cameras ? new CameraCondition(cameras) : null;
            case SourceCondition.Name:
                return ReadPick(item) is { } sources ? new SourceCondition(sources) : null;
            case KindCondition.Name:
                return ReadPick(item) is { } kinds ? new KindCondition(kinds) : null;
            case LabelCondition.Name:
                double? min = item.TryGetProperty("minConfidence", out JsonElement value) && value.ValueKind != JsonValueKind.Null ? value.GetDouble() : null;
                return ReadPick(item) is { } labels ? new LabelCondition(labels, min) : null;
            case ZoneCondition.Name:
                List<ZonePick>? include = ReadZones(item, "include");
                List<ZonePick>? leaveOut = ReadZones(item, "leaveOut");
                bool wholeFrame = item.TryGetProperty("wholeFrameWhenPtzAway", out JsonElement flag) && flag.ValueKind == JsonValueKind.True;
                return include is null || leaveOut is null ? null : new ZoneCondition(new Pick<ZonePick>(include, leaveOut), wholeFrame);
            case TimeCondition.Name:
                if (!item.TryGetProperty("days", out JsonElement days) || days.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }

                return WeekSchedule.TryParse([.. days.EnumerateArray().Select(day => day.ValueKind == JsonValueKind.String ? day.GetString() : null)], out WeekSchedule? hours)
                    ? new TimeCondition(hours)
                    : null;
            case AnyOfCondition.Name:
                if (!item.TryGetProperty("groups", out JsonElement groups) || groups.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }

                var read = new List<IReadOnlyList<FilterCondition>>();
                foreach (JsonElement group in groups.EnumerateArray())
                {
                    if (ReadGroup(group) is not { } inner)
                    {
                        return null;
                    }

                    read.Add(inner);
                }

                return new AnyOfCondition(read);
            default:
                return null;
        }
    }

    private static Pick<string>? ReadPick(JsonElement item)
    {
        List<string>? include = ReadStrings(item, "include");
        List<string>? leaveOut = ReadStrings(item, "leaveOut");
        return include is null || leaveOut is null ? null : new Pick<string>(include, leaveOut);
    }

    /// <summary>A missing list is empty; anything but an array of strings is unreadable.</summary>
    private static List<string>? ReadStrings(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out JsonElement list))
        {
            return [];
        }

        if (list.ValueKind != JsonValueKind.Array || list.EnumerateArray().Any(value => value.ValueKind != JsonValueKind.String))
        {
            return null;
        }

        return [.. list.EnumerateArray().Select(value => value.GetString()!)];
    }

    private static List<ZonePick>? ReadZones(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out JsonElement list))
        {
            return [];
        }

        if (list.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var zones = new List<ZonePick>();
        foreach (JsonElement zone in list.EnumerateArray())
        {
            if (zone.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string? id = zone.TryGetProperty("id", out JsonElement idValue) && idValue.ValueKind == JsonValueKind.String ? idValue.GetString() : null;
            string? zoneName = zone.TryGetProperty("name", out JsonElement nameValue) && nameValue.ValueKind == JsonValueKind.String ? nameValue.GetString() : null;
            if ((id is null) == (zoneName is null))
            {
                return null;
            }

            zones.Add(new ZonePick(zoneName, id));
        }

        return zones;
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}

/// <summary>The limits of a project decision (R10).</summary>
public static class FilterLimits
{
    /// <summary>A user's private filters at most (owner: "a limit per user of about 100").</summary>
    public const int MaxPrivatePerUser = 100;

    /// <summary>A filter's conditions at most, those in OR groups counted.</summary>
    public const int MaxConditions = 32;

    /// <summary>A filter's name, 1 to this many characters (as rules and views had).</summary>
    public const int MaxNameLength = 60;
}
