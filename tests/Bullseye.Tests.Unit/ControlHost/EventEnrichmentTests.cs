using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Events;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// A module's results kept on an object's own event: the event's source, kind, times and id stay, what the detector keeps
/// writing never loses them, and each change is published as an enrichment so the event's other listeners can tell it from the track's own news.
/// </summary>
public sealed class EventEnrichmentTests : IDisposable
{
    private const string Key = EventEnrichment.Prefix + "demo";
    private const string Track = "track-1";

    private readonly LogsHarness _harness = new();
    private readonly ListeningBus _bus = new();
    private readonly OpenEvents _open;

    public EventEnrichmentTests() => _open = new OpenEvents(_harness.Events, _bus, _harness.Time, _harness.Loggers);

    public void Dispose() => _harness.Dispose();

    private BoxEvent Open() => _open.Ensure("server_analytics", "person", "gate", Track, EventSeverity.Info, "Detector: person");

    private sealed class ListeningBus : IEventBus
    {
        public List<EventChange> Changes { get; } = [];

        public void Publish(EventChange change) => Changes.Add(change);

        public IDisposable Subscribe(string name, Func<EventChange, CancellationToken, ValueTask> handler) => throw new NotSupportedException();
    }

    [Fact]
    public void An_open_event_keeps_its_enrichment_through_the_detectors_later_writes()
    {
        BoxEvent started = Open();

        Assert.NotNull(_open.Enrich(started.Id, Key, "{\"a\":1}"));
        _open.Mark("server_analytics", "person", "gate", Track, new Dictionary<string, string> { ["fact.track"] = "{}" });
        _open.Close("server_analytics", "person", "gate", Track);

        BoxEvent stored = _harness.Events.Find(started.Id)!;
        Assert.Equal("{\"a\":1}", stored.Data[Key]);
        Assert.Equal("{}", stored.Data["fact.track"]);
        Assert.NotNull(stored.EndUtc);
    }

    [Fact]
    public void An_ended_event_is_enriched_and_stays_ended()
    {
        BoxEvent started = Open();
        BoxEvent ended = _open.Close("server_analytics", "person", "gate", Track)!;

        BoxEvent enriched = _open.Enrich(started.Id, Key, "{}")!;

        Assert.Equal(ended.EndUtc, enriched.EndUtc);
        Assert.Null(_open.Find("server_analytics", "person", "gate", Track));
        Assert.Equal((ended.Source, ended.Kind, ended.StartUtc, ended.Message, ended.Severity),
            (enriched.Source, enriched.Kind, enriched.StartUtc, enriched.Message, enriched.Severity));
    }

    [Fact]
    public void A_change_is_published_as_an_enrichment_and_the_same_value_is_not()
    {
        BoxEvent started = Open();

        _open.Enrich(started.Id, Key, "{}");
        EventChange change = _bus.Changes[^1];
        Assert.Equal(EventPhase.Updated, change.Phase);
        Assert.True(change.Enrichment);
        Assert.Equal([Key], change.NewFacts);

        int before = _bus.Changes.Count;
        _open.Enrich(started.Id, Key, "{}");
        Assert.Equal(before, _bus.Changes.Count);
    }

    [Fact]
    public void A_null_value_takes_the_part_away_and_an_unknown_event_is_nothing()
    {
        BoxEvent started = Open();
        _open.Enrich(started.Id, Key, "{}");

        Assert.False(_open.Enrich(started.Id, Key, null)!.Data.ContainsKey(Key));
        Assert.False(_harness.Events.Find(started.Id)!.Data.ContainsKey(Key));
        Assert.Null(_open.Enrich("no-such-event", Key, "{}"));
    }

    [Fact]
    public void A_deleted_modules_part_does_not_come_back_when_the_track_closes()
    {
        BoxEvent started = Open();
        _open.Enrich(started.Id, Key, "{}");

        _open.DropEnrichment(Key);
        Assert.False(_harness.Events.Find(started.Id)!.Data.ContainsKey(Key));
        _open.Close("server_analytics", "person", "gate", Track);

        Assert.False(_harness.Events.Find(started.Id)!.Data.ContainsKey(Key));
    }

    [Fact]
    public void A_part_the_log_did_not_take_is_published_to_no_one()
    {
        BoxEvent started = Open();
        int before = _bus.Changes.Count;
        _harness.Database.Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "CREATE TRIGGER no_updates BEFORE UPDATE ON events BEGIN SELECT RAISE(ABORT, 'no'); END;";
            return command.ExecuteNonQuery();
        });

        BoxEvent answer = _open.Enrich(started.Id, Key, "{}")!;

        Assert.False(answer.Data.ContainsKey(Key));
        Assert.Equal(before, _bus.Changes.Count);
    }

    [Fact]
    public void Only_an_enrichment_key_can_be_written_this_way()
    {
        BoxEvent started = Open();

        Assert.Throws<ArgumentException>(() => _open.Enrich(started.Id, "confidence", "1"));
    }
}
