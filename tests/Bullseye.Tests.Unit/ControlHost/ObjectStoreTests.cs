using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class ObjectStoreTests
{
    private static readonly DateTimeOffset T0 = LogsHarness.Start;

    private static ObjectRow Row(string id, DateTimeOffset start, DateTimeOffset updated, DateTimeOffset? end = null, string camera = "gate", string? item = null) =>
        new(id, camera, "onvif_profile_m", "person", null, start, end, end is null ? null : ObjectStore.EndedByEvent, 0.5, null, null, item, updated);

    [Fact]
    public void An_object_is_stored_with_every_column_and_read_back_by_its_event()
    {
        using var harness = new LogsHarness();
        var store = new ObjectStore(harness.Database, harness.Time);
        harness.Events.Insert(LogsHarness.Event("e1", T0, T0.AddSeconds(20), "gate", "vehicle", "onvif_profile_m"));
        var row = new ObjectRow("o1", "gate", "onvif_profile_m", "vehicle", "car", T0, T0.AddSeconds(20), ObjectStore.EndedByEvent, 0.875, "t7", "e1", "r1", T0.AddSeconds(21));

        store.Upsert(row);

        Assert.Equal(row, store.ByEvent("e1"));
        Assert.Null(store.ByEvent("e2"));

        // The columns the camera's ingest does not fill are as the table makes them.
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
    public void An_upsert_after_its_event_was_purged_inserts_nothing()
    {
        using var harness = new LogsHarness();
        var store = new ObjectStore(harness.Database, harness.Time);
        string old = Bullseye.Control.Domain.Events.EventIds.Prefix(T0.AddDays(-30)) + "00000000000000000001";
        harness.Events.Insert(LogsHarness.Event(old, T0.AddDays(-30), T0.AddDays(-30).AddMinutes(1), "gate", "person", "onvif_profile_m"));
        var row = new ObjectRow("o1", "gate", "onvif_profile_m", "person", null, T0.AddDays(-30), null, null, 0.5, null, old, null, T0.AddDays(-30));
        store.Upsert(row);
        ObjectRow read = store.ByEvent(old)!;

        // The purge comes between the read and the write that would end the object.
        harness.Events.Purge(T0, keepAtMost: 1000);
        store.Upsert(read with { End = T0.AddDays(-30).AddMinutes(1), EndReason = ObjectStore.EndedByEvent });
        Assert.Null(store.UpsertDetector(read with { Id = "o2", Source = "server_analytics" }));

        Assert.Empty(harness.Rows("objects"));
    }

    [Fact]
    public void A_detector_object_is_written_with_every_column_and_found_by_its_track_open_or_ended()
    {
        using var harness = new LogsHarness();
        var store = new ObjectStore(harness.Database, harness.Time);
        harness.Events.Insert(LogsHarness.Event("e1", T0, null, "gate", "person", "server_analytics"));
        var made = new ObjectRow(Bullseye.Security.GlobalIds.Prefix(T0) + "0000000000000000000a", "gate", "server_analytics", "person", null, T0, null, null, 0.7, "site:start:1", "e1", null, T0,
            BoxPath: [1, 2], GroundPointPath: [3], ZonesEntered: ["z1"], BestFrameAt: T0.AddSeconds(1), BestFrameRef: "2026-10-24/a.jpg",
            Stream: "sub", Model: "yolo", ModelVersion: "11n", PtzAway: true);

        ObjectRow placed = store.UpsertDetector(made)!;

        Assert.NotNull(placed.ReviewItemId);
        ObjectRow open = store.ByTrack("gate", "site:start:1", T0)!;
        Assert.Equal([1, 2], open.BoxPath);
        Assert.Equal(["z1"], open.ZonesEntered);
        Assert.Equal((T0.AddSeconds(1), "2026-10-24/a.jpg", "sub", "yolo", "11n", true), (open.BestFrameAt, open.BestFrameRef, open.Stream, open.Model, open.ModelVersion, open.PtzAway));
        Assert.Equal(open.Id, Assert.Single(store.OpenDetector()).Id);

        ObjectRow ended = store.UpsertDetector(open with { End = T0.AddSeconds(5), EndReason = ObjectStore.EndedByEvent, BoxPath = [1, 2, 4] })!;
        Assert.Equal(placed.ReviewItemId, ended.ReviewItemId);
        Assert.Equal([1, 2, 4], store.ByTrack("gate", "site:start:1", T0)!.BoxPath);
        Assert.Empty(store.OpenDetector());
        Assert.Null(store.ByTrack("gate", "site:start:2", T0));

        // Both lookups read an index, never the table.
        foreach (string query in new[] { ObjectStore.OpenByTrackQuery, ObjectStore.EndedByTrackQuery })
        {
            using SqliteConnection connection = harness.Database.Connect();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "EXPLAIN QUERY PLAN " + query;
            foreach (string name in new[] { "$camera", "$track", "$from", "$to" })
            {
                command.Parameters.AddWithValue(name, "x");
            }

            using SqliteDataReader reader = command.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Contains("USING INDEX", reader.GetString(3), StringComparison.Ordinal);
        }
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
    public void A_failure_after_the_item_is_written_leaves_no_orphan_item()
    {
        using var harness = new LogsHarness();
        var store = new ObjectStore(harness.Database, harness.Time);
        using (SqliteConnection connection = harness.Database.Connect())
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "CREATE TRIGGER fail_objects BEFORE INSERT ON objects BEGIN SELECT RAISE(ABORT, 'injected'); END;";
            command.ExecuteNonQuery();
        }

        Assert.Throws<SqliteException>(() => store.Place(Row("o1", T0, T0)));

        Assert.Empty(harness.Rows("review_items"));
        Assert.Empty(harness.Rows("objects"));
    }

    [Fact]
    public async Task Two_writers_placing_objects_for_one_camera_at_once_never_make_overlapping_items()
    {
        using var harness = new LogsHarness();
        var store = new ObjectStore(harness.Database, harness.Time);
        using var ready = new Barrier(2);

        // Two sources (the camera's and our detector) place objects of one camera at the same moment, in any order.
        Task Writer(string source, int seed) => Task.Run(() =>
        {
            var random = new Random(seed);
            ready.SignalAndWait();
            for (int n = 0; n < 150; n++)
            {
                DateTimeOffset start = T0.AddSeconds(random.Next(0, 7200));
                DateTimeOffset? end = random.Next(10) == 0 ? null : start.AddSeconds(random.Next(0, 120));
                store.Place(new ObjectRow($"{source}{n:D3}", "gate", source, "person", null, start, end, end is null ? null : ObjectStore.EndedByEvent, null, null, null, null, start));
            }
        });

        await Task.WhenAll(Writer("onvif_profile_m", 1), Writer("server_analytics", 2));

        using SqliteConnection connection = harness.Database.Connect();
        var items = new List<(string Id, long Start, long? End)>();
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "SELECT id, start_ms, end_ms FROM review_items WHERE camera_id = 'gate' ORDER BY start_ms;";
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                items.Add((reader.GetString(0), reader.GetInt64(1), reader.IsDBNull(2) ? null : reader.GetInt64(2)));
            }
        }

        for (int n = 0; n < items.Count; n++)
        {
            Assert.True(items[n].End is null || items[n].End - items[n].Start <= (long)Bullseye.Control.Domain.Objects.ReviewGrouping.MaxLength.TotalMilliseconds);
            if (n + 1 < items.Count)
            {
                Assert.True(items[n].End is { } end && end < items[n + 1].Start, "Two items overlap.");
            }
        }

        // Every object is in an item, and starts within its span.
        using SqliteCommand members = connection.CreateCommand();
        members.CommandText = """
            SELECT COUNT(*) FROM objects o LEFT JOIN review_items r ON r.id = o.review_item_id
            WHERE r.id IS NULL OR o.start_ms < r.start_ms OR (r.end_ms IS NOT NULL AND o.start_ms > r.end_ms);
            """;
        Assert.Equal(0L, (long)members.ExecuteScalar()!);
        Assert.Equal(300, harness.Rows("objects").Count);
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
