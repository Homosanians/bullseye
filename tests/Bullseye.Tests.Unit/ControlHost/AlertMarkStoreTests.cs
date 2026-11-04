using System.Security.Cryptography;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Store;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The per-user reviewed mark of the Alerts feed (D18), keyed on the feed row.</summary>
public sealed class AlertMarkStoreTests : IDisposable
{
    private readonly LogsHarness _harness = new();
    private readonly AlertMatchStore _matches;
    private readonly AlertMarkStore _marks;

    public AlertMarkStoreTests()
    {
        _matches = new AlertMatchStore(_harness.Database, _harness.Time);
        _marks = new AlertMarkStore(_harness.Database, _harness.Time);
    }

    public void Dispose() => _harness.Dispose();

    private string Row(DateTimeOffset start, DateTimeOffset? end = null)
    {
        var e = new BoxEvent(EventIds.New(start, RandomNumberGenerator.Create()), "server_analytics", "person", "gate", EventSeverity.Info, start, end, "Detector: person", new Dictionary<string, string>());
        _harness.Events.Insert(e);
        return _matches.Add("r1", "Gate", "normal", "gate", e.Id, "o1", "i1", start, MatchTriggers.Enters, [])!;
    }

    [Fact]
    public void A_reviewed_mark_is_per_user()
    {
        string row = Row(LogsHarness.Start);

        _marks.Mark(row, "ann");

        Assert.Equal([row], _marks.MarkedOf("ann", [row]));
        Assert.Empty(_marks.MarkedOf("bob", [row]));
        _marks.Unmark(row, "ann");
        Assert.Empty(_marks.MarkedOf("ann", [row]));
    }

    [Fact]
    public void Marking_many_counts_only_the_rows_not_marked_before()
    {
        string a = Row(LogsHarness.Start), b = Row(LogsHarness.Start.AddSeconds(1));
        _marks.Mark(a, "ann");

        Assert.Equal(1, _marks.MarkMany([a, b, b], "ann"));
    }

    [Fact]
    public void Forgetting_a_user_removes_only_their_marks()
    {
        string row = Row(LogsHarness.Start);
        _marks.Mark(row, "ann");
        _marks.Mark(row, "bob");
        _marks.Mark(row, "cy");

        _marks.ForgetUser("ann");
        Assert.Equal(1, _marks.ForgetUsersExcept(new HashSet<string>(["bob"])));

        Assert.Empty(_marks.MarkedOf("ann", [row]));
        Assert.Equal([row], _marks.MarkedOf("bob", [row]));
        Assert.Empty(_marks.MarkedOf("cy", [row]));
    }

    [Fact]
    public void A_mark_goes_with_its_purged_alert_row()
    {
        string old = Row(LogsHarness.Start.AddDays(-10), LogsHarness.Start.AddDays(-10).AddMinutes(1));
        string recent = Row(LogsHarness.Start, LogsHarness.Start.AddMinutes(1));
        _marks.MarkMany([old, recent], "ann");

        Assert.Equal(1, _harness.Events.Purge(LogsHarness.Start.AddDays(-1), keepAtMost: 1000));

        Assert.Equal([recent], _harness.Rows("alert_marks").Keys);
    }
}
