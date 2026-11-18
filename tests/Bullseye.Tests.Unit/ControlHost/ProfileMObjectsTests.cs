using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Objects;
using Bullseye.Control.Host.Objects;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class ProfileMObjectsTests : IDisposable
{
    private const string ProfileM = CameraEventSources.ProfileM;
    private const string Person = CameraEventKinds.Person;

    private readonly LogsHarness _harness = new();
    private readonly ObjectStore _objects;
    private readonly ProfileMObjects _service;
    private readonly SemaphoreSlim _handled = new(0);

    public ProfileMObjectsTests()
    {
        _objects = new ObjectStore(_harness.Database, _harness.Time);
        _service = new ProfileMObjects(_objects, _harness.Events, _harness.Bus, _harness.Time, _harness.Loggers) { Handled = _ => _handled.Release() };
        _service.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <summary>A while before the clock's start, so that event times can be set in the past.</summary>
    private static readonly DateTimeOffset B = LogsHarness.Start.AddHours(-1);

    public void Dispose()
    {
        _service.Dispose();
        _handled.Dispose();
        _harness.Dispose();
    }

    private static Dictionary<string, string> Facts(string objectClass = Person, string? confidence = "0.6")
    {
        var data = new Dictionary<string, string> { [CameraEventData.ObjectClass] = objectClass };
        if (confidence is not null)
        {
            data[CameraEventData.Confidence] = confidence;
        }

        return data;
    }

    /// <summary>Waits until the service has handled <paramref name="count"/> more changes from the bus.</summary>
    private async Task Handled(int count = 1)
    {
        for (int n = 0; n < count; n++)
        {
            Assert.True(await _handled.WaitAsync(TimeSpan.FromSeconds(10)), "The change was not handled.");
        }
    }

    private async Task<BoxEvent> StartAsync(string key, DateTimeOffset? start = null, string source = ProfileM, string kind = Person, Dictionary<string, string>? data = null)
    {
        BoxEvent started = _harness.Open.Ensure(source, kind, "gate", key, EventSeverity.Info, "A person.", start, data ?? Facts());
        await Handled();
        return started;
    }

    private async Task<BoxEvent> EndAsync(string key, DateTimeOffset? end = null)
    {
        BoxEvent ended = _harness.Open.Close(ProfileM, Person, "gate", key, end)!;
        await Handled();
        return ended;
    }

    private async Task PublishAsync(BoxEvent e, EventPhase phase)
    {
        _harness.Bus.Publish(new EventChange(e, phase));
        await Handled();
    }

    private List<ReviewItemRow> Items(LogsHarness? harness = null)
    {
        using SqliteConnection connection = (harness ?? _harness).Database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT id, camera_id, start_ms, end_ms, severity FROM review_items ORDER BY camera_id, start_ms;";
        using SqliteDataReader reader = command.ExecuteReader();
        var items = new List<ReviewItemRow>();
        while (reader.Read())
        {
            items.Add(new ReviewItemRow(reader.GetString(0), reader.GetString(1), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)),
                reader.IsDBNull(3) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)), reader.GetString(4)));
        }

        return items;
    }

    /// <summary>The items of a camera never overlap, only the latest can be open, and none spans more than the maximum length.</summary>
    private void AssertNoOverlap(LogsHarness? harness = null)
    {
        foreach (IGrouping<string, ReviewItemRow> camera in Items(harness).GroupBy(item => item.CameraId))
        {
            ReviewItemRow[] items = [.. camera];
            for (int n = 0; n < items.Length; n++)
            {
                if (items[n].End is { } end)
                {
                    Assert.True(end - items[n].Start <= ReviewGrouping.MaxLength, "An item spans more than the maximum length.");
                    Assert.True(end >= items[n].Start);
                }

                if (n + 1 < items.Length)
                {
                    Assert.True(items[n].End is { } closed && closed < items[n + 1].Start, "Two items overlap.");
                }
            }
        }
    }

    [Fact]
    public async Task A_profile_m_person_becomes_one_object_with_the_source_of_its_event()
    {
        BoxEvent e = await StartAsync("a", B, data: Facts(confidence: "0.6"));

        ObjectRow row = Assert.IsType<ObjectRow>(_objects.ByEvent(e.Id));
        Assert.Equal((ProfileM, "gate", Person, B, (DateTimeOffset?)null, (string?)null, (double?)0.6, e.Id), (row.Source, row.CameraId, row.Label, row.Start, row.End, row.EndReason, row.MaxScore, row.EventId));
        Assert.Equal(_harness.Time.GetUtcNow(), row.LastUpdate);
        Assert.Null(row.TrackId);
        Assert.Equal(32, row.Id.Length);
        Assert.StartsWith(Bullseye.Security.GlobalIds.Prefix(B), row.Id, StringComparison.Ordinal);
        Assert.Single(_harness.Rows("objects"));
        ReviewItemRow item = Assert.Single(Items());
        Assert.Equal((row.ReviewItemId, B, (DateTimeOffset?)null), (item.Id, item.Start, item.End));
    }

    [Fact]
    public async Task A_profile_t_motion_makes_no_object()
    {
        await StartAsync("motion", source: CameraEventSources.ProfileT, kind: CameraEventKinds.Motion, data: []);

        // Nor does a Profile M event that names no object class; one that names one does, by its class.
        await StartAsync("line", kind: CameraEventKinds.LineCross, data: []);
        BoxEvent crossing = await StartAsync("car", kind: CameraEventKinds.LineCross, data: Facts(objectClass: "vehicle"));

        Assert.Single(_harness.Rows("objects"));
        Assert.Equal("vehicle", _objects.ByEvent(crossing.Id)!.Label);
    }

    [Fact]
    public async Task A_person_from_the_camera_and_one_from_another_source_are_never_one_object()
    {
        BoxEvent camera = await StartAsync("camera", B);
        await StartAsync("server", B, source: "server_analytics");
        _service.CatchUpNow();

        ObjectRow only = _objects.ByEvent(camera.Id)!;
        Assert.Equal(ProfileM, only.Source);
        Assert.Equal(only.Id, Assert.Single(_harness.Rows("objects").Keys));
    }

    [Fact]
    public async Task Two_persons_ten_seconds_apart_share_a_review_item_and_two_a_minute_apart_do_not()
    {
        BoxEvent first = await StartAsync("a", B);
        await EndAsync("a", B.AddSeconds(2));
        BoxEvent second = await StartAsync("b", B.AddSeconds(12));
        await EndAsync("b", B.AddSeconds(14));
        BoxEvent third = await StartAsync("c", B.AddSeconds(74));
        await EndAsync("c", B.AddSeconds(80));

        Assert.Equal(_objects.ByEvent(first.Id)!.ReviewItemId, _objects.ByEvent(second.Id)!.ReviewItemId);
        Assert.NotEqual(_objects.ByEvent(second.Id)!.ReviewItemId, _objects.ByEvent(third.Id)!.ReviewItemId);
        Assert.Equal([(B, (DateTimeOffset?)B.AddSeconds(14)), (B.AddSeconds(74), B.AddSeconds(80))], Items().Select(item => (item.Start, item.End)));
        AssertNoOverlap();
    }

    [Fact]
    public async Task Every_review_item_is_a_detection_in_1c()
    {
        await StartAsync("a", B);
        await StartAsync("b", B.AddMinutes(40), data: Facts(objectClass: "vehicle"));
        await StartAsync("c", B.AddMinutes(45), kind: CameraEventKinds.Intrusion);

        Assert.Equal(2, Items().Count);
        Assert.All(Items(), item => Assert.Equal(ObjectStore.Detection, item.Severity));
    }

    [Fact]
    public async Task An_object_idle_for_eleven_minutes_is_ended_at_its_last_update_and_an_update_after_reopens_the_same_object()
    {
        DateTimeOffset now = _harness.Time.GetUtcNow();
        BoxEvent e = await StartAsync("a");
        ObjectRow before = _objects.ByEvent(e.Id)!;

        _harness.Time.Advance(TimeSpan.FromMinutes(11));
        ObjectRow idle = _objects.ByEvent(e.Id)!;
        Assert.Equal(before with { End = now, EndReason = ObjectStore.EndedIdle }, idle);
        Assert.Equal(now, Assert.Single(Items()).End);

        // The event changes: the same object, open again, in the same item.
        _harness.Open.Ensure(ProfileM, Person, "gate", "a", EventSeverity.Warning, "A person, still.");
        await Handled();
        ObjectRow reopened = _objects.ByEvent(e.Id)!;
        Assert.Equal(before with { LastUpdate = now.AddMinutes(11) }, reopened);
        Assert.Single(_harness.Rows("objects"));
        ReviewItemRow item = Assert.Single(Items());
        Assert.Equal((before.ReviewItemId, (DateTimeOffset?)null), (item.Id, item.End));
    }

    [Fact]
    public async Task A_modules_enrichment_is_no_sign_of_life_for_an_idle_object()
    {
        BoxEvent e = await StartAsync("a");
        _harness.Time.Advance(TimeSpan.FromMinutes(11));
        ObjectRow idle = _objects.ByEvent(e.Id)!;

        _harness.Open.Enrich(e.Id, EnrichedEvents.Key, "{}");
        await Handled();

        Assert.Equal(idle, _objects.ByEvent(e.Id));
    }

    [Fact]
    public async Task An_idle_ended_object_gets_its_real_end_when_the_event_ends()
    {
        DateTimeOffset now = _harness.Time.GetUtcNow();
        BoxEvent e = await StartAsync("a");
        _harness.Time.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal(ObjectStore.EndedIdle, _objects.ByEvent(e.Id)!.EndReason);

        await EndAsync("a", now.AddMinutes(10.5));

        ObjectRow ended = _objects.ByEvent(e.Id)!;
        Assert.Equal((now.AddMinutes(10.5), ObjectStore.EndedByEvent), (ended.End, ended.EndReason));
        Assert.Equal(now.AddMinutes(10.5), Assert.Single(Items()).End);
    }

    [Fact]
    public async Task Changes_lost_on_the_bus_are_made_up_at_the_next_catch_up()
    {
        // A start the bus delivered, then an update with a higher confidence and an end it lost: the log has them, the object not.
        BoxEvent seen = await StartAsync("a", B, data: Facts(confidence: "0.5"));
        BoxEvent updated = seen with { Data = new Dictionary<string, string>(seen.Data) { [CameraEventData.Confidence] = "0.9" } };
        _harness.Events.Update(updated);
        _harness.Events.Update(updated with { EndUtc = B.AddSeconds(20) });

        // And one whose start, update and end were all lost.
        string lostId = EventIds.New(B.AddMinutes(5), System.Security.Cryptography.RandomNumberGenerator.Create());
        var lost = new BoxEvent(lostId, ProfileM, Person, "gate", EventSeverity.Info, B.AddMinutes(5), B.AddMinutes(6), "A person.", Facts(confidence: "0.7"));
        _harness.Events.Insert(lost);

        _service.CatchUpNow();

        ObjectRow repaired = _objects.ByEvent(seen.Id)!;
        Assert.Equal((0.9, (DateTimeOffset?)B.AddSeconds(20), ObjectStore.EndedByEvent), (repaired.MaxScore, repaired.End, repaired.EndReason));
        ObjectRow made = _objects.ByEvent(lostId)!;
        Assert.Equal((0.7, (DateTimeOffset?)B.AddMinutes(6), ObjectStore.EndedByEvent), (made.MaxScore, made.End, made.EndReason));
        Assert.Equal(2, Items().Count);
        AssertNoOverlap();
    }

    [Fact]
    public async Task An_older_event_processed_after_a_newer_item_never_makes_overlapping_items()
    {
        BoxEvent newer = await StartAsync("n", B.AddSeconds(100));
        await EndAsync("n", B.AddSeconds(160));
        string itemId = _objects.ByEvent(newer.Id)!.ReviewItemId!;

        // The catch-up meets events the bus lost, older than the item: 20 s older, still open, and far older.
        BoxEvent Lost(int startSeconds, int? endSeconds)
        {
            var e = new BoxEvent(EventIds.New(B.AddSeconds(startSeconds), System.Security.Cryptography.RandomNumberGenerator.Create()), ProfileM, Person, "gate",
                EventSeverity.Info, B.AddSeconds(startSeconds), endSeconds is { } end ? B.AddSeconds(end) : null, "A person.", Facts());
            _harness.Events.Insert(e);
            return e;
        }

        BoxEvent older = Lost(80, 85);
        Lost(60, null);
        BoxEvent far = Lost(-2000, -1990);
        Lost(-1985, -1980);
        Lost(-3000, null);
        _service.CatchUpNow();

        Assert.Equal(itemId, _objects.ByEvent(older.Id)!.ReviewItemId);
        Assert.NotEqual(itemId, _objects.ByEvent(far.Id)!.ReviewItemId);
        Assert.Equal(6, _harness.Rows("objects").Count);
        AssertNoOverlap();

        // In any order: the same events arriving newest first, each met by a catch-up of its own, make no overlap either.
        using var again = new LogsHarness();
        var objects = new ObjectStore(again.Database, again.Time);
        using var service = new ProfileMObjects(objects, again.Events, again.Bus, again.Time, again.Loggers);
        foreach (BoxEvent e in _harness.Events.List(new EventQuery(null, null, null, null, null, null, 100)))
        {
            again.Events.Insert(e);
            service.CatchUpNow();
        }

        Assert.Equal(6, again.Rows("objects").Count);
        AssertNoOverlap(again);
    }

    [Fact]
    public async Task A_change_seen_twice_changes_nothing()
    {
        BoxEvent started = await StartAsync("a", B);
        string State() => string.Join("\n", _harness.Rows("objects").Values.Concat(_harness.Rows("review_items").Values).Order(StringComparer.Ordinal));

        // Each change comes again a while later: a start or an end seen twice changes nothing.
        var after = State();
        _harness.Time.Advance(TimeSpan.FromSeconds(30));
        await PublishAsync(started, EventPhase.Started);
        Assert.Equal(after, State());

        // An update is the event's sign of life, so one seen again moves the object's last update and nothing else.
        BoxEvent updated = started with { Data = new Dictionary<string, string>(started.Data) { [CameraEventData.Confidence] = "0.8" } };
        await PublishAsync(updated, EventPhase.Updated);
        ObjectRow once = _objects.ByEvent(started.Id)!;
        string items = string.Join("\n", _harness.Rows("review_items").Values);
        _harness.Time.Advance(TimeSpan.FromSeconds(30));
        await PublishAsync(updated, EventPhase.Updated);
        Assert.Equal(once with { LastUpdate = once.LastUpdate.AddSeconds(30) }, _objects.ByEvent(started.Id));
        Assert.Equal(items, string.Join("\n", _harness.Rows("review_items").Values));

        BoxEvent ended = await EndAsync("a", B.AddSeconds(30));
        after = State();
        _harness.Time.Advance(TimeSpan.FromSeconds(30));
        await PublishAsync(ended, EventPhase.Ended);
        _service.CatchUpNow();
        Assert.Equal(after, State());
        Assert.Single(_harness.Rows("objects"));
        Assert.Single(_harness.Rows("review_items"));
    }

    [Fact]
    public async Task No_event_row_is_changed()
    {
        var random = System.Security.Cryptography.RandomNumberGenerator.Create();
        BoxEvent open = new(EventIds.New(B, random), ProfileM, Person, "gate", EventSeverity.Info, B, null, "A person.", Facts());
        BoxEvent ended = new(EventIds.New(B.AddMinutes(1), random), ProfileM, Person, "gate", EventSeverity.Info, B.AddMinutes(1), B.AddMinutes(2), "A person.", Facts());
        _harness.Events.Insert(open);
        _harness.Events.Insert(ended);
        Dictionary<string, string> before = _harness.Rows("events");

        await PublishAsync(open, EventPhase.Started);
        await PublishAsync(open with { Data = Facts(confidence: "0.9") }, EventPhase.Updated);
        await PublishAsync(ended, EventPhase.Ended);
        _service.CatchUpNow();
        _harness.Time.Advance(TimeSpan.FromMinutes(30));
        _service.SweepNow();

        Assert.Equal(2, _harness.Rows("objects").Count);
        Assert.Equal(ObjectStore.EndedIdle, _objects.ByEvent(open.Id)!.EndReason);
        Assert.Equal(before, _harness.Rows("events"));
    }

    [Fact]
    public async Task Profile_m_objects_never_make_an_object_from_a_server_analytics_event()
    {
        _harness.Open.Ensure(AnalysisSources.ServerAnalytics, Person, "gate", "site:start:1", EventSeverity.Info, "A person.", B, Facts());
        await Handled();
        _service.CatchUpNow();

        Assert.Empty(_harness.Rows("objects"));
    }

    [Fact]
    public void The_1c_idle_rule_never_ends_a_server_analytics_object()
    {
        string eventId = EventIds.Prefix(B) + "00000000000000000001";
        _harness.Events.Insert(new BoxEvent(eventId, AnalysisSources.ServerAnalytics, Person, "gate", EventSeverity.Info, B, null, "A person.", new Dictionary<string, string>()));
        _objects.UpsertDetector(new ObjectRow(Bullseye.Security.GlobalIds.Prefix(B) + "00000000000000000001", "gate", AnalysisSources.ServerAnalytics, Person, null, B, null, null, 0.8, "site:start:1", eventId, null, B));

        _harness.Time.Advance(TimeSpan.FromMinutes(11));
        _service.SweepNow();

        ObjectRow open = Assert.Single(_objects.OpenDetector());
        Assert.Null(open.End);
    }
}
