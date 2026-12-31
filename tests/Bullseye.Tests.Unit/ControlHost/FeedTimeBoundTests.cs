using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;
using Xunit.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// PR 460 review: the feed on a past day asks with <c>to</c> (and, scrolling up, <c>from</c>). Neither events nor objects nor alert rows
/// have an index on their start, so the time is also a range of the id key (an id begins with its start), with
/// <see cref="EventIds.TimeSlack"/> either side; <c>start_ms</c> stays the exact test. Without it, SQLite walks the key from the newest row
/// down and reads every row since that day, again for every newer span.
/// </summary>
public sealed class FeedTimeBoundTests(ITestOutputHelper output) : IDisposable
{
    private const long Day = 86_400_000;
    private const long To = 1700000000000;
    private readonly LogsHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    private static string EventId(long ms, int n) => $"{ms:x12}{n:x16}";

    private static string GlobalId(long ms, int n) => $"{ms:x12}{n:x20}";

    private static FeedQuery Query(DateTimeOffset? from, DateTimeOffset? to) =>
        new("ann", null, FeedFilter.Any.Resolve([]), FeedFilter.Any.Rules, null, false, from, to, null, 50);

    private void Run(string sql) =>
        _harness.Database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            command.ExecuteNonQuery();
            return 0;
        });

    /// <summary>An event and its object (and an alert row of it) that started at <paramref name="startMs"/>, with ids made at <paramref name="idMs"/>.</summary>
    private void Add(int n, long startMs, long idMs)
    {
        Run($"""
            INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, data, updated_ms)
            VALUES ('{EventId(idMs, n)}', 'server_analytics', 'person', 'gate', 'info', {startMs}, {startMs + 5000}, 'Detector: person', json_object(), 1);
            INSERT INTO objects (id, camera_id, source, label, start_ms, end_ms, zones_entered, max_score, event_id, review_item_id, updated_ms)
            VALUES ('{GlobalId(idMs, n)}', 'gate', 'server_analytics', 'person', {startMs}, {startMs + 5000}, '[]', 0.9, '{EventId(idMs, n)}', NULL, 1);
            INSERT INTO alert_matches (id, rule_id, rule_name, urgency, camera_id, event_id, object_id, review_item_id, start_ms, end_ms, trigger, zones, updated_ms)
            VALUES ('{GlobalId(idMs, n + 1000)}', 'r0', 'Rule', 'normal', 'gate', '{EventId(idMs, n)}', '{GlobalId(idMs, n)}', NULL, {startMs}, {startMs + 5000}, 'enters', '[]', 1);
            """);
    }

    public static TheoryData<FeedShow, string> Lists => new()
    {
        { FeedShow.Detections, "d" },
        { FeedShow.All, "events" },
    };

    [Theory]
    [MemberData(nameof(Lists))]
    public void A_page_up_to_a_day_reads_a_range_of_the_key_never_every_row_since_that_day(FeedShow show, string table)
    {
        var feed = new FeedStore(_harness.Database);

        string upTo = feed.PagePlan(show, Query(null, DateTimeOffset.FromUnixTimeMilliseconds(To)));
        string span = feed.PagePlan(show, Query(DateTimeOffset.FromUnixTimeMilliseconds(To - Day), DateTimeOffset.FromUnixTimeMilliseconds(To)));
        output.WriteLine(upTo);
        output.WriteLine(span);

        Assert.Contains(upTo.Split('\n'), line => line.StartsWith($"SEARCH {table} ", StringComparison.Ordinal) && line.Contains("id<?", StringComparison.Ordinal));
        Assert.Contains(span.Split('\n'), line => line.StartsWith($"SEARCH {table} ", StringComparison.Ordinal) && line.Contains("id>? AND id<?", StringComparison.Ordinal));
        Assert.DoesNotContain(upTo.Split('\n'), line => line.StartsWith($"SCAN {table}", StringComparison.Ordinal));
    }

    [Fact]
    public void An_alert_page_up_to_a_day_reads_a_range_of_the_key()
    {
        var feed = new FeedStore(_harness.Database);

        string plan = feed.LanePlan(Query(DateTimeOffset.FromUnixTimeMilliseconds(To - Day), DateTimeOffset.FromUnixTimeMilliseconds(To)), NoticeLevel.Normal);
        output.WriteLine(plan);

        Assert.Contains(plan.Split('\n'), line => line.StartsWith("SEARCH m ", StringComparison.Ordinal) && line.Contains("id>? AND id<?", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(FeedShow.Detections)]
    [InlineData(FeedShow.All)]
    [InlineData(FeedShow.Alerts)]
    public void A_row_whose_id_was_made_a_little_after_or_before_its_start_is_still_read_by_its_start(FeedShow show)
    {
        long slack = (long)EventIds.TimeSlack.TotalMilliseconds;
        // Started a minute before `to`, its ids made just short of the slack after `to`: in.
        Add(1, To - 60_000, To + slack - 1000);
        // Started a minute after `from`, its ids made just short of the slack before `from`: in.
        Add(2, To - Day + 60_000, To - Day - slack + 1000);
        // Started at `to` (the end is not in the day): out, whatever its id.
        Add(3, To, To);
        // Started before `from`: out.
        Add(4, To - Day - 60_000, To - Day - 60_000);
        var feed = new FeedStore(_harness.Database);

        (IReadOnlyList<FeedRow> rows, _) = feed.Page(show, Query(DateTimeOffset.FromUnixTimeMilliseconds(To - Day), DateTimeOffset.FromUnixTimeMilliseconds(To)));

        Assert.Equal([To - 60_000, To - Day + 60_000], rows.Select(row => row.Start.ToUnixTimeMilliseconds()));
    }
}
