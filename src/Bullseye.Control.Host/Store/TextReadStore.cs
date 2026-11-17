using System.Text.Json;
using Bullseye.Control.Domain.Tier2;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// One read of a module whose reads carry a text (its manifest's <c>tier2.text</c>): a track's best enrichment of the module's kind, with
/// its object's camera. <see cref="At"/> is the moment of footage it was read at, else its object's start. <see cref="Low"/> is the ingest's
/// mark of a read below the module's confidence setting as it stood then (kept, never alerts). <see cref="Format"/> and <see cref="Country"/>
/// are the format the module fitted the text to and that format's country, as its value states them (<c>format</c>, <c>country</c>); null
/// when it states none (an older read). A read that fitted no format has the format <c>unknown</c> and no country. <see cref="Script"/> is
/// its format's script when not Latin (<c>cyrillic</c>, <c>greek</c>; 2026-11-15), so it is shown in it; null for Latin and older reads.
/// <see cref="Tier"/> is how a page's ranked search found it (<see cref="TextSearchMatch"/> as a number); 0 without one.
/// </summary>
public sealed record TextRead(string Id, string ObjectId, string CameraId, DateTimeOffset At, string Text, double Confidence, string? SearchKey, string? CropRef,
    bool Low = false, string? Format = null, string? Country = null, string? Script = null, int Tier = 0);

/// <summary>Where a page of reads goes on from: the last read given, by its search tier (0 without a ranked search), its moment and id.</summary>
public sealed record TextReadCursor(long AtMs, string Id, int Tier = 0);

/// <summary>A read a ranked text search found, by its id, and how (<see cref="TextSearchMatch"/> as a number: the page's order).</summary>
public sealed record TextReadFound(string Id, int Tier);

/// <summary>
/// The reads of a module with text, over <c>enrichments</c> and <c>objects</c> in <c>logs.sqlite</c> (1f Task 13): one per track, its best
/// read among those asked for, newest first. Best is, for a module that pools its frames (its manifest's <c>tier2.consensusKey</c>, given
/// by the caller), a consensus read first, as the track's event takes it: one not low, then of the most frames, then the later; its raw
/// rows stay reachable behind it (a search that only they match, <see cref="Find"/>). Else the highest confidence, then the first written. The camera scope is applied here, in the query. A text filter is a
/// set of <c>GLOB</c> patterns over the folded search key (<c>?</c> one character, <c>*</c> any run; one without either is looked up as a key) and a length window, the caller
/// confirming each row with the pure matcher. May be used from several threads at once.
/// </summary>
public sealed class TextReadStore(LogDatabase database)
{
    /// <summary>
    /// Up to <paramref name="limit"/> best reads on <paramref name="cameras"/>, newest first, from <paramref name="from"/> (inclusive) to
    /// <paramref name="to"/> (exclusive), after <paramref name="after"/>. With <paramref name="keyPatterns"/>, only reads whose search key is
    /// one of them or matches it (none given is every read; an empty list is none); with <paramref name="keyLength"/>, only keys of that
    /// length range; with <paramref name="objects"/>, only the reads of those tracks (an empty list is none). <paramref name="consensusKey"/>
    /// is the module's <c>tier2.consensusKey</c>, null for a module that pools nothing. With <paramref name="found"/> (a ranked text search,
    /// <see cref="Search"/>), only those reads, in their tier's order (each its <see cref="TextRead.Tier"/>), newest first within each.
    /// </summary>
    public IReadOnlyList<TextRead> Page(string module, string kind, IReadOnlyCollection<string> cameras, DateTimeOffset? from, DateTimeOffset? to,
        TextReadCursor? after, IReadOnlyCollection<string>? keyPatterns, (int Least, int Most)? keyLength, int limit, IReadOnlyCollection<string>? objects = null,
        string? consensusKey = null, IReadOnlyCollection<TextReadFound>? found = null)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(cameras);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        if (cameras.Count == 0 || keyPatterns is { Count: 0 } || objects is { Count: 0 } || found is { Count: 0 })
        {
            return [];
        }

        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        // Every filter but the cursor narrows the rows before the window, so the camera, time and search-key indexes do the work and a track's
        // best read is its best among the reads asked for.
        // A ranked search's reads lead the join (their ids, looked up by the primary key), so only they are read and windowed.
        string source = found is null
            ? "enrichments n"
            : "(SELECT json_extract(value, '$[0]') AS fid, json_extract(value, '$[1]') AS ftier FROM json_each($found)) f CROSS JOIN enrichments n ON n.id = f.fid";
        string tier = found is null ? "0" : "f.ftier";
        command.CommandText = $$"""
            SELECT r.id, r.object_id, r.camera_id, r.at_ms, r.text, r.confidence, r.search_key, r.crop_ref, r.low, r.format, r.country, r.script, r.tier
            FROM (SELECT n.id, n.object_id, o.camera_id, COALESCE(n.at_ms, o.start_ms) AS at_ms, json_extract(n.value, '$.text') AS text,
                         n.confidence, n.search_key, n.crop_ref, json_extract(n.value, '$.low') AS low,
                         json_extract(n.value, '$.format') AS format, json_extract(n.value, '$.country') AS country, json_extract(n.value, '$.script') AS script,
                         {{tier}} AS tier,
                         ROW_NUMBER() OVER (PARTITION BY n.object_id ORDER BY
                             COALESCE(json_extract(n.value, $consensus), 0) > 0 DESC,
                             CASE WHEN COALESCE(json_extract(n.value, $consensus), 0) > 0 THEN COALESCE(json_extract(n.value, '$.low'), 0) END,
                             COALESCE(json_extract(n.value, $consensus), 0) DESC,
                             CASE WHEN COALESCE(json_extract(n.value, $consensus), 0) > 0 THEN n.id END DESC,
                             n.confidence DESC, n.id) AS rank
                  FROM {{source}} JOIN objects o ON o.id = n.object_id
                  WHERE n.module = $module AND n.kind = $kind
                  AND o.camera_id IN (SELECT value FROM json_each($cameras))
                  AND ($objects IS NULL OR n.object_id IN (SELECT value FROM json_each($objects)))
                  AND ($from IS NULL OR COALESCE(n.at_ms, o.start_ms) >= $from) AND ($to IS NULL OR COALESCE(n.at_ms, o.start_ms) < $to)
                  AND ($patterns IS NULL OR n.search_key IN (SELECT value FROM json_each($keys))
                       OR EXISTS (SELECT 1 FROM json_each($globs) p WHERE n.search_key GLOB p.value))
                  AND ($least IS NULL OR length(n.search_key) BETWEEN $least AND $most)
                  AND json_extract(n.value, '$.text') IS NOT NULL) r
            WHERE r.rank = 1
            AND ($afterAt IS NULL OR r.tier > $afterTier OR (r.tier = $afterTier AND (r.at_ms < $afterAt OR (r.at_ms = $afterAt AND r.id < $afterId))))
            ORDER BY r.tier, r.at_ms DESC, r.id DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$module", module);
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$cameras", JsonSerializer.Serialize(cameras));
        command.Parameters.AddWithValue("$objects", objects is null ? DBNull.Value : JsonSerializer.Serialize(objects));
        command.Parameters.AddWithValue("$from", (object?)from?.ToUnixTimeMilliseconds() ?? DBNull.Value);
        command.Parameters.AddWithValue("$to", (object?)to?.ToUnixTimeMilliseconds() ?? DBNull.Value);
        command.Parameters.AddWithValue("$afterAt", (object?)after?.AtMs ?? DBNull.Value);
        command.Parameters.AddWithValue("$afterId", (object?)after?.Id ?? DBNull.Value);
        command.Parameters.AddWithValue("$afterTier", after?.Tier ?? 0);
        command.Parameters.AddWithValue("$found", found is null ? DBNull.Value : JsonSerializer.Serialize(found.Select(one => new object[] { one.Id, one.Tier })));
        // A pattern without a wildcard is a key: looked up through the search-key index, not matched row by row.
        command.Parameters.AddWithValue("$patterns", keyPatterns is null ? DBNull.Value : 1);
        command.Parameters.AddWithValue("$keys", JsonSerializer.Serialize(keyPatterns?.Where(pattern => !IsGlob(pattern)) ?? []));
        command.Parameters.AddWithValue("$globs", JsonSerializer.Serialize(keyPatterns?.Where(IsGlob) ?? []));
        command.Parameters.AddWithValue("$least", (object?)keyLength?.Least ?? DBNull.Value);
        command.Parameters.AddWithValue("$most", (object?)keyLength?.Most ?? DBNull.Value);
        command.Parameters.AddWithValue("$limit", limit);
        // The manifest's key is a plain name (its schema's pattern), so its JSON path is too.
        command.Parameters.AddWithValue("$consensus", consensusKey is null ? DBNull.Value : "$." + consensusKey);
        return Read(command);
    }

    /// <summary>
    /// The reads with text a search's query finds: its <see cref="EnrichmentText.CandidatePhrases"/> asked of the trigram
    /// index of read keys (<c>enrichment_texts</c>, FTS5), newest first, at most <paramref name="cap"/> of them; each kept when
    /// <see cref="EnrichmentText.Find"/> finds it, with its tier. Of every module: the caller narrows by module, kind and camera. Empty for a
    /// query with no <see cref="EnrichmentText.PartQuery"/> (a wildcard, or fewer than three characters).
    /// </summary>
    public IReadOnlyList<TextReadFound> Search(string query, int cap = SearchCap)
    {
        IReadOnlyList<string> phrases = EnrichmentText.CandidatePhrases(query);
        if (phrases.Count == 0)
        {
            return [];
        }

        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT r.id, f.key FROM enrichment_texts f JOIN enrichment_text_rows r ON r.row = f.rowid
            WHERE enrichment_texts MATCH $phrases ORDER BY f.rowid DESC LIMIT $cap;
            """;
        // Folded keys are letters and digits: a phrase needs only its quotes (a quote in one doubled, should one ever hold it).
        command.Parameters.AddWithValue("$phrases", string.Join(" OR ", phrases.Select(phrase => "\"" + phrase.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"")));
        command.Parameters.AddWithValue("$cap", cap);
        var found = new List<TextReadFound>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (EnrichmentText.Find(query, reader.GetString(1), parts: true) is { } hit)
            {
                found.Add(new TextReadFound(reader.GetString(0), (int)hit.Match));
            }
        }

        return found;
    }

    /// <summary>
    /// The most reads a search's index look-up weighs (newest first): a common part of three characters holds a few hundred of 200,000
    /// reads, so this bounds only a query that finds nearly everything.
    /// </summary>
    public const int SearchCap = 20_000;

    /// <summary>One read of the module by its id, best of its track or not; null when there is none (or its object is gone).</summary>
    public TextRead? Find(string module, string kind, string id)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(id);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT n.id, n.object_id, o.camera_id, COALESCE(n.at_ms, o.start_ms), json_extract(n.value, '$.text'), n.confidence, n.search_key, n.crop_ref,
                   json_extract(n.value, '$.low'), json_extract(n.value, '$.format'), json_extract(n.value, '$.country'), json_extract(n.value, '$.script')
            FROM enrichments n JOIN objects o ON o.id = n.object_id
            WHERE n.id = $id AND n.module = $module AND n.kind = $kind AND json_extract(n.value, '$.text') IS NOT NULL;
            """;
        command.Parameters.AddWithValue("$module", module);
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$id", id);
        return Read(command).SingleOrDefault();
    }

    private static bool IsGlob(string pattern) => pattern.AsSpan().IndexOfAny('?', '*') >= 0;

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
                reader.IsDBNull(7) ? null : reader.GetString(7),
                !reader.IsDBNull(8) && reader.GetInt64(8) != 0,
                Word(reader, 9),
                Word(reader, 10),
                Word(reader, 11),
                reader.FieldCount > 12 && !reader.IsDBNull(12) ? reader.GetInt32(12) : 0));
        }

        return rows;
    }

    /// <summary>A column that should be a short text: null when it is absent or not text (a value written by hand).</summary>
    private static string? Word(SqliteDataReader reader, int column) =>
        reader.IsDBNull(column) || reader.GetFieldType(column) != typeof(string) ? null : reader.GetString(column);
}
