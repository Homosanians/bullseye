using System.Text;
using System.Text.Json;

namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// One visit of a track in a zone, as the event keeps it (F2, R3): its in time, how long it lasted as far as written (<see cref="DwellMs"/>),
/// whether the track entered moving (an alert rule's Enters: an object that stood there never entered), and how many of our objects were
/// inside the zone when it entered, itself counted. F3: the track's score when it entered moving (<see cref="Score"/>, an Enters rule's least
/// score is read there), and the best score it reached while the visit was open (<see cref="Best"/>, a Stays rule's is read at any sweep while
/// inside); null where not written.
/// </summary>
public sealed record ZoneVisitFact(long InMs, long DwellMs, bool Moving, int Count, double? Score = null, double? Best = null);

/// <summary>
/// The facts of a whole track, as the event keeps them (F2, R3): its start; how long it was seen, as far as written (the dwell of "anywhere in
/// the picture"); its first confirmed step, for a label the detector looked for; when it was first seen moving; when it was first seen moving
/// while a PTZ camera was away from home (D26). Each moment is kept so that a schedule is read at the moment of the fact.
/// </summary>
/// <para>F3: the score and the zones it was inside at its first confirmed step (<see cref="FirstScore"/>, <see cref="FirstZones"/>), and its
/// <see cref="Steps"/>: where it was at the moments an alert rule asked about it, so that a least score, a zone left out and the whole picture
/// while away are read at the moment of the match.</para>
public sealed record TrackFact(long StartMs, long DwellMs, long? FirstStepMs, long? MovingMs, long? AwayMovingMs, double? FirstScore = null,
    IReadOnlyList<string>? FirstZones = null, IReadOnlyList<StepFact>? Steps = null)
{
    /// <summary>The fact as its <see cref="EventFacts.TrackKey"/> value.</summary>
    public string ToJson()
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteNumber("start", StartMs);
            json.WriteNumber("dwell", DwellMs);
            WriteMoment(json, "first", FirstStepMs);
            WriteMoment(json, "moving", MovingMs);
            WriteMoment(json, "awayMoving", AwayMovingMs);
            if (FirstScore is { } score)
            {
                json.WriteNumber("firstScore", score);
            }

            if (FirstZones is { } zones)
            {
                json.WriteStartArray("firstZones");
                foreach (string zone in zones)
                {
                    json.WriteStringValue(zone);
                }

                json.WriteEndArray();
            }

            if (Steps is { } steps)
            {
                json.WriteStartArray("steps");
                foreach (StepFact step in steps)
                {
                    json.WriteStartObject();
                    json.WriteNumber("at", step.AtMs);
                    json.WriteStartArray("zones");
                    foreach (string zone in step.Zones)
                    {
                        json.WriteStringValue(zone);
                    }

                    json.WriteEndArray();
                    json.WriteBoolean("away", step.Away);
                    json.WriteBoolean("moving", step.Moving);
                    json.WriteNumber("score", step.Score);
                    json.WriteEndObject();
                }

                json.WriteEndArray();
            }

            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void WriteMoment(Utf8JsonWriter json, string name, long? value)
    {
        if (value is { } ms)
        {
            json.WriteNumber(name, ms);
        }
    }
}

/// <summary>
/// A moment of a track as the box keeps it (F3): when, the zones it was inside, whether a PTZ camera was away from home, whether it had moved, and
/// its best score by then. A new one is kept when any of these changes, and, while it moves with the camera away, at each quarter of an hour
/// (<see cref="EventFacts.StepSlotMs"/>), so that an hourly schedule is asked at a step of each of its hours. It holds until the next one.
/// </summary>
public sealed record StepFact(long AtMs, IReadOnlyList<string> Zones, bool Away, bool Moving, double Score);

/// <summary>One crossing of a line: the line's name, whose line it is (<see cref="LineCrossedCondition.FromCamera"/> or ours, F2b), the way it was crossed when known, and when.</summary>
public sealed record LineFact(string Line, string Source, string? Direction, long AtMs);

/// <summary>
/// The stateful facts of a project decision (R3) as an event's data keeps them: written once per track, zone and line by the box, never per filter,
/// and read by both forms of the fact conditions. Each value is JSON text:
/// <list type="bullet">
/// <item><c>fact.zone.&lt;zone id&gt;</c>: the visits of the zone, an array of <c>{"in","dwell","moving","count"}</c>, at most
/// <see cref="MaxVisits"/>;</item>
/// <item><c>fact.track</c>: <see cref="TrackFact"/>;</item>
/// <item><c>fact.lines</c>: the crossings, an array of <c>{"line","source","direction","at"}</c>.</item>
/// </list>
/// A value that cannot be read is no fact. Pure.
/// </summary>
public static class EventFacts
{
    /// <summary>The prefix of a zone's visits.</summary>
    public const string ZonePrefix = "fact.zone.";

    /// <summary>The key of the whole track's facts.</summary>
    public const string TrackKey = "fact.track";

    /// <summary>The key of the line crossings.</summary>
    public const string LinesKey = "fact.lines";

    /// <summary>The visits of one zone a track keeps at most: a later one replaces the last, so the newest visit is always there.</summary>
    public const int MaxVisits = 32;

    /// <summary>The steps of a track it keeps at most (F3): a later one replaces the last, so the newest is always there.</summary>
    public const int MaxSteps = 32;

    /// <summary>A quarter of an hour: every time zone's hour starts on one, so a step kept per quarter meets each hour of a schedule.</summary>
    public const long StepSlotMs = 15 * 60 * 1000;

    /// <summary>True for a key a fact is kept under.</summary>
    public static bool IsFact(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key.StartsWith(ZonePrefix, StringComparison.Ordinal) || key is TrackKey or LinesKey;
    }

    /// <summary>The key of a zone's visits; null for a zone id no JSON path could name (a quote or a backslash), which then has no facts.</summary>
    public static string? ZoneKey(string zoneId)
    {
        ArgumentNullException.ThrowIfNull(zoneId);
        return zoneId.Length == 0 || zoneId.Contains('"', StringComparison.Ordinal) || zoneId.Contains('\\', StringComparison.Ordinal) ? null : ZonePrefix + zoneId;
    }

    /// <summary>The JSON path of a key in <c>events.data</c>, for the query form.</summary>
    public static string PathOf(string key) => "$.\"" + key + "\"";

    /// <summary>The visits of a zone the data holds.</summary>
    public static IReadOnlyList<ZoneVisitFact> Visits(IReadOnlyDictionary<string, string> data, string zoneId)
    {
        ArgumentNullException.ThrowIfNull(data);
        return ZoneKey(zoneId) is { } key && data.TryGetValue(key, out string? text) ? ReadVisits(text) : [];
    }

    /// <summary>The visits as their value.</summary>
    public static string VisitsJson(IReadOnlyList<ZoneVisitFact> visits)
    {
        ArgumentNullException.ThrowIfNull(visits);
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartArray();
            foreach (ZoneVisitFact visit in visits)
            {
                json.WriteStartObject();
                json.WriteNumber("in", visit.InMs);
                json.WriteNumber("dwell", visit.DwellMs);
                json.WriteBoolean("moving", visit.Moving);
                json.WriteNumber("count", visit.Count);
                if (visit.Score is { } score)
                {
                    json.WriteNumber("score", score);
                }

                if (visit.Best is { } best)
                {
                    json.WriteNumber("best", best);
                }

                json.WriteEndObject();
            }

            json.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>Adds a visit to a zone's facts in <paramref name="data"/> (a test's fixture, or a writer's).</summary>
    public static void AddVisit(IDictionary<string, string> data, string zoneId, ZoneVisitFact visit)
    {
        ArgumentNullException.ThrowIfNull(data);
        string key = ZoneKey(zoneId) ?? throw new ArgumentException("No fact can name this zone.", nameof(zoneId));
        List<ZoneVisitFact> visits = [.. data.TryGetValue(key, out string? text) ? ReadVisits(text) : []];
        visits.Add(visit);
        data[key] = VisitsJson(visits);
    }

    /// <summary>The whole track's facts the data holds; null when none.</summary>
    public static TrackFact? Track(IReadOnlyDictionary<string, string> data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (!data.TryGetValue(TrackKey, out string? text))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            JsonElement root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object && Number(root, "start") is { } start && Number(root, "dwell") is { } dwell
                ? new TrackFact(start, dwell, Number(root, "first"), Number(root, "moving"), Number(root, "awayMoving"), Real(root, "firstScore"),
                    Strings(root, "firstZones"), ReadSteps(root))
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The line crossings the data holds.</summary>
    public static IReadOnlyList<LineFact> Lines(IReadOnlyDictionary<string, string> data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (!data.TryGetValue(LinesKey, out string? text))
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var lines = new List<LineFact>();
            foreach (JsonElement item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object && Text(item, "line") is { } line && Text(item, "source") is { } source && Number(item, "at") is { } at)
                {
                    lines.Add(new LineFact(line, source, Text(item, "direction"), at));
                }
            }

            return lines;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The crossings as their value.</summary>
    public static string LinesJson(IReadOnlyList<LineFact> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartArray();
            foreach (LineFact line in lines)
            {
                json.WriteStartObject();
                json.WriteString("line", line.Line);
                json.WriteString("source", line.Source);
                if (line.Direction is { } direction)
                {
                    json.WriteString("direction", direction);
                }

                json.WriteNumber("at", line.AtMs);
                json.WriteEndObject();
            }

            json.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static List<ZoneVisitFact> ReadVisits(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var visits = new List<ZoneVisitFact>();
            foreach (JsonElement item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object && Number(item, "in") is { } inMs && Number(item, "dwell") is { } dwell && Number(item, "count") is { } count)
                {
                    bool moving = item.TryGetProperty("moving", out JsonElement flag) && flag.ValueKind == JsonValueKind.True;
                    visits.Add(new ZoneVisitFact(inMs, dwell, moving, (int)Math.Clamp(count, 0, int.MaxValue), Real(item, "score"), Real(item, "best")));
                }
            }

            return visits;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static long? Number(JsonElement item, string name) =>
        item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) ? number : null;

    private static string[]? Strings(JsonElement item, string name) =>
        item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Array
            ? [.. value.EnumerateArray().Where(zone => zone.ValueKind == JsonValueKind.String).Select(zone => zone.GetString()!)]
            : null;

    private static List<StepFact>? ReadSteps(JsonElement root)
    {
        if (!root.TryGetProperty("steps", out JsonElement steps) || steps.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var list = new List<StepFact>();
        foreach (JsonElement item in steps.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object && Number(item, "at") is { } at)
            {
                list.Add(new StepFact(at, Strings(item, "zones") ?? [], Flag(item, "away"), Flag(item, "moving"), Real(item, "score") ?? 0));
            }
        }

        return list;
    }

    private static bool Flag(JsonElement item, string name) => item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;

    private static double? Real(JsonElement item, string name) =>
        item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number) ? number : null;

    private static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
