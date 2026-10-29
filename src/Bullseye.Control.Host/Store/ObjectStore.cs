using System.Security.Cryptography;
using Bullseye.Control.Domain.Objects;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// An object as 1c fills it: from an event of the camera's (Profile M). The table has every column of a project decision; this names
/// only those 1c writes, and an upsert leaves the others (the detector's columns, <c>zones_entered</c>) as they are.
/// </summary>
/// <param name="Source">The source of the event the object comes from, never rewritten: two sources never share a row.</param>
/// <param name="EndReason"><c>event</c> when its event ended, <c>idle</c> when the idle rule ended it, null while it is open.</param>
/// <param name="MaxScore">The highest confidence seen, from 0 to 1; null when none was given.</param>
/// <param name="LastUpdate">When the object last changed (<c>updated_ms</c>): what the idle rule reads.</param>
public sealed record ObjectRow(string Id, string CameraId, string Source, string Label, string? SubLabel,
    DateTimeOffset Start, DateTimeOffset? End, string? EndReason, double? MaxScore, string? TrackId,
    string? EventId, string? ReviewItemId, DateTimeOffset LastUpdate);

/// <summary>
/// A review item: a span of a camera's time that holds objects. Its end is null while it is open: one of its objects is.
/// <para>
/// A reader takes an open item's span as reaching <see cref="ReviewGrouping.MaxLength"/> past its start at most: an object that
/// keeps updating can hold it open for longer, and once it closes its end is bounded there (<see cref="ReviewGrouping.Bound"/>).
/// Only a camera's latest item can be open.
/// </para>
/// </summary>
/// <param name="Severity"><c>detection</c> or <c>alert</c>; every item of 1c is a <c>detection</c>.</param>
public sealed record ReviewItemRow(string Id, string CameraId, DateTimeOffset Start, DateTimeOffset? End, string Severity);

/// <summary>
/// <c>objects</c>, <c>review_items</c> and <c>object_links</c> in <c>logs.sqlite</c> (D18, D19). Times are unix
/// milliseconds. Objects go with their events, in the events purge (<see cref="EventStore.Purge"/>).
/// <para>
/// Grouping lives here so that every source writes through it: <see cref="Place"/>, <see cref="Upsert(ObjectRow)"/> and
/// <see cref="Settle"/> each read the neighbouring items and write in one transaction of the log database's writer, which takes
/// one change at a time. So two writers, of one source or of two, can never read the same neighbours and make items that overlap,
/// and a failed write leaves nothing half done.
/// </para>
/// </summary>
public sealed class ObjectStore(LogDatabase database, TimeProvider time)
{
    /// <summary>The severity of every review item of 1c: alerts come with the alert rule of 1d.</summary>
    public const string Detection = "detection";

    /// <summary>The end reason of an object whose event ended.</summary>
    public const string EndedByEvent = "event";

    /// <summary>The end reason of an object the idle rule ended (<see cref="ReviewGrouping.StaleAfter"/>).</summary>
    public const string EndedIdle = "idle";

    private const string ObjectColumns = "id, camera_id, source, label, sub_label, start_ms, end_ms, end_reason, max_score, track_id, event_id, review_item_id, updated_ms";
    private const string ItemColumns = "id, camera_id, start_ms, end_ms, severity";

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    /// <summary>
    /// Makes a new object and puts it in the review item its own times choose (<see cref="ReviewGrouping.Choose"/>): a <c>detection</c>
    /// item it opens, or one it joins, whose times then grow within the rules. The item before it closes within its bounds when it now
    /// has one after it. All of it is one transaction.
    /// </summary>
    /// <returns>The object as stored, with its review item. An object of the same event that is there already is returned unchanged.</returns>
    public ObjectRow Place(ObjectRow made)
    {
        ArgumentNullException.ThrowIfNull(made);
        return database.Write((connection, transaction) =>
        {
            if (made.EventId is { } eventId && ByEvent(connection, transaction, eventId) is { } existing)
            {
                return existing;
            }

            (ReviewItemRow? before, ReviewItemRow? after) = ItemsAround(connection, transaction, made.CameraId, made.Start);
            string itemId;
            switch (ReviewGrouping.Choose(made.Start, made.End, Span(before), Span(after)))
            {
                case ReviewChoice.Into into:
                    itemId = into.ItemId;
                    ReviewItemRow joined = into.ItemId == before?.Id ? before : after!;
                    WriteItem(connection, transaction, joined with { Start = into.NewStart, End = into.NewEnd });
                    break;
                case ReviewChoice.New fresh:
                    itemId = GlobalIds.New(fresh.Start, Random);
                    WriteItem(connection, transaction, new ReviewItemRow(itemId, made.CameraId, fresh.Start, fresh.End, Detection));
                    break;
                default:
                    throw new InvalidOperationException("Not a review choice.");
            }

            ObjectRow placed = made with { ReviewItemId = itemId };
            WriteObject(connection, transaction, placed);
            Settle(connection, transaction, itemId);
            if (before is not null && before.Id != itemId)
            {
                Settle(connection, transaction, before.Id);
            }

            return placed;
        });
    }

    /// <summary>
    /// Changes an object (or makes one without placing it), and settles its review item in the same transaction. An object's camera
    /// and source are fixed when it is made; the columns <see cref="ObjectRow"/> does not name are left as they are.
    /// </summary>
    public void Upsert(ObjectRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        database.Write((connection, transaction) =>
        {
            WriteObject(connection, transaction, row);
            if (row.ReviewItemId is { } item)
            {
                Settle(connection, transaction, item);
            }

            return 0;
        });
    }

    /// <summary>
    /// Sets an item's end from its objects: open while one of them is, else the last of their ends; always within
    /// <see cref="ReviewGrouping.Bound"/>, so it spans no more than the maximum length and ends before the camera's next item. An item
    /// that holds no object is left as it is.
    /// </summary>
    public void Settle(string itemId)
    {
        ArgumentNullException.ThrowIfNull(itemId);
        database.Write((connection, transaction) =>
        {
            Settle(connection, transaction, itemId);
            return 0;
        });
    }

    /// <summary>The object made from the event <paramref name="eventId"/>; null when there is none (objects_by_event).</summary>
    public ObjectRow? ByEvent(string eventId)
    {
        ArgumentNullException.ThrowIfNull(eventId);
        using SqliteConnection connection = database.Connect();
        return ByEvent(connection, null, eventId);
    }

    /// <summary>The objects of a review item (objects_by_review_item).</summary>
    public IReadOnlyList<ObjectRow> InItem(string reviewItemId)
    {
        ArgumentNullException.ThrowIfNull(reviewItemId);
        using SqliteConnection connection = database.Connect();
        return InItem(connection, null, reviewItemId);
    }

    /// <summary>The camera's item that starts at or before <paramref name="at"/>, and the first that starts after it (review_items_by_camera).</summary>
    public (ReviewItemRow? AtOrBefore, ReviewItemRow? After) ItemsAround(string cameraId, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        using SqliteConnection connection = database.Connect();
        return ItemsAround(connection, null, cameraId, at);
    }

    /// <summary>Makes the review item, or changes its times and severity. Its <c>updated_ms</c> moves only when one of them changes.</summary>
    public void Upsert(ReviewItemRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        database.Write((connection, transaction) => WriteItem(connection, transaction, row));
    }

    /// <summary>Open objects whose last update is older than <paramref name="before"/> (objects_open).</summary>
    public IReadOnlyList<ObjectRow> StaleOpen(DateTimeOffset before)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = StaleOpenQuery;
        command.Parameters.AddWithValue("$before", before.ToUnixTimeMilliseconds());
        return ReadObjects(command);
    }

    /// <summary>The query of <see cref="StaleOpen"/>: it reads the open objects' index across cameras, never the table (the open set is small).</summary>
    internal const string StaleOpenQuery = $"SELECT {ObjectColumns} FROM objects INDEXED BY objects_open WHERE end_ms IS NULL AND updated_ms < $before;";

    /// <summary>
    /// Links two objects, the pair in ordinal order so that it has one row whatever the order it is given in; a second link of the
    /// pair changes its reason and score and keeps the time it was made. Nothing calls it in 1c.
    /// </summary>
    public void Link(string objectIdA, string objectIdB, string reason, double? score)
    {
        ArgumentException.ThrowIfNullOrEmpty(objectIdA);
        ArgumentException.ThrowIfNullOrEmpty(objectIdB);
        ArgumentException.ThrowIfNullOrEmpty(reason);
        if (string.Equals(objectIdA, objectIdB, StringComparison.Ordinal))
        {
            throw new ArgumentException("An object is not linked to itself.", nameof(objectIdB));
        }

        (string a, string b) = string.CompareOrdinal(objectIdA, objectIdB) < 0 ? (objectIdA, objectIdB) : (objectIdB, objectIdA);
        database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO object_links (object_id_a, object_id_b, reason, score, created_ms) VALUES ($a, $b, $reason, $score, $created)
                ON CONFLICT (object_id_a, object_id_b) DO UPDATE SET reason = excluded.reason, score = excluded.score;
                """;
            command.Parameters.AddWithValue("$a", a);
            command.Parameters.AddWithValue("$b", b);
            command.Parameters.AddWithValue("$reason", reason);
            command.Parameters.AddWithValue("$score", score is { } value ? value : DBNull.Value);
            command.Parameters.AddWithValue("$created", time.GetUtcNow().ToUnixTimeMilliseconds());
            return command.ExecuteNonQuery();
        });
    }

    private void Settle(SqliteConnection connection, SqliteTransaction transaction, string itemId)
    {
        if (ItemById(connection, transaction, itemId) is not { } self)
        {
            return;
        }

        List<ObjectRow> members = InItem(connection, transaction, itemId);
        if (members.Count == 0)
        {
            return;
        }

        ReviewItemRow? next = FirstItem(connection, transaction, self.CameraId, "start_ms > $at ORDER BY start_ms", self.Start.ToUnixTimeMilliseconds());
        DateTimeOffset? end = members.Any(member => member.End is null) ? null : members.Max(member => member.End);
        DateTimeOffset? bounded = ReviewGrouping.Bound(self.Start, end, Span(next));
        if (bounded != self.End)
        {
            WriteItem(connection, transaction, self with { End = bounded });
        }
    }

    private static void WriteObject(SqliteConnection connection, SqliteTransaction transaction, ObjectRow row)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            INSERT INTO objects ({ObjectColumns})
            VALUES ($id, $camera, $source, $label, $sub, $start, $end, $reason, $score, $track, $event, $item, $updated)
            ON CONFLICT (id) DO UPDATE SET label = excluded.label, sub_label = excluded.sub_label, start_ms = excluded.start_ms,
                end_ms = excluded.end_ms, end_reason = excluded.end_reason, max_score = excluded.max_score, track_id = excluded.track_id,
                event_id = excluded.event_id, review_item_id = excluded.review_item_id, updated_ms = excluded.updated_ms;
            """;
        command.Parameters.AddWithValue("$id", row.Id);
        command.Parameters.AddWithValue("$camera", row.CameraId);
        command.Parameters.AddWithValue("$source", row.Source);
        command.Parameters.AddWithValue("$label", row.Label);
        command.Parameters.AddWithValue("$sub", (object?)row.SubLabel ?? DBNull.Value);
        command.Parameters.AddWithValue("$start", row.Start.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$end", row.End is { } end ? end.ToUnixTimeMilliseconds() : DBNull.Value);
        command.Parameters.AddWithValue("$reason", (object?)row.EndReason ?? DBNull.Value);
        command.Parameters.AddWithValue("$score", row.MaxScore is { } score ? score : DBNull.Value);
        command.Parameters.AddWithValue("$track", (object?)row.TrackId ?? DBNull.Value);
        command.Parameters.AddWithValue("$event", (object?)row.EventId ?? DBNull.Value);
        command.Parameters.AddWithValue("$item", (object?)row.ReviewItemId ?? DBNull.Value);
        command.Parameters.AddWithValue("$updated", row.LastUpdate.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    private int WriteItem(SqliteConnection connection, SqliteTransaction transaction, ReviewItemRow row)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO review_items (id, camera_id, start_ms, end_ms, severity, updated_ms)
            VALUES ($id, $camera, $start, $end, $severity, $updated)
            ON CONFLICT (id) DO UPDATE SET start_ms = excluded.start_ms, end_ms = excluded.end_ms, severity = excluded.severity,
                updated_ms = excluded.updated_ms
            WHERE start_ms IS NOT excluded.start_ms OR end_ms IS NOT excluded.end_ms OR severity IS NOT excluded.severity;
            """;
        command.Parameters.AddWithValue("$id", row.Id);
        command.Parameters.AddWithValue("$camera", row.CameraId);
        command.Parameters.AddWithValue("$start", row.Start.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$end", row.End is { } end ? end.ToUnixTimeMilliseconds() : DBNull.Value);
        command.Parameters.AddWithValue("$severity", row.Severity);
        command.Parameters.AddWithValue("$updated", time.GetUtcNow().ToUnixTimeMilliseconds());
        return command.ExecuteNonQuery();
    }

    private static ObjectRow? ByEvent(SqliteConnection connection, SqliteTransaction? transaction, string eventId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {ObjectColumns} FROM objects WHERE event_id = $event ORDER BY id LIMIT 1;";
        command.Parameters.AddWithValue("$event", eventId);
        return ReadObjects(command).FirstOrDefault();
    }

    private static List<ObjectRow> InItem(SqliteConnection connection, SqliteTransaction? transaction, string reviewItemId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {ObjectColumns} FROM objects WHERE review_item_id = $item;";
        command.Parameters.AddWithValue("$item", reviewItemId);
        return ReadObjects(command);
    }

    private static (ReviewItemRow? AtOrBefore, ReviewItemRow? After) ItemsAround(SqliteConnection connection, SqliteTransaction? transaction, string cameraId, DateTimeOffset at)
    {
        long ms = at.ToUnixTimeMilliseconds();
        return (FirstItem(connection, transaction, cameraId, "start_ms <= $at ORDER BY start_ms DESC", ms),
            FirstItem(connection, transaction, cameraId, "start_ms > $at ORDER BY start_ms", ms));
    }

    private static ReviewItemRow? ItemById(SqliteConnection connection, SqliteTransaction? transaction, string itemId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {ItemColumns} FROM review_items WHERE id = $id;";
        command.Parameters.AddWithValue("$id", itemId);
        return ReadItem(command);
    }

    private static ReviewItemRow? FirstItem(SqliteConnection connection, SqliteTransaction? transaction, string cameraId, string condition, long at)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {ItemColumns} FROM review_items WHERE camera_id = $camera AND {condition} LIMIT 1;";
        command.Parameters.AddWithValue("$camera", cameraId);
        command.Parameters.AddWithValue("$at", at);
        return ReadItem(command);
    }

    private static ReviewItemRow? ReadItem(SqliteCommand command)
    {
        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new ReviewItemRow(
            reader.GetString(0),
            reader.GetString(1),
            DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)),
            reader.IsDBNull(3) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)),
            reader.GetString(4));
    }

    private static ReviewSpan? Span(ReviewItemRow? row) => row is null ? null : new ReviewSpan(row.Id, row.Start, row.End);

    private static List<ObjectRow> ReadObjects(SqliteCommand command)
    {
        var rows = new List<ObjectRow>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new ObjectRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5)),
                reader.IsDBNull(6) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6)),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetDouble(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetString(11),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(12))));
        }

        return rows;
    }
}
