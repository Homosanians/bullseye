using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// One read of a module whose reads carry a text (its manifest's <c>tier2.text</c>): a track's best enrichment of the module's kind, with
/// its object's camera. <see cref="At"/> is the moment of footage it was read at, else its object's start.
/// </summary>
public sealed record TextRead(string Id, string ObjectId, string CameraId, DateTimeOffset At, string Text, double Confidence, string? SearchKey, string? CropRef);

/// <summary>Where a page of reads goes on from: the last read given, by its moment and id.</summary>
public sealed record TextReadCursor(long AtMs, string Id);

/// <summary>
/// The reads of a module with text, over <c>enrichments</c> and <c>objects</c> in <c>logs.sqlite</c> (1f Task 13): one per track, its best
/// read (the highest confidence, then the first written), newest first. The camera scope is applied here, in the query. A text filter is a
/// set of <c>LIKE</c> patterns over the folded search key (<c>_</c> one character, <c>%</c> any run) and a length window, the caller
/// confirming each row with the pure matcher. May be used from several threads at once.
/// </summary>
public sealed class TextReadStore(LogDatabase database)
{
    private const string Best = """
        SELECT n.id, n.object_id, o.camera_id, COALESCE(n.at_ms, o.start_ms) AS at_ms, json_extract(n.value, '$.text') AS text, n.confidence,
               n.search_key, n.crop_ref
        FROM (SELECT e.*, ROW_NUMBER() OVER (PARTITION BY e.object_id ORDER BY e.confidence DESC, e.id) AS rank
              FROM enrichments e WHERE e.module = $module AND e.kind = $kind) n
        JOIN objects o ON o.id = n.object_id
        WHERE n.rank = 1
        """;

    /// <summary>
    /// Up to <paramref name="limit"/> best reads on <paramref name="cameras"/>, newest first, from <paramref name="from"/> (inclusive) to
    /// <paramref name="to"/> (exclusive), after <paramref name="after"/>. With <paramref name="keyPatterns"/>, only reads whose search key is
    /// <c>LIKE</c> one of them (none given is every read; an empty list is none); with <paramref name="keyLength"/>, only keys of that
    /// length range.
    /// </summary>
    public IReadOnlyList<TextRead> Page(string module, string kind, IReadOnlyCollection<string> cameras, DateTimeOffset? from, DateTimeOffset? to,
        TextReadCursor? after, IReadOnlyCollection<string>? keyPatterns, (int Least, int Most)? keyLength, int limit)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(cameras);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        if (cameras.Count == 0 || keyPatterns is { Count: 0 })
        {
            return [];
        }

        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT * FROM ({Best}) r
            WHERE r.camera_id IN (SELECT value FROM json_each($cameras))
            AND ($from IS NULL OR r.at_ms >= $from) AND ($to IS NULL OR r.at_ms < $to)
            AND ($afterAt IS NULL OR r.at_ms < $afterAt OR (r.at_ms = $afterAt AND r.id < $afterId))
            AND ($patterns IS NULL OR EXISTS (SELECT 1 FROM json_each($patterns) p WHERE r.search_key LIKE p.value))
            AND ($least IS NULL OR length(r.search_key) BETWEEN $least AND $most)
            AND r.text IS NOT NULL
            ORDER BY r.at_ms DESC, r.id DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$module", module);
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$cameras", JsonSerializer.Serialize(cameras));
        command.Parameters.AddWithValue("$from", (object?)from?.ToUnixTimeMilliseconds() ?? DBNull.Value);
        command.Parameters.AddWithValue("$to", (object?)to?.ToUnixTimeMilliseconds() ?? DBNull.Value);
        command.Parameters.AddWithValue("$afterAt", (object?)after?.AtMs ?? DBNull.Value);
        command.Parameters.AddWithValue("$afterId", (object?)after?.Id ?? DBNull.Value);
        command.Parameters.AddWithValue("$patterns", keyPatterns is null ? DBNull.Value : JsonSerializer.Serialize(keyPatterns));
        command.Parameters.AddWithValue("$least", (object?)keyLength?.Least ?? DBNull.Value);
        command.Parameters.AddWithValue("$most", (object?)keyLength?.Most ?? DBNull.Value);
        command.Parameters.AddWithValue("$limit", limit);
        return Read(command);
    }

    /// <summary>One read of the module by its id, best of its track or not; null when there is none (or its object is gone).</summary>
    public TextRead? Find(string module, string kind, string id)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(id);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT n.id, n.object_id, o.camera_id, COALESCE(n.at_ms, o.start_ms), json_extract(n.value, '$.text'), n.confidence, n.search_key, n.crop_ref
            FROM enrichments n JOIN objects o ON o.id = n.object_id
            WHERE n.id = $id AND n.module = $module AND n.kind = $kind AND json_extract(n.value, '$.text') IS NOT NULL;
            """;
        command.Parameters.AddWithValue("$module", module);
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$id", id);
        return Read(command).SingleOrDefault();
    }

    private static List<TextRead> Read(SqliteCommand command)
    {
        var rows = new List<TextRead>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new TextRead(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)),
                reader.GetString(4),
                reader.IsDBNull(5) ? 0 : reader.GetDouble(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7)));
        }

        return rows;
    }
}
