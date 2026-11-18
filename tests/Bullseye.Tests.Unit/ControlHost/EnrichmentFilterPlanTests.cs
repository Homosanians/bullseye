using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.SmartSearch;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;
using Xunit.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The query forms of what a module adds to an object's event, on a log as the box holds it (never analysed): each event reads its own object,
/// that object's rows and vectors, by the named indexes, so a search grows with the events and not with their square.
/// </summary>
public sealed class EnrichmentFilterPlanTests(ITestOutputHelper output) : IDisposable
{
    private const string Module = "smart_search", Model = "m", Camera = "gate";
    private const int Dimensions = 64;

    private static readonly ScoreBands Bands = ScoreBands.Parse(JsonNode.Parse("""{ "en": { "good": 0.9, "strong": 0.95 } }"""))!;

    private readonly LogsHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    private static float[] Axis(int axis)
    {
        float[] vector = new float[Dimensions];
        vector[axis] = 1;
        return vector;
    }

    private static FilterContext Context => new([], TimeZoneInfo.Utc, [new FilterCamera(Camera, true, []) { AttributeLeast = 0.5 }])
    {
        StoredAttributes = _ => [],
        StoredAttributesModule = Module,
        TextVectors = _ => [new TextVector(Module, Model, "1", EmbeddingVectors.Encode(Axis(0)), Bands)],
    };

    private static readonly FilterConditions Attribute = new([new AttributeCondition("upper_color", ["purple"])]);

    private static readonly FilterConditions Describes = new([new DescribesCondition("a person", StrengthWords.Good)]);

    /// <summary>Events <paramref name="from"/> up to <paramref name="to"/>: every other one enriched, each with its object, attribute rows and crop vectors.</summary>
    private void Fill(int from, int to) => _harness.Database.Write((connection, transaction) =>
    {
        byte[] vector = EmbeddingVectors.Encode(Axis(1));
        for (int n = from; n < to; n++)
        {
            string id = n.ToString("D10", CultureInfo.InvariantCulture);
            string[] rows = [$"r{id}a", $"r{id}b", $"r{id}c", $"r{id}d"];
            string data = n % 2 == 0
                ? System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string>
                {
                    [EnrichedEvents.Key] = EnrichedEvents.PartOf(new Dictionary<string, string> { ["upper_color"] = "red" }, new Dictionary<string, double> { ["upper_color"] = 0.9 }, rows),
                })
                : "{}";
            Run(connection, transaction, """
                INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, data, updated_ms) VALUES ($id, 'server_analytics', 'person', $camera, 'info', 1, 2, 'p', $data, 1);
                INSERT INTO objects (id, camera_id, source, label, start_ms, end_ms, event_id, updated_ms) VALUES ($object, $camera, 'server_analytics', 'person', 1, 2, $id, 1);
                """, ("$id", "e" + id), ("$camera", Camera), ("$data", data), ("$object", "o" + id));
            foreach ((string row, int at) in rows.Select((row, at) => (row, at)))
            {
                // Every object holds the same search keys, as a colour does across a real log: walking a key would visit them all.
                Run(connection, transaction, """
                    INSERT INTO enrichments (id, object_id, module, kind, source, model, model_version, value, confidence, search_key, at_ms, created_ms)
                    VALUES ($id, $object, $module, 'attribute', 'recorded', 'm', '1', '{}', $p, $key, 1, 1);
                    """, ("$id", row), ("$object", "o" + id), ("$module", Module), ("$p", 0.9 - (at * 0.1)), ("$key", at == 0 ? "upper_color:red" : "upper_color:purple"));
            }

            for (int crop = 0; crop < 3; crop++)
            {
                Run(connection, transaction, """
                    INSERT INTO embeddings (id, owner_kind, owner_id, module, kind, model, model_version, dim, vector, created_ms)
                    VALUES ($id, 'object', $owner, $module, 'image', 'm', '1', $dim, $vector, 1);
                    """, ("$id", $"v{id}{crop}"), ("$owner", "o" + id), ("$module", Module), ("$dim", Dimensions), ("$vector", vector));
            }
        }

        return 0;
    });

    private static void Run(SqliteConnection connection, SqliteTransaction transaction, string sql, params (string Name, object Value)[] parameters)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }

    private string[] Plan(FilterConditions conditions)
    {
        using SqliteConnection connection = _harness.Database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        var sql = new FilterSqlWriter();
        command.CommandText = $"EXPLAIN QUERY PLAN SELECT e.id FROM events e WHERE {conditions.Sql(sql, Context)};";
        FilterSqlFunctions.Bind(command, sql);
        var lines = new List<string>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            lines.Add(reader.GetString(3));
        }

        return [.. lines];
    }

    /// <summary>The best of three runs of the whole search, which every event must be read for: nothing matches.</summary>
    private double Milliseconds(FilterConditions conditions)
    {
        double best = double.MaxValue;
        for (int run = 0; run < 3; run++)
        {
            using SqliteConnection connection = _harness.Database.Connect();
            using SqliteCommand command = connection.CreateCommand();
            var sql = new FilterSqlWriter();
            command.CommandText = $"SELECT COUNT(*) FROM events e WHERE {conditions.Sql(sql, Context)};";
            FilterSqlFunctions.Bind(command, sql);
            var watch = Stopwatch.StartNew();
            command.ExecuteScalar();
            best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
        }

        return best;
    }

    [Fact]
    public void An_attribute_reads_each_events_object_and_rows_by_their_indexes()
    {
        string[] plan = Plan(Attribute);

        Assert.Contains(plan, line => line.Contains("objects_by_event", StringComparison.Ordinal));
        Assert.Contains(plan, line => line.Contains("enrichments_by_object", StringComparison.Ordinal));
        // A named row is found by its id; a search key alone would walk every object that has it.
        Assert.All(plan.Where(line => line.Contains("enrichments_by_key", StringComparison.Ordinal)), line => Assert.Contains("id=?", line, StringComparison.Ordinal));
        Assert.DoesNotContain(plan, line => line.StartsWith("SCAN fo", StringComparison.Ordinal));
    }

    [Fact]
    public void A_sentence_reads_each_events_object_and_vectors_by_their_indexes()
    {
        string[] plan = Plan(Describes);

        Assert.Contains(plan, line => line.Contains("objects_by_event", StringComparison.Ordinal));
        Assert.Contains(plan, line => line.Contains("embeddings_by_owner", StringComparison.Ordinal));
        Assert.DoesNotContain(plan, line => line.StartsWith("SCAN fo", StringComparison.Ordinal));
    }

    [Fact]
    public void Four_times_the_events_cost_about_four_times_as_much()
    {
        Fill(0, 1000);
        (double attribute, double describes) small = (Milliseconds(Attribute), Milliseconds(Describes));
        Fill(1000, 4000);
        (double attribute, double describes) large = (Milliseconds(Attribute), Milliseconds(Describes));
        output.WriteLine(FormattableString.Invariant($"TIMING attribute {small.attribute:0.0} ms -> {large.attribute:0.0} ms; describes {small.describes:0.0} ms -> {large.describes:0.0} ms"));

        // A square would be 16 times; the allowance is for a small number's noise on a busy machine.
        Assert.True(large.attribute <= (small.attribute * 8) + 250, $"attribute {small.attribute} -> {large.attribute}");
        Assert.True(large.describes <= (small.describes * 8) + 250, $"describes {small.describes} -> {large.describes}");
    }
}
