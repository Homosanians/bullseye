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

/// <summary>A review item: a span of a camera's time that holds objects. Its end is null while it is open.</summary>
/// <param name="Severity"><c>detection</c> or <c>alert</c>; every item of 1c is a <c>detection</c>.</param>
public sealed record ReviewItemRow(string Id, string CameraId, DateTimeOffset Start, DateTimeOffset? End, string Severity);

/// <summary>
/// <c>objects</c>, <c>review_items</c> and <c>object_links</c> in <c>logs.sqlite</c> (D18, D19). Each write is one
/// short transaction through the log database's writer. Times are unix milliseconds. Objects go with their events, in the
/// events purge (<see cref="EventStore.Purge"/>).
/// </summary>
public sealed class ObjectStore(LogDatabase database, TimeProvider time)
{
    /// <summary>The severity of every review item of 1c: alerts come with the alert rule of 1d.</summary>
    public const string Detection = "detection";

    /// <summary>The end reason of an object whose event ended.</summary>
    public const string EndedByEvent = "event";

    /// <summary>The end reason of an object the idle rule ended (<see cref="Bullseye.Control.Domain.Objects.ReviewGrouping.StaleAfter"/>).</summary>
    public const string EndedIdle = "idle";

    private const string ObjectColumns = "id, camera_id, source, label, sub_label, start_ms, end_ms, end_reason, max_score, track_id, event_id, review_item_id, updated_ms";
    private const string ItemColumns = "id, camera_id, start_ms, end_ms, severity";

    /// <summary>
    /// Makes the object, or changes it. An object's camera and source are fixed when it is made; the columns <see cref="ObjectRow"/>
    /// does not name are left as they are.
    /// </summary>
    public void Upsert(ObjectRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        database.Write((connection, transaction) =>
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
            return command.ExecuteNonQuery();
        });
    }

    /// <summary>The object made from the event <paramref name="eventId"/>; null when there is none (objects_by_event).</summary>
    public ObjectRow? ByEvent(string eventId)
    {
        ArgumentNullException.ThrowIfNull(eventId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {ObjectColumns} FROM objects WHERE event_id = $event ORDER BY id LIMIT 1;";
        command.Parameters.AddWithValue("$event", eventId);
        return ReadObjects(command).FirstOrDefault();
    }

    /// <summary>The objects of a review item (objects_by_review_item).</summary>
    public IReadOnlyList<ObjectRow> InItem(string reviewItemId)
    {
        ArgumentNullException.ThrowIfNull(reviewItemId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {ObjectColumns} FROM objects WHERE review_item_id = $item;";
        command.Parameters.AddWithValue("$item", reviewItemId);
        return ReadObjects(command);
    }

    /// <summary>The camera's item that starts at or before <paramref name="at"/>, and the first that starts after it (review_items_by_camera).</summary>
    public (ReviewItemRow? AtOrBefore, ReviewItemRow? After) ItemsAround(string cameraId, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        using SqliteConnection connection = database.Connect();
        long ms = at.ToUnixTimeMilliseconds();
        return (Item(connection, cameraId, "start_ms <= $at ORDER BY start_ms DESC", ms), Item(connection, cameraId, "start_ms > $at ORDER BY start_ms", ms));
    }

    /// <summary>Makes the review item, or changes its times and severity. Its <c>updated_ms</c> moves only when one of them changes.</summary>
    public void Upsert(ReviewItemRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        database.Write((connection, transaction) =>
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
        });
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

    private static ReviewItemRow? Item(SqliteConnection connection, string cameraId, string condition, long at)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {ItemColumns} FROM review_items WHERE camera_id = $camera AND {condition} LIMIT 1;";
        command.Parameters.AddWithValue("$camera", cameraId);
        command.Parameters.AddWithValue("$at", at);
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
