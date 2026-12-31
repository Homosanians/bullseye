using System.Globalization;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Store;
using Xunit.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The list of events: what it answers, and that it reads only what it needs for that. Programs ask for it again and again with nobody
/// watching, and a list that finds fewer events than it may hold would else read the whole log each time.
/// </summary>
public sealed class EventListTests(ITestOutputHelper output) : IDisposable
{
    private static readonly DateTimeOffset T0 = LogsHarness.Start;

    /// <summary>Cameras of the set below; the last has weak detections alone.</summary>
    private static readonly string?[] Cameras = [null, "cam-1", "cam-2", "cam-3", "cam-4", "weak-alone"];

    private readonly LogsHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    private static EventQuery Asked(DateTimeOffset? from = null, DateTimeOffset? to = null, string? kind = null, string? camera = null, string? before = null, string[]? any = null) =>
        new(from, to, null, kind, camera, before, 101) { AnyCameraOf = any, OfACamera = true };

    public static TheoryData<string, string> Plans
    {
        get
        {
            const string Key = "SEARCH events USING PRIMARY KEY (", ByCamera = "SEARCH events USING INDEX events_cameras (camera_id=? AND ",
                ByKind = "SEARCH events USING INDEX events_kinds (source=? AND kind=? AND camera_id=? AND ";
            const string From = "id>?)", To = "id>? AND id<?)";
            return new()
            {
                { "from", Key + From },
                { "to", Key + To },
                { "from to", Key + To },
                { "before", Key + To },
                { "kind", ByKind + From },
                { "kind from", ByKind + From },
                { "kind to", ByKind + To },
                { "kind camera", ByKind + From },
                { "kind camera from", ByKind + From },
                { "kind cameras", ByKind + From },
                { "kind cameras from to", ByKind + To },
                { "source", ByKind + From },
                { "source from to", ByKind + To },
                { "source camera", ByKind + From },
                { "source cameras", ByKind + From },
                { "source kind camera", ByKind + From },
                { "camera", ByCamera + From },
                { "camera from", ByCamera + From },
                { "camera to", ByCamera + To },
                { "cameras", ByCamera + From },
                { "cameras from", ByCamera + From },
                { "cameras from to", ByCamera + To },
                { "cameras before", ByCamera + To },
            };
        }
    }

    [Theory]
    [MemberData(nameof(Plans))]
    public void The_list_reads_a_part_of_an_index_in_its_order_and_never_the_whole_log(string asked, string step)
    {
        // The parts of an index that are read are looked up in the log, so there is one of each.
        _harness.Events.Insert(LogsHarness.Event(Id(T0, 1), T0, T0, "cam-1", "vehicle", AnalysisSources.ServerAnalytics));
        string[] words = asked.Split(' ');
        EventQuery query = Asked(
            words.Contains("from") ? T0 : null,
            words.Contains("to") ? T0.AddDays(1) : null,
            words.Contains("kind") ? "vehicle" : null,
            words.Contains("camera") ? "cam-1" : null,
            words.Contains("before") ? Id(T0, 5) : null,
            words.Contains("cameras") ? ["cam-1", "cam-2"] : null) with
        {
            Source = words.Contains("source") ? AnalysisSources.ServerAnalytics : null,
        };

        IReadOnlyList<string> plan = _harness.Events.ListPlan(query);
        output.WriteLine(string.Join('\n', plan));

        Assert.Equal(step, plan[^1]);

        // Neither what is sorted afterwards nor what is walked from end to end; "SCAN CONSTANT ROW" and a step of its own rows are no walk of the log.
        Assert.DoesNotContain(plan, line => line.Contains("TEMP B-TREE", StringComparison.Ordinal) || line.StartsWith("SCAN events", StringComparison.Ordinal));
    }

    private static string Id(DateTimeOffset at, int n) => string.Create(CultureInfo.InvariantCulture, $"{at.ToUnixTimeMilliseconds():x12}{n:x16}");

    /// <summary>
    /// Events of a few hours that touch each other in every way: many of one moment, of every source and of a kind that two sources have, of
    /// no camera, weak ones, a kind that is retired, and ids made a little before or after their start.
    /// </summary>
    private List<(BoxEvent Event, bool Weak)> Varied()
    {
        var random = new Random(20261231);
        (string Source, string Kind)[] kinds =
        [
            (AnalysisSources.ServerMotion, "motion"), (CameraEventSources.ProfileT, "motion"), (AnalysisSources.ServerAnalytics, "person"),
            (CameraEventSources.ProfileM, "person"), (AnalysisSources.ServerAnalytics, "vehicle"), (EventSources.System, SystemEventKinds.CameraOffline),
            (EventSources.System, SystemEventKinds.ModeChanged), ("a_source_of_tomorrow", "person"), .. RetiredEventKinds.All,
        ];
        var events = new List<(BoxEvent, bool)>();
        for (int n = 1; n <= 700; n++)
        {
            DateTimeOffset start = T0.AddMinutes(random.Next(0, 360));
            DateTimeOffset made = random.Next(8) == 0 ? start.AddMinutes(random.Next(-59, 60)) : start;
            (string source, string kind) = kinds[random.Next(kinds.Length)];
            string? camera = Cameras[random.Next(Cameras.Length)];
            bool weak = camera == "weak-alone" || random.Next(3) == 0;
            var data = new Dictionary<string, string> { ["key"] = n.ToString(CultureInfo.InvariantCulture) };
            if (weak)
            {
                data[WeakDetections.Data] = WeakDetections.Yes;
            }

            events.Add((new BoxEvent(Id(made, n), source, kind, camera, (EventSeverity)random.Next(3), start, start.AddMinutes(1), "A message.", data), weak));
        }

        _harness.Database.Write((connection, transaction) => events.Sum(e => _harness.Events.InsertIn(connection, transaction, e.Item1)));
        return events;
    }

    /// <summary>The list as it is described, read by hand from every event there is.</summary>
    private static string[] ReadPlainly(List<(BoxEvent Event, bool Weak)> all, EventQuery query) =>
    [
        .. all.Where(each => !each.Weak).Select(each => each.Event)
            .Where(e => query.From is not { } from || e.StartUtc >= from)
            .Where(e => query.To is not { } to || e.StartUtc < to)
            .Where(e => query.Source is null || e.Source == query.Source)
            .Where(e => query.Kind is null || e.Kind == query.Kind)
            .Where(e => query.CameraId is null || e.CameraId == query.CameraId)
            .Where(e => query.AnyCameraOf is not { Count: > 0 } cameras || cameras.Contains(e.CameraId))
            .Where(e => !query.OfACamera || e.CameraId is not null)
            .Where(e => query.AnySeverityOf is not { Count: > 0 } severities || severities.Contains(e.Severity))
            .Where(e => query.BeforeId is null || string.CompareOrdinal(e.Id, query.BeforeId) < 0)
            .Where(e => query.Filter is not { } filter || !filter.Kinds.LeaveOut.Contains(e.Kind))
            .Where(e => !RetiredEventKinds.Has(e.Source, e.Kind))
            .OrderByDescending(e => e.Id, StringComparer.Ordinal)
            .Take(query.Limit)
            .Select(e => e.Id),
    ];

    [Fact]
    public void The_list_is_what_a_plain_reading_of_every_event_gives()
    {
        List<(BoxEvent Event, bool Weak)> all = Varied();
        DateTimeOffset?[] froms = [null, T0.AddMinutes(-1), T0.AddMinutes(200), T0.AddMinutes(340), T0.AddDays(2)];
        DateTimeOffset?[] tos = [null, T0.AddMinutes(20), T0.AddMinutes(260), T0.AddDays(-2)];
        string?[] kinds = [null, "motion", "person", "vehicle", SystemEventKinds.ModeChanged, "never", .. RetiredEventKinds.All.Select(retired => retired.Kind)];
        string?[] befores = [null, Id(T0.AddMinutes(180), 350), all[17].Event.Id, string.Empty, "~"];
        (string? One, string[]? Any)[] cameras = [(null, null), (null, []), ("cam-1", null), ("cam-9", null), ("weak-alone", null),
            (null, ["cam-1"]), (null, ["cam-3", "cam-1", "cam-3", "cam-9", "weak-alone"]), ("cam-2", ["cam-1", "cam-2"]), ("cam-2", ["cam-1"])];
        int asked = 0, answered = 0;
        foreach ((DateTimeOffset? from, DateTimeOffset? to, string? kind, string? before) in
            from start in froms from end in tos from kind in kinds from before in befores select (start, end, kind, before))
        {
            foreach ((string? one, string[]? any) in cameras)
            {
                foreach (string? source in (string?[])[null, AnalysisSources.ServerAnalytics, EventSources.System, "nobody"])
                {
                    foreach (int limit in (int[])[7, 1000])
                    {
                        var query = new EventQuery(from, to, source, kind, one, before, limit) { AnyCameraOf = any, OfACamera = asked++ % 2 == 0 };
                        string[] expected = ReadPlainly(all, query);
                        answered += expected.Length > 0 ? 1 : 0;
                        Assert.True(expected.SequenceEqual(_harness.Events.List(query).Select(e => e.Id)), $"Not the same for {query}, cameras {string.Join(',', any ?? ["any"])}.");
                    }
                }
            }
        }

        // A good part of them has an answer, and a good part has none.
        Assert.InRange(answered, asked / 20, asked * 9 / 10);
    }

    [Fact]
    public void What_the_app_asks_besides_holds_in_every_part_that_is_read()
    {
        List<(BoxEvent Event, bool Weak)> all = Varied();
        FeedFilter leaveOut = FeedFilter.Any with { Conditions = RuleConditions.Any with { Kinds = new Pick<string>([], ["person"]) } };
        foreach (string? kind in (string?[])[null, "motion", "person"])
        {
            foreach (string[]? any in (string[]?[])[null, ["cam-1", "cam-2"]])
            {
                foreach (int limit in (int[])[0, 5, 1000])
                {
                    EventQuery query = Asked(kind: kind, any: any) with { Limit = limit, OfACamera = false, AnySeverityOf = [EventSeverity.Warning, EventSeverity.Error, EventSeverity.Error] };
                    Assert.Equal(ReadPlainly(all, query), _harness.Events.List(query).Select(e => e.Id));
                    query = query with { Filter = leaveOut.Resolve([]) };
                    Assert.Equal(ReadPlainly(all, query), _harness.Events.List(query).Select(e => e.Id));
                }
            }
        }
    }

    [Fact]
    public void An_event_of_a_source_never_seen_before_is_in_the_list_of_its_kind_at_once()
    {
        Assert.Empty(_harness.Events.List(Asked(kind: "drone")));
        _ = _harness.Events.Kinds();

        _harness.Events.Insert(LogsHarness.Event(Id(T0, 1), T0, T0, "cam-1", "drone", "a_source_of_tomorrow"));

        Assert.Single(_harness.Events.List(Asked(kind: "drone")));
    }

    /// <summary>An event keeps the start its camera gave it, however wrong, and a program may ask for any time that can be written.</summary>
    [Fact]
    public void Times_at_the_ends_of_the_calendar_hide_no_event_and_fail_no_request()
    {
        DateTimeOffset old = new(1955, 1, 1, 0, 0, 0, TimeSpan.Zero);
        BoxEvent wrong = LogsHarness.Event(EventIds.Prefix(old) + "00000000000000aa", old, old, "cam-1");
        BoxEvent now = LogsHarness.Event(Id(T0, 1), T0, T0, "cam-1");
        _harness.Events.Insert(wrong);
        _harness.Events.Insert(now);

        Assert.Equal([now.Id, wrong.Id], List(DateTimeOffset.MinValue, DateTimeOffset.MaxValue));
        Assert.Equal([wrong.Id], List(old, old.AddDays(1)));
        Assert.Equal([wrong.Id], List(null, DateTimeOffset.UnixEpoch));
        Assert.Equal([now.Id], List(DateTimeOffset.UnixEpoch, null));

        string[] List(DateTimeOffset? from, DateTimeOffset? to) => [.. _harness.Events.List(Asked(from, to)).Select(e => e.Id)];
    }

    [Fact]
    public void The_feed_takes_any_time_that_can_be_written_too()
    {
        _harness.Events.Insert(LogsHarness.Event(Id(T0, 1), T0, T0, "cam-1", "person", AnalysisSources.ServerAnalytics));
        var query = new FeedQuery("ann", null, FeedFilter.Any.Resolve([]), FeedFilter.Any.Rules, null, false, DateTimeOffset.MinValue, DateTimeOffset.MaxValue, null, 50);

        Assert.Single(new FeedStore(_harness.Database).Page(FeedShow.All, query).Rows);
    }
}
