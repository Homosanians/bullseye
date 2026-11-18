using System.Text.Json;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The trigram index of read keys a search by part of a plate, and one edit off it, is answered from: the SQLite the
/// app ships (Microsoft.Data.Sqlite's bundled build) has FTS5 and its trigram tokenizer; the reads there were go in after the box is open
/// while a search uses the search key alone; new reads go in as they are written; and the cut on candidates never drops the whole text,
/// one character off it, or a read holding it. Invented plates only.
/// </summary>
public sealed class TextReadIndexTests
{
    private static readonly TextReadScope Everywhere = new(["text"]);

    [Fact]
    public void The_shipped_sqlite_has_fts5_with_the_trigram_tokenizer()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT sqlite_version();
            CREATE VIRTUAL TABLE t USING fts5(key, tokenize = 'trigram');
            INSERT INTO t (key) VALUES ('A1238C77'), ('K1238XY');
            SELECT count(*) FROM t WHERE t MATCH '"238C"';
            """;
        using SqliteDataReader reader = command.ExecuteReader();
        Assert.True(reader.Read());
        // The trigram tokenizer came in SQLite 3.34.
        Version version = Version.Parse(reader.GetString(0));
        Assert.True(version >= new Version(3, 34), $"SQLite {version} has no trigram tokenizer");
        Assert.True(reader.NextResult() && reader.Read());
        Assert.Equal(1, reader.GetInt64(0));
    }

    [Fact]
    public void Reads_written_before_the_index_go_in_after_the_box_opens_and_a_search_waits_for_them()
    {
        using var directory = new TempDirectory();
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        using (LogDatabase before = LogDatabase.Open(path, TimeProvider.System, NullLogger.Instance, [.. LogDatabase.Migrations.TakeWhile(migration => !migration.Contains("enrichment_texts_filled", StringComparison.Ordinal))]))
        {
            Write(before, "n1", "A1234BC77", 1);
            Write(before, "n2", null, 2, "{\"label\":\"red\"}", "upper_color:red");
        }

        using LogDatabase after = LogDatabase.Open(path, TimeProvider.System, NullLogger.Instance);
        var reads = new TextReadStore(after);
        // Not filled yet: the caller searches the search key alone.
        Assert.Null(reads.Search("1234", Everywhere));

        Assert.Equal(1, new TextIndexFill(after, reads, NullLogger<TextIndexFill>.Instance).Fill(CancellationToken.None));
        Assert.Equal([new TextReadFound("n1", (int)TextSearchMatch.Part)], reads.Search("1234", Everywhere));

        Write(after, "n3", "K7234XY", 3);
        Assert.Equal(["n3", "n1"], reads.Search("1234", Everywhere)!.OrderByDescending(found => found.Id, StringComparer.Ordinal).Select(found => found.Id));
        Assert.Empty(reads.Search("RED", Everywhere)!);
    }

    [Fact]
    public async Task A_fill_that_fails_is_logged_and_tried_again_later_and_never_stops_the_box()
    {
        using var directory = new TempDirectory();
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        using (LogDatabase before = LogDatabase.Open(path, TimeProvider.System, NullLogger.Instance, [.. LogDatabase.Migrations.TakeWhile(migration => !migration.Contains("enrichment_texts_filled", StringComparison.Ordinal))]))
        {
            Write(before, "n1", "A1234BC77", 1);
        }

        using LogDatabase after = LogDatabase.Open(path, TimeProvider.System, NullLogger.Instance);
        var reads = new TextReadStore(after);
        var fill = new TextIndexFill(after, reads, NullLogger<TextIndexFill>.Instance);
        int tries = 0;
        var waits = new List<TimeSpan>();

        // The first try meets a busy database (as SQLite says it past its timeout); the second fills.
        await fill.RunAsync(
            cancellation => ++tries == 1 ? throw new SqliteException("database is locked", 5) : fill.Fill(cancellation),
            (wait, _) =>
            {
                waits.Add(wait);
                return Task.CompletedTask;
            },
            CancellationToken.None);

        Assert.Equal(2, tries);
        Assert.Equal([TextIndexFill.FirstWait], waits);
        Assert.Equal([new TextReadFound("n1", (int)TextSearchMatch.Part)], reads.Search("1234", Everywhere));
    }

    [Fact]
    public void A_box_with_no_reads_has_its_index_ready_at_once()
    {
        using var logs = new LogsHarness();
        Assert.True(new TextReadStore(logs.Database).IndexReady());
    }

    [Fact]
    public void The_cut_on_candidates_never_drops_the_whole_text_one_character_off_it_or_a_read_holding_it()
    {
        // 60,000 invented reads; a third share the region XY77, so every one of them shares runs with the query's end and is a candidate.
        using var logs = new LogsHarness();
        using (SqliteConnection connection = logs.Database.Connect())
        using (SqliteTransaction transaction = connection.BeginTransaction())
        {
            void Put(string id, string text, long at) => Insert(connection, transaction, id, text, at, JsonSerializer.Serialize(new { text }), EnrichmentText.Fold(text));
            Put("old-exact", "A555XY77", 1);
            Put("old-short", "A555XY7", 2);    // the region's last digit dropped: one character off the whole plate
            Put("old-part", "KA555XY77", 3);   // holds it
            Put("old-whole", "A565XY77", 4);   // one character off the whole plate
            Put("old-near", "ZZA565XY77", 5);  // one character off a part of a longer read: a fuzzy candidate, cut
            for (int i = 0; i < 60_000; i++)
            {
                string text = i % 3 == 0 ? $"M{i % 1000:000}XY77" : $"T{i % 1000:000}KC{i % 90 + 10}";
                Put($"r{i:00000}", text, 1_000 + i);
            }

            transaction.Commit();
        }

        var reads = new TextReadStore(logs.Database);
        IReadOnlyList<TextReadFound> found = reads.Search("A555XY77", Everywhere, nearParts: true, cap: 5_000)!;
        Dictionary<string, int> tiers = found.ToDictionary(one => one.Id, one => one.Tier);

        Assert.Equal((int)TextSearchMatch.Exact, tiers["old-exact"]);
        Assert.Equal((int)TextSearchMatch.LookAlike, tiers["old-short"]);
        Assert.Equal((int)TextSearchMatch.Part, tiers["old-part"]);
        Assert.Equal((int)TextSearchMatch.Near, tiers["old-whole"]);
        // One edit off a part of a newer read is weighed only among the newest candidates: an old one falls past the cut.
        Assert.DoesNotContain("old-near", tiers.Keys);
        // Without near parts the whole text one character off stays; a part one edit off goes.
        Dictionary<string, int> plain = reads.Search("A555XY77", Everywhere, nearParts: false)!.ToDictionary(one => one.Id, one => one.Tier);
        Assert.Contains("old-short", plain.Keys);
        Assert.Contains("old-whole", plain.Keys);
        Assert.DoesNotContain("old-near", plain.Keys);
        // Uncut, the old part one edit off is found.
        Assert.Contains("old-near", reads.Search("A555XY77", Everywhere, nearParts: true, cap: 1_000_000)!.Select(one => one.Id));
    }

    private static void Write(LogDatabase database, string id, string? text, long at, string? value = null, string? key = null)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteTransaction transaction = connection.BeginTransaction();
        Insert(connection, transaction, id, text ?? string.Empty, at, value ?? JsonSerializer.Serialize(new { text }), key ?? EnrichmentText.Fold(text));
        transaction.Commit();
    }

    private static void Insert(SqliteConnection connection, SqliteTransaction transaction, string id, string text, long at, string value, string key)
    {
        _ = text;
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO objects (id, camera_id, source, label, start_ms, updated_ms) VALUES ('o-' || $id, 'gate', 'server_analytics', 'vehicle', $at, $at);
            INSERT INTO enrichments (id, object_id, module, kind, source, model, model_version, value, confidence, search_key, at_ms, created_ms)
            VALUES ($id, 'o-' || $id, 'm', 'text', 'recorded', 'ocr', 'v1', $value, 0.9, $key, $at, $at);
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$at", at);
        command.Parameters.AddWithValue("$value", value);
        command.Parameters.AddWithValue("$key", key);
        command.ExecuteNonQuery();
    }
}
