
using System.Globalization;
using System.Text.Json;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Analysis;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>What <see cref="EventStore.List"/> is asked for. Every filter that is null is not applied.</summary>
/// <param name="From">Events that started at or after this.</param>
/// <param name="To">Events that started before this.</param>
/// <param name="BeforeId">The id of the last event of the previous page: the page continues below it.</param>
/// <param name="Limit">The most rows to return.</param>
public sealed record EventQuery(DateTimeOffset? From, DateTimeOffset? To, string? Source, string? Kind, string? CameraId, string? BeforeId, int Limit)
{
    /// <summary>Events of any one of these cameras (a grid's): one paged query for the set. Not applied when null or empty.</summary>
    public IReadOnlyList<string>? AnyCameraOf { get; init; }

    /// <summary>The feed's one filter: include and leave out, zones by id, labels through the objects. Not applied when null.</summary>
    public Domain.Alerts.ResolvedFilter? Filter { get; init; }

    /// <summary>Events of any one of these severities (System, Health's history). Not applied when null or empty.</summary>
    public IReadOnlyList<Domain.Events.EventSeverity>? AnySeverityOf { get; init; }

    /// <summary>Only events about a camera: none about the whole server.</summary>
    public bool OfACamera { get; init; }
}

/// <summary>
/// The event log: <c>events</c> in <c>logs.sqlite</c>. Events are listed newest first by id, and ids sort by
/// the time an event started (<see cref="EventIds"/>), so a page is "the rows below this id".
/// <para>
/// Every insert and update takes the next number of the journal in its own transaction, so a program can read what changed after the last
/// number it has (<see cref="ChangedAfter"/>). Writes come one at a time, so a number is never seen before a lower one. A deletion takes
/// none: the events are simply gone. Neither does the one statement that takes a deleted module's facts out of the whole log
/// (<see cref="Modules.ModuleData"/>). Only an event still open then takes one, as a correction of the past, when the facts leave the copy
/// kept of it (<see cref="Events.OpenEvents.DropEnrichment"/>).
/// </para>
/// </summary>
/// <param name="bestFrames">Where the best frames of the purged objects are deleted, after the purge commits; none when null.</param>
/// <param name="crops">Where the crops of the purged objects' enrichments are deleted, after the purge commits; none when null.</param>
public sealed class EventStore(LogDatabase database, TimeProvider time, BestFrameStore? bestFrames = null, IEnrichmentCrops? crops = null)
{
    private static readonly JsonSerializerOptions DataOptions = new() { WriteIndented = false };

    /// <summary>How long <see cref="Kinds"/> keeps its answer: a new kind shows in the filter lists within this.</summary>
    public static readonly TimeSpan KindsMemo = TimeSpan.FromSeconds(30);

    private readonly Lock _kindsGate = new();
    private IReadOnlyList<(string Source, string Kind, string? CameraId)>? _kinds;
    private DateTimeOffset _kindsAt;

    private const string Columns = "id, source, kind, camera_id, severity, start_ms, end_ms, message, data";
    private const int ColumnCount = 9;

    /// <summary>
    /// The ids of objects deleted, with what hangs from them (their vectors among it), raised once the deleting transaction has committed:
    /// by the events purge and a source's deletion. An index of their vectors drops them.
    /// </summary>
    public event Action<IReadOnlyList<string>>? ObjectsGone;

    /// <summary>
    /// The mode active now (<c>home</c>, <c>away</c>), written on each new event as <c>events.mode</c> (2026-11-23). The mode clock sets
    /// it as it starts; null, or an answer of null, leaves the mode empty. Read at insert only: an event keeps the mode it started in.
    /// </summary>
    public Func<string?>? ActiveMode { get; set; }

    /// <summary>Writes a new event; one of the same id that is there is changed instead.</summary>
    /// <param name="past">A correction of the past (old footage read again): it takes a number, and is no live change. An event that was
    /// never live (<see cref="Domain.Analysis.NotLive"/>) is always one.</param>
    public void Insert(BoxEvent e, bool past = false)
    {
        ArgumentNullException.ThrowIfNull(e);
        database.Write((connection, transaction) => InsertIn(connection, transaction, e, past));
    }

    /// <summary><see cref="Insert"/> inside a transaction the caller holds.</summary>
    internal int InsertIn(SqliteConnection connection, SqliteTransaction transaction, BoxEvent e, bool past = false)
    {
        {
            long change = NextChange(connection, transaction)!.Value;
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, data, updated_ms, weak, found_later, mode, change, live_change)
                VALUES ($id, $source, $kind, $camera, $severity, $start, $end, $message, $data, $updated, $weak, $foundLater, $mode, $change, $liveChange)
                ON CONFLICT (id) DO UPDATE SET severity = excluded.severity, end_ms = excluded.end_ms,
                    message = excluded.message, data = excluded.data, updated_ms = excluded.updated_ms,
                    change = excluded.change, live_change = max(live_change, excluded.live_change);
                """;
            Bind(command, e);
            BindChange(command, e, change, past);

            // A weak detection is weak from its start; its data says so, and the column lets today's screens leave it out.
            command.Parameters.AddWithValue("$weak", Domain.Analysis.WeakDetections.Of(e.Data) ? 1 : 0);

            // Found by a second look at skipped frames: kept and shown, and it never protects footage.
            command.Parameters.AddWithValue("$foundLater", Domain.Analysis.FoundLater.Of(e.Data) ? 1 : 0);
            command.Parameters.AddWithValue("$mode", (object?)ActiveMode?.Invoke() ?? DBNull.Value);
            return command.ExecuteNonQuery();
        }
    }

    /// <summary>The mode an event started in (<c>events.mode</c>); null for an event from before modes, or one that is not there.</summary>
    public string? ModeOf(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT mode FROM events WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() as string;
    }

    /// <summary>Changes an event's severity, end, message and data. An id that is not there changes nothing and takes no number.</summary>
    /// <param name="past">As for <see cref="Insert"/>: a live change that came before it is still told, with the event as it is now.</param>
    public void Update(BoxEvent e, bool past = false)
    {
        ArgumentNullException.ThrowIfNull(e);
        database.Write((connection, transaction) =>
        {
            if (NextChange(connection, transaction, e.Id) is not { } change)
            {
                return 0;
            }

            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE events SET severity = $severity, end_ms = $end, message = $message, data = $data, updated_ms = $updated, found_later = $foundLater,
                    change = $change, live_change = max(live_change, $liveChange)
                WHERE id = $id;
                """;
            Bind(command, e);
            BindChange(command, e, change, past);

            // The column follows the data as on insert: a detection found later that a late-kept track joined is found later no more.
            command.Parameters.AddWithValue("$foundLater", Domain.Analysis.FoundLater.Of(e.Data) ? 1 : 0);
            return command.ExecuteNonQuery();
        });
    }

    /// <summary>
    /// The events that changed after the number <paramref name="after"/>, in the order of their numbers, each once and as it is now. Weak
    /// detections are left out, as on every screen; so are events from before the numbers. The next page is after
    /// <see cref="EventPage.Scanned"/>.
    /// </summary>
    /// <param name="live">Only live changes: no correction of the past, and no event that was never live.</param>
    public EventPage ChangedAfter(long after, int limit, bool live)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        using SqliteConnection connection = database.Connect();

        // One look at the database for both reads: a change committed between them would be counted as read and never given.
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        long last = Changes(connection, transaction).Last;
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = ChangedAfterQuery(live);
        command.Parameters.AddWithValue("$after", after);
        command.Parameters.AddWithValue("$limit", limit + 1L);
        var items = new List<(BoxEvent Event, long Change)>();
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                items.Add((ReadEvent(reader), reader.GetInt64(ColumnCount)));
            }
        }

        if (items.Count <= limit)
        {
            return new EventPage(items, last, false);
        }

        items.RemoveAt(limit);
        return new EventPage(items, items[^1].Change, true);
    }

    /// <summary>
    /// The query of <see cref="ChangedAfter"/>. The bare <c>&gt; 0</c> is what lets SQLite use the partial index, and it stands after the
    /// bound asked for: SQLite begins its search at the first of the two, and at zero it would pass over every number ever given.
    /// </summary>
    internal static string ChangedAfterQuery(bool live)
    {
        string number = live ? "live_change" : "change";
        return $"SELECT {Columns}, {number} FROM events WHERE {number} > $after AND {number} > 0 AND weak = 0 ORDER BY {number} LIMIT $limit;";
    }

    /// <summary>
    /// The journal's name and its last number: the last one given, or left out at a start. The number never falls, whatever is
    /// deleted. The name tells whose numbers they are: a new journal, and one put back from a copy
    /// (<see cref="Bullseye.Control.Host.Events.EventJournalMark"/>), has another.
    /// </summary>
    public (string Journal, long Last) Changes()
    {
        using SqliteConnection connection = database.Connect();
        return Changes(connection, null);
    }

    private static (string Journal, long Last) Changes(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT journal, last FROM event_changes;";
        using SqliteDataReader reader = command.ExecuteReader();
        reader.Read();
        return (reader.GetString(0), reader.GetInt64(1));
    }

    /// <summary>
    /// Gives the journal another random name and lets it go on from <paramref name="mark"/> at the least: left below the mark, it would look
    /// older at every start until it caught up.
    /// </summary>
    internal void BecomeAnotherJournal(long mark) => database.Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE event_changes SET journal = lower(hex(randomblob(16))), last = max(last, $mark);";
        command.Parameters.AddWithValue("$mark", mark);
        return command.ExecuteNonQuery();
    });

    /// <summary>
    /// Takes the last number ahead by <paramref name="step"/>, or to <paramref name="least"/> when that is higher: no change ever has the
    /// numbers between.
    /// </summary>
    internal void GoAhead(long step, long least) => database.Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE event_changes SET last = max(last + $step, $least);";
        command.Parameters.AddWithValue("$step", step);
        command.Parameters.AddWithValue("$least", least);
        return command.ExecuteNonQuery();
    });

    /// <summary>
    /// Takes the next number in the caller's transaction, so a write undone gives it back. With <paramref name="id"/>, only when that event
    /// is there; null when it is not, and then no number is taken.
    /// </summary>
    private static long? NextChange(SqliteConnection connection, SqliteTransaction transaction, string? id = null)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = id is null
            ? "UPDATE event_changes SET last = last + 1 RETURNING last;"
            : "UPDATE event_changes SET last = last + 1 WHERE EXISTS (SELECT 1 FROM events WHERE id = $id) RETURNING last;";
        if (id is not null)
        {
            command.Parameters.AddWithValue("$id", id);
        }

        return (long?)command.ExecuteScalar();
    }

    /// <summary>The numbers a write puts on its event: zero for the live one leaves the one it has.</summary>
    private static void BindChange(SqliteCommand command, BoxEvent e, long change, bool past)
    {
        command.Parameters.AddWithValue("$change", change);
        command.Parameters.AddWithValue("$liveChange", past || Domain.Analysis.NotLive.Of(e.Data) ? 0 : change);
    }

    /// <summary>One event by id, or null when there is none (or it was purged).</summary>
    public BoxEvent? Find(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM events WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return Read(command).FirstOrDefault();
    }

    /// <summary>One event by id as <see cref="List"/> would give it: null also for a weak detection and for a retired kind.</summary>
    public BoxEvent? FindListed(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM events WHERE id = $id AND {Listed};";
        command.Parameters.AddWithValue("$id", id);
        return Read(command).FirstOrDefault();
    }

    /// <summary>
    /// When the oldest event about one of <paramref name="cameras"/> began, or about any camera when null, of those <see cref="List"/> gives;
    /// null when there is none. Each camera's first is read from its own index.
    /// </summary>
    public DateTimeOffset? Oldest(IReadOnlyList<string>? cameras)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT start_ms FROM events WHERE {(cameras is null ? "camera_id IS NOT NULL" : "camera_id = $camera")} AND {Listed} ORDER BY id LIMIT 1;";
        SqliteParameter camera = command.Parameters.Add("$camera", SqliteType.Text);
        DateTimeOffset? oldest = null;
        foreach (string? one in cameras ?? (IReadOnlyList<string?>)[null])
        {
            camera.Value = (object?)one ?? DBNull.Value;
            if (command.ExecuteScalar() is long ms && DateTimeOffset.FromUnixTimeMilliseconds(ms) is var began && !(began >= oldest))
            {
                oldest = began;
            }
        }

        return oldest;
    }

    /// <summary>What a list leaves out whatever it is asked for: weak detections and the retired kinds.</summary>
    private static string Listed => RetiredEventKinds.NotRetired("source", "kind") is { Length: > 0 } notRetired ? $"weak = 0 AND {notRetired}" : "weak = 0";

    /// <summary>The events that have not ended, oldest first.</summary>
    public IReadOnlyList<BoxEvent> OpenEvents()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM events WHERE end_ms IS NULL ORDER BY id;";
        return Read(command);
    }

    /// <summary>
    /// What the footage that counted events protect is made from (<see cref="EventFootage.Protect"/>): every event about a
    /// camera, of a source and kind in <paramref name="counted"/>, that is open or ended at or after
    /// <paramref name="endedSince"/> (every ended one when null). A kind of null takes every kind of the source. Only the
    /// columns that decide the footage are read, and equal names share one string.
    /// <para>
    /// The counted pairs (the union over the stored cameras) only narrow the read: which event counts on which camera is
    /// still decided by <see cref="EventFootage.Protect"/>. They leave out the events of the box and the plain motion most
    /// installations do not count, through <c>events_by_type</c>. The end has no index, so the rows of the counted pairs are
    /// all visited; the log holds at most <see cref="Bullseye.Control.Host.Events.EventLogPurge.RowCap"/> rows, and the link
    /// reads this at most once every thirty seconds.
    /// </para>
    /// <para>
    /// <paramref name="withIds"/>: each row carries its event's id, for the reader of the filters' rules; today's path leaves
    /// it null and never reads the column.
    /// </para>
    /// <para>
    /// <paramref name="keptToo"/> (after the camera alarms conversion): the events whose kept verdict keeps footage are read too,
    /// whatever their source and kind (<c>event_verdicts</c>, beside the log).
    /// </para>
    /// </summary>
    public IReadOnlyList<EventFootageRow> FootageRows(DateTimeOffset? endedSince, IReadOnlyCollection<(string Source, string? Kind)> counted, bool withIds = false,
        bool keptToo = false)
    {
        ArgumentNullException.ThrowIfNull(counted);
        if (counted.Count == 0 && !keptToo)
        {
            return [];
        }

        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        var pairs = new List<string>(counted.Count);
        int n = 0;
        foreach ((string source, string? kind) in counted)
        {
            command.Parameters.AddWithValue($"$s{n}", source);
            if (kind is null)
            {
                pairs.Add($"source = $s{n}");
            }
            else
            {
                pairs.Add($"(source = $s{n} AND kind = $k{n})");
                command.Parameters.AddWithValue($"$k{n}", kind);
            }

            n++;
        }

        string ended = "1";
        if (endedSince is { } since)
        {
            ended = "end_ms IS NULL OR end_ms >= $since";
            command.Parameters.AddWithValue("$since", since.ToUnixTimeMilliseconds());
        }

        // An event is an alert's when one of its objects is in a review item that alerted (objects_by_event, then the item's key).
        // A weak detection keeps no footage by its kind; a rule of a filter that asks for weak detections can still keep it, by its verdict.
        // One found later keeps none at all: it was never live, and the recording it came from goes as it would have.
        string[] counting = pairs.Count > 0 ? [$"(({string.Join(" OR ", pairs)}) AND weak = 0)"] : [];
        command.CommandText = $"""
            SELECT camera_id, source, kind, start_ms, end_ms,
                EXISTS (SELECT 1 FROM objects o JOIN review_items r ON r.id = o.review_item_id WHERE o.event_id = events.id AND r.severity = '{ObjectStore.Alert}'){(withIds ? ", id" : string.Empty)}
            FROM events WHERE ({string.Join(" OR ", [.. counting, .. keptToo ? ["id IN (SELECT event_id FROM event_verdicts WHERE keeps = 1)"] : Array.Empty<string>()])})
                AND camera_id IS NOT NULL AND found_later = 0 AND ({ended});
            """;
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        string Shared(string name) => names.TryGetValue(name, out string? kept) ? kept : names[name] = name;

        var rows = new List<EventFootageRow>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new EventFootageRow(
                Shared(reader.GetString(0)),
                Shared(reader.GetString(1)),
                Shared(reader.GetString(2)),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)),
                reader.IsDBNull(4) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)),
                reader.GetInt64(5) != 0,
                withIds ? reader.GetString(6) : null));
        }

        return rows;
    }

    /// <summary>
    /// Every combination of source, kind and camera the log holds an event of (read from an index, and kept for <see cref="KindsMemo"/>), sorted by source, kind and camera. The caller judges
    /// which of them a user may see (for the filter lists), so a camera is named here and an event about the whole box has none.
    /// </summary>
    public IReadOnlyList<(string Source, string Kind, string? CameraId)> Kinds()
    {
        DateTimeOffset now = time.GetUtcNow();
        lock (_kindsGate)
        {
            if (_kinds is not null && now - _kindsAt < KindsMemo)
            {
                return _kinds;
            }
        }

        IReadOnlyList<(string, string, string?)> read = ReadKinds();
        lock (_kindsGate)
        {
            _kinds = read;
            _kindsAt = now;
        }

        return read;
    }

    private List<(string Source, string Kind, string? CameraId)> ReadKinds()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        // Named, because migration 4's events_by_camera_type holds the same three columns and would draw the planner into a sort.
        // A kind or camera seen only in weak detections is not offered (the index holds no weak row).
        command.CommandText = "SELECT DISTINCT source, kind, camera_id FROM events INDEXED BY events_kinds WHERE weak = 0 ORDER BY source, kind, camera_id;";
        var kinds = new List<(string, string, string?)>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (!RetiredEventKinds.Has(reader.GetString(0), reader.GetString(1)))
            {
                kinds.Add((reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
            }
        }

        return kinds;
    }

    /// <summary>Events newest first, by id.</summary>
    public IReadOnlyList<BoxEvent> List(EventQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = ListCommand(connection, query);
        return Read(command);
    }

    /// <summary>The query plan of <see cref="List"/>, a line for each step (a test's look).</summary>
    internal IReadOnlyList<string> ListPlan(EventQuery query)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = ListCommand(connection, query);
        command.CommandText = "EXPLAIN QUERY PLAN " + command.CommandText;
        var steps = new List<string>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            steps.Add(reader.GetString(3));
        }

        return steps;
    }

    private static SqliteCommand ListCommand(SqliteConnection connection, EventQuery query)
    {
        SqliteCommand command = connection.CreateCommand();
        // The event log shows only what passes the camera's threshold, as before weak detections were kept.
        List<string> where = ["weak = 0"];
        if (query.From is { } from)
        {
            where.Add("start_ms >= $from");
            command.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
        }

        if (query.To is { } to)
        {
            where.Add("start_ms < $to");
            command.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());
        }

        if (query.Source is not null)
        {
            where.Add("source = $source");
            command.Parameters.AddWithValue("$source", query.Source);
        }

        if (query.Kind is not null)
        {
            where.Add("kind = $kind");
            command.Parameters.AddWithValue("$kind", query.Kind);
        }

        if (query.CameraId is not null)
        {
            where.Add("camera_id = $camera");
            command.Parameters.AddWithValue("$camera", query.CameraId);
        }

        if (query.OfACamera)
        {
            where.Add("camera_id IS NOT NULL");
        }

        if (query.AnyCameraOf is { Count: > 0 } cameras)
        {
            List<string> names = [];
            for (int i = 0; i < cameras.Count; i++)
            {
                string name = "$camera" + i.ToString(CultureInfo.InvariantCulture);
                names.Add(name);
                command.Parameters.AddWithValue(name, cameras[i]);
            }

            where.Add("camera_id IN (" + string.Join(", ", names) + ")");
        }

        if (query.AnySeverityOf is { Count: > 0 } severities)
        {
            List<string> names = [];
            foreach (Domain.Events.EventSeverity severity in severities.Distinct())
            {
                string name = "$severity" + names.Count.ToString(CultureInfo.InvariantCulture);
                names.Add(name);
                command.Parameters.AddWithValue(name, SeverityName(severity));
            }

            where.Add("severity IN (" + string.Join(", ", names) + ")");
        }

        if (query.BeforeId is not null)
        {
            where.Add("id < $before");
            command.Parameters.AddWithValue("$before", query.BeforeId);
        }

        // The one filter beyond the lanes: leave-out lists, and "In zone" and labels through the event's objects.
        if (query.Filter is { } filter && new FilterSql(command, "$f").Where(filter, "camera_id", "source", "kind", "o.event_id = events.id") is { Length: > 0 } filtered)
        {
            where.Add(filtered);
        }

        if (RetiredEventKinds.NotRetired("source", "kind") is { Length: > 0 } notRetired)
        {
            where.Add(notRetired);
        }

        string clause = where.Count == 0 ? string.Empty : "WHERE " + string.Join(" AND ", where) + ' ';
        command.CommandText = $"SELECT {Columns} FROM events {clause}ORDER BY id DESC LIMIT $limit;";
        command.Parameters.AddWithValue("$limit", Math.Max(0, query.Limit));
        return command;
    }

    /// <summary>
    /// Removes events that have ended and started before <paramref name="olderThan"/>, then the oldest
    /// ended ones beyond <paramref name="keepAtMost"/> rows in all. An event that has not ended is never
    /// removed: it is still true, however long it has lasted. Neither is an event that <paramref name="kept"/>
    /// names, whatever its age and the count: its footage is still protected, and the footage keeps it.
    /// </summary>
    /// <param name="kept">Events whose footage is still protected; none when null or empty.</param>
    /// <returns>How many rows went.</returns>
    /// <remarks>
    /// The objects of exactly the events removed go in the same transaction, found by their event ids through
    /// <c>objects_by_event</c>, with their links, and then the closed review items those objects leave empty, with their review marks
    ///: the work is proportional to the rows removed, and the <c>objects</c> table is never scanned. The enrichments and
    /// tier-2 jobs of those objects go too (a plate read follows event retention). The best frames and enrichment crops
    /// of the objects removed are deleted once the transaction has committed, so a purge undone leaves every file.
    /// </remarks>
    /// <param name="weakOlderThan">Weak detections that started before this go too, unless a rule kept their footage; they never count
    /// toward <paramref name="keepAtMost"/>. Null keeps them as long as any other row.</param>
    public int Purge(DateTimeOffset olderThan, int keepAtMost, IReadOnlyCollection<KeptEvents>? kept = null, DateTimeOffset? weakOlderThan = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(keepAtMost);
        kept ??= [];
        var frames = new List<string>();
        var cropRefs = new List<string>();
        var objects = new List<string>();
        int purged = database.Write((connection, transaction) =>
        {
            var removed = new List<string>();
            using (SqliteCommand byAge = connection.CreateCommand())
            {
                byAge.Transaction = transaction;

                // Ids begin with the start time, so "started before" is a range of the primary key and reads no other row.
                byAge.CommandText = $"{KeptTable(byAge, kept)}DELETE FROM events WHERE id < $before AND end_ms IS NOT NULL{NotKept(kept)} RETURNING id;";
                byAge.Parameters.AddWithValue("$before", EventIds.Prefix(olderThan));
                ReadIds(byAge, removed);
            }

            if (weakOlderThan is { } weakBefore)
            {
                using SqliteCommand weak = connection.CreateCommand();
                weak.Transaction = transaction;
                weak.CommandText = $"{KeptTable(weak, kept)}DELETE FROM events WHERE id < $before AND end_ms IS NOT NULL AND weak = 1{NotKept(kept)} AND id NOT IN (SELECT event_id FROM event_verdicts WHERE keeps = 1) RETURNING id;";
                weak.Parameters.AddWithValue("$before", EventIds.Prefix(weakBefore));
                ReadIds(weak, removed);
            }

            using SqliteCommand byCount = connection.CreateCommand();
            byCount.Transaction = transaction;
            string notKept = NotKept(kept);
            // The rows that stay whatever the count: the open ones and the kept ones.
            string isKept = kept.Count == 0 ? string.Empty : $" OR (end_ms IS NOT NULL AND {KeptRow})";
            byCount.CommandText = $"""
                {KeptTable(byCount, kept)}DELETE FROM events WHERE end_ms IS NOT NULL{notKept} AND id IN (
                    SELECT id FROM events WHERE end_ms IS NOT NULL AND weak = 0{notKept} ORDER BY id DESC
                    LIMIT -1 OFFSET MAX(0, $keep - (SELECT COUNT(*) FROM events WHERE weak = 0 AND (end_ms IS NULL{isKept}))))
                RETURNING id;
                """;
            byCount.Parameters.AddWithValue("$keep", keepAtMost);
            ReadIds(byCount, removed);
            frames.Clear();
            cropRefs.Clear();
            objects.Clear();
            PurgeObjects(connection, transaction, removed, objects, frames, cropRefs);
            return removed.Count;
        });

        if (objects.Count > 0)
        {
            ObjectsGone?.Invoke(objects);
        }

        if (frames.Count > 0)
        {
            bestFrames?.Delete(frames);
        }

        if (cropRefs.Count > 0)
        {
            crops?.Delete(cropRefs);
        }

        return purged;
    }

    /// <summary>
    /// Removes the ended events named, and what hangs from them as a purge removes it: their objects, links, enrichments, best frames and crops. Only
    /// those ids: an open event or one already gone is left as it is, so it may be asked again. Returns how many went.
    /// </summary>
    public int Delete(IReadOnlyCollection<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
        {
            return 0;
        }

        var frames = new List<string>();
        var cropRefs = new List<string>();
        var objects = new List<string>();
        string[] named = [.. ids.Distinct(StringComparer.Ordinal)];
        int deleted = database.Write((connection, transaction) =>
        {
            var removed = new List<string>();
            for (int at = 0; at < named.Length; at += ObjectBatch)
            {
                int count = Math.Min(ObjectBatch, named.Length - at);
                using SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"DELETE FROM events WHERE id IN ({Names("$e", count)}) AND end_ms IS NOT NULL RETURNING id;";
                for (int n = 0; n < count; n++)
                {
                    command.Parameters.AddWithValue($"$e{n}", named[at + n]);
                }

                ReadIds(command, removed);
            }

            frames.Clear();
            cropRefs.Clear();
            objects.Clear();
            PurgeObjects(connection, transaction, removed, objects, frames, cropRefs);
            return removed.Count;
        });

        if (objects.Count > 0)
        {
            ObjectsGone?.Invoke(objects);
        }

        if (frames.Count > 0)
        {
            bestFrames?.Delete(frames);
        }

        if (cropRefs.Count > 0)
        {
            crops?.Delete(cropRefs);
        }

        return deleted;
    }

    /// <summary>
    /// What hangs from one source's objects: enrichments (plate reads, faces), tier-2 jobs and vectors (<c>embeddings</c>), by the
    /// module whose they are. Read in
    /// <paramref name="transaction"/> when given, so a deletion counts exactly what it deletes.
    /// </summary>
    /// <param name="moduleKinds">The kinds of the source that are modules' events (a module's tier-2 event), by kind, with the
    /// module whose they are: counted as that module's <c>events</c>.</param>
    public static IReadOnlyList<SourceDependent> DependentsOf(SqliteConnection connection, SqliteTransaction? transaction, string source,
        IReadOnlyDictionary<string, string>? moduleKinds = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var dependents = new List<SourceDependent>();
        foreach ((string kind, string module) in moduleKinds ?? new Dictionary<string, string>())
        {
            using SqliteCommand count = connection.CreateCommand();
            count.Transaction = transaction;
            count.CommandText = "SELECT COUNT(*) FROM events WHERE source = $source AND kind = $kind;";
            count.Parameters.AddWithValue("$source", source);
            count.Parameters.AddWithValue("$kind", kind);
            int n = Convert.ToInt32(count.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            if (n > 0)
            {
                dependents.Add(new SourceDependent(module, "events", n));
            }
        }

        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT module, 'enrichments', COUNT(*) FROM enrichments WHERE object_id IN (SELECT id FROM objects WHERE source = $source) GROUP BY module"
            + " UNION ALL SELECT module, 'tier2_jobs', COUNT(*) FROM tier2_jobs WHERE object_id IN (SELECT id FROM objects WHERE source = $source) GROUP BY module"
            + " UNION ALL SELECT module, 'embeddings', COUNT(*) FROM embeddings WHERE owner_kind = 'object'"
            + " AND owner_id IN (SELECT id FROM objects WHERE source = $source) GROUP BY module"
            + " ORDER BY 1, 2;";
        command.Parameters.AddWithValue("$source", source);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            dependents.Add(new SourceDependent(reader.GetString(0), reader.GetString(1), reader.GetInt32(2)));
        }

        return dependents;
    }

    /// <summary>What hangs from one source's objects, read now (<see cref="DependentsOf(SqliteConnection, SqliteTransaction?, string)"/>).</summary>
    public IReadOnlyList<SourceDependent> DependentsOf(string source, IReadOnlyDictionary<string, string>? moduleKinds = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(source);
        using SqliteConnection connection = database.Connect();
        return DependentsOf(connection, null, source, moduleKinds);
    }

    /// <summary>
    /// Deletes everything of one source: its events, with their objects, the rules' matches, marks and verdicts, as the purge does,
    /// then the objects of the source that no such event held; with them their links from either side, the enrichments, tier-2
    /// jobs and vectors that hang from them (other modules' rows, counted by module first), and the review items left empty.
    /// <paramref name="also"/> runs in the same transaction and returns its own counts. The best frames and crops go last, once the rows
    /// are gone. Another source's events and objects stay: a link to one of them goes, the object stays (sources never merge).
    /// </summary>
    /// <param name="expectedDependents">How many other modules' rows the confirmation named. Counted again inside the transaction: when
    /// it differs, nothing is deleted and the answer is <see cref="SourceDeletion.Refused"/> with the rows as they are now.</param>
    /// <param name="moduleKinds">The kinds of the source that are modules' events: they go too, counted as those modules' dependents and
    /// not in <see cref="SourceDeletion.Events"/>.</param>
    public SourceDeletion DeleteSource(string source, Func<SqliteConnection, SqliteTransaction, IReadOnlyDictionary<string, int>>? also = null,
        int? expectedDependents = null, IReadOnlyDictionary<string, string>? moduleKinds = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(source);
        var frames = new List<string>();
        var cropRefs = new List<string>();
        var objects = new List<string>();
        SourceDeletion deleted = database.Write((connection, transaction) =>
        {
            IReadOnlyList<SourceDependent> dependents = DependentsOf(connection, transaction, source, moduleKinds);
            int moduleEvents = dependents.Where(dependent => dependent.Table == "events").Sum(dependent => dependent.Count);
            if (expectedDependents is { } expected && dependents.Sum(dependent => dependent.Count) != expected)
            {
                return new SourceDeletion(0, 0, 0, dependents, new Dictionary<string, int>()) { Refused = true };
            }

            var removed = new List<string>();
            using (SqliteCommand events = connection.CreateCommand())
            {
                events.Transaction = transaction;
                events.CommandText = "DELETE FROM events WHERE source = $source RETURNING id;";
                events.Parameters.AddWithValue("$source", source);
                ReadIds(events, removed);
            }

            var items = new List<string>();
            objects.Clear();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            DeleteEventRows(connection, transaction, removed, items, seen, objects, frames);
            using (SqliteCommand rest = connection.CreateCommand())
            {
                rest.Transaction = transaction;
                rest.CommandText = "DELETE FROM objects WHERE source = $source RETURNING review_item_id, id, best_frame_ref;";
                rest.Parameters.AddWithValue("$source", source);
                ReadObjects(rest, items, seen, objects, frames);
            }

            int links = PurgeObjectRows(connection, transaction, objects, items, cropRefs);
            IReadOnlyDictionary<string, int> extra = also?.Invoke(connection, transaction) ?? new Dictionary<string, int>();
            return new SourceDeletion(removed.Count - moduleEvents, objects.Count, links, dependents, extra);
        });

        if (!deleted.Refused && objects.Count > 0)
        {
            ObjectsGone?.Invoke(objects);
        }

        if (frames.Count > 0)
        {
            bestFrames?.Delete(frames);
        }

        if (cropRefs.Count > 0)
        {
            crops?.Delete(cropRefs);
        }

        return deleted;
    }

    /// <summary>How many ids one statement of the objects purge names.</summary>
    internal const int ObjectBatch = 500;

    /// <summary>
    /// Removes the objects of the events <paramref name="eventIds"/>, in batches through <c>objects_by_event</c>, then those of the
    /// review items they belonged to that are closed and hold no object any more. Runs in the purge's own transaction.
    /// </summary>
    private static void PurgeObjects(SqliteConnection connection, SqliteTransaction transaction, List<string> eventIds, List<string> objects,
        List<string> frames, List<string> cropRefs)
    {
        var items = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        DeleteEventRows(connection, transaction, eventIds, items, seen, objects, frames);
        PurgeObjectRows(connection, transaction, objects, items, cropRefs);
    }

    /// <summary>
    /// Removes the rules' matches, marks and verdicts of the events <paramref name="eventIds"/> and their objects, in batches through
    /// <c>objects_by_event</c>, collecting the objects, their review items and best frames.
    /// </summary>
    private static void DeleteEventRows(SqliteConnection connection, SqliteTransaction transaction, List<string> eventIds, List<string> items,
        HashSet<string> seen, List<string> objects, List<string> frames)
    {
        for (int at = 0; at < eventIds.Count; at += ObjectBatch)
        {
            int count = Math.Min(ObjectBatch, eventIds.Count - at);

            // The alert rules' matches of the events go with them, through alert_matches_by_event, and their reviewed marks
            // first; so do the rules' verdicts of them.
            using (SqliteCommand matches = connection.CreateCommand())
            {
                matches.Transaction = transaction;
                matches.CommandText = $"""
                    DELETE FROM alert_marks WHERE alert_id IN (SELECT id FROM alert_matches WHERE event_id IN ({Names("$e", count)}));
                    DELETE FROM alert_matches WHERE event_id IN ({Names("$e", count)});
                    DELETE FROM event_verdicts WHERE event_id IN ({Names("$e", count)});
                    """;
                for (int n = 0; n < count; n++)
                {
                    matches.Parameters.AddWithValue($"$e{n}", eventIds[at + n]);
                }

                matches.ExecuteNonQuery();
            }

            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = ObjectsDelete(count);
            for (int n = 0; n < count; n++)
            {
                command.Parameters.AddWithValue($"$e{n}", eventIds[at + n]);
            }

            ReadObjects(command, items, seen, objects, frames);
        }
    }

    /// <summary>Reads what an objects delete returned: each review item once, each object, and each best frame.</summary>
    private static void ReadObjects(SqliteCommand command, List<string> items, HashSet<string> seen, List<string> objects, List<string> frames)
    {
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (!reader.IsDBNull(0) && seen.Add(reader.GetString(0)))
            {
                items.Add(reader.GetString(0));
            }

            objects.Add(reader.GetString(1));
            if (!reader.IsDBNull(2))
            {
                frames.Add(reader.GetString(2));
            }
        }
    }

    /// <summary>
    /// Removes what hangs from objects removed: their links from either side, their enrichments with the crops they name and their
    /// tier-2 jobs, and the review items they leave closed and empty. Returns how many links went.
    /// </summary>
    private static int PurgeObjectRows(SqliteConnection connection, SqliteTransaction transaction, List<string> objects, List<string> items,
        List<string> cropRefs)
    {
        int links = 0;

        // The links of the objects removed, from either side (the key, then object_links_by_b).
        for (int at = 0; at < objects.Count; at += ObjectBatch)
        {
            int count = Math.Min(ObjectBatch, objects.Count - at);
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = LinksDelete(count);
            for (int n = 0; n < count; n++)
            {
                command.Parameters.AddWithValue($"$o{n}", objects[at + n]);
            }

            links += command.ExecuteNonQuery();

            // Their enrichments (through enrichments_by_object) with the crops they name, their tier-2 jobs (tier2_jobs_by_object) and
            // their vectors (embeddings_by_owner): a face's crop and vector go with its object.
            using SqliteCommand derived = connection.CreateCommand();
            derived.Transaction = transaction;
            derived.CommandText = EnrichmentsDelete(count);
            for (int n = 0; n < count; n++)
            {
                derived.Parameters.AddWithValue($"$o{n}", objects[at + n]);
            }

            using SqliteDataReader reader = derived.ExecuteReader();
            do
            {
                while (reader.Read())
                {
                    if (!reader.IsDBNull(0))
                    {
                        cropRefs.Add(reader.GetString(0));
                    }
                }
            }
            while (reader.NextResult());
        }

        for (int at = 0; at < items.Count; at += ObjectBatch)
        {
            int count = Math.Min(ObjectBatch, items.Count - at);
            // The reviewed marks are the feed rows' (alert_marks), removed with the rows above.
            var gone = new List<string>();
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = ItemsDelete(count);
            for (int n = 0; n < count; n++)
            {
                command.Parameters.AddWithValue($"$i{n}", items[at + n]);
            }

            ReadIds(command, gone);
        }

        return links;
    }

    /// <summary>
    /// The statement that removes the objects of <paramref name="count"/> events, <c>$e0</c> on, and returns the review item, id and best
    /// frame of each.
    /// </summary>
    internal static string ObjectsDelete(int count) =>
        $"DELETE FROM objects WHERE event_id IN ({Names("$e", count)}) RETURNING review_item_id, id, best_frame_ref;";

    /// <summary>The statement that removes the links of <paramref name="count"/> objects, <c>$o0</c> on, from either side.</summary>
    internal static string LinksDelete(int count)
    {
        string names = Names("$o", count);
        return $"DELETE FROM object_links WHERE object_id_a IN ({names}) OR object_id_b IN ({names});";
    }

    /// <summary>
    /// The statements that remove the enrichments of <paramref name="count"/> objects, <c>$o0</c> on, returning the crop each names,
    /// and then their tier-2 jobs and their vectors (through embeddings_by_owner). Only the first returns rows.
    /// </summary>
    internal static string EnrichmentsDelete(int count)
    {
        string names = Names("$o", count);
        return $"DELETE FROM enrichments WHERE object_id IN ({names}) RETURNING crop_ref; DELETE FROM tier2_jobs WHERE object_id IN ({names});"
            + $" DELETE FROM embeddings WHERE owner_kind = 'object' AND owner_id IN ({names});"
            + $" DELETE FROM tier2_catchup WHERE owner_kind = 'object' AND owner_id IN ({names});";
    }

    /// <summary>
    /// The statement that removes those of <paramref name="count"/> review items, <c>$i0</c> on, that are closed and hold no object, and
    /// returns their ids.
    /// </summary>
    internal static string ItemsDelete(int count)
    {
        string names = Names("$i", count);
        return $"DELETE FROM review_items WHERE id IN ({names}) AND end_ms IS NOT NULL"
            + $" AND id NOT IN (SELECT review_item_id FROM objects WHERE review_item_id IN ({names})) RETURNING id;";
    }

    private static string Names(string prefix, int count) => string.Join(", ", Enumerable.Range(0, count).Select(n => prefix + n.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    private static void ReadIds(SqliteCommand command, List<string> ids)
    {
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }
    }

    /// <summary>The <c>WITH</c> clause that lists <paramref name="kept"/> as a table, with its parameters; empty when there are none.</summary>
    private static string KeptTable(SqliteCommand command, IReadOnlyCollection<KeptEvents> kept)
    {
        if (kept.Count == 0)
        {
            return string.Empty;
        }

        var rows = new List<string>(kept.Count);
        int n = 0;
        foreach (KeptEvents rule in kept)
        {
            rows.Add($"($c{n}, $s{n}, $k{n}, $e{n}, $b{n})");
            command.Parameters.AddWithValue($"$c{n}", rule.CameraId);
            command.Parameters.AddWithValue($"$s{n}", (object?)rule.Source ?? DBNull.Value);
            command.Parameters.AddWithValue($"$k{n}", (object?)rule.Kind ?? DBNull.Value);
            command.Parameters.AddWithValue($"$e{n}", rule.EndedSince.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue($"$b{n}", (object?)rule.StartedBefore?.ToUnixTimeMilliseconds() ?? DBNull.Value);
            n++;
        }

        return $"WITH kept (camera_id, source, kind, ended_since, started_before) AS (VALUES {string.Join(", ", rows)}) ";
    }

    /// <summary>True for a row of <c>events</c> that a rule of the <c>kept</c> table names.</summary>
    private const string KeptRow = "EXISTS (SELECT 1 FROM kept WHERE kept.camera_id = events.camera_id"
        + " AND (kept.source = events.source AND (kept.kind IS NULL OR kept.kind = events.kind)"
        + " OR kept.source IS NULL AND events.id IN (SELECT event_id FROM event_verdicts WHERE keeps = 1))"
        + " AND events.end_ms >= kept.ended_since AND (kept.started_before IS NULL OR events.start_ms < kept.started_before))";

    /// <summary>The condition that leaves out the rows a rule of <paramref name="kept"/> names; empty when there are none.</summary>
    private static string NotKept(IReadOnlyCollection<KeptEvents> kept) => kept.Count == 0 ? string.Empty : " AND NOT " + KeptRow;

    private void Bind(SqliteCommand command, BoxEvent e)
    {
        command.Parameters.AddWithValue("$id", e.Id);
        command.Parameters.AddWithValue("$source", e.Source);
        command.Parameters.AddWithValue("$kind", e.Kind);
        command.Parameters.AddWithValue("$camera", (object?)e.CameraId ?? DBNull.Value);
        command.Parameters.AddWithValue("$severity", SeverityName(e.Severity));
        command.Parameters.AddWithValue("$start", e.StartUtc.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$end", e.EndUtc is { } end ? end.ToUnixTimeMilliseconds() : DBNull.Value);
        command.Parameters.AddWithValue("$message", e.Message);
        command.Parameters.AddWithValue("$data", JsonSerializer.Serialize(e.Data, DataOptions));

        command.Parameters.AddWithValue("$updated", time.GetUtcNow().ToUnixTimeMilliseconds());
    }

    private static List<BoxEvent> Read(SqliteCommand command)
    {
        List<BoxEvent> events = [];
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            events.Add(ReadEvent(reader));
        }

        return events;
    }

    /// <summary>The event of a row that begins with <see cref="Columns"/>.</summary>
    private static BoxEvent ReadEvent(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.IsDBNull(3) ? null : reader.GetString(3),
        ParseSeverity(reader.GetString(4)),
        DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5)),
        reader.IsDBNull(6) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6)),
        reader.GetString(7),
        ParseData(reader.GetString(8)));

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

    internal static string SeverityName(EventSeverity severity) => severity switch
    {
        EventSeverity.Info => "info",
        EventSeverity.Warning => "warning",
        EventSeverity.Error => "error",
        _ => throw new ArgumentOutOfRangeException(nameof(severity), severity.ToString(), "Not a severity."),
    };

    private static EventSeverity ParseSeverity(string name) => name switch
    {
        "info" => EventSeverity.Info,
        "error" => EventSeverity.Error,

        // A word this release does not know is shown as a warning, like the media core's unknown severity.
        _ => EventSeverity.Warning,
    };
}

/// <summary>
/// Events the purge keeps whatever their age: those of one camera, one source and one kind (every kind when
/// <paramref name="Kind"/> is null) that ended at or after <paramref name="EndedSince"/>. A null <paramref name="Source"/> is the events of
/// the camera whose kept verdict keeps footage (a keep-footage rule's filter passed them); <paramref name="StartedBefore"/>, when
/// given, only those that started before it.
/// </summary>
public readonly record struct KeptEvents(string CameraId, string? Source, string? Kind, DateTimeOffset EndedSince, DateTimeOffset? StartedBefore = null);

/// <summary>One page of the changes of events (<see cref="EventStore.ChangedAfter"/>).</summary>
/// <param name="Items">The events in the order of their numbers, each with the number it was found by.</param>
/// <param name="Scanned">How far the page read: the last item's number when there is more, else the journal's last number, so
/// that a reader moves past the changes its list leaves out.</param>
/// <param name="More">Whether there are changes after this page.</param>
public sealed record EventPage(IReadOnlyList<(BoxEvent Event, long Change)> Items, long Scanned, bool More);

/// <summary>Rows of a module that hang from one source's objects: <paramref name="Count"/> rows of <paramref name="Table"/>.</summary>
public sealed record SourceDependent(string Module, string Table, int Count);

/// <summary>
/// What <see cref="EventStore.DeleteSource"/> deleted: events, objects and links of the source, the other modules' rows that hung from
/// them (as deleted), and the counts of what ran with it in the same transaction. <see cref="Refused"/>: the other modules' rows were not
/// those the confirmation named, so nothing went, and <paramref name="Dependents"/> are the rows as they are now.
/// </summary>
public sealed record SourceDeletion(int Events, int Objects, int Links, IReadOnlyList<SourceDependent> Dependents, IReadOnlyDictionary<string, int> Also)
{
    public bool Refused { get; init; }
}
