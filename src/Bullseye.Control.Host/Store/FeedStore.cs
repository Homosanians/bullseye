using System.Globalization;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>What the feed shows: the rule matches, every object, or every event.</summary>
public enum FeedShow
{
    Alerts,
    Detections,
    All,
}

/// <summary>
/// One row of the feed. <paramref name="Id"/> is the feed row's id for an alert (<c>alert_matches</c>), the object's for a detection and the
/// event's for an event. The rule's fields, <paramref name="Pushed"/> and <paramref name="Reviewed"/> are an alert's only.
/// </summary>
public sealed record FeedRow(
    string Id,
    FeedShow Show,
    string? CameraId,
    DateTimeOffset Start,
    DateTimeOffset? End,
    string? EventId,
    string? ObjectId,
    string? ReviewItemId,
    string Source,
    string? Kind,
    string? Label,
    double? Score,
    IReadOnlyList<string> Zones,
    string? RuleId,
    string? RuleName,
    string? Urgency,
    string? Trigger,
    bool Pushed,
    bool Reviewed,
    string? BestFrameRef,
    bool FoundLater = false,
    bool PtzAway = false);

/// <summary>A rule's rows in the feed as filtered: how many, and how many of them the user has not reviewed.</summary>
public sealed record FeedGroup(string RuleId, string Name, int Count, int Unreviewed);

/// <summary>
/// The query of a feed page. <paramref name="Cameras"/>: the cameras the user may see, null for every camera (an admin); events about no
/// camera are asked by <paramref name="BoxWide"/> (every one, an admin's) or <paramref name="BoxWideKinds"/> (those everyone sees).
/// </summary>
public sealed record FeedQuery(
    string UserId,
    IReadOnlyList<string>? Cameras,
    ResolvedFilter Filter,
    Pick<string> Rules,
    NoticeLevel? Urgency,
    bool UnreviewedOnly,
    DateTimeOffset? From,
    DateTimeOffset? To,
    string? Before,
    int Limit)
{
    public bool BoxWide { get; init; }

    public IReadOnlyList<(string Source, string Kind)> BoxWideKinds { get; init; } = [];

    /// <summary>A saved filter (F5) the row's event must pass, as its query form; null for none.</summary>
    public FilterClause? Saved { get; init; }

    /// <summary>The saved filter's id (<c>feed?filter=</c>): its events come critical first, as its verdicts say (E2 review).</summary>
    public string? SavedId { get; init; }

    /// <summary>"Every day from 20:00 to 02:30": the rows must overlap it on some day (<see cref="TimeOfDaySql"/>); null for none.</summary>
    public TimeOfDayClause? TimeOfDay { get; init; }
}

/// <summary>
/// The reads of the Alerts feed over <c>alert_matches</c>, <c>objects</c> and <c>events</c> in the log database. Alerts come
/// critical first, then newest; the rest newest first. Every page is one bounded read in id order with a limit, paged by the last id. It opens
/// its own read connections and never takes the writer lock.
/// </summary>
/// <remarks>
/// <paramref name="verdictsFrom"/> (F5b): once events' urgency comes from the rules on filters, when the box switched (read at
/// each query; null: today's path). An alert row's urgency, its lane and its <c>urgency</c> filter are then its event's kept verdict
/// (<c>event_verdicts</c>) for the row's rule's filter; a row from before the switch with no verdict keeps the urgency its match was given;
/// one after it with no verdict is normal (no rule acted on its event).
/// </remarks>
public sealed class FeedStore(LogDatabase database, Func<DateTimeOffset?>? verdictsFrom = null)
{
    /// <summary>
    /// A saved filter's clause for a row whose event id is <paramref name="eventId"/>: the event of that id passes the filter's query form
    /// (F5). Binds the filter's values to <paramref name="command"/>. A row with no event passes nothing.
    /// </summary>
    public static string SavedFilter(SqliteCommand command, FilterClause saved, string eventId)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(saved);
        foreach ((string name, object value) in saved.Parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return $"EXISTS (SELECT 1 FROM events {saved.Alias} WHERE {saved.Alias}.id = {eventId} AND {saved.Sql})";
    }

    /// <summary>The most a count says before it says "more".</summary>
    public const int CountCap = 999;

    /// <summary>The most alert rows the groups of a page count.</summary>
    public const int GroupCap = 10_000;

    private string AlertColumns => $"""
        m.id, m.camera_id, m.start_ms, m.end_ms, m.event_id, m.object_id, m.review_item_id, COALESCE(o.source, e.source, ''), e.kind, o.label,
        o.max_score, m.zones, m.rule_id, m.rule_name, {UrgencyOfAlert("m")}, m.trigger, m.pushed,
        EXISTS (SELECT 1 FROM alert_marks k WHERE k.alert_id = m.id AND k.user_id = $user), o.best_frame_ref
        """;

    /// <summary>
    /// The urgency of the alert row <paramref name="m"/>: its match's on today's path; once switched, its event's kept verdict for the row's
    /// rule's filter (critical when the event passed that filter while its critical urgency rule acted).
    /// </summary>
    private string UrgencyOfAlert(string m) => verdictsFrom?.Invoke() is { } from
        ? string.Create(CultureInfo.InvariantCulture, $"""
            COALESCE((SELECT CASE WHEN EXISTS (SELECT 1 FROM json_each(v.critical) u WHERE u.value = {m}.rule_id) THEN 'critical' ELSE 'normal' END
                FROM event_verdicts v WHERE v.event_id = {m}.event_id), CASE WHEN {m}.start_ms < {from.ToUnixTimeMilliseconds()} THEN {m}.urgency ELSE 'normal' END)
            """)
        : $"{m}.urgency";

    /// <summary>A page of the feed, and the id to ask the next page below; null at the end.</summary>
    public (IReadOnlyList<FeedRow> Rows, string? Next) Page(FeedShow show, FeedQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return show switch
        {
            FeedShow.Alerts => Alerts(query),
            FeedShow.Detections => Detections(query),
            _ => Events(query),
        };
    }

    /// <summary>One alert row, whoever may see it; null when there is none.</summary>
    public FeedRow? Alert(string id, string userId)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(userId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {AlertColumns} FROM alert_matches m LEFT JOIN events e ON e.id = m.event_id LEFT JOIN objects o ON o.id = m.object_id WHERE m.id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$user", userId);
        return ReadAlerts(command).FirstOrDefault();
    }

    /// <summary>The alert rows' ids of the query below <paramref name="before"/> (a time), whatever page: "mark all".</summary>
    public IReadOnlyList<string> AlertIds(FeedQuery query, DateTimeOffset before, int cap)
    {
        ArgumentNullException.ThrowIfNull(query);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        string where = AlertWhere(command, query with { To = query.To is { } to && to < before ? to : before, Before = null }, null);
        command.CommandText = $"SELECT m.id FROM alert_matches m {Joins(query.Filter)} WHERE {where} ORDER BY m.id DESC LIMIT $cap;";
        command.Parameters.AddWithValue("$user", query.UserId);
        command.Parameters.AddWithValue("$cap", cap);
        var ids = new List<string>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    /// <summary>
    /// The alert rows per rule as filtered (the rule and urgency asked are not applied: the groups are the choices), with the user's
    /// unreviewed, counted over the newest <see cref="GroupCap"/> rows the filter keeps: <c>Capped</c> when there were more, and the counts
    /// are then of those rows. The cap bounds the page's cost on a box with years of alerts.
    /// </summary>
    public (IReadOnlyList<FeedGroup> Groups, bool Capped) Groups(FeedQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        string where = AlertWhere(command, query with { Rules = Pick.Any<string>(), Urgency = null, UnreviewedOnly = false, Before = null }, null);
        command.CommandText = $"""
            SELECT rule_id, MAX(rule_name), COUNT(*), SUM(unreviewed) FROM (
                SELECT m.id, m.rule_id, m.rule_name, NOT EXISTS (SELECT 1 FROM alert_marks k WHERE k.alert_id = m.id AND k.user_id = $user) AS unreviewed
                FROM alert_matches m {Joins(query.Filter)} WHERE {where} ORDER BY m.id DESC LIMIT $cap)
            GROUP BY rule_id ORDER BY MAX(id) DESC;
            """;
        command.Parameters.AddWithValue("$user", query.UserId);
        command.Parameters.AddWithValue("$cap", GroupCap);
        var groups = new List<FeedGroup>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            groups.Add(new FeedGroup(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3)));
        }

        // Counts that reach the cap are "at least": the rows past it were not read.
        return (groups, groups.Sum(group => group.Count) >= GroupCap);
    }

    /// <summary>The user's unreviewed alert rows, up to <see cref="CountCap"/>; <c>More</c> past it.</summary>
    public (int Count, bool More) Unreviewed(string userId, IReadOnlyList<string>? cameras)
    {
        ArgumentNullException.ThrowIfNull(userId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        var sql = new FilterSql(command, "$c");
        string cameraWhere = cameras is null ? "1" : cameras.Count == 0 ? "0" : $"m.camera_id IN ({sql.List(cameras)})";
        command.CommandText = $"""
            SELECT COUNT(*) FROM (SELECT 1 FROM alert_matches m WHERE {cameraWhere}
              AND NOT EXISTS (SELECT 1 FROM alert_marks k WHERE k.alert_id = m.id AND k.user_id = $user) LIMIT $cap);
            """;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$cap", CountCap + 1);
        int count = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        return (Math.Min(count, CountCap), count > CountCap);
    }

    /// <summary>The query plan of a saved filter's events lane (a test's look: an index, never every event).</summary>
    internal string EventLanePlan(FeedQuery query, NoticeLevel lane)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = EventsCommand(connection, query, lane, query.Limit);
        command.CommandText = "EXPLAIN QUERY PLAN " + command.CommandText;
        var lines = new List<string>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            lines.Add(reader.GetString(3));
        }

        return string.Join('\n', lines);
    }

    /// <summary>The query plan of one lane's page (a test's look at what it reads: an index, never every alert row).</summary>
    internal string LanePlan(FeedQuery query, NoticeLevel lane)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = LaneCommand(connection, query, lane, query.Limit);
        command.CommandText = "EXPLAIN QUERY PLAN " + command.CommandText;
        var lines = new List<string>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            lines.Add(reader.GetString(3));
        }

        return string.Join('\n', lines);
    }

    /// <summary>
    /// The query plan of a page of Detections or All events, under no saved filter (a test's look: a day's page reads a range of the key,
    /// never every row since that day).
    /// </summary>
    internal string PagePlan(FeedShow show, FeedQuery query)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = show == FeedShow.Detections ? DetectionsCommand(connection, query) : EventsCommand(connection, query, null, query.Limit);
        command.CommandText = "EXPLAIN QUERY PLAN " + command.CommandText;
        var lines = new List<string>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            lines.Add(reader.GetString(3));
        }

        return string.Join('\n', lines);
    }

    private SqliteCommand LaneCommand(SqliteConnection connection, FeedQuery query, NoticeLevel lane, int take)
    {
        SqliteCommand command = connection.CreateCommand();
        string where = AlertWhere(command, query, lane);
        command.CommandText = $"SELECT {AlertColumns} FROM alert_matches m LEFT JOIN events e ON e.id = m.event_id LEFT JOIN objects o ON o.id = m.object_id WHERE {where} ORDER BY m.id DESC LIMIT $take;";
        command.Parameters.AddWithValue("$user", query.UserId);
        command.Parameters.AddWithValue("$take", take);
        return command;
    }

    private (IReadOnlyList<FeedRow>, string?) Alerts(FeedQuery query)
    {
        // Critical first, then newest: the critical rows below the cursor, then the normal ones from the top. A cursor on a normal row reads
        // the normal rows below it only.
        NoticeLevel? cursor = query.Before is { } before ? UrgencyOfRow(before) ?? NoticeLevel.Normal : null;
        var lanes = new List<(NoticeLevel Urgency, string? Below)>();
        if (cursor != NoticeLevel.Normal)
        {
            lanes.Add((NoticeLevel.Critical, query.Before));
        }

        lanes.Add((NoticeLevel.Normal, cursor == NoticeLevel.Normal ? query.Before : null));
        var rows = new List<FeedRow>();
        foreach ((NoticeLevel urgency, string? below) in lanes)
        {
            if (query.Urgency is { } asked && asked != urgency)
            {
                continue;
            }

            using SqliteConnection connection = database.Connect();
            using SqliteCommand command = LaneCommand(connection, query with { Before = below }, urgency, query.Limit - rows.Count);
            rows.AddRange(ReadAlerts(command));
            if (rows.Count >= query.Limit)
            {
                break;
            }
        }

        return (rows, rows.Count >= query.Limit ? rows[^1].Id : null);
    }

    /// <summary>
    /// The joins a count over the alert rows needs: the object for its label and source, the event for its source and kind; none when the
    /// filter asks none of them, so a count reads <c>alert_matches</c> alone. ("In zone" reads the objects in its own subquery.)
    /// </summary>
    private static string Joins(ResolvedFilter filter)
    {
        static bool Asked(Pick<string> pick) => pick.Include.Count > 0 || pick.LeaveOut.Count > 0;
        bool source = Asked(filter.Sources);
        return (Asked(filter.Labels) || source ? "LEFT JOIN objects o ON o.id = m.object_id " : string.Empty)
            + (Asked(filter.Kinds) || source ? "LEFT JOIN events e ON e.id = m.event_id " : string.Empty);
    }

    /// <summary>
    /// The lane's test: today's, the match's urgency (<c>alert_matches_by_urgency</c>). Once switched (review finding 5), critical is a row
    /// whose event has a critical verdict naming the row's rule (found through the partial index <c>event_verdicts_critical</c>, then
    /// <c>alert_matches_by_event</c>), or, from before the switch with no verdict, a match given critical (<c>alert_matches_by_urgency</c>);
    /// normal is every other row. Each side of the OR has its index, so a box with few critical rows never walks every alert row for the lane.
    /// </summary>
    private string Lane(SqliteCommand command, NoticeLevel lane)
    {
        if (verdictsFrom?.Invoke() is not { } from)
        {
            command.Parameters.AddWithValue("$urgency", FeedFilter.UrgencyName(lane));
            return "m.urgency = $urgency";
        }

        command.Parameters.AddWithValue("$switched", from.ToUnixTimeMilliseconds());
        const string Critical = """
            ((m.event_id IN (SELECT event_id FROM event_verdicts WHERE critical <> '[]')
                AND EXISTS (SELECT 1 FROM event_verdicts v, json_each(v.critical) u WHERE v.event_id = m.event_id AND u.value = m.rule_id))
             OR (m.urgency = 'critical' AND m.start_ms < $switched AND NOT EXISTS (SELECT 1 FROM event_verdicts v WHERE v.event_id = m.event_id)))
            """;
        return lane == NoticeLevel.Critical ? Critical : $"NOT {Critical}";
    }

    private NoticeLevel? UrgencyOfRow(string id)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {UrgencyOfAlert("m")} FROM alert_matches m WHERE m.id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return FeedFilter.UrgencyOf(command.ExecuteScalar() as string);
    }

    private string AlertWhere(SqliteCommand command, FeedQuery query, NoticeLevel? urgency)
    {
        var sql = new FilterSql(command, "$f");
        var where = new List<string>();
        if ((urgency ?? query.Urgency) is { } lane)
        {
            where.Add(Lane(command, lane));
        }

        Common(command, sql, where, query, "m.id", "m.start_ms", "m.end_ms", "m.camera_id");
        Saved(command, where, query, "m.event_id");
        sql.Pick(where, query.Rules, "m.rule_id");
        if (query.UnreviewedOnly)
        {
            where.Add("NOT EXISTS (SELECT 1 FROM alert_marks k WHERE k.alert_id = m.id AND k.user_id = $user)");
        }

        string filter = sql.Where(query.Filter, "m.camera_id", "COALESCE(o.source, e.source)", "e.kind", "o.id = m.object_id", "o.label");

        // The zones of a feed row are those the object entered, read through its object; a camera event's row has none.
        if (filter.Length > 0)
        {
            where.Add(filter);
        }

        return where.Count == 0 ? "1" : string.Join(" AND ", where);
    }

    /// <summary>
    /// The saved filter's clause; without one, only what passes the camera's threshold (F7: <paramref name="weak"/>, the row's weak column,
    /// is 0), as before weak detections were kept. A saved filter decides that itself: its label condition may ask for them.
    /// </summary>
    private static void Saved(SqliteCommand command, List<string> where, FeedQuery query, string eventId, string? weak = null)
    {
        if (query.Saved is { } saved)
        {
            where.Add(SavedFilter(command, saved, eventId));
        }
        else if (weak is not null)
        {
            where.Add($"{weak} = 0");
        }
    }

    private static void Common(SqliteCommand command, FilterSql sql, List<string> where, FeedQuery query, string id, string start, string end, string camera)
    {
        if (query.Cameras is { } cameras)
        {
            where.Add(cameras.Count == 0 ? "0" : $"+{camera} IN ({sql.List(cameras)})");
        }

        if (query.Before is { } before)
        {
            where.Add($"{id} < $before");
            command.Parameters.AddWithValue("$before", before);
        }

        // The start is the exact test; the same time, IdTimeSlack wider, is a range of the id key (no table has an index on its start), so a
        // past day reads its own rows rather than every row since it.
        if (query.From is { } from)
        {
            where.Add($"{start} >= $from");
            where.Add($"{id} >= $fromId");
            command.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$fromId", EventIds.Prefix(from - IdTimeSlack));
        }

        if (query.To is { } to)
        {
            where.Add($"{start} < $to");
            where.Add($"{id} < $toId");
            command.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$toId", EventIds.Prefix(to + IdTimeSlack));
        }

        if (query.TimeOfDay is { } window)
        {
            where.Add(TimeOfDaySql.Condition(command, window, start, end));
        }
    }

    private static SqliteCommand DetectionsCommand(SqliteConnection connection, FeedQuery query)
    {
        SqliteCommand command = connection.CreateCommand();
        var sql = new FilterSql(command, "$f");
        var where = new List<string>();
        Common(command, sql, where, query, "d.id", "d.start_ms", "d.end_ms", "d.camera_id");
        Saved(command, where, query, "d.event_id", "d.weak");
        string filter = sql.Where(query.Filter, "d.camera_id", "d.source", "(SELECT kind FROM events WHERE id = d.event_id)", "o.id = d.id", "d.label");
        if (filter.Length > 0)
        {
            where.Add(filter);
        }

        command.CommandText = $"""
            SELECT d.id, d.camera_id, d.start_ms, d.end_ms, d.event_id, d.review_item_id, d.source, (SELECT kind FROM events WHERE id = d.event_id),
                   d.label, d.max_score, d.zones_entered, d.best_frame_ref,
                   coalesce((SELECT found_later FROM events WHERE id = d.event_id), 0), coalesce((SELECT json_extract(data, '$.ptzAway') FROM events WHERE id = d.event_id), '') = 'true'
            FROM objects d WHERE {(where.Count == 0 ? "1" : string.Join(" AND ", where))} ORDER BY d.id DESC LIMIT $take;
            """;
        command.Parameters.AddWithValue("$take", query.Limit);
        return command;
    }

    private (IReadOnlyList<FeedRow>, string?) Detections(FeedQuery query)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = DetectionsCommand(connection, query);
        var rows = new List<FeedRow>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new FeedRow(
                reader.GetString(0), FeedShow.Detections, reader.GetString(1),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)),
                reader.IsDBNull(3) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetString(0),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetDouble(9),
                Zones(reader.GetString(10)),
                null, null, null, null, false, false,
                reader.IsDBNull(11) ? null : reader.GetString(11),
                reader.GetInt64(12) != 0,
                reader.GetInt64(13) != 0));
        }

        return (rows, rows.Count >= query.Limit ? rows[^1].Id : null);
    }

    /// <summary>
    /// The events page: every event the user sees under the query, newest first. Under a saved filter (<see cref="FeedQuery.SavedId"/>), two
    /// lanes as Alerts had (E2 review): critical first, then the rest, each newest first; a cursor on a normal row reads the normal rows below it.
    /// </summary>
    private (IReadOnlyList<FeedRow>, string?) Events(FeedQuery query)
    {
        if (query.SavedId is null)
        {
            using SqliteConnection plain = database.Connect();
            using SqliteCommand all = EventsCommand(plain, query, null, query.Limit);
            List<FeedRow> rows = ReadEvents(all, null);
            return (rows, rows.Count >= query.Limit ? rows[^1].Id : null);
        }

        // The cursor carries its lane ("u:" or "n:" before the id), so a verdict arriving between pages neither skips nor repeats a row; a bare
        // id (an older page) is placed by its row as it stands now.
        (NoticeLevel? cursor, string? at) = query.Before switch
        {
            null => ((NoticeLevel?)null, (string?)null),
            { } marked when marked.StartsWith(CriticalCursor, StringComparison.Ordinal) => (NoticeLevel.Critical, marked[CriticalCursor.Length..]),
            { } marked when marked.StartsWith(NormalCursor, StringComparison.Ordinal) => (NoticeLevel.Normal, marked[NormalCursor.Length..]),
            { } bare => (IsCriticalEvent(bare, query.SavedId) ? NoticeLevel.Critical : NoticeLevel.Normal, bare),
        };
        var lanes = new List<(NoticeLevel Urgency, string? Below)>();
        if (cursor != NoticeLevel.Normal)
        {
            lanes.Add((NoticeLevel.Critical, at));
        }

        lanes.Add((NoticeLevel.Normal, cursor == NoticeLevel.Normal ? at : null));
        var found = new List<FeedRow>();
        foreach ((NoticeLevel lane, string? below) in lanes)
        {
            using SqliteConnection connection = database.Connect();
            using SqliteCommand command = EventsCommand(connection, query with { Before = below }, lane, query.Limit - found.Count);
            found.AddRange(ReadEvents(command, FeedFilter.UrgencyName(lane)));
            if (found.Count >= query.Limit)
            {
                break;
            }
        }

        if (found.Count < query.Limit)
        {
            return (found, null);
        }

        FeedRow last = found[^1];
        return (found, (last.Urgency == FeedFilter.UrgencyName(NoticeLevel.Critical) ? CriticalCursor : NormalCursor) + last.Id);
    }

    /// <summary>
    /// How far an id's time may be from its row's start: a <c>from</c> or <c>to</c> is also a range of the id key, this much wider either
    /// side, and the start is the exact test. Ids are made from the start (events, objects and alert rows alike), so the
    /// margin is spare; an hour of rows costs little to read past.
    /// </summary>
    internal static readonly TimeSpan IdTimeSlack = TimeSpan.FromHours(1);

    private const string CriticalCursor = "u:";
    private const string NormalCursor = "n:";

    private SqliteCommand EventsCommand(SqliteConnection connection, FeedQuery query, NoticeLevel? lane, int take)
    {
        SqliteCommand command = connection.CreateCommand();
        var sql = new FilterSql(command, "$f");
        var where = new List<string>();

        // The camera rule of the event list: the cameras the user may see, and of the events about no camera, an admin every one and
        // anyone else those everyone sees.
        var cameraRule = new StringBuilder();
        cameraRule.Append(query.Cameras is null ? "events.camera_id IS NOT NULL" : query.Cameras.Count == 0 ? "0" : $"+events.camera_id IN ({sql.List(query.Cameras)})");
        if (query.BoxWide)
        {
            cameraRule.Append(" OR events.camera_id IS NULL");
        }
        else
        {
            foreach ((string source, string kind) in query.BoxWideKinds)
            {
                cameraRule.Append(CultureInfo.InvariantCulture, $" OR (events.camera_id IS NULL AND events.source = {sql.List([source])} AND events.kind = {sql.List([kind])})");
            }
        }

        where.Add("(" + cameraRule + ")");
        if (NotCameraStatus(connection, sql) is { Length: > 0 } status)
        {
            where.Add(status);
        }

        if (RetiredEventKinds.NotRetired("events.source", "events.kind") is { Length: > 0 } notRetired)
        {
            where.Add(notRetired);
        }

        // Bullseye's own entries kept for the camera's log only (a corrected camera clock): never a row of the feed.
        where.Add($"NOT (events.source = {sql.List([EventSources.System])} AND events.kind IN ({sql.List(SystemEventKinds.NotInFeed)}))");

        Common(command, sql, where, query with { Cameras = null }, "events.id", "events.start_ms", "events.end_ms", "events.camera_id");
        Saved(command, where, query, "events.id", "events.weak");
        string filter = sql.Where(query.Filter, "events.camera_id", "events.source", "events.kind", "o.event_id = events.id");
        if (filter.Length > 0)
        {
            where.Add(filter);
        }

        if (lane is { } asked && query.SavedId is { } savedId)
        {
            string critical = EventCritical(command, savedId);
            where.Add(asked == NoticeLevel.Critical ? critical : $"NOT {critical}");
        }

        // Each event's object and its label (1g D4): a module's read names it in its data, a track's event is its object's event_id. The
        // web folds a read into its track's card by it, and the track's card shows the read through the module's slot by the label.
        command.CommandText = $"""
            SELECT id, camera_id, start_ms, end_ms, source, kind,
                   COALESCE(json_extract(data, '$.objectId'), (SELECT o.id FROM objects o WHERE o.event_id = events.id LIMIT 1)),
                   COALESCE((SELECT o.label FROM objects o WHERE o.id = json_extract(events.data, '$.objectId')),
                            (SELECT o.label FROM objects o WHERE o.event_id = events.id LIMIT 1)),
                   found_later, coalesce(json_extract(data, '$.ptzAway'), '') = 'true'
            FROM events WHERE {string.Join(" AND ", where)} ORDER BY id DESC LIMIT $take;
            """;
        command.Parameters.AddWithValue("$take", take);
        return command;
    }

    private static List<FeedRow> ReadEvents(SqliteCommand command, string? urgency)
    {
        var rows = new List<FeedRow>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new FeedRow(
                reader.GetString(0), FeedShow.All, reader.IsDBNull(1) ? null : reader.GetString(1),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)),
                reader.IsDBNull(3) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)),
                reader.GetString(0), reader.IsDBNull(6) ? null : reader.GetString(6), null, reader.GetString(4), reader.GetString(5),
                reader.IsDBNull(7) ? null : reader.GetString(7), null, [],
                null, null, urgency, null, false, false, null, reader.GetInt64(8) != 0, reader.GetInt64(9) != 0));
        }

        return rows;
    }

    /// <summary>
    /// A saved filter's critical events, as one indexed set of ids: those whose kept verdict names the filter critical (the partial index
    /// <c>event_verdicts_critical</c>), and, from before the switch with no verdict, those its rule's match was given critical (F5b's fallback, the
    /// filter's id being its rule's; <c>alert_matches_by_urgency</c>). Not switched yet: the rule's critical matches alone.
    /// </summary>
    private string EventCritical(SqliteCommand command, string savedId)
    {
        command.Parameters.AddWithValue("$savedId", savedId);
        if (verdictsFrom?.Invoke() is not { } from)
        {
            return "events.id IN (SELECT event_id FROM alert_matches WHERE urgency = 'critical' AND rule_id = $savedId AND event_id IS NOT NULL)";
        }

        command.Parameters.AddWithValue("$switched", from.ToUnixTimeMilliseconds());
        return """
            events.id IN (
                SELECT v.event_id FROM event_verdicts v WHERE v.critical <> '[]' AND EXISTS (SELECT 1 FROM json_each(v.critical) u WHERE u.value = $savedId)
                UNION ALL
                SELECT m.event_id FROM alert_matches m
                WHERE m.urgency = 'critical' AND m.rule_id = $savedId AND m.start_ms < $switched AND m.event_id IS NOT NULL
                    AND NOT EXISTS (SELECT 1 FROM event_verdicts w WHERE w.event_id = m.event_id))
            """;
    }

    private bool IsCriticalEvent(string id, string savedId)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT EXISTS (SELECT 1 FROM events WHERE events.id = $id AND {EventCritical(command, savedId)});";
        command.Parameters.AddWithValue("$id", id);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
    }

    /// <summary>
    /// The condition that leaves out a camera's status reports (its processor load, a restart, a clock sync are in Logs,
    /// never in the feed); empty when the log holds none. The class is decided in C# (<see cref="EventClasses.IsCameraStatus"/>), so the
    /// condition names the camera kinds of the log that are status, read with a loose index scan as the search reads its types. The box's
    /// own events are not a camera's and stay.
    /// </summary>
    private static string NotCameraStatus(SqliteConnection connection, FilterSql sql)
    {
        var types = new List<string>();
        foreach (string source in CameraEventSources.All)
        {
            var status = new List<string>();
            using (SqliteCommand kinds = connection.CreateCommand())
            {
                kinds.CommandText = """
                    WITH RECURSIVE k(kind) AS (
                      SELECT (SELECT MIN(kind) FROM events WHERE source = $source)
                      UNION ALL
                      SELECT (SELECT MIN(kind) FROM events WHERE source = $source AND kind > k.kind) FROM k WHERE k.kind IS NOT NULL
                    )
                    SELECT kind FROM k WHERE kind IS NOT NULL;
                    """;
                kinds.Parameters.AddWithValue("$source", source);
                using SqliteDataReader reader = kinds.ExecuteReader();
                while (reader.Read())
                {
                    string kind = reader.GetString(0);
                    if (EventClasses.IsCameraStatus(source, kind))
                    {
                        status.Add(kind);
                    }
                }
            }

            if (status.Count > 0)
            {
                types.Add($"(events.source = {sql.List([source])} AND events.kind IN ({sql.List(status)}))");
            }
        }

        return types.Count == 0 ? string.Empty : $"NOT ({string.Join(" OR ", types)})";
    }

    private static List<FeedRow> ReadAlerts(SqliteCommand command)
    {
        var rows = new List<FeedRow>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new FeedRow(
                reader.GetString(0), FeedShow.Alerts, reader.GetString(1),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)),
                reader.IsDBNull(3) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetDouble(10),
                Zones(reader.GetString(11)),
                reader.GetString(12), reader.GetString(13), reader.GetString(14), reader.GetString(15),
                reader.GetInt64(16) != 0, reader.GetInt64(17) != 0,
                reader.IsDBNull(18) ? null : reader.GetString(18)));
        }

        return rows;
    }

    private static string[] Zones(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<string[]>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
