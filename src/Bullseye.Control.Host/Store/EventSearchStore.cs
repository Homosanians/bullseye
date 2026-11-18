using System.Globalization;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Search;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// The reads of event search over <c>events</c> in <c>logs.sqlite</c> (D3, D20). Each read is one bounded range of an
/// index, ordered by id, with a <c>LIMIT</c>; no read sorts a large set and no value is ever put into the text of a
/// statement (source, kind, camera and every bound are parameters). It opens its own read connections and never takes the writer lock.
/// </summary>
public sealed class EventSearchStore(LogDatabase database)
{
    private const string Columns = "id, source, kind, camera_id, severity, start_ms, end_ms, message, data";

    private static readonly JsonSerializerOptions DataOptions = new() { WriteIndented = false };

    [ThreadStatic]
    private static int s_rowsRead;

    /// <summary>For the scale tests: rows read by the last call on this thread.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Read through the store the test used, as the plan's interface has it.")]
    internal int LastRowsRead => s_rowsRead;

    /// <summary>At most <paramref name="take"/> closed rows of one lane, newest first, within the key bounds, ended at or after <paramref name="fromMs"/> (D20).</summary>
    public IReadOnlyList<BoxEvent> Lane(Lane lane, string lowerId, string upperId, long? fromMs, int take, IReadOnlyList<string>? cameraIn = null, ResolvedFilter? narrow = null, FilterClause? saved = null, TimeOfDayClause? timeOfDay = null)
    {
        ArgumentNullException.ThrowIfNull(lane);
        ArgumentNullException.ThrowIfNull(lowerId);
        ArgumentNullException.ThrowIfNull(upperId);
        s_rowsRead = 0;
        if (take <= 0)
        {
            return [];
        }

        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        BuildLane(command, lane, lowerId, upperId, fromMs, take, cameraIn, narrow, saved, timeOfDay);
        return Read(command);
    }

    /// <summary>The statement of <see cref="Lane"/> as SQLite plans it, one line per step. Built by the code that reads, so a plan test cannot drift from it.</summary>
    internal IReadOnlyList<string> PlanLane(Lane lane, string lowerId, string upperId, long? fromMs, int take, IReadOnlyList<string>? cameraIn = null) =>
        Plan(command => BuildLane(command, lane, lowerId, upperId, fromMs, take, cameraIn));

    /// <summary>The statement of <see cref="Open"/> as SQLite plans it.</summary>
    internal IReadOnlyList<string> PlanOpen(IReadOnlyList<Lane> lanes, long? toMs, string upperId, int cap, IReadOnlyList<string>? cameraIn = null) =>
        Plan(command => BuildOpen(command, lanes, toMs, upperId, cap, cameraIn));

    /// <summary>The statement of <see cref="Count"/> as SQLite plans it.</summary>
    internal IReadOnlyList<string> PlanCount(Lane lane, string lowerId, string upperId, long? fromMs, int cap, IReadOnlyList<string>? cameraIn = null) =>
        Plan(command => BuildCount(command, lane, lowerId, upperId, fromMs, cap, cameraIn));

    private List<string> Plan(Action<SqliteCommand> build)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        build(command);
        command.CommandText = "EXPLAIN QUERY PLAN " + command.CommandText;
        List<string> lines = [];
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            lines.Add(reader.GetString(3));
        }

        return lines;
    }

    private static void BuildLane(SqliteCommand command, Lane lane, string lowerId, string upperId, long? fromMs, int take, IReadOnlyList<string>? cameraIn, ResolvedFilter? narrow = null, FilterClause? saved = null, TimeOfDayClause? timeOfDay = null)
    {
        string where = ClosedWhere(command, lane, lowerId, upperId, fromMs, cameraIn) + Narrow(command, narrow, saved) + Window(command, timeOfDay);
        command.CommandText = $"SELECT {Columns} FROM events {IndexHint(lane)}WHERE {where} ORDER BY id DESC LIMIT $take;";
        command.Parameters.AddWithValue("$take", take);
    }

    private static void BuildCount(SqliteCommand command, Lane lane, string lowerId, string upperId, long? fromMs, int cap, IReadOnlyList<string>? cameraIn, ResolvedFilter? narrow = null, FilterClause? saved = null, TimeOfDayClause? timeOfDay = null)
    {
        string where = ClosedWhere(command, lane, lowerId, upperId, fromMs, cameraIn) + Narrow(command, narrow, saved);
        if (timeOfDay is not null)
        {
            // A window counts what it finds in a bounded scan of the lane: the rows scanned and those that pass, so a scan that stopped
            // at its cap says there may be more.
            string window = TimeOfDaySql.Condition(command, timeOfDay, "start_ms", "end_ms");
            command.CommandText = $"SELECT COUNT(*), COALESCE(SUM(pass), 0) FROM (SELECT ({window}) AS pass FROM events {IndexHint(lane)}WHERE {where} LIMIT $scan);";
            command.Parameters.AddWithValue("$scan", EventFilter.WindowCountScanCap);
            return;
        }

        command.CommandText = $"SELECT COUNT(*) FROM (SELECT 1 FROM events {IndexHint(lane)}WHERE {where} LIMIT $cap);";
        command.Parameters.AddWithValue("$cap", cap);
    }

    private static void BuildOpen(SqliteCommand command, IReadOnlyList<Lane> lanes, long? toMs, string upperId, int cap, IReadOnlyList<string>? cameraIn, ResolvedFilter? narrow = null, FilterClause? saved = null, TimeOfDayClause? timeOfDay = null)
    {
        StringBuilder where = new("end_ms IS NULL AND id < $upper");
        command.Parameters.AddWithValue("$upper", upperId);
        if (toMs is { } to)
        {
            where.Append(" AND start_ms < $to");
            command.Parameters.AddWithValue("$to", to);
        }

        int parameter = 0;
        List<string> alternatives = [];
        List<Lane> plain = [.. lanes.Where(lane => !lane.NoCamera)];
        bool anything = false;
        if (plain.Count > 0)
        {
            // The plain lanes are the product of their cameras and their types (LanePlan): the camera list is written once and the
            // pairs are ORed, not one alternative for every lane.
            List<string?> cameras = [.. plain.Select(lane => lane.Camera).Distinct(StringComparer.Ordinal)];
            List<EventType?> types = [.. plain.Select(lane => lane.Type).Distinct()];
            bool uniform = (cameras.All(c => c is null) || cameras.All(c => c is not null)) && (types.All(t => t is null) || types.All(t => t is not null));
            if (uniform && plain.Distinct().Count() == cameras.Count * types.Count)
            {
                List<string> parts = [];
                if (cameras[0] is not null)
                {
                    List<string> names = [];
                    foreach (string? camera in cameras)
                    {
                        names.Add(Bind(command, camera!, ref parameter));
                    }

                    parts.Add("camera_id IN (" + string.Join(", ", names) + ")");
                }
                else if (cameraIn is not null)
                {
                    parts.Add(CameraList(command, cameraIn, ref parameter));
                }

                if (types[0] is not null)
                {
                    List<string> pairs = [];
                    foreach (EventType? type in types)
                    {
                        pairs.Add($"(source = {Bind(command, type!.Value.Source, ref parameter)} AND kind = {Bind(command, type.Value.Kind, ref parameter)})");
                    }

                    parts.Add("(" + string.Join(" OR ", pairs) + ")");
                }

                if (parts.Count == 0)
                {
                    anything = true;
                }
                else
                {
                    alternatives.Add("(" + string.Join(" AND ", parts) + ")");
                }
            }
            else
            {
                foreach (Lane lane in plain)
                {
                    string one = LaneConditions(command, lane, cameraIn, ref parameter);
                    if (one.Length == 0)
                    {
                        anything = true;
                        break;
                    }

                    alternatives.Add("(" + one + ")");
                }
            }
        }

        foreach (Lane lane in lanes.Where(lane => lane.NoCamera))
        {
            alternatives.Add("(" + LaneConditions(command, lane, cameraIn, ref parameter) + ")");
        }

        // A lane of any camera and any type holds every open row: no condition at all.
        if (!anything && alternatives.Count > 0)
        {
            where.Append(" AND (").Append(string.Join(" OR ", alternatives)).Append(')');
        }

        // The partial index holds the open rows and nothing else: reading through it is what keeps this query off the rest of the log.
        where.Append(Narrow(command, narrow, saved)).Append(Window(command, timeOfDay));
        command.CommandText = $"SELECT {Columns} FROM events INDEXED BY events_open WHERE {where} ORDER BY id DESC LIMIT $cap;";
        command.Parameters.AddWithValue("$cap", cap);
    }

    /// <summary>
    /// The  one filter beyond the lanes: what is left out, labels, and "In zone" through the event's objects (<c>objects_by_event</c>).
    /// Empty when nothing is asked, so the lanes' plans are as they were. A saved filter (F5) is ANDed in as its query form
    /// over the same row (<see cref="FeedStore.SavedFilter"/>). Without one, only what passes the camera's threshold is read, as before weak
    /// detections were kept (F7); a saved filter decides that itself (its label condition may ask for them).
    /// </summary>
    private static string Narrow(SqliteCommand command, ResolvedFilter? narrow, FilterClause? saved)
    {
        string text = narrow is not null && new FilterSql(command, "$n").Where(narrow, "camera_id", "source", "kind", "o.event_id = events.id") is { Length: > 0 } conditions
            ? " AND " + conditions
            : string.Empty;
        if (RetiredEventKinds.NotRetired("source", "kind") is { Length: > 0 } notRetired)
        {
            text += " AND " + notRetired;
        }

        return saved is null ? text + " AND weak = 0" : text + " AND " + FeedStore.SavedFilter(command, saved, "events.id");
    }

    /// <summary>"Every day from 20:00 to 02:30" (<see cref="TimeOfDaySql"/>); empty when none is asked, so the plans are as they were.</summary>
    private static string Window(SqliteCommand command, TimeOfDayClause? timeOfDay) =>
        timeOfDay is null ? string.Empty : " AND " + TimeOfDaySql.Condition(command, timeOfDay, "start_ms", "end_ms");

    private static string Bind(SqliteCommand command, string value, ref int parameter)
    {
        string name = "$p" + parameter.ToString(CultureInfo.InvariantCulture);
        parameter++;
        command.Parameters.AddWithValue(name, value);
        return name;
    }

    private static string CameraList(SqliteCommand command, IReadOnlyList<string> cameras, ref int parameter)
    {
        if (cameras.Count == 0)
        {
            return "0";
        }

        List<string> names = [];
        foreach (string camera in cameras)
        {
            names.Add(Bind(command, camera, ref parameter));
        }

        return "camera_id IN (" + string.Join(", ", names) + ")";
    }

    /// <summary>
    /// Open rows (end_ms IS NULL) of the given lanes that started before <paramref name="toMs"/> and sort below <paramref name="upperId"/>,
    /// read through <c>events_open</c>; at most <paramref name="cap"/> (D20). A row is taken when any one lane holds it.
    /// </summary>
    public IReadOnlyList<BoxEvent> Open(IReadOnlyList<Lane> lanes, long? toMs, string upperId, int cap, IReadOnlyList<string>? cameraIn = null, ResolvedFilter? narrow = null, FilterClause? saved = null, TimeOfDayClause? timeOfDay = null)
    {
        ArgumentNullException.ThrowIfNull(lanes);
        ArgumentNullException.ThrowIfNull(upperId);
        s_rowsRead = 0;
        if (lanes.Count == 0 || cap <= 0)
        {
            return [];
        }

        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        BuildOpen(command, lanes, toMs, upperId, cap, cameraIn, narrow, saved, timeOfDay);
        return Read(command);
    }

    /// <summary>The distinct sources of the log (a loose index scan: one seek per source).</summary>
    public IReadOnlyList<string> Sources()
    {
        s_rowsRead = 0;
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            WITH RECURSIVE s(source) AS (
              SELECT (SELECT MIN(source) FROM events INDEXED BY events_kinds WHERE weak = 0)
              UNION ALL
              SELECT (SELECT MIN(source) FROM events INDEXED BY events_kinds WHERE weak = 0 AND source > s.source) FROM s WHERE s.source IS NOT NULL
            )
            SELECT source FROM s;
            """;
        return ReadStrings(command);
    }

    /// <summary>The distinct kinds of a source (a loose index scan: one seek per kind).</summary>
    public IReadOnlyList<string> KindsOf(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        s_rowsRead = 0;
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            WITH RECURSIVE k(kind) AS (
              SELECT (SELECT MIN(kind) FROM events INDEXED BY events_kinds WHERE weak = 0 AND source = $source)
              UNION ALL
              SELECT (SELECT MIN(kind) FROM events INDEXED BY events_kinds WHERE weak = 0 AND source = $source AND kind > k.kind) FROM k WHERE k.kind IS NOT NULL
            )
            SELECT kind FROM k;
            """;
        command.Parameters.AddWithValue("$source", source);
        return [.. ReadStrings(command).Where(kind => !RetiredEventKinds.Has(source, kind))];
    }

    /// <summary>The distinct non-null camera ids of the log (a loose index scan).</summary>
    public IReadOnlyList<string> Cameras()
    {
        s_rowsRead = 0;
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            WITH RECURSIVE k(camera) AS (
              SELECT (SELECT MIN(camera_id) FROM events INDEXED BY events_cameras WHERE weak = 0 AND camera_id IS NOT NULL)
              UNION ALL
              SELECT (SELECT MIN(camera_id) FROM events INDEXED BY events_cameras WHERE weak = 0 AND camera_id IS NOT NULL AND camera_id > k.camera) FROM k WHERE k.camera IS NOT NULL
            )
            SELECT camera FROM k;
            """;
        return ReadStrings(command);
    }

    /// <summary>Rows of the lane within the bounds, up to <paramref name="cap"/>.</summary>
    public int Count(Lane lane, string lowerId, string upperId, long? fromMs, int cap, IReadOnlyList<string>? cameraIn = null, ResolvedFilter? narrow = null, FilterClause? saved = null, TimeOfDayClause? timeOfDay = null)
    {
        ArgumentNullException.ThrowIfNull(lane);
        ArgumentNullException.ThrowIfNull(lowerId);
        ArgumentNullException.ThrowIfNull(upperId);
        s_rowsRead = 0;
        if (cap <= 0)
        {
            return 0;
        }

        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        BuildCount(command, lane, lowerId, upperId, fromMs, cap, cameraIn, narrow, saved, timeOfDay);
        if (timeOfDay is null)
        {
            int count = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            s_rowsRead = count;
            return count;
        }

        using SqliteDataReader reader = command.ExecuteReader();
        reader.Read();
        int scanned = reader.GetInt32(0);
        int passed = reader.GetInt32(1);
        s_rowsRead = scanned;
        LastCountStopped = scanned >= EventFilter.WindowCountScanCap;
        return Math.Min(passed, cap);
    }

    /// <summary>
    /// The last count with a time-of-day window stopped at <see cref="EventFilter.WindowCountScanCap"/> rows scanned, on this thread: what
    /// it found is a lower bound, and the answer says "more".
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Read through the store that counted, as LastRowsRead is.")]
    public bool LastCountStopped
    {
        get => s_countStopped;
        private set => s_countStopped = value;
    }

    [ThreadStatic]
    private static bool s_countStopped;

    /// <summary>The index a lane reads through, named so that the plan does not depend on what the planner guesses; empty where the primary key or the planner serves.</summary>
    private static string IndexHint(Lane lane)
    {
        bool aboutCamera = lane.NoCamera || lane.Camera is not null;
        return (aboutCamera, lane.Type is not null) switch
        {
            (true, true) => "INDEXED BY events_by_camera_type ",
            (true, false) => "INDEXED BY events_by_camera ",
            (false, true) => "INDEXED BY events_by_type ",
            _ => string.Empty,
        };
    }

    private static string ClosedWhere(SqliteCommand command, Lane lane, string lowerId, string upperId, long? fromMs, IReadOnlyList<string>? cameraIn)
    {
        StringBuilder where = new("id >= $lower AND id < $upper AND end_ms IS NOT NULL");
        command.Parameters.AddWithValue("$lower", lowerId);
        command.Parameters.AddWithValue("$upper", upperId);
        if (fromMs is { } from)
        {
            where.Append(" AND end_ms >= $from");
            command.Parameters.AddWithValue("$from", from);
        }

        int parameter = 0;
        string conditions = LaneConditions(command, lane, cameraIn, ref parameter);
        if (conditions.Length > 0)
        {
            where.Append(" AND ").Append(conditions);
        }

        return where.ToString();
    }

    /// <summary>
    /// The conditions of one lane: its camera, and its source and kind, each bound as a parameter. Empty for a lane of any camera and any type.
    /// <paramref name="cameraIn"/> narrows a lane that is not about a camera of its own, and never the lane of events about no camera.
    /// </summary>
    private static string LaneConditions(SqliteCommand command, Lane lane, IReadOnlyList<string>? cameraIn, ref int parameter)
    {
        List<string> conditions = [];
        if (lane.NoCamera)
        {
            conditions.Add("camera_id IS NULL");
        }
        else if (lane.Camera is not null)
        {
            string name = "$p" + parameter.ToString(CultureInfo.InvariantCulture);
            parameter++;
            conditions.Add("camera_id = " + name);
            command.Parameters.AddWithValue(name, lane.Camera);
        }
        else if (cameraIn is not null)
        {
            if (cameraIn.Count == 0)
            {
                conditions.Add("0");
            }
            else
            {
                List<string> names = [];
                foreach (string camera in cameraIn)
                {
                    string name = "$p" + parameter.ToString(CultureInfo.InvariantCulture);
                    parameter++;
                    names.Add(name);
                    command.Parameters.AddWithValue(name, camera);
                }

                // The plus keeps the planner off the camera index: a list of cameras is read in id order and stops at the page, not sorted whole.
                conditions.Add("+camera_id IN (" + string.Join(", ", names) + ")");
            }
        }

        if (lane.Type is { } type)
        {
            string source = "$p" + parameter.ToString(CultureInfo.InvariantCulture);
            string kind = "$p" + (parameter + 1).ToString(CultureInfo.InvariantCulture);
            parameter += 2;
            conditions.Add($"source = {source} AND kind = {kind}");
            command.Parameters.AddWithValue(source, type.Source);
            command.Parameters.AddWithValue(kind, type.Kind);
        }

        return string.Join(" AND ", conditions);
    }

    private static List<BoxEvent> Read(SqliteCommand command)
    {
        List<BoxEvent> events = [];
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            s_rowsRead++;
            events.Add(new BoxEvent(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                ParseSeverity(reader.GetString(4)),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5)),
                reader.IsDBNull(6) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6)),
                reader.GetString(7),
                ParseData(reader.GetString(8))));
        }

        return events;
    }

    /// <summary>The non-null values of a one-column scan; the null that ends a loose scan is a row read, and is not returned.</summary>
    private static List<string> ReadStrings(SqliteCommand command)
    {
        List<string> values = [];
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            s_rowsRead++;
            if (!reader.IsDBNull(0))
            {
                values.Add(reader.GetString(0));
            }
        }

        return values;
    }

    private static Dictionary<string, string> ParseData(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json, DataOptions) ?? [];
        }
        catch (JsonException)
        {
            // A row made by hand: its data is not read, the rest of it is.
            return new Dictionary<string, string>();
        }
    }

    private static EventSeverity ParseSeverity(string name) => name switch
    {
        "info" => EventSeverity.Info,
        "error" => EventSeverity.Error,

        // A word this release does not know is shown as a warning, as the event list shows it.
        _ => EventSeverity.Warning,
    };
}
