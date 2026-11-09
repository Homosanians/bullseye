using System.Diagnostics;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;
using Xunit.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The feed's merge gate (1d Task 15d): 1 M objects and 50 k alert rows, and a feed page within its budget. It seeds for a while, so it
/// runs only when asked: <c>BULLSEYE_FEED_SCALE=1 dotnet test tests/Bullseye.Tests.Unit --filter FeedScaleTests</c>.
/// </summary>
public sealed class FeedScaleTests(ITestOutputHelper output) : IDisposable
{
    private const int Objects = 1_000_000;
    private const int Alerts = 50_000;
    private const int Cameras = 16;

    /// <summary>A page of the feed on the box: the same budget as a search page.</summary>
    private static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(250);

    private readonly LogsHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void Once_switched_the_urgent_lane_reads_through_an_index_never_every_alert_row()
    {
        // Review finding 5: the lane's test is indexed (the urgent verdicts, the matches by event; before the switch, by priority).
        var feed = new FeedStore(_harness.Database, () => DateTimeOffset.FromUnixTimeMilliseconds(1700000000000));
        var query = new FeedQuery("ann", null, FeedFilter.Any.Resolve([]), FeedFilter.Any.Rules, null, false, null, null, null, 50);

        string plan = feed.LanePlan(query, NoticeLevel.Critical);
        output.WriteLine(plan);

        Assert.DoesNotContain(plan.Split('\n'), line => line.StartsWith("SCAN m", StringComparison.Ordinal));
        Assert.Contains("event_verdicts_critical", plan, StringComparison.Ordinal);
    }

    [Fact]
    public void A_saved_filters_urgent_lane_reads_through_an_index_never_every_event()
    {
        // E2 review: a saved filter's results keep the urgent lane, keyed on the filter in the kept verdicts (and, from before the switch,
        // its rule's urgent matches), each side through its index.
        var feed = new FeedStore(_harness.Database, () => DateTimeOffset.FromUnixTimeMilliseconds(1700000000000));
        var query = new FeedQuery("ann", null, FeedFilter.Any.Resolve([]), FeedFilter.Any.Rules, null, false, null, null, null, 50) { SavedId = "r0" };

        string plan = feed.EventLanePlan(query, NoticeLevel.Critical);
        output.WriteLine(plan);

        Assert.DoesNotContain(plan.Split('\n'), line => line.StartsWith("SCAN events", StringComparison.Ordinal));
        Assert.Contains("event_verdicts_critical", plan, StringComparison.Ordinal);
    }

    [Fact]
    public void The_lists_summary_count_reads_a_range_of_the_event_key_never_every_event()
    {
        // E2 review: GET filters/summary counts each listed filter with the preview's count, the last 24 h as a range of the key.
        var query = new FilterQuery(_harness.Database);
        var person = new Filter("f", "People", null, FilterVisibility.Public, null,
            FilterConditions.FromJson("{\"version\":1,\"all\":[{\"kind\":\"label\",\"include\":[\"person\"],\"leaveOut\":[]}]}"), 1, null,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

        IReadOnlyList<string> plan = query.PlanPreview(person, new FilterReader(null, true, []), new FilterContext([], TimeZoneInfo.Utc),
            DateTimeOffset.FromUnixTimeMilliseconds(1700000000000));
        output.WriteLine(string.Join('\n', plan));

        Assert.DoesNotContain(plan, line => line.StartsWith("SCAN e", StringComparison.Ordinal));
        Assert.Contains(plan, line => line.StartsWith("SEARCH e", StringComparison.Ordinal) && line.Contains("id>?", StringComparison.Ordinal));
    }

    [Fact]
    public void A_feed_page_over_a_million_objects_and_fifty_thousand_alerts_answers_within_its_budget()
    {
        if (Environment.GetEnvironmentVariable("BULLSEYE_FEED_SCALE") != "1")
        {
            return;
        }

        Seed();
        var feed = new FeedStore(_harness.Database);

        // F5b: once switched, the urgent lane reads each row's kept verdict; half the log is from before the switch, and about one event in a
        // thousand after it has an urgent verdict (a rare-urgent box, review finding 5).
        DateTimeOffset switchedAt = DateTimeOffset.FromUnixTimeMilliseconds(1700000000000 + (Objects / 2 * 1000L));
        var switched = new FeedStore(_harness.Database, () => switchedAt);
        _harness.Database.Write((connection, transaction) =>
        {
            Run(connection, transaction, $"""
                INSERT INTO event_verdicts (event_id, urgency, keeps, filters, critical, updated_ms)
                SELECT id, 'critical', 1, '[]', '["r0"]', 1 FROM events WHERE start_ms >= {switchedAt.ToUnixTimeMilliseconds()} AND (start_ms / 1000) % 1000 = 0;
                """);
            return 0;
        });
        var street = new FeedFilter(RuleConditions.Any with { Zones = new Pick<ZonePick>([], [ZonePick.ById("z-street-3")]) }, Pick.Any<string>(), null);
        string[] someCameras = [.. Enumerable.Range(0, Cameras / 2).Select(n => $"cam{n}")];
        FeedQuery Query(FeedFilter filter, bool unreviewed = false, IReadOnlyList<string>? cameras = null) =>
            new("ann", cameras, filter.Resolve([]), filter.Rules, filter.Urgency, unreviewed, null, null, null, 50);

        (string Name, Action Run)[] reads =
        [
            ("alerts, first page", () => feed.Page(FeedShow.Alerts, Query(FeedFilter.Any))),
            ("alerts, groups", () => feed.Groups(Query(FeedFilter.Any))),
            ("alerts, groups leaving out a zone", () => feed.Groups(Query(street))),
            ("alerts, mark all ids", () => feed.AlertIds(Query(FeedFilter.Any, unreviewed: true), DateTimeOffset.MaxValue, 10_000)),
            ("alerts, leave out a zone", () => feed.Page(FeedShow.Alerts, Query(street))),
            ("alerts, unreviewed with 25 k marks", () => feed.Page(FeedShow.Alerts, Query(FeedFilter.Any, unreviewed: true))),
            ("alerts, half the cameras", () => feed.Page(FeedShow.Alerts, Query(FeedFilter.Any, cameras: someCameras))),
            ("detections, leave out a zone", () => feed.Page(FeedShow.Detections, Query(street))),
            ("unreviewed count", () => feed.Unreviewed("ann", someCameras)),
            ("switched: alerts, first page", () => switched.Page(FeedShow.Alerts, Query(FeedFilter.Any))),
            ("switched: alerts, urgent only", () => switched.Page(FeedShow.Alerts, Query(FeedFilter.Any with { Urgency = NoticeLevel.Critical }))),
            ("switched: alerts, half the cameras", () => switched.Page(FeedShow.Alerts, Query(FeedFilter.Any, cameras: someCameras))),
            ("switched: a saved filter's events, urgent first", () => switched.Page(FeedShow.All, Query(FeedFilter.Any) with { SavedId = "r0" })),
            ("the list's summary: 40 filters' counts in 24 h", () => SummaryCounts(40)),
        ];
        var slow = new List<string>();
        foreach ((string name, Action run) in reads)
        {
            run();
            var watch = Stopwatch.StartNew();
            run();
            watch.Stop();
            output.WriteLine($"{name}: {watch.Elapsed.TotalMilliseconds:0.0} ms");
            if (watch.Elapsed > Budget)
            {
                slow.Add(name);
            }
        }

        Assert.Empty(slow);
    }

    /// <summary>The list's summary as <c>GET filters/summary</c> counts it: each filter's count of the last 24 h, capped (the box's last day).</summary>
    private void SummaryCounts(int filters)
    {
        var query = new FilterQuery(_harness.Database);
        var reader = new FilterReader(null, true, []);
        var context = new FilterContext([], TimeZoneInfo.Utc);
        DateTimeOffset since = DateTimeOffset.FromUnixTimeMilliseconds(1700000000000 + (Objects * 1000L) - 86_400_000);
        string[] labels = ["person", "vehicle", "animal"];
        for (int n = 0; n < filters; n++)
        {
            var filter = new Filter($"f{n}", $"F{n}", null, FilterVisibility.Public, null,
                FilterConditions.FromJson($"{{\"version\":1,\"all\":[{{\"kind\":\"label\",\"include\":[\"{labels[n % 3]}\"],\"leaveOut\":[]}}]}}"), 1, null,
                DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
            query.Preview(filter, reader, context, since, 999, 0);
        }
    }

    private void Seed()
    {
        _harness.Database.Write((connection, transaction) =>
        {
            Run(connection, transaction, $"""
                WITH RECURSIVE n(i) AS (SELECT 0 UNION ALL SELECT i + 1 FROM n WHERE i < {Objects - 1})
                INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, data, updated_ms)
                SELECT printf('%012x%016x', 1700000000000 + i * 1000, i), 'server_analytics', 'person', 'cam' || (i % {Cameras}), 'info',
                       1700000000000 + i * 1000, 1700000000000 + i * 1000 + 5000, 'Detector: person', json_object(), 1 FROM n;
                """);
            Run(connection, transaction, $"""
                WITH RECURSIVE n(i) AS (SELECT 0 UNION ALL SELECT i + 1 FROM n WHERE i < {Objects - 1})
                INSERT INTO objects (id, camera_id, source, label, start_ms, end_ms, zones_entered, max_score, event_id, review_item_id, updated_ms)
                SELECT printf('%012x%020x', 1700000000000 + i * 1000, i), 'cam' || (i % {Cameras}), 'server_analytics',
                       CASE i % 3 WHEN 0 THEN 'person' WHEN 1 THEN 'vehicle' ELSE 'animal' END,
                       1700000000000 + i * 1000, 1700000000000 + i * 1000 + 5000,
                       CASE i % 4 WHEN 0 THEN '["z-street-' || (i % {Cameras}) || '"]' WHEN 1 THEN '["z-drive"]' ELSE '[]' END,
                       0.9, printf('%012x%016x', 1700000000000 + i * 1000, i), 'item' || (i / 4), 1 FROM n;
                """);
            Run(connection, transaction, $"""
                WITH RECURSIVE n(i) AS (SELECT 0 UNION ALL SELECT i + 1 FROM n WHERE i < {Alerts - 1})
                INSERT INTO alert_matches (id, rule_id, rule_name, urgency, camera_id, event_id, object_id, review_item_id, start_ms, end_ms, trigger, zones, updated_ms)
                SELECT printf('%012x%020x', 1700000000000 + i * 20000, i), 'r' || (i % 8), 'Rule ' || (i % 8), CASE WHEN i % 50 = 0 THEN 'critical' ELSE 'normal' END,
                       'cam' || ((i * 20) % {Cameras}), printf('%012x%016x', 1700000000000 + i * 20000, i * 20), printf('%012x%020x', 1700000000000 + i * 20000, i * 20),
                       'item' || (i * 5), 1700000000000 + i * 20000, 1700000000000 + i * 20000 + 5000, 'enters', '[]', 1 FROM n;
                """);
            Run(connection, transaction, $"INSERT INTO alert_marks (alert_id, user_id, reviewed_ms) SELECT id, 'ann', 1 FROM alert_matches WHERE id < printf('%012x', 1700000000000 + {Alerts / 2} * 20000);");
            return 0;
        });
    }

    private static void Run(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.CommandTimeout = 0;
        command.ExecuteNonQuery();
    }
}
