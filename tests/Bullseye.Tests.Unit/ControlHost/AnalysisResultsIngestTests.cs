using System.Diagnostics.Metrics;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Google.Protobuf;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The AI host's results into events, objects, links and best frames, on a real log database, event store, bus and object store.</summary>
public sealed class AnalysisResultsIngestTests : IDisposable
{
    private const string Site = "0123456789abcdef";

    /// <summary>Two start ids of the AI host, global ids, the first older.</summary>
    internal const string S1 = "019a1111111100000000000000000001", S2 = "019a2222222200000000000000000002";
    private const string Camera = "gate";

    private static readonly DateTimeOffset B = LogsHarness.Start.AddMinutes(-30);

    private readonly LogsHarness _harness = new();
    private readonly ObjectStore _objects;
    private readonly BestFrameStore _frames;
    private readonly FakeAiHost _ai = new();
    private readonly AnalysisResultsIngest _ingest;
    private readonly Meter _meter = new("Bullseye.Control.AnalysisResultsIngestTests." + Guid.NewGuid().ToString("N"));
    private readonly ControlDatabase _control;
    private readonly SettingsStore _settings;

    public AnalysisResultsIngestTests()
    {
        _objects = new ObjectStore(_harness.Database, _harness.Time);
        _frames = new BestFrameStore(_harness.Directory.Path, _harness.Loggers);
        // Our motion events start off; these tests are about what they make, so the box records them.
        _control = ControlDatabase.Open(Path.Combine(_harness.Directory.Path, ControlDatabase.FileName));
        _settings = new SettingsStore(_control, _harness.Time, _meter);
        Assert.True(_settings.SaveGlobal(new SettingsLayer { EventRecording = new Dictionary<string, bool>(StringComparer.Ordinal) { [EventRecordPaths.ServerMotion] = true } }).IsSaved);
        _ingest = new AnalysisResultsIngest(_objects, _harness.Open, _frames, _ai, Site, _harness.Time, _harness.Loggers, settings: _settings);
    }

    public void Dispose()
    {
        _ingest.Dispose();
        _control.Dispose();
        _meter.Dispose();
        _harness.Dispose();
    }

    internal static TrackChange Track(string phase, string trackId = $"{Site}:{S1}:1", string label = "person", double score = 0.8, DateTimeOffset? start = null, DateTimeOffset? end = null,
        byte[]? box = null, string[]? zones = null, byte[]? jpeg = null, bool ptzAway = false)
    {
        DateTimeOffset from = start ?? B;
        var change = new TrackChange
        {
            CameraId = Camera,
            TrackId = trackId,
            Phase = phase,
            Label = label,
            MaxScore = score,
            StartUnixMs = from.ToUnixTimeMilliseconds(),
            EndUnixMs = end?.ToUnixTimeMilliseconds() ?? 0,
            BoxPath = ByteString.CopyFrom(box ?? [1, 2, 3]),
            GroundPointPath = ByteString.CopyFrom([9]),
            BestFrameAtUnixMs = jpeg is null ? 0 : from.AddSeconds(1).ToUnixTimeMilliseconds(),
            BestFrameJpeg = jpeg is null ? ByteString.Empty : ByteString.CopyFrom(jpeg),
            Model = "yolo11n",
            ModelVersion = "2026.10",
            PtzAway = ptzAway,
        };
        foreach (string zone in zones ?? [])
        {
            change.Zones.Add(new ZoneVisit { ZoneId = zone, InUnixMs = from.ToUnixTimeMilliseconds() });
        }

        return change;
    }

    private void Apply(TrackChange change) => _ingest.Apply(new AnalysisResult { Track = change });

    private void Motion(bool started, DateTimeOffset at) =>
        _ingest.Apply(new AnalysisResult { Motion = new MotionChange { CameraId = Camera, Started = started, AtUnixMs = at.ToUnixTimeMilliseconds() } });

    private BoxEvent[] EventsOf(string source) => [.. _harness.Events.List(new EventQuery(null, null, source, null, null, null, 100))];

    /// <summary>A Profile M object of the camera, with its event, as the camera's ingest makes it.</summary>
    private ObjectRow CameraObject(string label, DateTimeOffset start, DateTimeOffset end)
    {
        string eventId = EventIds.Prefix(start) + "000000000000000000ff";
        _harness.Events.Insert(new BoxEvent(eventId, CameraEventSources.ProfileM, label, Camera, EventSeverity.Info, start, end, "A person.", new Dictionary<string, string>()));
        return _objects.Place(new ObjectRow(GlobalIds.Prefix(start) + "000000000000000000ff", Camera, CameraEventSources.ProfileM, label, null, start, end, ObjectStore.EndedByEvent, 0.6, null, eventId, null, end));
    }

    [Fact]
    public void A_confirmed_track_makes_one_server_analytics_event_and_one_object_with_its_event_id()
    {
        Apply(Track("confirmed"));

        BoxEvent e = Assert.Single(EventsOf(AnalysisSources.ServerAnalytics));
        Assert.Equal(("person", Camera, B, (DateTimeOffset?)null), (e.Kind, e.CameraId, e.StartUtc, e.EndUtc));
        Assert.Equal(("yolo11n", "2026.10"), (e.Data["model"], e.Data["modelVersion"]));
        ObjectRow row = _objects.ByTrack(Camera, $"{Site}:{S1}:1", B)!;
        Assert.Equal((AnalysisSources.ServerAnalytics, e.Id, "person", 0.8), (row.Source, row.EventId, row.Label, row.MaxScore));
        Assert.Equal(("sub", "yolo11n", "2026.10"), (row.Stream, row.Model, row.ModelVersion));
        Assert.NotNull(row.ReviewItemId);
        Assert.Single(_harness.Rows("objects"));
    }

    [Fact]
    public void Our_person_and_the_camera_person_at_one_moment_are_two_objects_and_one_link()
    {
        ObjectRow theirs = CameraObject("person", B.AddSeconds(1), B.AddSeconds(5));

        Apply(Track("confirmed"));
        Apply(Track("ended", end: B.AddSeconds(4)));

        ObjectRow ours = _objects.ByTrack(Camera, $"{Site}:{S1}:1", B)!;
        Assert.Equal(2, _harness.Rows("objects").Count);
        string link = Assert.Single(_harness.Rows("object_links").Values);
        (string a, string b) = string.CompareOrdinal(ours.Id, theirs.Id) < 0 ? (ours.Id, theirs.Id) : (theirs.Id, ours.Id);

        // Three seconds shared of five covered.
        Assert.StartsWith($"{a}|{b}|{ObjectLinker.SameMoment}|0.6|", link, StringComparison.Ordinal);
    }

    [Fact]
    public void A_link_never_changes_either_object()
    {
        // Ours ends before the camera's object is there, so nothing is linked yet; both rows are as they are before the link.
        Apply(Track("confirmed"));
        Apply(Track("ended", end: B.AddSeconds(4)));
        CameraObject("person", B.AddSeconds(1), B.AddSeconds(5));
        Assert.Empty(_harness.Rows("object_links"));
        Dictionary<string, string> before = _harness.Rows("objects");
        _harness.Time.Advance(TimeSpan.FromMinutes(1));

        ObjectRow ours = _objects.ByTrack(Camera, $"{Site}:{S1}:1", B)!;
        Assert.Equal(1, _objects.LinkSameMoment(ours));

        Assert.Equal(before, _harness.Rows("objects"));
        Assert.Single(_harness.Rows("object_links"));
    }

    [Fact]
    public void The_ended_change_stores_the_whole_path_and_the_zones()
    {
        Apply(Track("confirmed", box: BoxPath(0), zones: ["z1"]));
        Apply(Track("updated", box: BoxPath(1000), zones: ["z2"]));
        Assert.Equal([0, 1000], Ms(_objects.ByTrack(Camera, $"{Site}:{S1}:1", B)!.BoxPath));

        Apply(Track("ended", end: B.AddSeconds(9), box: BoxPath(0, 1000, 2000), zones: ["z2", "z3"]));

        ObjectRow row = _objects.ByTrack(Camera, $"{Site}:{S1}:1", B)!;
        Assert.Equal(BoxPath(0, 1000, 2000), row.BoxPath);
        Assert.Equal([9], row.GroundPointPath);
        Assert.Equal(["z1", "z2", "z3"], row.ZonesEntered);
        Assert.Equal((B.AddSeconds(9), ObjectStore.EndedByEvent), (row.End, row.EndReason));
        Assert.Equal(B.AddSeconds(9), Assert.Single(EventsOf(AnalysisSources.ServerAnalytics)).EndUtc);
    }

    [Fact]
    public void Motion_changes_make_one_server_motion_event_folding_a_restart_within_ten_seconds()
    {
        DateTimeOffset now = _harness.Time.GetUtcNow();
        Motion(true, now);
        Motion(false, now.AddSeconds(2));
        _harness.Time.Advance(TimeSpan.FromSeconds(5));
        Motion(true, now.AddSeconds(5));
        Motion(false, now.AddSeconds(8));
        _harness.Time.Advance(TimeSpan.FromSeconds(9));
        Assert.Null(Assert.Single(EventsOf(AnalysisSources.ServerMotion)).EndUtc);

        _harness.Time.Advance(TimeSpan.FromSeconds(2));

        BoxEvent e = Assert.Single(EventsOf(AnalysisSources.ServerMotion));
        Assert.Equal((CameraEventKinds.Motion, now, (DateTimeOffset?)now.AddSeconds(8)), (e.Kind, e.StartUtc, e.EndUtc));

        // A start after the fold is a new event.
        Motion(true, now.AddSeconds(30));
        Assert.Equal(2, EventsOf(AnalysisSources.ServerMotion).Length);
    }

    [Fact]
    public void A_change_seen_twice_changes_nothing()
    {
        Apply(Track("confirmed", box: BoxPath(0), jpeg: [0xff, 0xd8, 1]));
        Apply(Track("updated", box: BoxPath(1000)));
        Dictionary<string, string> objects = _harness.Rows("objects");
        Dictionary<string, string> events = _harness.Rows("events");
        _harness.Time.Advance(TimeSpan.FromSeconds(1));

        Apply(Track("confirmed", box: BoxPath(0), jpeg: [0xff, 0xd8, 1]));
        Apply(Track("updated", box: BoxPath(1000)));
        Assert.Equal(objects, _harness.Rows("objects"));
        Assert.Equal(events, _harness.Rows("events"));
        Assert.Equal([0, 1000], Ms(_objects.ByTrack(Camera, $"{Site}:{S1}:1", B)!.BoxPath));

        Apply(Track("ended", end: B.AddSeconds(3), box: BoxPath(0, 1000)));
        objects = _harness.Rows("objects");
        events = _harness.Rows("events");
        _harness.Time.Advance(TimeSpan.FromSeconds(1));
        Apply(Track("ended", end: B.AddSeconds(3), box: BoxPath(0, 1000)));
        Apply(Track("updated", box: BoxPath(2000)));
        Apply(Track("confirmed", box: BoxPath(0)));

        Assert.Equal(objects, _harness.Rows("objects"));
        Assert.Equal(events, _harness.Rows("events"));
    }

    [Fact]
    public void An_ai_host_restart_ends_every_open_object_of_an_older_start_id_at_its_last_update()
    {
        Apply(Track("confirmed", trackId: $"{Site}:{S1}:1"));
        DateTimeOffset lastUpdate = _harness.Time.GetUtcNow();
        _harness.Time.Advance(TimeSpan.FromMinutes(2));

        Apply(Track("confirmed", trackId: $"{Site}:{S2}:1", start: B.AddMinutes(2)));

        ObjectRow old = _objects.ByTrack(Camera, $"{Site}:{S1}:1", B)!;
        Assert.Equal((lastUpdate, ObjectStore.EndedByEvent), (old.End, old.EndReason));
        ObjectRow fresh = Assert.Single(_objects.OpenDetector());
        Assert.Equal($"{Site}:{S2}:1", fresh.TrackId);
        BoxEvent oldEvent = _harness.Events.Find(old.EventId!)!;
        Assert.Equal(lastUpdate, oldEvent.EndUtc);
    }

    [Fact]
    public void A_late_result_of_an_older_start_ends_nothing_of_the_newer_start()
    {
        Apply(Track("confirmed", trackId: $"{Site}:{S1}:1"));
        Apply(Track("confirmed", trackId: $"{Site}:{S2}:1", start: B.AddMinutes(2)));

        // s1's process is gone, but a result of it was still on its way.
        Apply(Track("updated", trackId: $"{Site}:{S1}:1", box: [7]));
        Apply(Track("ended", trackId: $"{Site}:{S1}:3", end: B.AddSeconds(4)));

        ObjectRow open = Assert.Single(_objects.OpenDetector());
        Assert.Equal($"{Site}:{S2}:1", open.TrackId);
        Assert.Null(_harness.Events.Find(open.EventId!)!.EndUtc);
    }

    [Fact]
    public void A_malformed_start_id_neither_ends_nor_blocks_a_later_valid_start()
    {
        Apply(Track("confirmed", trackId: $"{Site}:{S1}:1"));

        // "zz…" sorts after every global id; taken as the current start, it would end S1's object and block S2.
        Apply(Track("confirmed", trackId: $"{Site}:zzzz:1"));
        Apply(Track("confirmed", trackId: $"{Site}:ZZZZ1111111100000000000000000001:2"));
        _ingest.StartIdSeen("not-a-global-id");
        Assert.Equal($"{Site}:{S1}:1", Assert.Single(_objects.OpenDetector()).TrackId);
        Assert.Single(_harness.Logs.Lines, line => line.Level == Microsoft.Extensions.Logging.LogLevel.Warning);

        Apply(Track("confirmed", trackId: $"{Site}:{S2}:1", start: B.AddMinutes(1)));

        Assert.Equal($"{Site}:{S2}:1", Assert.Single(_objects.OpenDetector()).TrackId);
    }

    [Fact]
    public void A_late_confirmed_of_an_older_start_creates_nothing()
    {
        Apply(Track("confirmed", trackId: $"{Site}:{S2}:1"));
        Dictionary<string, string> objects = _harness.Rows("objects");
        Dictionary<string, string> events = _harness.Rows("events");

        Apply(Track("confirmed", trackId: $"{Site}:{S1}:9"));

        Assert.Equal(objects, _harness.Rows("objects"));
        Assert.Equal(events, _harness.Rows("events"));
    }

    [Fact]
    public void The_newer_start_s_updates_and_end_still_apply_after_a_late_older_result()
    {
        Apply(Track("confirmed", trackId: $"{Site}:{S2}:1", box: BoxPath(0)));
        Apply(Track("confirmed", trackId: $"{Site}:{S1}:9"));

        Apply(Track("updated", trackId: $"{Site}:{S2}:1", box: BoxPath(1000)));
        Assert.Equal([0, 1000], Ms(_objects.ByTrack(Camera, $"{Site}:{S2}:1", B)!.BoxPath));
        Apply(Track("ended", trackId: $"{Site}:{S2}:1", end: B.AddSeconds(8), box: BoxPath(0, 1000, 2000)));

        ObjectRow row = _objects.ByTrack(Camera, $"{Site}:{S2}:1", B)!;
        Assert.Equal((B.AddSeconds(8), ObjectStore.EndedByEvent), (row.End, row.EndReason));
        Assert.Equal(BoxPath(0, 1000, 2000), row.BoxPath);
    }

    [Fact]
    public void An_open_track_s_path_reads_back_whole_across_its_updates()
    {
        // Each update carries its own tail, encoded with its own version byte: the stored path must stay one encoding.
        Apply(Track("confirmed", box: BoxPath(0, 200)));
        Apply(Track("updated", box: BoxPath(400, 600)));
        Apply(Track("updated", box: BoxPath(1400)));

        byte[] stored = _objects.ByTrack(Camera, $"{Site}:{S1}:1", B)!.BoxPath!;

        Assert.Equal(BoxPath(0, 200, 400, 600, 1400), stored);
        Assert.Equal([0, 200, 400, 600, 1400], Ms(stored));
    }

    [Fact]
    public void Appending_keeps_one_version_byte_and_ignores_a_tail_seen_already()
    {
        byte[] head = BoxPath(0, 200);

        Assert.Equal(BoxPath(0, 200, 400), AnalysisResultsIngest.Append(head, BoxPath(400)));
        Assert.Equal(head, AnalysisResultsIngest.Append(head, BoxPath(200)));
        Assert.Equal(head, AnalysisResultsIngest.Append(head, BoxPath(0)));
        Assert.Equal(head, AnalysisResultsIngest.Append(head, [1]));
        Assert.Equal(BoxPath(400), AnalysisResultsIngest.Append(null, BoxPath(400)));
    }

    /// <summary>A box path in the path encoding with one record per millisecond mark.</summary>
    private static byte[] BoxPath(params int[] ms) =>
        Bullseye.Ai.Domain.Paths.PathCodec.WriteBoxes([.. ms.Select(at => (at, new Bullseye.Ai.Domain.Detection.Box(0.1f, 0.2f, 0.3f, 0.4f + (at / 100_000f))))]);

    private static int[] Ms(byte[]? path) => [.. Bullseye.Ai.Domain.Paths.PathCodec.ReadBoxes(path ?? []).Select(record => record.Ms)];

    [Fact]
    public void An_unchanged_change_writes_no_best_frame_file()
    {
        Apply(Track("confirmed", jpeg: [0xff, 0xd8, 1]));
        string file = _frames.PathOf(_objects.ByTrack(Camera, $"{Site}:{S1}:1", B)!.BestFrameRef!)!;
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, old);

        Apply(Track("confirmed", jpeg: [0xff, 0xd8, 1]));

        Assert.Equal(old, File.GetLastWriteTimeUtc(file));
    }

    [Fact]
    public void A_log_database_that_fails_is_warned_of_once_a_minute_with_a_count()
    {
        _harness.Database.Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "CREATE TRIGGER fail_objects BEFORE INSERT ON objects BEGIN SELECT RAISE(ABORT, 'injected'); END;";
            return command.ExecuteNonQuery();
        });

        for (int n = 1; n <= 5; n++)
        {
            Apply(Track("confirmed", trackId: $"{Site}:{S1}:{n}"));
        }

        Assert.Single(_harness.Logs.Lines, line => line.Level == Microsoft.Extensions.Logging.LogLevel.Warning);
        _harness.Time.Advance(TimeSpan.FromMinutes(1));
        Apply(Track("confirmed", trackId: $"{Site}:{S1}:6"));

        CapturedLogs.Line[] warnings = [.. _harness.Logs.Lines.Where(line => line.Level == Microsoft.Extensions.Logging.LogLevel.Warning)];
        Assert.Equal(2, warnings.Length);
        Assert.Contains("5", warnings[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_ended_change_without_a_confirmed_one_makes_the_whole_object()
    {
        Apply(Track("ended", end: B.AddSeconds(6), box: [1, 2, 3], zones: ["z1"], jpeg: [0xff, 0xd8, 7]));

        ObjectRow row = _objects.ByTrack(Camera, $"{Site}:{S1}:1", B)!;
        Assert.Equal((B, (DateTimeOffset?)B.AddSeconds(6), ObjectStore.EndedByEvent), (row.Start, row.End, row.EndReason));
        Assert.Equal([1, 2, 3], row.BoxPath);
        Assert.Equal(["z1"], row.ZonesEntered);
        Assert.NotNull(row.BestFrameRef);
        Assert.NotNull(row.ReviewItemId);
        BoxEvent e = Assert.Single(EventsOf(AnalysisSources.ServerAnalytics));
        Assert.Equal((row.EventId, (DateTimeOffset?)B.AddSeconds(6)), (e.Id, e.EndUtc));
    }

    [Fact]
    public void No_event_of_another_source_is_changed()
    {
        BoxEvent theirs = _harness.Open.Ensure(CameraEventSources.ProfileM, "person", Camera, "camera-key", EventSeverity.Info, "A person.", B);
        BoxEvent system = _harness.Open.Ensure(EventSources.System, SystemEventKinds.CameraOffline, Camera, "camera", EventSeverity.Warning, "Offline.", B);
        Dictionary<string, string> before = _harness.Rows("events");

        Apply(Track("confirmed"));
        Apply(Track("ended", end: B.AddSeconds(4)));
        Apply(Track("confirmed", trackId: $"{Site}:{S2}:1"));
        Motion(true, B);

        Dictionary<string, string> after = _harness.Rows("events");
        Assert.Equal(before[theirs.Id], after[theirs.Id]);
        Assert.Equal(before[system.Id], after[system.Id]);
    }

    [Fact]
    public async Task A_server_analytics_event_without_an_alert_notifies_nobody()
    {
        var changes = new List<EventChange>();
        using var seen = new SemaphoreSlim(0);
        using IDisposable subscription = _harness.Bus.Subscribe("test", (change, _) =>
        {
            lock (changes)
            {
                changes.Add(change);
            }

            seen.Release();
            return ValueTask.CompletedTask;
        });

        Apply(Track("confirmed"));
        Apply(Track("ended", end: B.AddSeconds(4)));
        Assert.True(await seen.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(await seen.WaitAsync(TimeSpan.FromSeconds(10)));

        lock (changes)
        {
            Assert.Equal([EventPhase.Started, EventPhase.Ended], changes.Select(change => change.Phase));
            Assert.All(changes, change => Assert.Null(NotificationRules.TriggerOf(change)));
        }
    }

    [Fact]
    public void Our_object_ids_are_global_ids_and_track_ids_carry_the_site_id()
    {
        Apply(Track("confirmed"));
        Apply(Track("confirmed", trackId: $"another-site:{S1}:2"));

        ObjectRow row = Assert.Single(_objects.OpenDetector());
        Assert.Equal(GlobalIds.Length, row.Id.Length);
        Assert.StartsWith(GlobalIds.Prefix(B), row.Id, StringComparison.Ordinal);
        Assert.Matches("^[0-9a-f]{32}$", row.Id);
        Assert.StartsWith($"{Site}:", row.TrackId, StringComparison.Ordinal);
        Assert.Single(EventsOf(AnalysisSources.ServerAnalytics));
    }

    [Fact]
    public void A_track_seen_away_from_home_is_stored_with_ptz_away()
    {
        Apply(Track("confirmed", ptzAway: true));
        Apply(Track("confirmed", trackId: $"{Site}:{S1}:2"));

        Assert.True(_objects.ByTrack(Camera, $"{Site}:{S1}:1", B)!.PtzAway);
        Assert.False(_objects.ByTrack(Camera, $"{Site}:{S1}:2", B)!.PtzAway);
        // ptz_away is the table's last column but one; weak is the last.
        Assert.EndsWith("|1|0", _harness.Rows("objects")[_objects.ByTrack(Camera, $"{Site}:{S1}:1", B)!.Id], StringComparison.Ordinal);
    }

    [Fact]
    public void A_weak_track_is_kept_marked_weak_with_no_review_item_and_today_s_event_list_leaves_it_out()
    {
        TrackChange weak = Track("confirmed", score: 0.25);
        weak.Weak = true;
        Apply(weak);
        Apply(Track("confirmed", trackId: $"{Site}:{S1}:2", score: 0.8));

        ObjectRow kept = _objects.ByTrack(Camera, $"{Site}:{S1}:1", B)!;
        ObjectRow sure = _objects.ByTrack(Camera, $"{Site}:{S1}:2", B)!;
        Assert.True(kept.Weak);
        Assert.Null(kept.ReviewItemId);
        Assert.False(sure.Weak);
        Assert.NotNull(sure.ReviewItemId);

        // Its event is in the log, marked weak in its data and its column, and the event list shows only the sure one.
        BoxEvent shown = Assert.Single(EventsOf(AnalysisSources.ServerAnalytics));
        Assert.Equal(sure.EventId, shown.Id);
        BoxEvent stored = _harness.Events.Find(kept.EventId!)!;
        Assert.True(WeakDetections.Of(stored.Data));
        // By name: the events table gained columns after these (found_later, mode), and a row's tail is not its weak column.
        Assert.Equal((1L, 0L), (_harness.Column("events", kept.EventId!, "weak"), _harness.Column("events", kept.EventId!, "found_later")));
        Assert.Equal((0L, 0L), (_harness.Column("events", sure.EventId!, "weak"), _harness.Column("events", sure.EventId!, "found_later")));
        Assert.Single(_harness.Rows("review_items"));
    }
}
