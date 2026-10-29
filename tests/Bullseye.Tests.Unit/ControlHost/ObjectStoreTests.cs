using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class ObjectStoreTests
{
    private static readonly DateTimeOffset T0 = LogsHarness.Start;

    private static ObjectRow Row(string id, DateTimeOffset start, DateTimeOffset updated, DateTimeOffset? end = null, string camera = "gate", string? item = null) =>
        new(id, camera, "onvif_profile_m", "person", null, start, end, end is null ? null : ObjectStore.EndedByEvent, 0.5, null, "event-" + id, item, updated);

    [Fact]
    public void An_object_is_stored_with_every_column_and_read_back_by_its_event()
    {
        using var harness = new LogsHarness();
        var store = new ObjectStore(harness.Database, harness.Time);
        var row = new ObjectRow("o1", "gate", "onvif_profile_m", "vehicle", "car", T0, T0.AddSeconds(20), ObjectStore.EndedByEvent, 0.875, "t7", "e1", "r1", T0.AddSeconds(21));

        store.Upsert(row);

        Assert.Equal(row, store.ByEvent("e1"));
        Assert.Null(store.ByEvent("e2"));

        // The columns 1c does not fill are as the table makes them.
        using SqliteConnection connection = harness.Database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT zones_entered, box_path, ground_point_path, best_frame_at_ms, best_frame_ref, stream, model, model_version FROM objects WHERE id = 'o1';";
        using SqliteDataReader reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal("[]", reader.GetString(0));
        Assert.All(Enumerable.Range(1, 7), column => Assert.True(reader.IsDBNull(column)));

        // An upsert changes the row, its source and camera staying what they were made with.
        store.Upsert(row with { End = null, EndReason = null, MaxScore = 0.9, Source = "server_analytics", CameraId = "yard" });
        Assert.Equal(row with { End = null, EndReason = null, MaxScore = 0.9 }, store.ByEvent("e1"));
    }

    [Fact]
    public void A_link_is_stored_once_whatever_the_order_of_the_pair_with_its_score_and_time()
    {
        using var harness = new LogsHarness();
        var store = new ObjectStore(harness.Database, harness.Time);

        store.Link("b", "a", "same_track", 0.7);
        harness.Time.Advance(TimeSpan.FromMinutes(1));
        store.Link("a", "b", "same_track", 0.8);

        using SqliteConnection connection = harness.Database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT object_id_a, object_id_b, reason, score, created_ms FROM object_links;";
        using SqliteDataReader reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(("a", "b", "same_track", 0.8, T0.ToUnixTimeMilliseconds()), (reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetDouble(3), reader.GetInt64(4)));
        Assert.False(reader.Read());
        Assert.Throws<ArgumentException>(() => store.Link("a", "a", "same_track", null));
    }

    [Fact]
    public void Items_around_a_time_are_the_one_at_or_before_and_the_next()
    {
        using var harness = new LogsHarness();
        var store = new ObjectStore(harness.Database, harness.Time);
        var first = new ReviewItemRow("r1", "gate", T0, T0.AddMinutes(1), ObjectStore.Detection);
        var second = new ReviewItemRow("r2", "gate", T0.AddMinutes(5), null, ObjectStore.Detection);
        store.Upsert(first);
        store.Upsert(second);
        store.Upsert(new ReviewItemRow("r3", "yard", T0.AddMinutes(2), T0.AddMinutes(3), ObjectStore.Detection));

        Assert.Equal((null, first), store.ItemsAround("gate", T0.AddSeconds(-1)));
        Assert.Equal((first, second), store.ItemsAround("gate", T0));
        Assert.Equal((first, second), store.ItemsAround("gate", T0.AddMinutes(3)));
        Assert.Equal((second, null), store.ItemsAround("gate", T0.AddMinutes(5)));
        Assert.Equal((null, null), store.ItemsAround("porch", T0));

        // An item written again unchanged keeps the time it last changed.
        long Updated()
        {
            using SqliteConnection connection = harness.Database.Connect();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "SELECT updated_ms FROM review_items WHERE id = 'r1';";
            return (long)command.ExecuteScalar()!;
        }

        harness.Time.Advance(TimeSpan.FromMinutes(1));
        store.Upsert(first);
        Assert.Equal(T0.ToUnixTimeMilliseconds(), Updated());
        store.Upsert(first with { End = T0.AddMinutes(2) });
        Assert.Equal(T0.AddMinutes(1).ToUnixTimeMilliseconds(), Updated());
    }

    [Fact]
    public void Stale_open_objects_are_found_by_their_last_update()
    {
        using var harness = new LogsHarness();
        var store = new ObjectStore(harness.Database, harness.Time);
        store.Upsert(Row("old", T0, T0.AddMinutes(1)));
        store.Upsert(Row("fresh", T0, T0.AddMinutes(9), camera: "yard"));
        store.Upsert(Row("ended", T0, T0.AddMinutes(1), end: T0.AddMinutes(1)));

        Assert.Equal(["old"], store.StaleOpen(T0.AddMinutes(5)).Select(row => row.Id));
        Assert.Equal(["fresh", "old"], store.StaleOpen(T0.AddMinutes(10)).Select(row => row.Id).Order());

        // It reads the open objects' index, never the table.
        using SqliteConnection connection = harness.Database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + ObjectStore.StaleOpenQuery;
        command.Parameters.AddWithValue("$before", 0);
        using SqliteDataReader reader = command.ExecuteReader();
        var plan = new List<string>();
        while (reader.Read())
        {
            plan.Add(reader.GetString(3));
        }

        Assert.Contains(plan, step => step.Contains("objects_open", StringComparison.Ordinal));
    }
}
