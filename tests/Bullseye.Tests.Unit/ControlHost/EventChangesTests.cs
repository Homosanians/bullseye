using System.Globalization;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The numbers the journal gives the changes of events: a program that stopped at one goes on after it and misses nothing.
/// </summary>
public sealed class EventChangesTests : IDisposable
{
    private static readonly DateTimeOffset T0 = LogsHarness.Start;

    private readonly LogsHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    private EventStore Events => _harness.Events;

    private static string Id(int n) => string.Create(CultureInfo.InvariantCulture, $"{T0.AddMinutes(n).ToUnixTimeMilliseconds():x12}{n:x16}");

    private static BoxEvent Event(int n, params (string Name, string Value)[] facts) =>
        LogsHarness.Event(Id(n), T0.AddMinutes(n), T0.AddMinutes(n + 1), "gate") with { Data = facts.ToDictionary(fact => fact.Name, fact => fact.Value) };

    private long Number(string id, string column = "change") => (long)_harness.Column("events", id, column)!;

    private (string Id, long Change)[] After(long after, bool live, int limit = 1000) =>
        [.. Events.ChangedAfter(after, limit, live).Items.Select(item => (item.Event.Id, item.Change))];

    [Fact]
    public void Every_write_takes_the_next_number_in_its_own_transaction()
    {
        Assert.Equal(0, Events.Changes().Last);

        Events.Insert(Event(1));
        Assert.Equal((1L, 1L), (Number(Id(1)), Events.Changes().Last));
        Events.Insert(Event(2));
        Events.Update(Event(1) with { Message = "Changed." });
        Assert.Equal((3L, 2L, 3L), (Number(Id(1)), Number(Id(2)), Events.Changes().Last));

        // The same id again changes the row that is there, and is a change like any other.
        Events.Insert(Event(2) with { Message = "Again." });
        Assert.Equal((4L, 4L), (Number(Id(2)), Events.Changes().Last));
        Assert.Equal([(Id(1), 3L), (Id(2), 4L)], After(0, live: false));
        Assert.Equal([(Id(1), 3L), (Id(2), 4L)], After(0, live: true));
    }

    [Fact]
    public async Task Fifty_writers_at_once_leave_no_gap_and_no_number_twice()
    {
        const int Writers = 50, Each = 8;
        using var together = new Barrier(Writers);

        await Task.WhenAll(Enumerable.Range(0, Writers).Select(writer => Task.Factory.StartNew(
            () =>
            {
                together.SignalAndWait();
                for (int n = 0; n < Each; n++)
                {
                    Events.Insert(Event((writer * Each) + n));
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default)));

        Assert.Equal(Enumerable.Range(1, Writers * Each).Select(n => (long)n), After(0, live: true).Select(item => item.Change));
        Assert.Equal(Writers * Each, Events.Changes().Last);
    }

    [Fact]
    public void A_rolled_back_write_gives_no_number_away()
    {
        Events.Insert(Event(1));

        Assert.Throws<InvalidOperationException>(() => _harness.Database.Write<int>((connection, transaction) =>
        {
            Events.InsertIn(connection, transaction, Event(2));
            throw new InvalidOperationException("Undone.");
        }));

        Assert.Equal(1, Events.Changes().Last);
        Events.Insert(Event(3));
        Assert.Equal([(Id(1), 1L), (Id(3), 2L)], After(0, live: false));
    }

    [Fact]
    public void An_update_of_an_event_that_is_not_there_changes_nothing_and_takes_no_number()
    {
        Events.Insert(Event(1));

        Events.Update(Event(2));

        Assert.Equal(1, Events.Changes().Last);
        Assert.Equal([(Id(1), 1L)], After(0, live: false));
        Events.Insert(Event(3));
        Assert.Equal(2, Number(Id(3)));
    }

    [Fact]
    public void Purging_the_newest_events_never_gives_a_number_twice()
    {
        for (int n = 1; n <= 5; n++)
        {
            Events.Insert(Event(n));
        }

        Assert.Equal(2, Events.Delete([Id(4), Id(5)]));
        Events.Insert(Event(6));
        Assert.Equal(6, Number(Id(6)));

        Assert.Equal(4, Events.Purge(T0.AddDays(1), 0));
        Assert.Equal(6, Events.Changes().Last);
        Events.Insert(Event(7));
        Assert.Equal(7, Number(Id(7)));
    }

    [Fact]
    public void Deleting_events_takes_no_number()
    {
        Events.Insert(Event(1));
        Events.Insert(Event(2));

        Events.Delete([Id(1)]);
        Events.DeleteSource(EventSources.System);

        Assert.Equal(2, Events.Changes().Last);
    }

    [Fact]
    public void A_correction_of_the_past_moves_change_and_not_live_change()
    {
        Events.Insert(Event(1), past: true);
        Events.Insert(Event(2));
        Events.Update(Event(2) with { Message = "Corrected." }, past: true);

        Assert.Equal((1L, 0L), (Number(Id(1)), Number(Id(1), "live_change")));
        Assert.Equal((3L, 2L), (Number(Id(2)), Number(Id(2), "live_change")));
        Assert.Equal([(Id(1), 1L), (Id(2), 3L)], After(0, live: false));
        Assert.Equal([(Id(2), 2L)], After(0, live: true));
    }

    [Theory]
    [InlineData(FoundLater.Data)]
    [InlineData(LateKept.Data)]
    public void An_event_that_was_never_live_moves_change_and_not_live_change(string mark)
    {
        BoxEvent e = Event(1, (mark, "true"));

        Events.Insert(e);
        Assert.Equal((1L, 0L), (Number(e.Id), Number(e.Id, "live_change")));
        Events.Update(e with { Message = "Changed." });
        Assert.Equal((2L, 0L), (Number(e.Id), Number(e.Id, "live_change")));
        Events.Insert(e with { Message = "Again." });
        Assert.Equal((3L, 0L), (Number(e.Id), Number(e.Id, "live_change")));

        Assert.Empty(After(0, live: true));
        Assert.Equal([(e.Id, 3L)], After(0, live: false));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("other", false)]
    [InlineData(FoundLater.Data, true)]
    [InlineData(LateKept.Data, true)]
    public void Found_later_and_kept_late_are_what_was_never_live(string? mark, bool expected) =>
        Assert.Equal(expected, NotLive.Of(mark is null ? null : new Dictionary<string, string> { [mark] = "true" }));

    [Fact]
    public void An_event_changed_and_then_corrected_is_still_told_as_changed()
    {
        Events.Insert(Event(1));
        Events.Update(Event(1) with { Message = "Live." });
        Events.Update(Event(1) with { Message = "Corrected." }, past: true);
        Events.Insert(Event(1) with { Message = "Corrected again." }, past: true);

        // One who stopped after the insert gets it once, by the number of the live change, as it is now.
        (BoxEvent told, long change) = Assert.Single(Events.ChangedAfter(1, 10, live: true).Items);
        Assert.Equal((Id(1), "Corrected again.", 2L), (told.Id, told.Message, change));
        Assert.Equal([(Id(1), 4L)], After(1, live: false));
    }

    [Fact]
    public void A_weak_event_is_in_neither_list()
    {
        Events.Insert(Event(1, (WeakDetections.Data, WeakDetections.Yes)));
        Events.Insert(Event(2));
        Events.Update(Event(1, (WeakDetections.Data, WeakDetections.Yes)) with { Message = "Changed." });

        Assert.Equal([(Id(2), 2L)], After(0, live: false));
        Assert.Equal([(Id(2), 2L)], After(0, live: true));

        // The page still says how far it read, so its reader does not stay behind the weak ones.
        Assert.Equal(3, Events.ChangedAfter(0, 10, live: true).Scanned);
    }

    [Fact]
    public void Events_from_before_have_no_number()
    {
        string path = Path.Combine(_harness.Directory.Path, "before.sqlite");
        using (LogDatabase before = LogDatabase.Open(path, _harness.Time, NullLogger.Instance, [.. LogDatabase.Migrations.TakeWhile(migration => !migration.Contains("event_changes", StringComparison.Ordinal))]))
        {
            Run(before, $"INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, data, updated_ms) VALUES ('{Id(1)}', 'system', 'camera_offline', 'gate', 'warning', 1, 2, 'm', '{{}}', 1);");
        }

        using LogDatabase database = LogDatabase.Open(path, _harness.Time, NullLogger.Instance);
        var events = new EventStore(database, _harness.Time);

        Assert.Equal(0, events.Changes().Last);
        Assert.Empty(events.ChangedAfter(0, 10, live: false).Items);
        Assert.Empty(events.ChangedAfter(-1, 10, live: true).Items);
        Assert.NotNull(events.Find(Id(1)));

        // It gets one with its next change.
        events.Update(events.Find(Id(1))! with { Message = "Changed." });
        Assert.Equal([(Id(1), 1L)], events.ChangedAfter(0, 10, live: true).Items.Select(item => (item.Event.Id, item.Change)));
    }

    [Fact]
    public void Each_journal_has_a_name_of_its_own_and_keeps_it()
    {
        string path = Path.Combine(_harness.Directory.Path, "other.sqlite");
        string name;
        using (LogDatabase database = LogDatabase.Open(path, _harness.Time, NullLogger.Instance))
        {
            name = new EventStore(database, _harness.Time).Changes().Journal;
        }

        Assert.Matches("^[0-9a-f]{32}$", name);
        Assert.NotEqual(Events.Changes().Journal, name);
        using LogDatabase again = LogDatabase.Open(path, _harness.Time, NullLogger.Instance);
        Assert.Equal(name, new EventStore(again, _harness.Time).Changes().Journal);
    }

    [Fact]
    public void Pages_give_each_change_once_and_say_how_far_they_read()
    {
        for (int n = 1; n <= 5; n++)
        {
            Events.Insert(Event(n));
        }

        // The last number is of an event that this list leaves out.
        Events.Insert(Event(6), past: true);

        EventPage first = Events.ChangedAfter(0, 2, live: true);
        EventPage second = Events.ChangedAfter(first.Scanned, 2, live: true);
        EventPage third = Events.ChangedAfter(second.Scanned, 2, live: true);
        EventPage none = Events.ChangedAfter(third.Scanned, 2, live: true);

        Assert.Equal([1L, 2L], first.Items.Select(item => item.Change));
        Assert.Equal((2L, true), (first.Scanned, first.More));
        Assert.Equal([3L, 4L], second.Items.Select(item => item.Change));
        Assert.Equal((4L, true), (second.Scanned, second.More));
        Assert.Equal([5L], third.Items.Select(item => item.Change));
        Assert.Equal((6L, false), (third.Scanned, third.More));
        Assert.Empty(none.Items);
        Assert.Equal((6L, false), (none.Scanned, none.More));
    }

    [Fact]
    public void An_event_that_changed_during_the_reading_comes_again_with_its_new_number()
    {
        for (int n = 1; n <= 3; n++)
        {
            Events.Insert(Event(n));
        }

        EventPage first = Events.ChangedAfter(0, 2, live: true);
        Events.Update(Event(1) with { Message = "Changed." });

        Assert.Equal([(Id(3), 3L), (Id(1), 4L)], After(first.Scanned, live: true));
    }

    [Fact]
    public async Task A_reader_beside_writers_ends_with_the_journals_state()
    {
        Task[] writers = [.. Enumerable.Range(0, 4).Select(writer => Task.Run(() =>
        {
            for (int n = 0; n < 60; n++)
            {
                Events.Insert(Event((writer * 10) + (n % 10)) with { Message = string.Create(CultureInfo.InvariantCulture, $"{writer} {n}") });
            }
        }))];
        var held = new Dictionary<string, string>(StringComparer.Ordinal);
        long at = 0;
        bool last;
        do
        {
            // Read once more after the writers are done.
            last = writers.All(writer => writer.IsCompleted);
            EventPage page;
            do
            {
                page = Events.ChangedAfter(at, 7, live: true);
                foreach ((BoxEvent e, long change) in page.Items)
                {
                    Assert.True(change > at);
                    held[e.Id] = e.Message;
                }

                Assert.True(page.Scanned >= at);
                at = page.Scanned;
            }
            while (page.More);
        }
        while (!last);
        await Task.WhenAll(writers);

        Assert.Equal(40, held.Count);
        Assert.All(held, pair => Assert.Equal(Events.Find(pair.Key)!.Message, pair.Value));
    }

    [Theory]
    [InlineData(true, "events_live_changes")]
    [InlineData(false, "events_changes")]
    public void ChangedAfter_uses_its_index(bool live, string index)
    {
        using SqliteConnection connection = _harness.Database.Connect();
        List<string> plan = Explain(connection, "EXPLAIN QUERY PLAN " + EventStore.ChangedAfterQuery(live), reader => reader.GetString(3));

        string step = Assert.Single(plan);
        Assert.StartsWith($"SEARCH events USING INDEX {index} (", step, StringComparison.Ordinal);

        // The plan reads the same when the search begins at zero and passes over every number up to the one given. The program itself tells:
        // the register the search begins at is filled from the parameter.
        List<(string Op, long P1, long P2, long P3)> program = Explain(connection, "EXPLAIN " + EventStore.ChangedAfterQuery(live),
            reader => (reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4)));
        (_, _, _, long from) = Assert.Single(program, step => step.Op == "SeekGT");
        Assert.Contains(program, step => step.Op == "Variable" && step.P2 == from);
    }

    [Fact]
    public void What_the_box_only_notes_for_itself_is_no_live_change()
    {
        BoxEvent started = _harness.Open.Ensure(EventSources.System, SystemEventKinds.CameraOffline, "gate", "camera", EventSeverity.Warning, "m");
        Assert.True(_harness.Open.Note(EventSources.System, SystemEventKinds.CameraOffline, "gate", "camera", "lastHeard", "1"));
        Assert.Equal((2L, 1L), (Number(started.Id), Number(started.Id, "live_change")));

        // What is told to those who listen is one.
        _harness.Open.Mark(EventSources.System, SystemEventKinds.CameraOffline, "gate", "camera", new Dictionary<string, string> { ["told"] = "yes" });
        Assert.Equal(3, Number(started.Id, "live_change"));
        _harness.Open.Close(EventSources.System, SystemEventKinds.CameraOffline, "gate", "camera");
        Assert.Equal(4, Number(started.Id, "live_change"));
    }

    [Fact]
    public void A_quiet_revision_is_no_live_change()
    {
        BoxEvent recorded = _harness.Open.Record(Event(1));

        BoxEvent revised = _harness.Open.Revise(recorded, recorded with { Message = "Corrected." }, quiet: true);
        Assert.Equal((2L, 1L), (Number(recorded.Id), Number(recorded.Id, "live_change")));
        _harness.Open.Revise(revised, revised with { Message = "Read better." });
        Assert.Equal((3L, 3L), (Number(recorded.Id), Number(recorded.Id, "live_change")));
    }

    [Fact]
    public void Old_footage_read_again_makes_no_live_change()
    {
        BoxEvent recorded = _harness.Open.Record(Event(1), past: true);
        _harness.Open.Revise(recorded, recorded with { Message = "Read again." }, past: true);
        _harness.Open.Enrich(recorded.Id, EventEnrichment.KeyOf("smart_search"), "{}", past: true);

        Assert.Equal((3L, 0L), (Number(recorded.Id), Number(recorded.Id, "live_change")));
    }

    [Fact]
    public void A_module_whose_data_is_deleted_makes_no_live_change_of_an_open_event()
    {
        BoxEvent started = _harness.Open.Ensure(EventSources.System, SystemEventKinds.CameraOffline, "gate", "camera", EventSeverity.Warning, "m");
        string key = EventEnrichment.KeyOf("smart_search");
        _harness.Open.Enrich(started.Id, key, "{}");
        Assert.Equal(2, Number(started.Id, "live_change"));

        _harness.Open.DropEnrichment(key);

        Assert.Equal((3L, 2L), (Number(started.Id), Number(started.Id, "live_change")));
    }

    private static List<T> Explain<T>(SqliteConnection connection, string sql, Func<SqliteDataReader, T> read)
    {
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // The store's own query.
        command.CommandText = sql;
#pragma warning restore CA2100
        command.Parameters.AddWithValue("$after", 5);
        command.Parameters.AddWithValue("$limit", 10);
        using SqliteDataReader reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
        {
            rows.Add(read(reader));
        }

        return rows;
    }

    private static void Run(LogDatabase database, string sql) => database.Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // A test's own rows.
        command.CommandText = sql;
#pragma warning restore CA2100
        return command.ExecuteNonQuery();
    });
}
