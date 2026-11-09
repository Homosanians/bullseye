using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Media.Retention;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using Google.Protobuf;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// The footage of counted events (Phase 2): sent whole by the control plane, held by the core for every retention pass,
/// saved beside the configuration and reported by its digest. The cameras receive nothing, so the only footage is what a
/// test writes.
/// </summary>
public sealed class EventFootageTests : IAsyncDisposable
{
    private const long U = 1_000;
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    private readonly TempDirectory _directory = new();
    private readonly RecordedLog _log = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 14, 9, 0, 0, TimeSpan.Zero));
    private readonly FileSegmentStore _store;
    private readonly SegmentIndex _index;
    private readonly MediaCore _core;
    private readonly AppliedConfigurationFile _saved;
    private readonly PreviewStreams _previews;
    private readonly MediaControl _control;

    public EventFootageTests()
    {
        string root = Path.Combine(_directory.Path, "recordings");
        _store = new FileSegmentStore(root);
        _index = SegmentIndex.OpenOrRebuild(Path.Combine(_directory.Path, SegmentIndex.FileName), _store, _time, out _, fill: false, verify: false);
        _core = new MediaCore(root, CoreConfiguration.Empty, _store, new RecordedLogFactory(_log), _time, static () => 0, new MediaCoreOptions { Sessions = Silent, Index = _index });
        _saved = new AppliedConfigurationFile(Path.Combine(_directory.Path, AppliedConfigurationFile.FileName), new SecretBox(new byte[32], SecretPurposes.AppliedConfiguration));
        _previews = new PreviewStreams(_core.Services, _time, _log);
        _control = new MediaControl(_core, _saved, _previews, static () => null, _log, _time, ServeStart.Clean);
        _core.Start();
        Assert.True(SpinWait.SpinUntil(() => _index.IsComplete, Soon), "the index was never reconciled");
    }

    public async ValueTask DisposeAsync()
    {
        await _previews.DisposeAsync();
        await _core.DisposeAsync();
        _index.Dispose();
        _directory.Dispose();
    }

    private string FootageFile => Path.Combine(_directory.Path, EventFootageFile.FileName);

    /// <summary>A camera that connects and sends nothing.</summary>
    private static RtspSessionRunner Silent(RtspStreamOptions options, RtspStreamCallbacks callbacks) => async cancellation =>
    {
        callbacks.Tracks(new RtspStreamTracks(VideoCodec.H264, null));
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
        return new RtspSessionEnd(RtspEndReason.Canceled, 0, "never reached");
    };

    /// <summary>
    /// "gate" keeps its regular footage <paramref name="totalDays"/> days and its event footage <paramref name="eventDays"/>;
    /// a space limit, when given, forces deletion by space.
    /// </summary>
    private static Wire.DesiredConfiguration Desired(int totalDays = 2, int? eventDays = 10, long? spaceLimitBytes = null, Wire.RetentionStrategy strategy = Wire.RetentionStrategy.Days)
    {
        // Event days are the days mode for both streams; none is off.
        var retention = new Wire.RetentionSettings { TotalDays = totalDays, EventMode = eventDays is null ? Wire.EventFootageMode.Off : Wire.EventFootageMode.Days };
        if (eventDays is { } days)
        {
            retention.EventHqDays = days;
            retention.EventLqDays = days;
        }

        var desired = new Wire.DesiredConfiguration
        {
            Version = 1,
            SegmentSeconds = 2,
            SpaceLimitPercent = 90,
            GlobalRetention = new Wire.RetentionSettings { TotalDays = totalDays },
            RetentionStrategy = strategy,
            Cameras =
            {
                new Wire.CameraSettings
                {
                    Id = "gate",
                    Retention = retention,
                    Streams = { new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = "rtsp://192.0.2.1/gate/main", SilenceSeconds = 20, Recorded = true } },
                },
            },
        };
        if (spaceLimitBytes is { } bytes)
        {
            desired.SpaceLimitBytes = bytes;
        }

        return desired;
    }

    private static Wire.CameraEventFootage Ranges(string camera, params (DateTimeOffset Start, DateTimeOffset End)[] ranges)
    {
        var footage = new Wire.CameraEventFootage { CameraId = camera };
        footage.StartUnixMs.AddRange(ranges.Select(range => range.Start.ToUnixTimeMilliseconds()));
        footage.EndUnixMs.AddRange(ranges.Select(range => range.End.ToUnixTimeMilliseconds()));
        return footage;
    }

    private static Wire.EventFootage Set(string digest, params Wire.CameraEventFootage[] cameras)
    {
        var set = new Wire.EventFootage { Digest = ByteString.CopyFromUtf8(digest) };
        set.Cameras.AddRange(cameras);
        return set;
    }

    /// <summary>A closed segment of ten thousand bytes that began <paramref name="daysAgo"/> days ago, a minute long, on disk and in the index.</summary>
    private SegmentId Recorded(double daysAgo, StreamRole role = StreamRole.Main)
    {
        var id = new SegmentId("gate", role, DateTimeOffset.FromUnixTimeMilliseconds(_time.GetUtcNow().AddDays(-daysAgo).ToUnixTimeMilliseconds()));
        using (ISegmentWriter writer = _store.Begin(id, new byte[10 * U]))
        {
            writer.Complete();
        }

        _index.Opened(id, 10 * U);
        _index.Grown(id, 10 * U, 60 * MediaTime.ClockRate, new KeyframeEntry(0, 1));
        _index.Closed(id);
        return id;
    }

    /// <summary>The executor as the host composes it, over this core.</summary>
    private RetentionExecutor ComposedExecutor()
    {
        var services = new ServiceCollection();
        services.AddSingleton(_core);
        services.AddSingleton(_store);
        services.AddSingleton(_index);
        services.AddSingleton<TimeProvider>(_time);
        services.AddSingleton<ILoggerFactory>(new RecordedLogFactory(_log));
        services.AddSingleton(new RetentionExecutorOptions { MinReserveBytes = 0, ReserveShare = 0 });
        services.AddSingleton<Func<string, VolumeFigures?>>(static _ => new VolumeFigures(100_000 * U, 50_000 * U));
        return MediaComposition.Retention(services.BuildServiceProvider());
    }

    private IEnumerable<SegmentId> OnDisk => _store.List().Select(segment => segment.Id);

    private string HeldDigest => _control.Status().EventFootageDigest.ToStringUtf8();

    [Fact]
    public async Task Under_the_days_strategy_a_counted_event_keeps_its_footage_in_both_streams_past_the_regular_days()
    {
        SegmentId eventMain = Recorded(4, StreamRole.Main);
        SegmentId eventSub = Recorded(4, StreamRole.Sub);
        SegmentId regular = Recorded(3, StreamRole.Main);
        SegmentId regularSub = Recorded(3, StreamRole.Sub);
        SegmentId fresh = Recorded(1);
        await _control.ApplyAsync(Desired(totalDays: 2, eventDays: 10));

        _control.SetEventFootage(Set("a", Ranges("gate", (eventMain.StartUtc.AddSeconds(10), eventMain.StartUtc.AddSeconds(20)))));
        RetentionReport report = await ComposedExecutor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(2, report.Deleted);
        Assert.Contains(eventMain, OnDisk);
        Assert.Contains(eventSub, OnDisk);
        Assert.DoesNotContain(regular, OnDisk);
        Assert.DoesNotContain(regularSub, OnDisk);
        Assert.Contains(fresh, OnDisk);
    }

    [Fact]
    public async Task Without_the_set_the_same_pass_deletes_the_footage_the_event_would_have_kept()
    {
        SegmentId eventMain = Recorded(4);
        Recorded(1);
        await _control.ApplyAsync(Desired(totalDays: 2, eventDays: 10));

        await ComposedExecutor().RunOnceAsync(CancellationToken.None);

        Assert.DoesNotContain(eventMain, OnDisk);
    }

    [Fact]
    public async Task Event_footage_older_than_the_event_days_ages_out_all_the_same()
    {
        SegmentId old = Recorded(12);
        await _control.ApplyAsync(Desired(totalDays: 2, eventDays: 10));

        _control.SetEventFootage(Set("a", Ranges("gate", (old.StartUtc, old.StartUtc.AddSeconds(30)))));
        await ComposedExecutor().RunOnceAsync(CancellationToken.None);

        Assert.DoesNotContain(old, OnDisk);
    }

    [Theory]
    [InlineData(Wire.CameraSharing.EqualTime)]
    [InlineData(Wire.CameraSharing.EqualSpace)]
    public async Task Under_the_space_strategy_regular_footage_goes_before_event_footage(Wire.CameraSharing sharing)
    {
        SegmentId eventFootage = Recorded(4);
        SegmentId[] regular = [Recorded(3), Recorded(2.5)];
        SegmentId newest = Recorded(1);
        Wire.DesiredConfiguration desired = Desired(totalDays: 30, eventDays: 30, spaceLimitBytes: 25 * U, strategy: Wire.RetentionStrategy.Space);
        desired.CameraSharing = sharing;
        await _control.ApplyAsync(desired);

        _control.SetEventFootage(Set("a", Ranges("gate", (eventFootage.StartUtc, eventFootage.StartUtc.AddSeconds(30)))));
        RetentionReport report = await ComposedExecutor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(2, report.Deleted);
        Assert.Contains(eventFootage, OnDisk);
        Assert.DoesNotContain(regular[0], OnDisk);
        Assert.DoesNotContain(regular[1], OnDisk);
        Assert.Contains(newest, OnDisk);
    }

    [Fact]
    public async Task Under_the_space_strategy_the_same_pass_without_the_set_deletes_the_oldest_footage()
    {
        SegmentId oldest = Recorded(4);
        Recorded(3);
        SegmentId younger = Recorded(2.5);
        Recorded(1);
        await _control.ApplyAsync(Desired(totalDays: 30, eventDays: null, spaceLimitBytes: 25 * U, strategy: Wire.RetentionStrategy.Space));

        await ComposedExecutor().RunOnceAsync(CancellationToken.None);

        Assert.DoesNotContain(oldest, OnDisk);
        Assert.Contains(younger, OnDisk);
    }

    /// <summary>The segment is a minute long; a range is given in milliseconds from its start. The wire's end is inclusive.</summary>
    [Theory]
    [InlineData(-30_000, 0, true)]
    [InlineData(-30_000, -1, false)]
    [InlineData(59_999, 90_000, true)]
    [InlineData(60_000, 90_000, false)]
    [InlineData(10_000, 10_000, true)]
    public async Task A_range_protects_a_segment_that_begins_on_its_last_instant_and_not_one_that_ends_where_it_begins(int fromMs, int toMs, bool protects)
    {
        SegmentId segment = Recorded(4);
        await _control.ApplyAsync(Desired(totalDays: 2, eventDays: 10));

        _control.SetEventFootage(Set("a", Ranges("gate", (segment.StartUtc.AddMilliseconds(fromMs), segment.StartUtc.AddMilliseconds(toMs)))));
        await ComposedExecutor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(protects, OnDisk.Contains(segment));
    }

    [Fact]
    public async Task An_open_range_protects_everything_from_its_start_on()
    {
        SegmentId before = Recorded(5);
        SegmentId from = Recorded(4);
        SegmentId later = Recorded(3);
        await _control.ApplyAsync(Desired(totalDays: 2, eventDays: 10));
        var open = new Wire.CameraEventFootage { CameraId = "gate", OpenFromUnixMs = from.StartUtc.AddSeconds(59).ToUnixTimeMilliseconds() };

        _control.SetEventFootage(Set("a", open));
        await ComposedExecutor().RunOnceAsync(CancellationToken.None);

        Assert.DoesNotContain(before, OnDisk);
        Assert.Contains(from, OnDisk);
        Assert.Contains(later, OnDisk);
        RecordedEvent held = Assert.Single(_core.EventFootage.Events);
        Assert.Equal(new RecordedEvent("gate", from.StartUtc.AddSeconds(59), null, true, TimeSpan.Zero, TimeSpan.Zero), held);
    }

    [Fact]
    public async Task A_set_sent_later_replaces_the_one_before_for_the_next_pass()
    {
        SegmentId first = Recorded(4);
        SegmentId second = Recorded(3);
        await _control.ApplyAsync(Desired(totalDays: 2, eventDays: 10));
        RetentionExecutor executor = ComposedExecutor();

        _control.SetEventFootage(Set("a", Ranges("gate", (first.StartUtc, first.StartUtc.AddSeconds(1)))));
        _control.SetEventFootage(Set("b", Ranges("gate", (second.StartUtc, second.StartUtc.AddSeconds(1)))));
        await executor.RunOnceAsync(CancellationToken.None);

        Assert.DoesNotContain(first, OnDisk);
        Assert.Contains(second, OnDisk);
        Assert.Equal("b", HeldDigest);
    }

    [Fact]
    public void The_status_reports_the_digest_of_the_set_held_and_an_empty_one_before_any()
    {
        Assert.True(_control.Status().EventFootageDigest.IsEmpty);

        _control.SetEventFootage(Set("digest-1", Ranges("gate", (_time.GetUtcNow().AddDays(-1), _time.GetUtcNow()))));

        Assert.Equal("digest-1", HeldDigest);
    }

    [Fact]
    public void Cameras_the_core_does_not_run_may_be_listed()
    {
        _control.SetEventFootage(Set("a", Ranges("removed-camera", (_time.GetUtcNow().AddDays(-1), _time.GetUtcNow()))));

        Assert.Equal("removed-camera", Assert.Single(_core.EventFootage.Events).CameraId);
    }

    public static TheoryData<string, Wire.EventFootage> Refusals()
    {
        DateTimeOffset at = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);
        var mismatched = new Wire.CameraEventFootage { CameraId = "gate", StartUnixMs = { at.ToUnixTimeMilliseconds(), at.ToUnixTimeMilliseconds() }, EndUnixMs = { at.ToUnixTimeMilliseconds() } };
        var noTime = new Wire.CameraEventFootage { CameraId = "gate", StartUnixMs = { long.MinValue }, EndUnixMs = { 0 } };
        var openNoTime = new Wire.CameraEventFootage { CameraId = "gate", OpenFromUnixMs = long.MaxValue };
        var tooMany = new Wire.CameraEventFootage { CameraId = "gate", OpenFromUnixMs = at.ToUnixTimeMilliseconds() };
        tooMany.StartUnixMs.AddRange(Enumerable.Repeat(at.ToUnixTimeMilliseconds(), 100_000));
        tooMany.EndUnixMs.AddRange(Enumerable.Repeat(at.ToUnixTimeMilliseconds(), 100_000));
        return new TheoryData<string, Wire.EventFootage>
        {
            { "an empty camera id", Set("x", Ranges(string.Empty, (at, at))) },
            { "a camera id in capitals", Set("x", Ranges("Gate", (at, at))) },
            { "a camera id that leaves its directory", Set("x", Ranges("../escape", (at, at))) },
            { "a camera twice", Set("x", Ranges("gate", (at, at)), Ranges("gate", (at.AddHours(1), at.AddHours(1)))) },
            { "starts and ends that do not pair", Set("x", mismatched) },
            { "an end before its start", Set("x", Ranges("gate", (at, at.AddMilliseconds(-1)))) },
            { "a time that is no time", Set("x", noTime) },
            { "an open start that is no time", Set("x", openNoTime) },
            { "more than 100,000 ranges, the open one counted", Set("x", tooMany) },
        };
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public void A_set_that_cannot_be_used_is_refused_whole_and_the_set_before_stays(string what, Wire.EventFootage refused)
    {
        _ = what;
        _control.SetEventFootage(Set("kept", Ranges("gate", (_time.GetUtcNow().AddDays(-1), _time.GetUtcNow()))));
        EventFootageSet before = _core.EventFootage;

        ArgumentException error = Assert.Throws<ArgumentException>(() => _control.SetEventFootage(refused));

        Assert.False(string.IsNullOrWhiteSpace(error.Message));
        Assert.Same(before, _core.EventFootage);
        Assert.Equal("kept", HeldDigest);
        Assert.Equal("kept", System.Text.Encoding.UTF8.GetString(new EventFootageFile(FootageFile).Load(out _).Digest));
    }

    [Fact]
    public void Exactly_100000_ranges_are_taken()
    {
        DateTimeOffset at = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);
        var camera = new Wire.CameraEventFootage { CameraId = "gate", OpenFromUnixMs = at.ToUnixTimeMilliseconds() };
        camera.StartUnixMs.AddRange(Enumerable.Repeat(at.ToUnixTimeMilliseconds(), 99_999));
        camera.EndUnixMs.AddRange(Enumerable.Repeat(at.ToUnixTimeMilliseconds(), 99_999));

        _control.SetEventFootage(Set("full", camera));

        Assert.Equal(100_000, _core.EventFootage.Events.Count);
    }

    [Fact]
    public async Task A_core_started_again_from_the_same_directory_holds_the_set_and_reports_its_digest()
    {
        DateTimeOffset start = new(2026, 10, 12, 8, 30, 0, TimeSpan.Zero);
        Wire.CameraEventFootage gate = Ranges("gate", (start, start.AddMinutes(5)), (start.AddHours(1), start.AddHours(1)));
        gate.OpenFromUnixMs = start.AddHours(2).ToUnixTimeMilliseconds();
        _control.SetEventFootage(Set("saved", gate, Ranges("yard", (start, start.AddSeconds(1)))));

        EventFootageSet loaded = EventFootageFile.Beside(_saved).Load(out bool unreadable);
        await using var restarted = new MediaCore(Path.Combine(_directory.Path, "recordings"), CoreConfiguration.Empty, _store, new RecordedLogFactory(_log), _time, static () => 0, new MediaCoreOptions { Sessions = Silent, StartEventFootage = loaded });
        await using var previews = new PreviewStreams(restarted.Services, _time, _log);
        var control = new MediaControl(restarted, _saved, previews, static () => null, _log, _time, ServeStart.Clean);

        Assert.False(unreadable);
        Assert.Equal("saved", control.Status().EventFootageDigest.ToStringUtf8());
        Assert.Equal(_core.EventFootage.Events, restarted.EventFootage.Events);
        Assert.Contains(new RecordedEvent("gate", start, start.AddMinutes(5), true, TimeSpan.Zero, TimeSpan.Zero), restarted.EventFootage.Events);
        Assert.Contains(new RecordedEvent("gate", start.AddHours(2), null, true, TimeSpan.Zero, TimeSpan.Zero), restarted.EventFootage.Events);
    }

    [Fact]
    public async Task A_range_that_leaves_the_set_keeps_an_events_only_cameras_footage_for_one_hold_window_more()
    {
        // The gate is in Events only with a ten-minute hold, the yard records Always. A set that comes empty, as one sent just after the
        // control plane started might, is followed by the cut only once a hold window has passed without the ranges.
        static CoreCamera Camera(string id, CameraRetention retention) =>
            new(id, null, null, [new CoreStream(StreamRole.Main, new Uri($"rtsp://192.0.2.1/{id}"), TimeSpan.FromSeconds(20), true)], retention);
        CoreConfiguration configuration = CoreConfiguration.Empty with
        {
            Version = 1,
            Cameras = [Camera("gate", CoreConfiguration.DefaultRetention with { EventsOnlyHold = TimeSpan.FromMinutes(10) }), Camera("yard", CoreConfiguration.DefaultRetention)],
        };
        await using var core = new MediaCore(Path.Combine(_directory.Path, "held"), configuration, _store, new RecordedLogFactory(_log), _time, static () => 0, new MediaCoreOptions { Sessions = Silent });
        DateTimeOffset at = _time.GetUtcNow().AddHours(-1);
        EventFootageSet full = WireMapping.ToCore(Set("full", Ranges("gate", (at, at.AddMinutes(1))), Ranges("yard", (at, at.AddMinutes(1)))), out _)!;
        core.HoldEventFootage(full);

        core.HoldEventFootage(EventFootageSet.None);
        IReadOnlyList<RecordedEvent> soon = core.RetainedEvents();
        _time.Advance(TimeSpan.FromMinutes(10));
        IReadOnlyList<RecordedEvent> later = core.RetainedEvents();

        Assert.Equal(["gate"], soon.Select(e => e.CameraId));
        Assert.Empty(later);
    }

    [Fact]
    public async Task The_ranges_that_left_the_set_are_saved_with_it_and_a_restart_inside_their_window_keeps_them()
    {
        static CoreCamera Camera(string id) =>
            new(id, null, null, [new CoreStream(StreamRole.Main, new Uri($"rtsp://192.0.2.1/{id}"), TimeSpan.FromSeconds(20), true)], CoreConfiguration.DefaultRetention with { EventsOnlyHold = TimeSpan.FromMinutes(10) });
        CoreConfiguration configuration = CoreConfiguration.Empty with { Version = 1, Cameras = [Camera("gate")] };
        DateTimeOffset at = _time.GetUtcNow().AddHours(-1);
        await using (var core = new MediaCore(Path.Combine(_directory.Path, "first"), configuration, _store, new RecordedLogFactory(_log), _time, static () => 0, new MediaCoreOptions { Sessions = Silent }))
        {
            core.HoldEventFootage(WireMapping.ToCore(Set("full", Ranges("gate", (at, at.AddMinutes(1)))), out _)!);
            core.HoldEventFootage(EventFootageSet.None);
            new EventFootageFile(FootageFile).Save(core.EventFootage, core.DroppedEventFootage());
        }

        EventFootageSet loaded = new EventFootageFile(FootageFile).Load(out bool unreadable, out IReadOnlyList<DroppedRange> dropped);
        _time.Advance(TimeSpan.FromMinutes(5));
        await using var restarted = new MediaCore(Path.Combine(_directory.Path, "second"), configuration, _store, new RecordedLogFactory(_log), _time, static () => 0,
            new MediaCoreOptions { Sessions = Silent, StartEventFootage = loaded, StartDroppedEventFootage = dropped });

        Assert.False(unreadable);
        Assert.Equal([new RecordedEvent("gate", at, at.AddMinutes(1), true, TimeSpan.Zero, TimeSpan.Zero)], restarted.RetainedEvents());
        _time.Advance(TimeSpan.FromMinutes(5));
        Assert.Empty(restarted.RetainedEvents());
    }

    [Fact]
    public async Task A_core_that_started_without_a_saved_set_knows_the_kept_events_only_once_one_is_sent()
    {
        // Events only cuts nothing at its hold window until then (RetentionMarks.EventsKnown).
        await using var core = new MediaCore(Path.Combine(_directory.Path, "recordings"), CoreConfiguration.Empty, _store, new RecordedLogFactory(_log), _time, static () => 0, new MediaCoreOptions { Sessions = Silent, StartEventFootageKnown = false });

        Assert.False(core.EventFootageKnown);
        core.HoldEventFootage(EventFootageSet.None);
        Assert.True(core.EventFootageKnown);
        Assert.True(_core.EventFootageKnown);
    }

    [Fact]
    public void A_file_without_an_open_range_field_loads_its_ranges()
    {
        File.WriteAllText(FootageFile, "{\"Format\":1,\"Digest\":\"YQ==\",\"Cameras\":[{\"CameraId\":\"gate\",\"StartsMs\":[1],\"EndsMs\":[2]}]}");

        EventFootageSet loaded = new EventFootageFile(FootageFile).Load(out bool unreadable);

        Assert.False(unreadable);
        Assert.Equal("a", System.Text.Encoding.UTF8.GetString(loaded.Digest));
        Assert.Equal(new RecordedEvent("gate", DateTimeOffset.FromUnixTimeMilliseconds(1), DateTimeOffset.FromUnixTimeMilliseconds(2), true, TimeSpan.Zero, TimeSpan.Zero), Assert.Single(loaded.Events));
    }

    [Fact]
    public void No_file_is_no_set_and_not_unreadable()
    {
        EventFootageSet loaded = new EventFootageFile(FootageFile).Load(out bool unreadable);

        Assert.False(unreadable);
        Assert.Same(EventFootageSet.None, loaded);
        Assert.True(loaded.Digest.IsEmpty);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{\"Format\":1,\"Digest\":\"YQ==\",\"Cameras\":[{\"CameraId\":\"gate\",\"StartsMs\":[1],\"EndsMs\":[]}]}")]
    [InlineData("{\"Format\":1,\"Digest\":\"YQ==\",\"Cameras\":[{\"CameraId\":\"Gate\",\"StartsMs\":[1],\"EndsMs\":[2]}]}")]
    [InlineData("{\"Format\":1,\"Digest\":\"YQ==\",\"Cameras\":[{\"CameraId\":null,\"StartsMs\":[1],\"EndsMs\":[2],\"OpenFromMs\":null}]}")]
    [InlineData("{\"Format\":1,\"Digest\":\"YQ==\",\"Cameras\":[{\"CameraId\":\"gate\",\"StartsMs\":null,\"EndsMs\":[2],\"OpenFromMs\":5}]}")]
    [InlineData("{\"Format\":1,\"Digest\":\"YQ==\",\"Cameras\":[{\"CameraId\":\"gate\",\"StartsMs\":[3],\"EndsMs\":[2],\"OpenFromMs\":null}]}")]
    [InlineData("{\"Format\":1,\"Digest\":\"YQ==\",\"Cameras\":[null]}")]
    [InlineData("{\"Format\":99,\"Digest\":\"YQ==\",\"Cameras\":[]}")]
    [InlineData("{\"Format\":1,\"Digest\":\"YQ==\"")]
    public void A_file_that_does_not_read_is_treated_as_absent(string content)
    {
        File.WriteAllText(FootageFile, content);

        EventFootageSet loaded = new EventFootageFile(FootageFile).Load(out bool unreadable);

        Assert.True(unreadable);
        Assert.Same(EventFootageSet.None, loaded);
    }

    [Fact]
    public void A_save_that_fails_leaves_the_set_held_and_is_logged()
    {
        Directory.CreateDirectory(FootageFile);

        _control.SetEventFootage(Set("unsaved", Ranges("gate", (_time.GetUtcNow().AddDays(-1), _time.GetUtcNow()))));

        Assert.Equal("unsaved", HeldDigest);
        Assert.Single(_core.EventFootage.Events);
        Assert.Contains(_log.At(LogLevel.Error), line => line.Message.Contains(EventFootageFile.FileName, StringComparison.Ordinal) && line.Error is not null);
    }

    [Fact]
    public void Alert_ranges_are_read_as_counted_events_and_a_set_whose_alert_ends_do_not_pair_is_refused()
    {
        var camera = new Wire.CameraEventFootage { CameraId = "gate", StartUnixMs = { 1_000 }, EndUnixMs = { 9_000 }, AlertStartUnixMs = { 2_000 }, AlertEndUnixMs = { 3_000 }, AlertOpenFromUnixMs = 8_000 };
        var footage = new Wire.EventFootage { Cameras = { camera } };

        EventFootageSet set = WireMapping.ToCore(footage, out string? problem)!;

        Assert.Null(problem);
        Assert.Equal(
            [(1_000L, (long?)9_000L), (2_000L, 3_000L), (8_000L, null)],
            set.Events.Select(e => (e.StartUtc.ToUnixTimeMilliseconds(), e.EndUtc?.ToUnixTimeMilliseconds())));
        Assert.All(set.Events, e => Assert.True(e.Counted));

        camera.AlertEndUnixMs.Clear();
        Assert.Null(WireMapping.ToCore(footage, out problem));
        Assert.NotNull(problem);
    }
}
