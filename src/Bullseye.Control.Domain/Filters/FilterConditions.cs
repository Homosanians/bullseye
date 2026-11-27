using System.Globalization;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Settings;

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

    /// <summary>
    /// Whether an event of camera <paramref name="cameraId"/> can pass (1k D13: a follow rule's camera is one its filter covers): every camera
    /// condition at the top lets it through, and some OR group does, when there are groups. Other conditions do not narrow the cameras.
    /// </summary>
    public bool Covers(string cameraId)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        return CoversIn(All, cameraId);
    }

    private static bool CoversIn(IReadOnlyList<FilterCondition> group, string cameraId) => group.All(condition => condition switch
    {
        CameraCondition camera => Picks.In(camera.Cameras, cameraId),
        AnyOfCondition any => any.Groups.Any(inner => CoversIn(inner, cameraId)),
        _ => true,
    });

    /// <summary>
    /// Whether some AND group of the filter reads a module's read event (its text or lists; 1g D4): such a filter is about a read event and
    /// binds it to its object, so it is told of the read, once, when it first passes.
    /// </summary>
    public bool ReadsARead => LiveFilters.Groups(All).Any(FilterGroup.Binds);

    /// <summary>
    /// Whether the filter asks something a module's enrichment of an event answers (<see cref="FilterGroup.ReadsEnrichment"/>): it can come to
    /// pass after the event's start, and is then told once.
    /// </summary>
    public bool ReadsEnrichment => FilterGroup.ReadsEnrichment(All);

    /// <summary>
    /// Whether some zone of the filter stands for its camera's whole picture while the camera is turned (a zone or "entered moving" condition with
    /// zones, not silent while turned), in an OR group too: the events it lists carry the note "Camera was turned; the zone was not checked".
    /// </summary>
    public bool CountsWholePictureWhenTurned => WholePicture(All);

    private static bool WholePicture(IReadOnlyList<FilterCondition> group) =>
        group.Any(condition => condition switch
        {
            ZoneCondition zone => zone.WholeFrameWhenPtzAway && zone.Zones.Include.Count > 0,
            MovingCondition moving => moving.WholeFrameWhenPtzAway && moving.Zones.Count > 0,
            AnyOfCondition any => any.Groups.Any(WholePicture),
            _ => false,
        });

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
    /// its name or by its id; a least confidence from 0 to 1; an attribute and values the vocabulary names; a sentence of 1 to
    /// <see cref="DescribesCondition.MaxLength"/> characters at a strength word, and, given <paramref name="textRead"/>, one the box has read
    /// (a sentence never read passes nothing, 1g D14). Problems name the condition by its place: <c>conditions[2].include</c>.
    /// </summary>
    /// <param name="textRead">Whether the box keeps a vector of a sentence; null: not asked (a sentence is then judged by its words alone).</param>
    /// <param name="textModelMissing">A sentence was not read because no text model is installed (not because the worker is away): the problem says so.</param>
    public static IReadOnlyList<RuleProblem> Check(FilterConditions conditions, Func<string, bool>? textRead = null, bool textModelMissing = false)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        var problems = new List<RuleProblem>();
        int count = 0;
        CheckGroup(conditions.All, "conditions", nested: false, problems, ref count, textRead, textModelMissing);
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

    private static void CheckGroup(IReadOnlyList<FilterCondition> group, string path, bool nested, List<RuleProblem> problems, ref int count,
        Func<string, bool>? textRead, bool textModelMissing)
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
                case FirstStepCondition first:
                    CheckZoneList(first.LeaveOut ?? [], at + ".leaveOut", problems);
                    break;
                case TimeCondition:
                    break;
                case ModeCondition mode:
                    CheckModes(mode.Modes, at, problems);
                    break;
                case CountedCondition:
                    // F8 item 7: the built-in camera events rule's condition is retired; a stored filter's is still read, never a new one.
                    problems.Add(new RuleProblem(at, "Retired: name the cameras' sources and event types instead, as Camera alarms does."));
                    break;
                case DwellCondition dwell:
                    CheckZoneList(dwell.Zones, at + ".zones", problems);
                    CheckZoneList(dwell.LeaveOut ?? [], at + ".leaveOut", problems);
                    if (dwell.Seconds is < AlertRuleRules.MinStaysSeconds or > AlertRuleRules.MaxStaysSeconds)
                    {
                        problems.Add(new RuleProblem(at + ".seconds", Invariant($"Give {AlertRuleRules.MinStaysSeconds} to {AlertRuleRules.MaxStaysSeconds} seconds.")));
                    }

                    break;
                case MovingCondition moving:
                    CheckZoneList(moving.Zones, at + ".zones", problems);
                    CheckZoneList(moving.LeaveOut ?? [], at + ".leaveOut", problems);
                    break;
                case CountCondition countIn:
                    if (countIn.Zones.Count == 0)
                    {
                        problems.Add(new RuleProblem(at + ".zones", "Give at least one zone."));
                    }

                    CheckZoneList(countIn.Zones, at + ".zones", problems);
                    if (countIn.AtLeast is < 1 or > FilterLimits.MaxZoneCount)
                    {
                        problems.Add(new RuleProblem(at + ".atLeast", Invariant($"Give 1 to {FilterLimits.MaxZoneCount}.")));
                    }

                    break;
                case LineCrossedCondition line:
                    CheckPick(line.Lines, at, problems);
                    if (line.Direction is not (null or LineCrossedCondition.AToB or LineCrossedCondition.BToA))
                    {
                        problems.Add(new RuleProblem(at + ".direction", "Give a_to_b, b_to_a or none."));
                    }

                    if (line.Source is not (null or LineCrossedCondition.FromCamera or LineCrossedCondition.Ours))
                    {
                        problems.Add(new RuleProblem(at + ".source", "Give camera, ours or none."));
                    }

                    break;
                case ListMatchCondition listMatch:
                    if (listMatch.Lists.Count is 0 or > AlertRuleRules.MaxEntries)
                    {
                        problems.Add(new RuleProblem(at + ".lists", Invariant($"Give 1 to {AlertRuleRules.MaxEntries} lists.")));
                    }

                    if (listMatch.Lists.Any(id => id.Length == 0 || id.Trim().Length != id.Length))
                    {
                        problems.Add(new RuleProblem(at + ".lists", "Must not be empty or start or end with a space."));
                    }

                    break;
                case IdentityMatchCondition identityMatch:
                    if (identityMatch.Identities.Count is 0 or > IdentityMatchCondition.MaxIdentities)
                    {
                        problems.Add(new RuleProblem(at + ".identities", Invariant($"Give 1 to {IdentityMatchCondition.MaxIdentities} people.")));
                    }

                    if (identityMatch.Identities.Any(id => id.Length == 0 || id.Trim().Length != id.Length))
                    {
                        problems.Add(new RuleProblem(at + ".identities", "Must not be empty or start or end with a space."));
                    }

                    break;
                case UnknownFaceCondition:
                    break;
                case TextMatchCondition textMatch:
                    if (textMatch.Text.Length > TextMatchCondition.MaxLength || !TextMatchCondition.IsSearch(textMatch.Text))
                    {
                        problems.Add(new RuleProblem(at + ".text", Invariant($"Give some letters or digits, at most {TextMatchCondition.MaxLength} characters; ? is one character and * any run.")));
                    }

                    break;
                case AttributeCondition attribute:
                    CheckAttribute(attribute, at, problems);
                    break;
                case DescribesCondition describes:
                    if (describes.Text.Trim().Length == 0 || describes.Text.Length > DescribesCondition.MaxLength)
                    {
                        problems.Add(new RuleProblem(at + ".text", Invariant($"Describe what to find in 1 to {DescribesCondition.MaxLength} characters.")));
                    }
                    else if (textRead is not null && !textRead(describes.Text))
                    {
                        problems.Add(new RuleProblem(at + ".text", textModelMissing
                            ? "This sentence has not been read: its text model is not installed. Install it in the model library, then save again."
                            : "This sentence has not been read: the AI worker is away. Try again once it is back."));
                    }

                    if (describes.Strength is not (SmartSearch.StrengthWords.Good or SmartSearch.StrengthWords.Strong))
                    {
                        problems.Add(new RuleProblem(at + ".strength", "Give good or strong."));
                    }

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

                        CheckGroup(anyOf.Groups[g], groupPath, nested: true, problems, ref count, textRead, textModelMissing);
                    }

                    break;
            }
        }
    }

    /// <summary>An attribute the vocabulary names (1g D5), 1 to <see cref="AlertRuleRules.MaxEntries"/> of its values, a least confidence from 0 to 1.</summary>
    private static void CheckAttribute(AttributeCondition attribute, string at, List<RuleProblem> problems)
    {
        SmartSearch.VocabularyEntry[] entries = [.. SmartSearch.Vocabulary.All.Where(entry => entry.Attribute == attribute.Attribute)];
        if (entries.Length == 0)
        {
            problems.Add(new RuleProblem(at + ".attribute", "Give an attribute Bullseye can tell apart."));
        }
        else if (attribute.Values.Count is 0 or > AlertRuleRules.MaxEntries)
        {
            problems.Add(new RuleProblem(at + ".values", Invariant($"Give 1 to {AlertRuleRules.MaxEntries} values.")));
        }
        else if (attribute.Values.Any(value => !entries.Any(entry => entry.Values.Contains(value, StringComparer.Ordinal))))
        {
            problems.Add(new RuleProblem(at + ".values", "Pick only values Bullseye can tell apart for this."));
        }

        if (attribute.MinConfidence is { } min && (double.IsNaN(min) || min < 0 || min > 1))
        {
            problems.Add(new RuleProblem(at + ".minConfidence", "Give a confidence from 0 to 1."));
        }
    }

    /// <summary>
    /// A Mode condition names one mode or more, each a mode Bullseye has, and leaves none out: a leave-out list would let through the events
    /// from before modes existed, which no Mode condition matches.
    /// </summary>
    private static void CheckModes(Pick<string> pick, string at, List<RuleProblem> problems)
    {
        if (pick.Include.Count == 0)
        {
            problems.Add(new RuleProblem(at + ".include", "Pick at least one mode."));
        }

        for (int i = 0; i < pick.Include.Count; i++)
        {
            if (!BuiltInModes.All.Contains(pick.Include[i], StringComparer.Ordinal))
            {
                problems.Add(new RuleProblem(Invariant($"{at}.include[{i}]"), $"There is no mode '{pick.Include[i]}'."));
            }
        }

        if (pick.LeaveOut.Count > 0)
        {
            problems.Add(new RuleProblem(at + ".leaveOut", "Name the modes to match; a Mode condition leaves none out."));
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

    private static void CheckZoneList(IReadOnlyList<ZonePick> zones, string at, List<RuleProblem> problems)
    {
        if (zones.Count > AlertRuleRules.MaxEntries)
        {
            problems.Add(new RuleProblem(at, Invariant($"At most {AlertRuleRules.MaxEntries} entries.")));
        }

        CheckZones(zones, at, problems);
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
                    WriteTurned(json, zone.WholeFrameWhenPtzAway);

                    break;
                case TimeCondition time:
                    WriteHours(json, time.Hours);
                    break;
                case ModeCondition mode:
                    // Only an include list: the wire form is {"kind": "mode", "include": ["away"]}.
                    json.WriteStartArray("include");
                    foreach (string value in mode.Modes.Include)
                    {
                        json.WriteStringValue(value);
                    }

                    json.WriteEndArray();
                    break;
                case DwellCondition dwell:
                    WriteZones(json, "zones", dwell.Zones);
                    json.WriteNumber("seconds", dwell.Seconds);
                    WriteHours(json, dwell.Hours);
                    WriteMinScore(json, dwell.MinScore);
                    WriteLeaveOut(json, dwell.LeaveOut);
                    break;
                case MovingCondition moving:
                    WriteZones(json, "zones", moving.Zones);
                    WriteHours(json, moving.Hours);
                    WriteTurned(json, moving.WholeFrameWhenPtzAway);

                    WriteMinScore(json, moving.MinScore);
                    WriteLeaveOut(json, moving.LeaveOut);
                    break;
                case FirstStepCondition first:
                    WriteHours(json, first.Hours);
                    WriteMinScore(json, first.MinScore);
                    WriteLeaveOut(json, first.LeaveOut);
                    break;
                case CountCondition countIn:
                    WriteZones(json, "zones", countIn.Zones);
                    json.WriteNumber("atLeast", countIn.AtLeast);
                    break;
                case LineCrossedCondition line:
                    WritePick(json, line.Lines);
                    if (line.Direction is { } direction)
                    {
                        json.WriteString("direction", direction);
                    }

                    if (line.Source is { } lineSource)
                    {
                        json.WriteString("source", lineSource);
                    }

                    break;
                case CountedCondition:
                    break;
                case ListMatchCondition listMatch:
                    json.WriteStartArray("lists");
                    foreach (string id in listMatch.Lists)
                    {
                        json.WriteStringValue(id);
                    }

                    json.WriteEndArray();
                    break;
                case TextMatchCondition textMatch:
                    json.WriteString("text", textMatch.Text);
                    break;
                case IdentityMatchCondition identityMatch:
                    json.WriteStartArray("identities");
                    foreach (string id in identityMatch.Identities)
                    {
                        json.WriteStringValue(id);
                    }

                    json.WriteEndArray();
                    break;
                case UnknownFaceCondition:
                    break;
                case AttributeCondition attribute:
                    json.WriteString("attribute", attribute.Attribute);
                    json.WriteStartArray("values");
                    foreach (string value in attribute.Values)
                    {
                        json.WriteStringValue(value);
                    }

                    json.WriteEndArray();
                    if (attribute.MinConfidence is { } least)
                    {
                        json.WriteNumber("minConfidence", least);
                    }

                    break;
                case DescribesCondition describes:
                    json.WriteString("text", describes.Text);
                    json.WriteString("strength", describes.Strength);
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

    private static void WriteHours(Utf8JsonWriter json, WeekSchedule? hours)
    {
        if (hours is null)
        {
            return;
        }

        json.WriteStartArray("days");
        foreach (string day in hours.Days)
        {
            json.WriteStringValue(day);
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
                bool wholeFrame = ReadTurned(item);
                return include is null || leaveOut is null ? null : new ZoneCondition(new Pick<ZonePick>(include, leaveOut), wholeFrame);
            case ModeCondition.Name:
                return ReadPick(item) is { } modes ? new ModeCondition(modes) : null;
            case TimeCondition.Name:
                return item.TryGetProperty("days", out _) && ReadHours(item, out WeekSchedule? hours) && hours is not null ? new TimeCondition(hours) : null;
            case DwellCondition.Name:
                return item.TryGetProperty("zones", out _) && ReadZones(item, "zones") is { } dwellZones && ReadInt(item, "seconds") is { } seconds
                    && ReadHours(item, out WeekSchedule? dwellHours)
                    && ReadMinScore(item, out double? dwellMin) && ReadLeaveOut(item, out List<ZonePick>? dwellOut)
                    ? new DwellCondition(dwellZones, seconds, dwellHours, dwellMin, dwellOut)
                    : null;
            case MovingCondition.Name:
                bool away = ReadTurned(item);
                return item.TryGetProperty("zones", out _) && ReadZones(item, "zones") is { } movingZones && ReadHours(item, out WeekSchedule? movingHours)
                    && ReadMinScore(item, out double? movingMin) && ReadLeaveOut(item, out List<ZonePick>? movingOut)
                    ? new MovingCondition(movingZones, movingHours, away, movingMin, movingOut)
                    : null;
            case FirstStepCondition.Name:
                return ReadHours(item, out WeekSchedule? firstHours) && ReadMinScore(item, out double? firstMin) && ReadLeaveOut(item, out List<ZonePick>? firstOut)
                    ? new FirstStepCondition(firstHours, firstMin, firstOut)
                    : null;
            case CountCondition.Name:
                return item.TryGetProperty("zones", out _) && ReadZones(item, "zones") is { } countZones && ReadInt(item, "atLeast") is { } atLeast
                    ? new CountCondition(countZones, atLeast)
                    : null;
            case LineCrossedCondition.Name:
                string? direction = ReadText(item, "direction", out bool directionOk);
                string? lineSource = ReadText(item, "source", out bool sourceOk);
                return directionOk && sourceOk && ReadPick(item) is { } lines ? new LineCrossedCondition(lines, direction, lineSource) : null;
            case CountedCondition.Name:
                return new CountedCondition();
            case ListMatchCondition.Name:
                return item.TryGetProperty("lists", out JsonElement lists) && lists.ValueKind == JsonValueKind.Array
                    && lists.EnumerateArray().All(id => id.ValueKind == JsonValueKind.String)
                    ? new ListMatchCondition([.. lists.EnumerateArray().Select(id => id.GetString()!)])
                    : null;
            case IdentityMatchCondition.Name:
                return item.TryGetProperty("identities", out JsonElement identities) && identities.ValueKind == JsonValueKind.Array
                    && identities.EnumerateArray().All(id => id.ValueKind == JsonValueKind.String)
                    ? new IdentityMatchCondition([.. identities.EnumerateArray().Select(id => id.GetString()!)])
                    : null;
            case UnknownFaceCondition.Name:
                return new UnknownFaceCondition();
            case TextMatchCondition.Name:
                return item.TryGetProperty("text", out JsonElement text) && text.ValueKind == JsonValueKind.String
                    ? new TextMatchCondition(text.GetString()!)
                    : null;
            case AttributeCondition.Name:
                string? attributeName = ReadText(item, "attribute", out bool attributeOk);
                return attributeOk && attributeName is not null && item.TryGetProperty("values", out _) && ReadStrings(item, "values") is { } values
                    && ReadMinConfidence(item, out double? attributeMin)
                    ? new AttributeCondition(attributeName, values, attributeMin)
                    : null;
            case DescribesCondition.Name:
                string? sentence = ReadText(item, "text", out bool sentenceOk);
                string? strength = ReadText(item, "strength", out bool strengthOk);
                return sentenceOk && strengthOk && sentence is not null && strength is not null ? new DescribesCondition(sentence, strength) : null;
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

    /// <summary>Optional hours: missing is none (true, null); anything but seven days of 24 hours is unreadable (false).</summary>
    private static bool ReadHours(JsonElement item, out WeekSchedule? hours)
    {
        hours = null;
        if (!item.TryGetProperty("days", out JsonElement days))
        {
            return true;
        }

        return days.ValueKind == JsonValueKind.Array
            && WeekSchedule.TryParse([.. days.EnumerateArray().Select(day => day.ValueKind == JsonValueKind.String ? day.GetString() : null)], out hours);
    }

    /// <summary>F3: a fact condition's optional least score, the score at the fact's moment: missing is none; anything but 0 to 1 is unreadable.</summary>
    private static bool ReadMinScore(JsonElement item, out double? min)
    {
        min = null;
        if (!item.TryGetProperty("minScore", out JsonElement value) || value.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double number) || number is < 0 or > 1)
        {
            return false;
        }

        min = number;
        return true;
    }

    /// <summary>An optional least confidence: missing or null is none; anything but a number is unreadable (its range is <see cref="Check"/>'s).</summary>
    private static bool ReadMinConfidence(JsonElement item, out double? min)
    {
        min = null;
        if (!item.TryGetProperty("minConfidence", out JsonElement value) || value.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double number))
        {
            return false;
        }

        min = number;
        return true;
    }

    /// <summary>F3: a fact condition's optional zones left out: missing is none (null); a list that cannot be read is unreadable.</summary>
    private static bool ReadLeaveOut(JsonElement item, out List<ZonePick>? leaveOut)
    {
        leaveOut = null;
        if (!item.TryGetProperty("leaveOut", out _))
        {
            return true;
        }

        leaveOut = ReadZones(item, "leaveOut");
        return leaveOut is not null;
    }

    private static void WriteLeaveOut(Utf8JsonWriter json, IReadOnlyList<ZonePick>? leaveOut)
    {
        if (leaveOut is { Count: > 0 })
        {
            WriteZones(json, "leaveOut", leaveOut);
        }
    }

    /// <summary>
    /// A zone's "while the camera is turned" (D26): the whole picture by default, so only the opt-out is written
    /// (<c>"wholeFrameWhenPtzAway": false</c>, stay silent). Missing is the whole picture: a filter stored before the default changed counts
    /// the whole picture too, as the owner asked.
    /// </summary>
    private static void WriteTurned(Utf8JsonWriter json, bool wholeFrame)
    {
        if (!wholeFrame)
        {
            json.WriteBoolean("wholeFrameWhenPtzAway", false);
        }
    }

    private static bool ReadTurned(JsonElement item) =>
        !(item.TryGetProperty("wholeFrameWhenPtzAway", out JsonElement flag) && flag.ValueKind == JsonValueKind.False);

    private static void WriteMinScore(Utf8JsonWriter json, double? min)
    {
        if (min is { } value)
        {
            json.WriteNumber("minScore", value);
        }
    }

    private static int? ReadInt(JsonElement item, string name) =>
        item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : null;

    /// <summary>An optional string: missing or null is none; anything but a string is unreadable.</summary>
    private static string? ReadText(JsonElement item, string name, out bool readable)
    {
        readable = true;
        if (!item.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        readable = value.ValueKind == JsonValueKind.String;
        return readable ? value.GetString() : null;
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

    /// <summary>The highest count a count condition asks for (F2).</summary>
    public const int MaxZoneCount = 100;

    /// <summary>
    /// The distinct live dwell thresholds one zone may have (controller's ruling after F2): a save that would add another is refused with the
    /// zone and the thresholds in use, never rounded, because the owner's numbers mean what they say.
    /// </summary>
    public const int MaxDwellThresholdsPerZone = 8;

    /// <summary>The live dwell thresholds per zone each user's own private filters may add beyond the public ones (PR 137's review).</summary>
    public const int MaxOwnDwellThresholdsPerZone = 2;
}

/// <summary>
/// A saved filter's query form as one clause over an events alias, with its values (the feed and Search take a filter). The host
/// binds <see cref="Parameters"/> to the statement it adds <see cref="Sql"/> to.
/// </summary>
public sealed record FilterClause(string Alias, string Sql, IReadOnlyList<KeyValuePair<string, object>> Parameters)
{
    /// <summary>The filter's query form over the alias <paramref name="alias"/>, through the reader's scope; parameter names start with <paramref name="prefix"/>.</summary>
    public static FilterClause Of(Filter filter, FilterReader reader, FilterContext context, string alias, string prefix)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var sql = new FilterSqlWriter(prefix);
        string where = filter.Sql(sql, reader, context, alias);
        return new FilterClause(alias, where, [.. sql.Parameters]);
    }
}
