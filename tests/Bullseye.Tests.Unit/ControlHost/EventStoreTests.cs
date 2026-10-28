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
        command.CommandText = "EXPLAIN QUERY PLAN SELECT DISTINCT source, kind, camera_id FROM events INDEXED BY events_kinds ORDER BY source, kind, camera_id;";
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
}
