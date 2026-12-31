using System.Globalization;
using Bullseye.Control.Domain.Events;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// Reads one list of events (<see cref="EventStore.List"/>), newest first. A list that finds fewer events than it may hold is read to its
/// end, and one of a rare kind, of a quiet camera or of the last ten minutes would so read the whole log. So a list is read in parts that
/// hold little else than what is asked for, each a piece of one index in the order of the ids:
/// <list type="bullet">
/// <item>with a kind or a source, a part for each source, kind and camera that has events of it (<c>events_kinds</c>);</item>
/// <item>else, with cameras, a part for each of them (<c>events_cameras</c>);</item>
/// <item>else the log itself.</item>
/// </list>
/// Neither index holds a weak detection, however many there are, and both end in the id: the table has no other key. A time is a range of the
/// ids besides (<see cref="EventIds.TimeSlack"/>).
/// <para>
/// The parts are read one after another. Once there are as many events as the list may hold, the oldest of them is where the next part ends,
/// so many parts read little more than one.
/// </para>
/// </summary>
internal sealed class EventLists
{
    /// <summary>
    /// Every source, kind and camera there are events of, for one source, one kind, or both. The index is asked for the next one after each: a
    /// DISTINCT would read every entry of the index. Asked every time, because a source or a camera may be new since the last list. No camera is
    /// one of them too.
    /// </summary>
    private const string PartsOfAKind = """
        WITH RECURSIVE sources(source) AS (
            SELECT coalesce($source, (SELECT min(source) FROM events INDEXED BY events_kinds WHERE weak = 0))
            UNION ALL
            SELECT (SELECT min(source) FROM events INDEXED BY events_kinds WHERE weak = 0 AND source > sources.source)
            FROM sources WHERE $source IS NULL AND sources.source IS NOT NULL
        ), kinds(source, kind) AS (
            SELECT source, coalesce($kind, (SELECT min(kind) FROM events INDEXED BY events_kinds WHERE weak = 0 AND source = sources.source))
            FROM sources WHERE source IS NOT NULL
            UNION ALL
            SELECT source, (SELECT min(kind) FROM events INDEXED BY events_kinds WHERE weak = 0 AND source = kinds.source AND kind > kinds.kind)
            FROM kinds WHERE $kind IS NULL AND kinds.kind IS NOT NULL
        ), parts(source, kind, camera, first) AS (
            SELECT source, kind, NULL, 1 FROM kinds WHERE kind IS NOT NULL
            UNION ALL
            SELECT source, kind, (SELECT min(camera_id) FROM events INDEXED BY events_kinds
                WHERE weak = 0 AND source = parts.source AND kind = parts.kind AND camera_id > coalesce(parts.camera, '')), 0
            FROM parts WHERE first = 1 OR camera IS NOT NULL
        )
        SELECT source, kind, camera FROM parts WHERE first = 1 OR camera IS NOT NULL;
        """;

    private readonly EventQuery _query;
    private readonly IReadOnlyList<Part> _parts;
    private readonly SqliteCommand _command;

    private EventLists(SqliteConnection connection, SqliteTransaction transaction, EventQuery query)
    {
        _query = query;
        _parts = PartsOf(connection, transaction, query);
        _command = connection.CreateCommand();
        _command.Transaction = transaction;
        _command.CommandText = Statement(_command, query);
    }

    /// <summary>One piece of an index: of a source, a kind and a camera, of a camera alone, or, with none of them, of the whole log.</summary>
    private readonly record struct Part(string? Source, string? Kind, string? Camera);

    /// <summary>Whether the parts are those of <see cref="PartsOfAKind"/>.</summary>
    private static bool ByKind(EventQuery query) => query.Kind is not null || query.Source is not null;

    public static IReadOnlyList<BoxEvent> Read(SqliteConnection connection, EventQuery query)
    {
        // One look at the log for all the parts: an event is not missed because its camera is new since they were found.
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        var list = new EventLists(connection, transaction, query);
        using (list._command)
        {
            return list.Read();
        }
    }

    /// <summary>How the parts are found and how each is read, as SQLite plans it: a line for each step.</summary>
    internal static IReadOnlyList<string> Plan(SqliteConnection connection, EventQuery query)
    {
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        var steps = new List<string>();
        if (ByKind(query))
        {
            using SqliteCommand parts = PartsCommand(connection, transaction, query);
            Explain(parts);
        }

        using SqliteCommand part = new EventLists(connection, transaction, query)._command;
        Explain(part);
        return steps;

        void Explain(SqliteCommand command)
        {
            command.CommandText = "EXPLAIN QUERY PLAN " + command.CommandText;
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                steps.Add(reader.GetString(3));
            }
        }
    }

    private List<BoxEvent> Read()
    {
        var found = new List<BoxEvent>();
        if (_query.Limit <= 0)
        {
            return found;
        }

        foreach (Part part in _parts)
        {
            _command.Parameters["$partSource"].Value = (object?)part.Source ?? DBNull.Value;
            _command.Parameters["$partKind"].Value = (object?)part.Kind ?? DBNull.Value;
            _command.Parameters["$partCamera"].Value = (object?)part.Camera ?? DBNull.Value;
            List<BoxEvent> more = EventStore.Read(_command);
            if (more.Count == 0)
            {
                // Many parts hold nothing of what is asked for, and what was found before is in order already.
                continue;
            }

            found = found.Count == 0 ? more : [.. found.Concat(more).OrderByDescending(e => e.Id, StringComparer.Ordinal).Take(_query.Limit)];
            if (found.Count == _query.Limit)
            {
                // It has this very event already, and no other has its id.
                _command.Parameters["$lowest"].Value = found[^1].Id;
            }
        }

        return found;
    }

    private static List<Part> PartsOf(SqliteConnection connection, SqliteTransaction transaction, EventQuery query)
    {
        IReadOnlyList<string>? cameras = query.AnyCameraOf is { Count: > 0 } any
            ? [.. any.Distinct(StringComparer.Ordinal).Where(camera => query.CameraId is null || string.Equals(camera, query.CameraId, StringComparison.Ordinal))]
            : query.CameraId is { } one ? [one] : null;
        if (!ByKind(query))
        {
            return cameras is null ? [default] : [.. cameras.Select(camera => new Part(null, null, camera))];
        }

        var parts = new List<Part>();
        using SqliteCommand command = PartsCommand(connection, transaction, query);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            var part = new Part(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2));
            bool asked = part.Camera is null ? cameras is null && !query.OfACamera : cameras?.Contains(part.Camera) ?? true;
            if (asked && !RetiredEventKinds.Has(part.Source!, part.Kind!))
            {
                parts.Add(part);
            }
        }

        return parts;
    }

    private static SqliteCommand PartsCommand(SqliteConnection connection, SqliteTransaction transaction, EventQuery query)
    {
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = PartsOfAKind;
        command.Parameters.AddWithValue("$source", (object?)query.Source ?? DBNull.Value);
        command.Parameters.AddWithValue("$kind", (object?)query.Kind ?? DBNull.Value);
        return command;
    }

    /// <summary>What reads one part, with the values that are the same for all of them.</summary>
    private static string Statement(SqliteCommand command, EventQuery query)
    {
        // The event log shows only what passes the camera's threshold, as before weak detections were kept.
        List<string> where = ["weak = 0"];
        command.Parameters.AddWithValue("$partSource", DBNull.Value);
        command.Parameters.AddWithValue("$partKind", DBNull.Value);
        command.Parameters.AddWithValue("$partCamera", DBNull.Value);
        string index = string.Empty;
        if (ByKind(query))
        {
            index = " INDEXED BY events_kinds";
            where.Add("source = $partSource AND kind = $partKind AND camera_id IS $partCamera");
        }
        else
        {
            if (query.CameraId is not null || query.AnyCameraOf is { Count: > 0 })
            {
                index = " INDEXED BY events_cameras";
                where.Add("camera_id = $partCamera");
            }
            else if (query.OfACamera)
            {
                where.Add("camera_id IS NOT NULL");
            }

            if (RetiredEventKinds.NotRetired("source", "kind") is { Length: > 0 } notRetired)
            {
                where.Add(notRetired);
            }
        }

        // SQLite goes to one lower and one upper end of the ids, and looks at every row for another. So there is one of each.
        where.Add("id >= $lowest");
        command.Parameters.AddWithValue("$lowest", query.From is { } earliest ? EventIds.NoneBelow(earliest) : string.Empty);
        if (Below(query) is { } below)
        {
            where.Add("id < $below");
            command.Parameters.AddWithValue("$below", below);
        }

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

        if (query.AnySeverityOf is { Count: > 0 } severities)
        {
            List<string> names = [];
            foreach (EventSeverity severity in severities.Distinct())
            {
                string name = "$severity" + names.Count.ToString(CultureInfo.InvariantCulture);
                names.Add(name);
                command.Parameters.AddWithValue(name, EventStore.SeverityName(severity));
            }

            where.Add("severity IN (" + string.Join(", ", names) + ")");
        }

        // The one filter beyond the lanes: leave-out lists, and "In zone" and labels through the event's objects.
        if (query.Filter is { } filter && new FilterSql(command, "$f").Where(filter, "camera_id", "source", "kind", "o.event_id = events.id") is { Length: > 0 } filtered)
        {
            where.Add(filtered);
        }

        command.Parameters.AddWithValue("$limit", query.Limit);
        return $"SELECT {EventStore.Columns} FROM events{index} WHERE {string.Join(" AND ", where)} ORDER BY id DESC LIMIT $limit;";
    }

    /// <summary>The lower of the two ends a list can have: the page before, and the time it goes up to. Null when it has none.</summary>
    private static string? Below(EventQuery query)
    {
        string? time = query.To is { } to ? EventIds.AllBelow(to) : null;
        return query.BeforeId is not { } before ? time
            : time is null || string.CompareOrdinal(before, time) < 0 ? before
            : time;
    }
}
