using System.Diagnostics.Metrics;
using System.Globalization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Search;
using Bullseye.Control.Host.Search;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class EventSearchStoreTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 24, 12, 0, 0, TimeSpan.Zero);

    private static readonly Principal Admin = new(User.Admin("admin-1"));

    private readonly LogsHarness _logs = new(Now);
    private readonly Meter _meter = new("Bullseye.Control.SearchStoreTests");
    private readonly FakeMediaCore _media = new();
    private int _sequence;

    public EventSearchStoreTests()
    {
        Store = new EventSearchStore(_logs.Database);
        Search = new EventSearch(Store, new FootageExtents(_media, _logs.Time), _logs.Time, new SearchMeasurements(_meter));
    }

    private EventSearchStore Store { get; }

    private EventSearch Search { get; }

    public void Dispose()
    {
        _logs.Dispose();
        _meter.Dispose();
    }

    private BoxEvent Add(DateTimeOffset start, DateTimeOffset? end, string source = "onvif_profile_m", string kind = "person", string? camera = "gate")
    {
        string id = EventIds.Prefix(start) + (++_sequence).ToString("x16", CultureInfo.InvariantCulture);
        var made = new BoxEvent(id, source, kind, camera, EventSeverity.Info, start, end, "m", new Dictionary<string, string>());
        _logs.Events.Insert(made);
        return made;
    }

    private async Task<List<string>> SearchIdsAsync(DateTimeOffset? from, DateTimeOffset? to, int limit = 50)
    {
        EventSearchResult result = await Search.RunAsync(Admin, new EventFilter(from, to, [], [], [], null, limit), CancellationToken.None);
        return [.. result.Items.Select(hit => hit.Event.Id)];
    }

    [Fact]
    public void A_lane_reads_only_its_camera_and_type_newest_first()
    {
        BoxEvent a = Add(Now.AddMinutes(-50), Now.AddMinutes(-49));
        Add(Now.AddMinutes(-45), Now.AddMinutes(-44), kind: "vehicle");
        Add(Now.AddMinutes(-40), Now.AddMinutes(-39), camera: "yard");
        Add(Now.AddMinutes(-35), Now.AddMinutes(-34), source: "onvif_profile_t");
        BoxEvent b = Add(Now.AddMinutes(-30), Now.AddMinutes(-29));

        IReadOnlyList<BoxEvent> rows = Store.Lane(new Lane("gate", false, new EventType("onvif_profile_m", "person")), string.Empty, "g", null, 10);

        Assert.Equal([b.Id, a.Id], rows.Select(e => e.Id));
    }

    [Fact]
    public void A_lane_of_no_camera_reads_only_rows_without_one()
    {
        BoxEvent none = Add(Now.AddMinutes(-30), Now.AddMinutes(-29), "system", "storage_problem", null);
        Add(Now.AddMinutes(-31), Now.AddMinutes(-30), "system", "storage_problem", "gate");

        IReadOnlyList<BoxEvent> rows = Store.Lane(new Lane(null, true, new EventType("system", "storage_problem")), string.Empty, "g", null, 10);

        Assert.Equal([none.Id], rows.Select(e => e.Id));
    }

    [Fact]
    public void A_lane_asks_for_a_camera_list_only_when_it_has_none_of_its_own()
    {
        BoxEvent gate = Add(Now.AddMinutes(-30), Now.AddMinutes(-29));
        Add(Now.AddMinutes(-31), Now.AddMinutes(-30), camera: "yard");
        BoxEvent none = Add(Now.AddMinutes(-32), Now.AddMinutes(-31), "system", "recorder_unreachable", null);

        Assert.Equal([gate.Id], Store.Lane(new Lane(null, false, null), string.Empty, "g", null, 10, ["gate"]).Select(e => e.Id));
        Assert.Equal([none.Id], Store.Lane(new Lane(null, true, new EventType("system", "recorder_unreachable")), string.Empty, "g", null, 10, ["gate"]).Select(e => e.Id));
        Assert.Empty(Store.Lane(new Lane(null, false, null), string.Empty, "g", null, 10, []));
    }

    [Fact]
    public void Kinds_of_a_source_are_found_with_one_seek_each()
    {
        _logs.Database.Write((connection, transaction) =>
        {
            for (int i = 0; i < 10_000; i++)
            {
                Insert(connection, transaction, i, "onvif_profile_t", "motion", "gate");
            }

            Insert(connection, transaction, 10_001, "onvif_profile_t", "person", "gate");
            Insert(connection, transaction, 10_002, "onvif_profile_t", "tamper", "yard");
            Insert(connection, transaction, 10_003, "onvif_profile_t", "vendor.X/Y", "yard");
            Insert(connection, transaction, 10_004, "onvif_profile_m", "person", "yard");
            return 0;
        });

        IReadOnlyList<string> kinds = Store.KindsOf("onvif_profile_t");

        Assert.Equal(["motion", "person", "tamper", "vendor.X/Y"], kinds);
        Assert.True(Store.LastRowsRead <= 5, $"read {Store.LastRowsRead} rows");
        Assert.Empty(Store.KindsOf("nosuchsource"));
    }

    [Fact]
    public void The_cameras_of_the_log_are_found_with_one_seek_each()
    {
        _logs.Database.Write((connection, transaction) =>
        {
            for (int i = 0; i < 5_000; i++)
            {
                Insert(connection, transaction, i, "onvif_profile_t", "motion", i % 2 == 0 ? "gate" : "yard");
            }

            Insert(connection, transaction, 6_000, "system", "storage_problem", null);
            return 0;
        });

        Assert.Equal(["gate", "yard"], Store.Cameras());
        Assert.True(Store.LastRowsRead <= 3, $"read {Store.LastRowsRead} rows");
    }

    [Fact]
    public void The_count_stops_at_its_cap()
    {
        for (int i = 0; i < 30; i++)
        {
            Add(Now.AddMinutes(-100 + i), Now.AddMinutes(-99 + i));
        }

        var lane = new Lane("gate", false, new EventType("onvif_profile_m", "person"));

        Assert.Equal(10, Store.Count(lane, string.Empty, "g", null, 10));
        Assert.Equal(30, Store.Count(lane, string.Empty, "g", null, 100));
        Assert.Equal(0, Store.Count(lane, string.Empty, "g", null, 0));
    }

    [Fact]
    public async Task An_event_starting_exactly_at_to_is_out_and_one_ending_exactly_at_from_is_in()
    {
        DateTimeOffset from = Now.AddHours(-3);
        DateTimeOffset to = Now.AddHours(-1);
        BoxEvent startsAtTo = Add(to, to.AddMinutes(1));
        BoxEvent startsJustBeforeTo = Add(to.AddMilliseconds(-1), to.AddMinutes(1));
        BoxEvent endsAtFrom = Add(from.AddMinutes(-5), from);
        BoxEvent endsJustBeforeFrom = Add(from.AddMinutes(-5), from.AddMilliseconds(-1));

        List<string> found = await SearchIdsAsync(from, to);

        Assert.Contains(startsJustBeforeTo.Id, found);
        Assert.Contains(endsAtFrom.Id, found);
        Assert.DoesNotContain(startsAtTo.Id, found);
        Assert.DoesNotContain(endsJustBeforeFrom.Id, found);
    }

    [Fact]
    public async Task An_event_that_started_before_the_range_and_ended_inside_it_is_found()
    {
        DateTimeOffset from = Now.AddHours(-3);
        BoxEvent crossing = Add(from.AddMinutes(-20), from.AddMinutes(10));

        Assert.Equal([crossing.Id], await SearchIdsAsync(from, Now));
    }

    [Fact]
    public async Task An_event_that_ended_before_the_range_is_not_found()
    {
        DateTimeOffset from = Now.AddHours(-3);
        Add(from.AddMinutes(-20), from.AddMinutes(-10));

        Assert.Empty(await SearchIdsAsync(from, Now));
    }

    [Fact]
    public async Task A_camera_offline_for_72_hours_with_its_event_still_open_is_found_by_a_window_inside_those_hours()
    {
        BoxEvent offline = Add(Now.AddHours(-72), null, "system", SystemEventKinds.CameraOffline, "gate");
        Add(Now.AddHours(-40), Now.AddHours(-39), "system", SystemEventKinds.StorageProblem, null);

        List<string> lastSixHours = await SearchIdsAsync(Now.AddHours(-6), Now);
        List<string> twoHoursThirtyHoursAgo = await SearchIdsAsync(Now.AddHours(-32), Now.AddHours(-30));

        Assert.Equal([offline.Id], lastSixHours);
        Assert.Equal([offline.Id], twoHoursThirtyHoursAgo);
    }

    [Fact]
    public async Task An_open_event_that_started_after_the_range_is_not_found()
    {
        Add(Now.AddHours(-1), null, "system", SystemEventKinds.CameraOffline, "gate");

        Assert.Empty(await SearchIdsAsync(Now.AddHours(-6), Now.AddHours(-2)));
    }

    [Fact]
    public async Task A_closed_event_longer_than_the_look_back_is_found_only_by_a_range_holding_its_start()
    {
        // The documented cost of D20: closed lanes begin 24 h before `from`.
        BoxEvent longEvent = Add(Now.AddHours(-60), Now.AddHours(-10));

        Assert.Empty(await SearchIdsAsync(Now.AddHours(-20), Now.AddHours(-12)));
        Assert.Equal([longEvent.Id], await SearchIdsAsync(Now.AddHours(-61), Now.AddHours(-58)));

        // Within the look-back of a range's start it is found, though it began before the range.
        Assert.Equal([longEvent.Id], await SearchIdsAsync(Now.AddHours(-36), Now.AddHours(-12)));
    }

    [Fact]
    public async Task Open_and_closed_rows_never_appear_twice_across_pages()
    {
        for (int i = 0; i < 12; i++)
        {
            Add(Now.AddMinutes(-200 + (i * 10)), Now.AddMinutes(-199 + (i * 10)), kind: i % 3 == 0 ? "person" : "vehicle");
        }

        Add(Now.AddMinutes(-150), null, "system", SystemEventKinds.CameraOffline, "gate");
        Add(Now.AddMinutes(-90), null, "system", SystemEventKinds.CameraOffline, "yard");
        List<string> all = [];
        string? before = null;
        for (int page = 0; page < 20; page++)
        {
            EventSearchResult result = await Search.RunAsync(Admin, new EventFilter(Now.AddHours(-4), Now, [], [], [], before, 3), CancellationToken.None);
            all.AddRange(result.Items.Select(hit => hit.Event.Id));
            before = result.Next;
            if (before is null)
            {
                break;
            }
        }

        Assert.Equal(14, all.Count);
        Assert.Equal(all.Count, all.Distinct().Count());
        Assert.Equal(all.OrderByDescending(id => id, StringComparer.Ordinal), all);
    }

    [Fact]
    public void The_open_events_query_uses_the_events_open_index()
    {
        Add(Now.AddHours(-1), null, "system", SystemEventKinds.CameraOffline, "gate");
        using SqliteConnection connection = _logs.Database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN SELECT id FROM events INDEXED BY events_open WHERE end_ms IS NULL AND id < $upper AND start_ms < $to AND ((source = $a AND kind = $b)) ORDER BY id DESC LIMIT 1000;";
        command.Parameters.AddWithValue("$upper", "g");
        command.Parameters.AddWithValue("$to", 1);
        command.Parameters.AddWithValue("$a", "system");
        command.Parameters.AddWithValue("$b", "camera_offline");
        List<string> plan = [];
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                plan.Add(reader.GetString(3));
            }
        }

        Assert.Contains(plan, line => line.Contains("events_open", StringComparison.Ordinal));
        Assert.DoesNotContain(plan, line => line.Contains("SCAN events", StringComparison.Ordinal) && !line.Contains("events_open", StringComparison.Ordinal));
    }

    [Fact]
    public void A_lane_is_a_range_scan_of_its_index_and_never_a_sort()
    {
        foreach ((Lane lane, string index) in new (Lane, string)[]
        {
            (new Lane("gate", false, new EventType("onvif_profile_m", "person")), "events_by_camera_type"),
            (new Lane("gate", false, null), "events_by_camera"),
            (new Lane(null, false, new EventType("onvif_profile_m", "person")), "events_by_type"),
            (new Lane(null, false, null), "sqlite_autoindex_events_1"),
        })
        {
            using SqliteConnection connection = _logs.Database.Connect();
            using SqliteCommand command = connection.CreateCommand();
            string hint = lane.Camera is not null && lane.Type is not null ? "INDEXED BY events_by_camera_type " : lane.Camera is not null ? "INDEXED BY events_by_camera " : lane.Type is not null ? "INDEXED BY events_by_type " : string.Empty;
            string camera = lane.Camera is not null ? " AND camera_id = 'gate'" : string.Empty;
            string type = lane.Type is not null ? " AND source = 'onvif_profile_m' AND kind = 'person'" : string.Empty;
            command.CommandText = $"EXPLAIN QUERY PLAN SELECT * FROM events {hint}WHERE id >= 'a' AND id < 'g' AND end_ms IS NOT NULL{camera}{type} ORDER BY id DESC LIMIT 51;";
            List<string> plan = [];
            using (SqliteDataReader reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    plan.Add(reader.GetString(3));
                }
            }

            Assert.DoesNotContain(plan, line => line.Contains("TEMP B-TREE", StringComparison.Ordinal));
            if (lane.Camera is not null || lane.Type is not null)
            {
                Assert.Contains(plan, line => line.Contains(index, StringComparison.Ordinal));
            }
        }
    }

    [Fact]
    public async Task A_search_with_a_camera_list_over_256_lanes_is_the_same_answer_read_the_other_way()
    {
        string[] cameras = [.. Enumerable.Range(0, 20).Select(i => $"cam-{i}")];
        for (int i = 0; i < cameras.Length; i++)
        {
            Add(Now.AddMinutes(-100 + i), Now.AddMinutes(-99 + i), camera: cameras[i]);
            Add(Now.AddMinutes(-100 + i), Now.AddMinutes(-99 + i), "onvif_profile_t", "motion", cameras[i]);
        }

        // 20 cameras and 14 pairs make 280 lanes.
        EventType[] types = [.. Enumerable.Range(0, 13).Select(i => new EventType("onvif_profile_t", $"k{i}")), new EventType("onvif_profile_m", "person")];
        var filter = new EventFilter(null, null, cameras, [], types, null, 50);
        using var readings = new MeterReadings(_meter);

        EventSearchResult result = await Search.RunAsync(Admin, filter, CancellationToken.None);

        Assert.Equal(20, result.Items.Count);
        Assert.All(result.Items, hit => Assert.Equal("person", hit.Event.Kind));
        Assert.Equal(1, readings.Sum("bullseye.search.events.fallback"));
        Assert.Equal(new SearchTotal(20, false), result.Total);
    }

    private static void Insert(SqliteConnection connection, SqliteTransaction transaction, int n, string source, string kind, string? camera)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, data, updated_ms) VALUES ($id, $s, $k, $c, 'info', $t, $e, 'm', '{}', 0);";
        command.Parameters.AddWithValue("$id", n.ToString("x12", CultureInfo.InvariantCulture) + "0000000000000000");
        command.Parameters.AddWithValue("$s", source);
        command.Parameters.AddWithValue("$k", kind);
        command.Parameters.AddWithValue("$c", (object?)camera ?? DBNull.Value);
        command.Parameters.AddWithValue("$t", n);
        command.Parameters.AddWithValue("$e", n + 1);
        command.ExecuteNonQuery();
    }
}
