using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// E2 review: a saved filter's events (<c>feed?show=all&amp;filter=</c>) keep the urgent lane Alerts had: urgent first, as the kept verdicts
/// say for that filter, or, from before the switch with no verdict, as its rule's match was given; then the rest newest first.
/// </summary>
public sealed class FeedUrgentLaneTests : IDisposable
{
    private const long Switched = 1700000100000;
    private readonly LogsHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    private static string Id(long ms, int n) => $"{ms:x12}{n:x16}";

    private void Seed()
    {
        _harness.Database.Write((connection, transaction) =>
        {
            void Run(string sql)
            {
                using SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = sql;
                command.ExecuteNonQuery();
            }

            // Four events on gate, oldest first: before the switch an urgent match of the door rule (no verdict) and a plain one; after it,
            // one with an urgent verdict naming door, and a newer plain one.
            long[] at = [Switched - 20000, Switched - 10000, Switched + 10000, Switched + 20000];
            for (int n = 0; n < at.Length; n++)
            {
                Run($"""
                    INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, data, updated_ms)
                    VALUES ('{Id(at[n], n)}', 'server_analytics', 'person', 'gate', 'info', {at[n]}, {at[n] + 5000}, 'Detector: person', json_object(), 1);
                    """);
            }

            Run($"""
                INSERT INTO alert_matches (id, rule_id, rule_name, urgency, camera_id, event_id, object_id, review_item_id, start_ms, end_ms, trigger, zones, updated_ms)
                VALUES ('{Id(at[0], 90)}', 'door', 'Door', 'critical', 'gate', '{Id(at[0], 0)}', NULL, NULL, {at[0]}, {at[0] + 5000}, 'enters', '[]', 1);
                """);
            Run($"""
                INSERT INTO event_verdicts (event_id, urgency, keeps, filters, critical, updated_ms)
                VALUES ('{Id(at[2], 2)}', 'critical', 0, '["door"]', '["door"]', 1);
                """);
            return 0;
        });
    }

    [Fact]
    public void A_saved_filters_events_come_urgent_first_by_its_verdicts_and_before_the_switch_by_its_rules_matches()
    {
        Seed();
        var feed = new FeedStore(_harness.Database, () => DateTimeOffset.FromUnixTimeMilliseconds(Switched));
        var query = new FeedQuery("ann", null, FeedFilter.Any.Resolve([]), FeedFilter.Any.Rules, null, false, null, null, null, 3) { SavedId = "door" };

        (IReadOnlyList<FeedRow> first, string? next) = feed.Page(FeedShow.All, query);
        (IReadOnlyList<FeedRow> rest, _) = feed.Page(FeedShow.All, query with { Before = next });

        Assert.Equal(
            [(Id(Switched + 10000, 2), "critical"), (Id(Switched - 20000, 0), "critical"), (Id(Switched + 20000, 3), "normal")],
            first.Select(row => (row.Id, row.Urgency)));
        Assert.Equal([(Id(Switched - 10000, 1), "normal")], rest.Select(row => (row.Id, row.Urgency)));
    }

    [Fact]
    public void A_verdict_arriving_between_pages_neither_skips_nor_repeats_a_row()
    {
        Seed();
        var feed = new FeedStore(_harness.Database, () => DateTimeOffset.FromUnixTimeMilliseconds(Switched));
        var query = new FeedQuery("ann", null, FeedFilter.Any.Resolve([]), FeedFilter.Any.Rules, null, false, null, null, null, 3) { SavedId = "door" };
        (IReadOnlyList<FeedRow> first, string? next) = feed.Page(FeedShow.All, query);
        Assert.Equal(Id(Switched + 20000, 3), first[^1].Id);

        // The page's last row, a normal one, turns urgent before the next page is asked.
        _harness.Database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"INSERT INTO event_verdicts (event_id, urgency, keeps, filters, critical, updated_ms) VALUES ('{Id(Switched + 20000, 3)}', 'critical', 0, '[\"door\"]', '[\"door\"]', 2);";
            command.ExecuteNonQuery();
            return 0;
        });
        (IReadOnlyList<FeedRow> rest, _) = feed.Page(FeedShow.All, query with { Before = next });

        Assert.Equal([Id(Switched - 10000, 1)], rest.Select(row => row.Id));
    }

    [Fact]
    public void Without_a_saved_filter_all_events_have_no_lane()
    {
        Seed();
        var feed = new FeedStore(_harness.Database, () => DateTimeOffset.FromUnixTimeMilliseconds(Switched));
        var query = new FeedQuery("ann", null, FeedFilter.Any.Resolve([]), FeedFilter.Any.Rules, null, false, null, null, null, 10);

        (IReadOnlyList<FeedRow> rows, _) = feed.Page(FeedShow.All, query);

        Assert.Equal(4, rows.Count);
        Assert.All(rows, row => Assert.Null(row.Urgency));
        Assert.Equal(Id(Switched + 20000, 3), rows[0].Id);
    }
}
