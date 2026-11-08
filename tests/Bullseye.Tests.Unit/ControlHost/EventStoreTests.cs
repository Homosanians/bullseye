using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Store;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class EventStoreTests
{
    private static readonly DateTimeOffset T0 = LogsHarness.Start;

    private static string Id(int n) => EventIds.New(T0.AddMinutes(n), System.Security.Cryptography.RandomNumberGenerator.Create());

    private static EventQuery All(int limit = 100, string? before = null) => new(null, null, null, null, null, before, limit);

    [Fact]
    public void Events_list_newest_first_and_page_by_id()
    {
        using var harness = new LogsHarness();
        string[] ids = [.. Enumerable.Range(0, 7).Select(Id)];
        foreach ((string id, int n) in ids.Select((id, n) => (id, n)))
        {
            harness.Events.Insert(LogsHarness.Event(id, T0.AddMinutes(n), T0.AddMinutes(n + 1)));
        }

        IReadOnlyList<BoxEvent> first = harness.Events.List(All(limit: 3));
        IReadOnlyList<BoxEvent> second = harness.Events.List(All(limit: 3, before: first[^1].Id));
        IReadOnlyList<BoxEvent> third = harness.Events.List(All(limit: 3, before: second[^1].Id));

        Assert.Equal(ids.Reverse().Take(3), first.Select(e => e.Id));
        Assert.Equal(ids.Reverse().Skip(3).Take(3), second.Select(e => e.Id));
        Assert.Equal([ids[0]], third.Select(e => e.Id));
    }

    [Fact]
    public void The_footage_rows_are_the_open_events_and_those_ending_at_or_after_the_bound_of_a_camera()
    {
        using var harness = new LogsHarness();
        harness.Events.Insert(LogsHarness.Event(Id(0), T0, T0.AddMinutes(5), camera: "gate", source: "onvif_profile_t", kind: "motion"));
        harness.Events.Insert(LogsHarness.Event(Id(1), T0.AddMinutes(1), T0.AddMinutes(10), camera: "gate"));
        harness.Events.Insert(LogsHarness.Event(Id(2), T0.AddMinutes(2), T0.AddMinutes(30), camera: "yard"));
        harness.Events.Insert(LogsHarness.Event(Id(3), T0.AddMinutes(3), null, camera: "yard"));
        harness.Events.Insert(LogsHarness.Event(Id(4), T0.AddMinutes(4), null, camera: null, kind: SystemEventKinds.RecorderUnreachable));
        harness.Events.Insert(LogsHarness.Event(Id(5), T0.AddMinutes(5), T0.AddMinutes(40), camera: null));

        (string, string?)[] all = [("onvif_profile_t", null), (EventSources.System, null)];
        IReadOnlyList<EventFootageRow> bounded = harness.Events.FootageRows(T0.AddMinutes(10), all);
        IReadOnlyList<EventFootageRow> unbounded = harness.Events.FootageRows(null, all);

        (string?, DateTimeOffset, DateTimeOffset?)[] expected = [("gate", T0.AddMinutes(1), T0.AddMinutes(10)), ("yard", T0.AddMinutes(2), T0.AddMinutes(30)), ("yard", T0.AddMinutes(3), null)];
        Assert.Equal(expected, bounded.Select(row => (row.CameraId, row.Start, row.End)).OrderBy(row => row.Item2));
        Assert.Equal(4, unbounded.Count);
        Assert.Contains(unbounded, row => row is { CameraId: "gate", Source: "onvif_profile_t", Kind: "motion" } && row.End == T0.AddMinutes(5));
    }

    [Fact]
    public void The_footage_rows_are_only_those_of_the_counted_sources_and_kinds_and_share_their_names()
    {
        using var harness = new LogsHarness();
        harness.Events.Insert(LogsHarness.Event(Id(0), T0, T0.AddMinutes(1), camera: "gate", source: "onvif_profile_t", kind: "motion"));
        harness.Events.Insert(LogsHarness.Event(Id(1), T0.AddMinutes(1), T0.AddMinutes(2), camera: "gate", source: "onvif_profile_t", kind: "tamper"));
        harness.Events.Insert(LogsHarness.Event(Id(2), T0.AddMinutes(2), T0.AddMinutes(3), camera: "gate", source: "onvif_profile_m", kind: "person"));
        harness.Events.Insert(LogsHarness.Event(Id(3), T0.AddMinutes(3), T0.AddMinutes(4), camera: "yard", source: "onvif_profile_m", kind: "vehicle"));
        harness.Events.Insert(LogsHarness.Event(Id(4), T0.AddMinutes(4), T0.AddMinutes(5), camera: "yard", source: "server_motion", kind: "motion"));
        harness.Events.Insert(LogsHarness.Event(Id(5), T0.AddMinutes(5), null, camera: "gate"));

        IReadOnlyList<EventFootageRow> rows = harness.Events.FootageRows(null, [("onvif_profile_t", "tamper"), ("onvif_profile_m", null)]);

        Assert.Equal([("onvif_profile_m", "person"), ("onvif_profile_m", "vehicle"), ("onvif_profile_t", "tamper")], rows.Select(row => (row.Source, row.Kind)).Order());
        Assert.Same(rows.Single(row => row.Kind == "person").Source, rows.Single(row => row.Kind == "vehicle").Source);
        Assert.Empty(harness.Events.FootageRows(null, []));
    }

    [Fact]
    public void The_footage_rows_carry_the_event_id_only_when_the_filters_rules_ask_for_it()
    {
        // F4 review: today's path never reads the id (about 100 B a row on every rebuild); the filters' rules read it to look up the verdict.
        using var harness = new LogsHarness();
        string id = Id(0);
        harness.Events.Insert(LogsHarness.Event(id, T0, T0.AddMinutes(1), camera: "gate", source: "onvif_profile_m", kind: "person"));

        Assert.Null(Assert.Single(harness.Events.FootageRows(null, [("onvif_profile_m", null)])).EventId);
        Assert.Equal(id, Assert.Single(harness.Events.FootageRows(null, [("onvif_profile_m", null)], withIds: true)).EventId);
    }

    [Fact]
    public void A_footage_row_is_an_alerts_when_one_of_its_objects_is_in_a_review_item_that_alerted()
    {
        using var harness = new LogsHarness();
        var objects = new ObjectStore(harness.Database, harness.Time);
        string alerted = Seed(harness, objects, "o1", T0, T0.AddMinutes(1), "r1");
        Seed(harness, objects, "o2", T0.AddMinutes(10), T0.AddMinutes(11), "r2");
        objects.Upsert(new ReviewItemRow("r1", "gate", T0, T0.AddMinutes(1), ObjectStore.Alert));
        harness.Events.Insert(LogsHarness.Event(Id(20), T0.AddMinutes(20), T0.AddMinutes(21), "gate", "person", ProfileMSource));

        IReadOnlyList<EventFootageRow> rows = harness.Events.FootageRows(null, [(ProfileMSource, null)]);

        Assert.Equal([true, false, false], rows.OrderBy(row => row.Start).Select(row => row.Alert));
        Assert.Equal(T0, rows.Single(row => row.Alert).Start);
        Assert.NotNull(alerted);
    }

    [Fact]
    public void The_filters_narrow_the_list()
    {
        using var harness = new LogsHarness();
        harness.Events.Insert(LogsHarness.Event(Id(0), T0, T0.AddMinutes(1), camera: "gate"));
        harness.Events.Insert(LogsHarness.Event(Id(10), T0.AddMinutes(10), T0.AddMinutes(11), camera: "yard"));
        harness.Events.Insert(LogsHarness.Event(Id(20), T0.AddMinutes(20), null, camera: null, kind: SystemEventKinds.RecorderUnreachable));
        harness.Events.Insert(LogsHarness.Event(Id(30), T0.AddMinutes(30), null, camera: "gate", kind: "motion", source: "onvif_profile_t"));

        Assert.Equal(["gate", "gate"], harness.Events.List(All() with { CameraId = "gate" }).Select(e => e.CameraId));
        Assert.Equal([SystemEventKinds.RecorderUnreachable], harness.Events.List(All() with { Kind = SystemEventKinds.RecorderUnreachable }).Select(e => e.Kind));
        Assert.Equal(["onvif_profile_t"], harness.Events.List(All() with { Source = "onvif_profile_t" }).Select(e => e.Source));
        Assert.Equal(2, harness.Events.List(All() with { From = T0.AddMinutes(10), To = T0.AddMinutes(21) }).Count);
    }

    [Fact]
    public void An_update_changes_the_end_the_message_and_the_severity_and_open_events_list_those_not_ended()
    {
        using var harness = new LogsHarness();
        string id = Id(0);
        BoxEvent open = LogsHarness.Event(id, T0, null, "gate");
        harness.Events.Insert(open);
        Assert.Equal([id], harness.Events.OpenEvents().Select(e => e.Id));

        harness.Events.Update(open with { EndUtc = T0.AddMinutes(2), Message = "Gate is back.", Severity = EventSeverity.Info });

        BoxEvent stored = Assert.Single(harness.Events.List(All()));
        Assert.Equal((T0.AddMinutes(2), "Gate is back.", EventSeverity.Info), (stored.EndUtc, stored.Message, stored.Severity));
        Assert.Equal("camera", stored.Data["key"]);
        Assert.Empty(harness.Events.OpenEvents());
    }

    [Fact]
    public void Purge_removes_the_oldest_beyond_the_age_and_the_count()
    {
        using var harness = new LogsHarness();
        for (int n = 0; n < 10; n++)
        {
            harness.Events.Insert(LogsHarness.Event(Id(n * 1440), T0.AddDays(n), T0.AddDays(n).AddMinutes(1)));
        }

        // Older than the age: the first three days go.
        int byAge = harness.Events.Purge(T0.AddDays(3), keepAtMost: 100);
        Assert.Equal(3, byAge);
        Assert.Equal(7, harness.Events.List(All()).Count);

        // Beyond the count: of the seven, the oldest three go and four stay.
        int byCount = harness.Events.Purge(T0, keepAtMost: 4);
        Assert.Equal(3, byCount);
        Assert.Equal([9, 8, 7, 6], harness.Events.List(All()).Select(e => (int)(e.StartUtc - T0).TotalDays));
    }

    [Fact]
    public void Purge_keeps_the_events_a_rule_names_whatever_their_age_and_the_count()
    {
        using var harness = new LogsHarness();
        const string ProfileM = "onvif_profile_m";
        harness.Events.Insert(LogsHarness.Event(Id(0), T0, T0.AddMinutes(1), "gate", "person", ProfileM));
        harness.Events.Insert(LogsHarness.Event(Id(10), T0.AddMinutes(10), T0.AddMinutes(11), "gate", "vehicle", ProfileM));
        harness.Events.Insert(LogsHarness.Event(Id(20), T0.AddMinutes(20), T0.AddMinutes(21), "yard", "person", ProfileM));
        harness.Events.Insert(LogsHarness.Event(Id(30), T0.AddMinutes(30), T0.AddMinutes(31), "gate", "person", ProfileM));

        // Gate's person events that ended at T0 + 5 minutes or later stay: the one at 30 does, the one at 0 ended too early.
        KeptEvents[] kept = [new("gate", ProfileM, "person", T0.AddMinutes(5))];
        int removed = harness.Events.Purge(T0.AddYears(1), keepAtMost: 0, kept);

        Assert.Equal(3, removed);
        Assert.Equal([30], harness.Events.List(All()).Select(e => (int)(e.StartUtc - T0).TotalMinutes));
    }

    [Fact]
    public void A_rule_without_a_kind_keeps_every_kind_of_its_source_and_the_count_spares_the_kept_rows()
    {
        using var harness = new LogsHarness();
        const string ProfileM = "onvif_profile_m";
        harness.Events.Insert(LogsHarness.Event(Id(0), T0, T0.AddMinutes(1), "gate", "person", ProfileM));
        harness.Events.Insert(LogsHarness.Event(Id(10), T0.AddMinutes(10), T0.AddMinutes(11), "gate", "vehicle", ProfileM));
        harness.Events.Insert(LogsHarness.Event(Id(20), T0.AddMinutes(20), T0.AddMinutes(21), "gate"));
        harness.Events.Insert(LogsHarness.Event(Id(30), T0.AddMinutes(30), T0.AddMinutes(31), "gate"));

        // Two kept rows and a cap of three: one of the two system events may stay, the newer.
        int removed = harness.Events.Purge(T0, keepAtMost: 3, [new KeptEvents("gate", ProfileM, null, T0)]);

        Assert.Equal(1, removed);
        Assert.Equal([30, 10, 0], harness.Events.List(All()).Select(e => (int)(e.StartUtc - T0).TotalMinutes));
    }

    [Fact]
    public void Purge_never_removes_an_event_that_has_not_ended()
    {
        using var harness = new LogsHarness();
        harness.Events.Insert(LogsHarness.Event(Id(0), T0, null, "gate"));
        harness.Events.Insert(LogsHarness.Event(Id(1), T0.AddMinutes(1), T0.AddMinutes(2)));

        int removed = harness.Events.Purge(T0.AddYears(1), keepAtMost: 0);

        Assert.Equal(1, removed);
        Assert.Equal("gate", Assert.Single(harness.Events.OpenEvents()).CameraId);
    }

    [Fact]
    public void Kinds_lists_each_source_kind_and_camera_once_in_order()
    {
        using var harness = new LogsHarness();
        harness.Events.Insert(LogsHarness.Event(Id(0), T0, null, "gate", "motion", "onvif_profile_t"));
        harness.Events.Insert(LogsHarness.Event(Id(1), T0.AddMinutes(1), null, "gate", "motion", "onvif_profile_t"));
        harness.Events.Insert(LogsHarness.Event(Id(2), T0.AddMinutes(2), null, "yard", "motion", "onvif_profile_t"));
        harness.Events.Insert(LogsHarness.Event(Id(3), T0.AddMinutes(3), null, null, SystemEventKinds.StorageProblem));

        Assert.Equal(
            [("onvif_profile_t", "motion", "gate"), ("onvif_profile_t", "motion", "yard"), ("system", "storage_problem", null)],
            harness.Events.Kinds());
    }

    [Fact]
    public void The_query_for_kinds_reads_the_covering_index_and_not_the_table()
    {
        using var harness = new LogsHarness();
        harness.Events.Insert(LogsHarness.Event(Id(0), T0, null, "gate", "motion", "onvif_profile_t"));

        using Microsoft.Data.Sqlite.SqliteConnection connection = harness.Database.Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN SELECT DISTINCT source, kind, camera_id FROM events INDEXED BY events_kinds WHERE weak = 0 ORDER BY source, kind, camera_id;";
        using Microsoft.Data.Sqlite.SqliteDataReader reader = command.ExecuteReader();
        var plan = new List<string>();
        while (reader.Read())
        {
            plan.Add(reader.GetString(3));
        }

        Assert.Contains(plan, step => step.Contains("COVERING INDEX events_kinds", StringComparison.Ordinal));
    }

    [Fact]
    public void Kinds_is_kept_for_thirty_seconds_and_read_again_after_that()
    {
        using var harness = new LogsHarness();
        harness.Events.Insert(LogsHarness.Event(Id(0), T0, null, "gate", "motion", "onvif_profile_t"));
        Assert.Single(harness.Events.Kinds());

        harness.Events.Insert(LogsHarness.Event(Id(1), T0.AddMinutes(1), null, "gate", "tamper", "onvif_profile_t"));
        harness.Time.Advance(TimeSpan.FromSeconds(29));
        Assert.Single(harness.Events.Kinds());

        harness.Time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(2, harness.Events.Kinds().Count);
    }

    private const string ProfileMSource = "onvif_profile_m";

    /// <summary>An ended Profile M person of gate at <paramref name="start"/>, with its object in the review item <paramref name="item"/> (closed unless said).</summary>
    private static string Seed(LogsHarness harness, ObjectStore objects, string name, DateTimeOffset start, DateTimeOffset? end, string item, bool itemOpen = false)
    {
        string id = EventIds.New(start, System.Security.Cryptography.RandomNumberGenerator.Create());
        harness.Events.Insert(LogsHarness.Event(id, start, end, "gate", "person", ProfileMSource));
        objects.Upsert(new ObjectRow(name, "gate", ProfileMSource, "person", null, start, end, end is null ? null : ObjectStore.EndedByEvent, 0.5, null, id, item, start));

        // The item after its object, so that it keeps the times given here rather than those its object settles.
        objects.Upsert(new ReviewItemRow(item, "gate", start, itemOpen ? null : start.AddMinutes(1), ObjectStore.Detection));
        return id;
    }

    private static List<string> Plan(LogsHarness harness, string sql, string prefix, int count)
    {
        using Microsoft.Data.Sqlite.SqliteConnection connection = harness.Database.Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + sql;
        for (int n = 0; n < count; n++)
        {
            command.Parameters.AddWithValue(prefix + n.ToString(System.Globalization.CultureInfo.InvariantCulture), "x");
        }

        using Microsoft.Data.Sqlite.SqliteDataReader reader = command.ExecuteReader();
        var plan = new List<string>();
        while (reader.Read())
        {
            plan.Add(reader.GetString(3));
        }

        return plan;
    }

    [Fact]
    public void Purging_events_by_age_and_by_the_row_cap_removes_their_objects_in_the_same_transaction()
    {
        using var harness = new LogsHarness();
        var objects = new ObjectStore(harness.Database, harness.Time);
        for (int n = 0; n < 10; n++)
        {
            Seed(harness, objects, $"o{n}", T0.AddDays(n), T0.AddDays(n).AddMinutes(1), $"r{n}");
        }

        // A failure after the event deletes undoes all of it: the events, their objects and their items stay.
        using (Microsoft.Data.Sqlite.SqliteConnection connection = harness.Database.Connect())
        using (Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "CREATE TRIGGER fail_objects BEFORE DELETE ON objects BEGIN SELECT RAISE(ABORT, 'injected'); END;";
            command.ExecuteNonQuery();
        }

        Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => harness.Events.Purge(T0.AddDays(3), keepAtMost: 100));
        Assert.Equal(10, harness.Events.List(All()).Count);
        Assert.Equal(10, harness.Rows("objects").Count);
        Assert.Equal(10, harness.Rows("review_items").Count);

        using (Microsoft.Data.Sqlite.SqliteConnection connection = harness.Database.Connect())
        using (Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "DROP TRIGGER fail_objects;";
            command.ExecuteNonQuery();
        }

        // By age: the first three days go, with their objects and items.
        Assert.Equal(3, harness.Events.Purge(T0.AddDays(3), keepAtMost: 100));
        Assert.Equal(["o3", "o4", "o5", "o6", "o7", "o8", "o9"], harness.Rows("objects").Keys.Order());
        Assert.Equal(["r3", "r4", "r5", "r6", "r7", "r8", "r9"], harness.Rows("review_items").Keys.Order());

        // By the cap: of the seven, the oldest three go, with theirs.
        Assert.Equal(3, harness.Events.Purge(T0, keepAtMost: 4));
        Assert.Equal(["o6", "o7", "o8", "o9"], harness.Rows("objects").Keys.Order());
        Assert.Equal(["r6", "r7", "r8", "r9"], harness.Rows("review_items").Keys.Order());
        Assert.Equal(harness.Events.List(All()).Select(e => e.Id).Order(), harness.Events.List(All()).Select(e => objects.ByEvent(e.Id)!.EventId!).Order());
    }

    [Fact]
    public void A_review_item_left_with_no_object_goes_with_the_purge()
    {
        using var harness = new LogsHarness();
        var objects = new ObjectStore(harness.Database, harness.Time);

        // Two objects in one closed item: the item stays while one of them does.
        Seed(harness, objects, "older", T0, T0.AddMinutes(1), "shared");
        string newer = Seed(harness, objects, "newer", T0.AddDays(2), T0.AddDays(2).AddMinutes(1), "other");
        objects.Upsert(objects.ByEvent(newer)! with { ReviewItemId = "shared" });

        // An open item is never removed, even with no object left.
        Seed(harness, objects, "in_open", T0.AddMinutes(5), T0.AddMinutes(6), "open", itemOpen: true);

        harness.Events.Purge(T0.AddDays(1), keepAtMost: 100);
        Assert.Equal(["newer"], harness.Rows("objects").Keys);
        Assert.Equal(["open", "other", "shared"], harness.Rows("review_items").Keys.Order());

        harness.Events.Purge(T0.AddDays(3), keepAtMost: 100);
        Assert.Empty(harness.Rows("objects"));

        // "other" held no object of a purged event, so it is not looked at: only the items of the removed objects are.
        Assert.Equal(["open", "other"], harness.Rows("review_items").Keys.Order());
    }

    [Fact]
    public void The_purge_never_touches_objects_of_surviving_events()
    {
        using var harness = new LogsHarness();
        var objects = new ObjectStore(harness.Database, harness.Time);
        Seed(harness, objects, "gone", T0, T0.AddMinutes(1), "r_gone");

        // An open event older than the age limit, an event inside the cap, an event a rule keeps, and our detector's object with no event.
        Seed(harness, objects, "open", T0.AddMinutes(10), null, "r_open", itemOpen: true);
        Seed(harness, objects, "recent", T0.AddDays(30), T0.AddDays(30).AddMinutes(1), "r_recent");
        Seed(harness, objects, "kept", T0.AddMinutes(20), T0.AddMinutes(21), "r_kept");
        objects.Upsert(new ReviewItemRow("r_detector", "gate", T0.AddMinutes(40), T0.AddMinutes(41), ObjectStore.Detection));
        objects.Upsert(new ObjectRow("detector", "gate", "server_analytics", "person", null, T0.AddMinutes(40), T0.AddMinutes(41), ObjectStore.EndedByEvent, 0.9, "t1", null, "r_detector", T0.AddMinutes(41)));

        Dictionary<string, string> objectsBefore = harness.Rows("objects");
        Dictionary<string, string> itemsBefore = harness.Rows("review_items");

        int removed = harness.Events.Purge(T0.AddDays(1), keepAtMost: 3, [new KeptEvents("gate", ProfileMSource, "person", T0.AddMinutes(21))]);

        Assert.Equal(1, removed);
        objectsBefore.Remove("gone");
        itemsBefore.Remove("r_gone");
        Assert.Equal(objectsBefore, harness.Rows("objects"));
        Assert.Equal(itemsBefore, harness.Rows("review_items"));
    }

    [Fact]
    public void The_purge_reads_only_the_objects_of_the_events_it_removes()
    {
        using var harness = new LogsHarness();
        var objects = new ObjectStore(harness.Database, harness.Time);

        // RETURNING needs SQLite 3.35 or later.
        using (Microsoft.Data.Sqlite.SqliteConnection connection = harness.Database.Connect())
        using (Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "SELECT sqlite_version();";
            Assert.True(Version.Parse((string)command.ExecuteScalar()!) >= new Version(3, 35));
        }

        harness.Database.Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO objects (id, camera_id, source, label, start_ms, event_id, review_item_id, updated_ms)
                VALUES ($id, 'yard', 'onvif_profile_m', 'person', 0, $event, $item, 0);
                """;
            Microsoft.Data.Sqlite.SqliteParameter id = command.Parameters.Add("$id", Microsoft.Data.Sqlite.SqliteType.Text);
            Microsoft.Data.Sqlite.SqliteParameter eventId = command.Parameters.Add("$event", Microsoft.Data.Sqlite.SqliteType.Text);
            Microsoft.Data.Sqlite.SqliteParameter item = command.Parameters.Add("$item", Microsoft.Data.Sqlite.SqliteType.Text);
            command.Prepare();
            for (int n = 0; n < 100_000; n++)
            {
                id.Value = $"seeded{n:D6}";
                eventId.Value = $"x{n:D6}";
                item.Value = $"ri{n / 10:D5}";
                command.ExecuteNonQuery();
            }

            return 0;
        });

        for (int n = 0; n < 10; n++)
        {
            Seed(harness, objects, $"o{n}", T0.AddMinutes(n), T0.AddMinutes(n).AddSeconds(30), $"r{n}");
        }

        Assert.Equal(10, harness.Events.Purge(T0.AddDays(1), keepAtMost: 100));
        using (Microsoft.Data.Sqlite.SqliteConnection connection = harness.Database.Connect())
        using (Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "SELECT COUNT(*) FROM objects;";
            Assert.Equal(100_000L, (long)command.ExecuteScalar()!);
        }

        Assert.Empty(harness.Rows("review_items"));

        // Each object delete reads the rows of its ids through objects_by_event, never the table; the item check, through objects_by_review_item.
        List<string> objectPlan = Plan(harness, EventStore.ObjectsDelete(10), "$e", 10);
        Assert.Contains(objectPlan, step => step.Contains("SEARCH objects USING INDEX objects_by_event", StringComparison.Ordinal));
        Assert.DoesNotContain(objectPlan, step => step.StartsWith("SCAN", StringComparison.Ordinal));
        List<string> itemPlan = Plan(harness, EventStore.ItemsDelete(10), "$i", 10);
        Assert.Contains(itemPlan, step => step.Contains("objects_by_review_item", StringComparison.Ordinal));
        Assert.DoesNotContain(itemPlan, step => step.StartsWith("SCAN", StringComparison.Ordinal));

        // The links of the objects removed are found by either side's index, never by reading the table.
        List<string> linkPlan = Plan(harness, EventStore.LinksDelete(10), "$o", 10);
        Assert.DoesNotContain(linkPlan, step => step.StartsWith("SCAN", StringComparison.Ordinal));
    }

    /// <summary>F7: a weak detection's event, as the detector ingest writes it.</summary>
    private static BoxEvent Weak(string id, DateTimeOffset start, string camera = "gate", string kind = "animal") =>
        new(id, "server_analytics", kind, camera, EventSeverity.Info, start, start.AddMinutes(1), "Detector: animal",
            new Dictionary<string, string> { [Bullseye.Control.Domain.Analysis.WeakDetections.Data] = Bullseye.Control.Domain.Analysis.WeakDetections.Yes });

    [Fact]
    public void Weak_detections_never_count_toward_the_row_cap_and_go_after_their_own_days()
    {
        using var harness = new LogsHarness();
        for (int n = 0; n < 4; n++)
        {
            harness.Events.Insert(LogsHarness.Event(Id(n * 1440), T0.AddDays(n), T0.AddDays(n).AddMinutes(1)));
            harness.Events.Insert(Weak(Id((n * 1440) + 1), T0.AddDays(n)));
        }

        // A cap of four: the four events that are not weak all stay, whatever the weak ones are.
        Assert.Equal(0, harness.Events.Purge(T0, keepAtMost: 4));

        // Weak ones older than their days go; the others keep the event log's days.
        int removed = harness.Events.Purge(T0, keepAtMost: 4, weakOlderThan: T0.AddDays(2));
        Assert.Equal(2, removed);
        Assert.Equal(6, harness.Rows("events").Count);
        Assert.Equal(4, harness.Events.List(All()).Count);

        // A weak detection whose footage a rule still protects stays past its days.
        Assert.Equal(0, harness.Events.Purge(T0, keepAtMost: 4, [new KeptEvents("gate", "server_analytics", "animal", T0)], T0.AddDays(10)));
        Assert.Equal(1, harness.Events.Purge(T0, keepAtMost: 4, [new KeptEvents("gate", "server_analytics", "animal", T0.AddDays(3))], T0.AddDays(10)));
    }

    [Fact]
    public void A_kind_or_camera_seen_only_in_weak_detections_is_not_offered()
    {
        using var harness = new LogsHarness();
        harness.Events.Insert(LogsHarness.Event(Id(0), T0, T0.AddMinutes(1), camera: "gate"));
        harness.Events.Insert(Weak(Id(1), T0, camera: "yard", kind: "animal"));
        var search = new EventSearchStore(harness.Database);

        Assert.DoesNotContain(harness.Events.Kinds(), k => k.Kind == "animal" || k.CameraId == "yard");
        Assert.DoesNotContain("server_analytics", search.Sources());
        Assert.Empty(search.KindsOf("server_analytics"));
        Assert.Equal(["gate"], search.Cameras());
    }
}
