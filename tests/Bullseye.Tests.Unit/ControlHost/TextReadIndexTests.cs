using System.Text.Json;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The trigram index of read keys a search by part of a plate, and one edit off it, is answered from: the SQLite the
/// app ships (Microsoft.Data.Sqlite's bundled build) has FTS5 and its trigram tokenizer, the index is filled from the reads there are when
/// the box updates, and kept as reads come and go. Invented plates only.
/// </summary>
public sealed class TextReadIndexTests
{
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
    public void Reads_written_before_the_index_are_in_it_after_the_update_and_other_rows_are_not()
    {
        using var directory = new TempDirectory();
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        using (LogDatabase before = LogDatabase.Open(path, TimeProvider.System, NullLogger.Instance, [.. LogDatabase.Migrations.SkipLast(1)]))
        {
            Write(before, "n1", "o1", JsonSerializer.Serialize(new { text = "A1234BC77" }), EnrichmentText.Fold("A1234BC77"));
            Write(before, "n2", "o2", "{\"label\":\"red\"}", "upper_color:red");
        }

        using LogDatabase after = LogDatabase.Open(path, TimeProvider.System, NullLogger.Instance);
        var reads = new TextReadStore(after);
        Assert.Equal([new TextReadFound("n1", (int)TextSearchMatch.Part)], reads.Search("1234"));

        Write(after, "n3", "o3", JsonSerializer.Serialize(new { text = "K1734XY" }), EnrichmentText.Fold("K1734XY"));
        Assert.Equal(["n3", "n1"], reads.Search("1234").Select(found => found.Id));
        Assert.Empty(reads.Search("RED"));
    }

    private static void Write(LogDatabase database, string id, string objectId, string value, string key)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO enrichments (id, object_id, module, kind, source, model, model_version, value, confidence, search_key, at_ms, created_ms)
            VALUES ($id, $object, 'm', 'text', 'recorded', 'ocr', 'v1', $value, 0.9, $key, 0, 0);
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$object", objectId);
        command.Parameters.AddWithValue("$value", value);
        command.Parameters.AddWithValue("$key", key);
        command.ExecuteNonQuery();
    }
}
