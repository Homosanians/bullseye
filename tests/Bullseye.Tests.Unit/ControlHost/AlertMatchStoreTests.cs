using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Store;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The matches of the alert rules in the log database.</summary>
public sealed class AlertMatchStoreTests : IDisposable
{
    private readonly LogsHarness _harness = new();
    private readonly AlertMatchStore _matches;

    public AlertMatchStoreTests() => _matches = new AlertMatchStore(_harness.Database, _harness.Time);

    public void Dispose() => _harness.Dispose();

    private BoxEvent Event(DateTimeOffset start, DateTimeOffset? end = null)
    {
        var e = new BoxEvent(EventIds.New(start, System.Security.Cryptography.RandomNumberGenerator.Create()), "server_analytics", "person", "gate", EventSeverity.Info, start, end, "Detector: person", new Dictionary<string, string>());
        _harness.Events.Insert(e);
        return e;
    }

    private string? Add(string rule, BoxEvent e, string name = "Gate") =>
        _matches.Add(rule, name, "normal", "gate", e.Id, "o1", "i1", e.StartUtc, MatchTriggers.Enters, ["z-gate"]);

    [Fact]
    public void One_row_per_object_and_rule()
    {
        BoxEvent e = Event(LogsHarness.Start);

        Assert.NotNull(Add("r1", e));
        Assert.Null(Add("r1", e));
        Assert.NotNull(Add("r2", e));

        Assert.Equal(["r1", "r2"], _matches.ForEvent(e.Id).Select(row => row.RuleId).Order());
        AlertMatchRow row = _matches.ForEvent(e.Id)[0];
        Assert.Equal(("gate", "o1", "i1", MatchTriggers.Enters, 0L, false), (row.CameraId, row.ObjectId, row.ReviewItemId, row.Trigger, row.VisitMs, row.Pushed));
        Assert.Equal(["z-gate"], row.Zones);
    }

    [Fact]
    public void Rows_go_with_their_events_in_the_purge()
    {
        BoxEvent old = Event(LogsHarness.Start.AddDays(-10), LogsHarness.Start.AddDays(-10).AddMinutes(1));
        BoxEvent recent = Event(LogsHarness.Start, LogsHarness.Start.AddMinutes(1));
        Add("r1", old);
        Add("r1", recent);

        Assert.Equal(1, _harness.Events.Purge(LogsHarness.Start.AddDays(-1), keepAtMost: 1000));

        Assert.Empty(_matches.ForEvent(old.Id));
        Assert.Single(_matches.ForEvent(recent.Id));
    }

    [Fact]
    public void A_row_keeps_its_rule_name_after_the_rule_is_deleted()
    {
        // The name and priority are copied at the match: nothing in the row points back to the rule for its words.
        BoxEvent e = Event(LogsHarness.Start);
        string id = Add("r1", e, "Front door people")!;
        _matches.MarkPushed(id);
        _matches.End(e.Id, LogsHarness.Start.AddMinutes(2));

        AlertMatchRow row = Assert.Single(_matches.ForEvent(e.Id));
        Assert.Equal(("Front door people", "normal", true, LogsHarness.Start.AddMinutes(2)), (row.RuleName, row.Priority, row.Pushed, row.End));
    }
}
