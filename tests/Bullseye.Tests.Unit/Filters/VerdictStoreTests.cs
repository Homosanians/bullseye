using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.ControlHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// A project decision, the switchover (the rules copy's preconditions): the rules' verdict of each event is kept in the log database as it arrives, sticky, across restarts,
/// and goes with its event; the footage set reads the kept verdicts once; the filters, subscriptions and rules are read again only when one of
/// them changed.
/// </summary>
public sealed class VerdictStoreTests
{
    private static readonly StoredVerdict Urgent = new(new RuleVerdict(NoticeLevel.Critical, false), ["f-door"], ["f-door"]);
    private static readonly StoredVerdict Keeps = new(new RuleVerdict(NoticeLevel.Normal, true), ["f-yard"], []);

    [Fact]
    public void A_verdict_is_sticky_kept_across_a_restart_and_purged_with_its_event()
    {
        using var harness = new LogsHarness();
        var store = new VerdictStore(harness.Database, harness.Time);
        DateTimeOffset start = harness.Time.GetUtcNow();
        harness.Events.Insert(LogsHarness.Event("e-1", start, start.AddMinutes(1), camera: "gate", source: "server_analytics", kind: "person"));

        Assert.Equal(StoredVerdict.None, store.Note("e-0", StoredVerdict.None));
        Assert.Equal(0, store.Count());
        store.Note("e-1", Urgent);
        StoredVerdict both = store.Note("e-1", Keeps);
        StoredVerdict after = store.Note("e-1", StoredVerdict.None);

        Assert.Equal((NoticeLevel.Critical, true), (both.Verdict.Urgency, both.Verdict.KeepsFootage));
        Assert.Equal(["f-door", "f-yard"], both.Filters);
        Assert.Equal(["f-door"], both.Critical);
        Assert.Equal(both.Verdict, after.Verdict);

        // A restart: a new store over the same file reads what was kept.
        var restarted = new VerdictStore(harness.Database, harness.Time);
        Assert.Equal(both.Verdict, restarted.Find("e-1")!.Verdict);
        Assert.Contains("e-1", restarted.Keeping());

        // The verdict goes with its event in the events purge: bounded by the event log.
        harness.Time.Advance(TimeSpan.FromDays(400));
        harness.Events.Purge(harness.Time.GetUtcNow(), 0);
        Assert.Null(restarted.Find("e-1"));
        Assert.Equal(0, restarted.Count());
    }

    [Fact]
    public async Task The_footage_set_reads_the_kept_verdicts_and_an_event_from_before_the_switch_keeps_todays_flag()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        EventRules rules = host.Services.GetRequiredService<EventRules>();
        Assert.Equal(RulePath.FilterRules, rules.Path);
        DateTimeOffset switched = rules.SwitchedAt!.Value;
        host.Services.GetRequiredService<VerdictStore>().Note("e-kept", Keeps);

        IReadOnlyList<EventFootageRow> rows = rules.Keeping(
        [
            new("gate", "server_analytics", "person", switched.AddMinutes(-5), null, Alert: true, EventId: "e-before"),
            new("gate", "server_analytics", "person", switched.AddMinutes(1), null, Alert: true, EventId: "e-spread"),
            new("gate", "server_analytics", "person", switched.AddMinutes(1), null, Alert: false, EventId: "e-kept"),
        ]);

        // Before the switch: as today's path left it. After: only a kept verdict keeps (the review item's spread is gone).
        Assert.Equal([true, false, true], rows.Select(row => row.Alert));
    }

    [Fact]
    public async Task The_filters_subscriptions_and_rules_are_read_again_only_when_one_of_them_changed()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var cache = new FilterCache(host.Services.GetRequiredService<ControlDatabase>());

        FilterSnapshot first = cache.Current();
        FilterSnapshot again = cache.Current();
        Assert.Same(first, again);
        Assert.Equal(1, cache.Reads);

        // Any write, by any path (here raw SQL, as a migration or an old route's sync writes): read again.
        using (SqliteConnection connection = host.Services.GetRequiredService<ControlDatabase>().Connect())
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE filters SET name = name || ' (renamed)' WHERE built_in = 'detections';";
            Assert.Equal(1, command.ExecuteNonQuery());
        }

        FilterSnapshot changed = cache.Current();
        Assert.Equal(2, cache.Reads);
        Assert.True(changed.Stamp > first.Stamp);
        Assert.Contains(changed.Filters.Values, filter => filter.Name.EndsWith(" (renamed)", StringComparison.Ordinal));
    }
}
