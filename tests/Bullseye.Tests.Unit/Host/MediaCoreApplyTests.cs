using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Mp4;
using Bullseye.Media.Recording;
using Bullseye.Media.Retention;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using Bullseye.Tools.GapCheck;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// The media core handed a new configuration while it runs. No sockets: stand-in cameras
/// (<see cref="StandInCameras"/>) deliver two groups of pictures per session and more when a test asks.
/// A group of pictures is a keyframe and a delta frame, 80 ms long.
/// </summary>
public sealed class MediaCoreApplyTests : IDisposable
{
    /// <summary>Made up, like every login here.</summary>
    private const string Secret = "s3cret-pass";

    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    private readonly RecordedLog _log = new();
    private readonly InMemorySegmentStore _store = new();
    private readonly StandInCameras _cameras = new();

    public void Dispose() => _cameras.Dispose();

    private static CoreStream Stream(string camera, StreamRole role, string path, TimeSpan? silence = null, bool recorded = true, ulong generation = 0) =>
        new(role, new Uri($"rtsp://192.0.2.1/{camera}/{path}"), silence ?? TimeSpan.FromSeconds(20), recorded) { RestartGeneration = generation };

    private static CoreCamera Camera(
        string id,
        string mainPath = "main",
        string? password = null,
        bool withSub = false,
        TimeSpan? mainSilence = null,
        bool recorded = true,
        CameraRetention? retention = null,
        ulong mainGeneration = 0)
    {
        var streams = new List<CoreStream> { Stream(id, StreamRole.Main, mainPath, mainSilence, recorded, mainGeneration) };
        if (withSub)
        {
            streams.Add(Stream(id, StreamRole.Sub, "sub", recorded: recorded));
        }

        return new CoreCamera(id, password is null ? null : "viewer", password, streams, retention ?? CoreConfiguration.DefaultRetention);
    }

    private static CoreConfiguration Config(long version, params CoreCamera[] cameras) => new(
        version,
        TimeSpan.FromSeconds(60),
        HostConfiguration.DefaultGopCacheBytes,
        WriteQueueBudgetBytes: null,
        WriteQueuePriority.ProtectLowQuality,
        SpaceLimitPercent: 90,
        SpaceLimitBytes: null,
        CoreConfiguration.DefaultRetention,
        cameras);

    private MediaCoreOptions Options(TimeSpan? receiverStop = null, TimeSpan? budget = null) => new()
    {
        ReceiverStopTimeout = receiverStop ?? TimeSpan.FromSeconds(2),
        WriterStopTimeout = TimeSpan.FromSeconds(2),
        StopBudget = budget ?? TimeSpan.FromSeconds(8),
        Sessions = _cameras.Sessions,
    };

    private MediaCore NewCore(CoreConfiguration configuration, ISegmentStore? store = null, MediaCoreOptions? options = null, string volumeRoot = "volume", ILoggerFactory? loggers = null) => new(
        volumeRoot,
        configuration,
        store ?? _store,
        loggers ?? new RecordedLogFactory(_log),
        TimeProvider.System,
        static () => 64L * 1024 * 1024,
        options ?? Options());

    private MediaCore StartedCore(params CoreCamera[] cameras) => Started(NewCore(Config(1, cameras)));

    private MediaCore Started(MediaCore core, int? sessions = null)
    {
        core.Start();
        UntilSessions(sessions ?? core.Streams.Count);
        return core;
    }

    /// <summary>Longer than any test: a wait of the core that is given this never ends by its clock, only by what the test does.</summary>
    private static readonly TimeSpan Minutes = TimeSpan.FromMinutes(10);

    /// <summary>A core whose waits for receivers never run out, for tests that hold a camera and let it go themselves.</summary>
    private MediaCoreOptions Patient() => Options(receiverStop: Minutes, budget: Minutes);

    /// <summary>Returns once the core's worker has nothing left to do, so everything it says about an apply has been said.</summary>
    private static async Task IdleAsync(MediaCore core) => await core.RetryAsync("nobody").WaitAsync(Soon);

    private double SecondsWaitedFor(string stream) =>
        (double)Assert.Single(_log.At(LogLevel.Error), line => line.Message.Contains($"{stream} did not stop", StringComparison.Ordinal)).Properties["Seconds"]!;

    private static void Until(Func<bool> condition, string what) => Assert.True(SpinWait.SpinUntil(condition, Soon), what);

    private void UntilSessions(int total) => Until(() => _cameras.Total >= total, $"fewer than {total} sessions began");

    private static StreamPipeline Pipeline(MediaCore core, string camera, StreamRole role = StreamRole.Main) =>
        core.Streams.Single(stream => stream.CameraId == camera && stream.Role == role);

    private static string[] Ids(MediaCore core) => [.. core.Streams.Select(stream => $"{stream.CameraId}/{stream.StreamName}")];

    /// <summary>Returns once the writing thread has done everything that was queued before the call.</summary>
    private static async Task WrittenAsync(MediaCore core)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(core.Writer.Post(() => done.TrySetResult()));
        await done.Task.WaitAsync(Soon);
    }

    /// <summary>What an apply did to the streams, without the version it left in effect.</summary>
    private static ApplyResult Counts(ApplyResult result) => result with { Version = 0 };

    private static long Dropped(StreamPipeline stream) => stream.Recorder.Counters.FramesDropped + stream.Feed.FramesDropped;

    /// <summary>Nothing that was logged, as text or as a property, holds one of the made-up logins.</summary>
    private void AssertNoLoginInTheLog(params string[] secrets)
    {
        foreach (LoggedLine line in _log.Lines)
        {
            string everything = line.Message + " " + string.Join(" ", line.Properties.Values) + " " + line.Error;
            foreach (string secret in secrets)
            {
                Assert.DoesNotContain(secret, everything, StringComparison.Ordinal);
            }
        }
    }

    // ---- what starts, stops and restarts ----

    [Fact]
    public async Task The_apply_that_turns_a_cameras_hold_on_records_when_it_became_events_only_and_restarts_nothing()
    {
        await using MediaCore core = StartedCore(Camera("gate"));
        DateTimeOffset before = DateTimeOffset.UtcNow;

        ApplyResult result = await core.ApplyAsync(Config(2, Camera("gate", retention: CoreConfiguration.DefaultRetention with { EventsOnlyHold = TimeSpan.FromMinutes(10) })));

        Assert.Equal(new ApplyResult(Started: 0, Stopped: 0, Restarted: 0), Counts(result));
        DateTimeOffset since = Assert.NotNull(core.Configuration.Cameras[0].Retention.EventsOnlySince);
        Assert.InRange(since, before, DateTimeOffset.UtcNow);
        Assert.True(await core.StopAsync().WaitAsync(Soon));
    }

    [Fact]
    public async Task A_camera_added_while_running_starts_and_the_others_keep_their_sessions()
    {
        await using MediaCore core = StartedCore(Camera("gate"));

        ApplyResult result = await core.ApplyAsync(Config(2, Camera("gate"), Camera("yard")));
        UntilSessions(2);

        Assert.Equal(new ApplyResult(Started: 1, Stopped: 0, Restarted: 0), Counts(result));
        Assert.Equal(["gate", "yard"], core.Streams.Select(stream => stream.CameraId));
        Assert.Equal(1, _cameras.Began("gate/main"));
        Assert.Equal(2, core.Configuration.Version);

        Assert.True(await core.StopAsync().WaitAsync(Soon));
        Assert.Equal(["gate", "yard"], _store.Segments.Select(segment => segment.Id.CameraId).Order());
        Assert.All(_store.Segments, segment => Assert.True(segment.Completed));
        Assert.Empty(_log.At(LogLevel.Error));
    }

    [Fact]
    public async Task A_removed_camera_stops_its_segment_is_completed_and_the_other_goes_on()
    {
        await using MediaCore core = StartedCore(Camera("gate"), Camera("yard"));
        StreamPipeline yard = Pipeline(core, "yard");

        ApplyResult result = await core.ApplyAsync(Config(2, Camera("gate")));

        // Before any stop of the core: the removal itself completed the segment.
        Assert.Equal(new ApplyResult(Started: 0, Stopped: 1, Restarted: 0), Counts(result));
        Assert.Equal(["gate"], core.Streams.Select(stream => stream.CameraId));
        Assert.Equal(StreamState.Stopped, yard.State);
        Assert.Equal(1, _cameras.Began("gate/main"));
        Assert.Contains(_store.Segments, segment => segment.Id.CameraId == "yard" && segment.Completed && segment.Fragments == 2);
        Assert.Contains(_store.Segments, segment => segment.Id.CameraId == "gate" && !segment.Completed);

        Assert.True(await core.StopAsync().WaitAsync(Soon));
        Assert.Empty(_log.At(LogLevel.Error));
    }

    [Fact]
    public async Task A_changed_address_restarts_that_stream_only()
    {
        await using MediaCore core = StartedCore(Camera("gate", withSub: true), Camera("yard"));

        ApplyResult result = await core.ApplyAsync(Config(2, Camera("gate", mainPath: "other", withSub: true), Camera("yard")));
        UntilSessions(4);

        Assert.Equal(new ApplyResult(Started: 0, Stopped: 0, Restarted: 1), Counts(result));
        Assert.Equal(2, _cameras.Began("gate/main"));
        Assert.Equal(1, _cameras.Began("gate/sub"));
        Assert.Equal(1, _cameras.Began("yard/main"));
        Assert.Equal(3, core.Streams.Count);
        Assert.Equal("rtsp://192.0.2.1/gate/other", _cameras.Last("gate/main").Options.Address.OriginalString);
    }

    [Fact]
    public async Task A_changed_password_restarts_every_stream_of_that_camera_and_no_other()
    {
        await using MediaCore core = StartedCore(Camera("gate", password: "one", withSub: true), Camera("yard"));

        ApplyResult result = await core.ApplyAsync(Config(2, Camera("gate", password: "two", withSub: true), Camera("yard")));
        UntilSessions(5);

        Assert.Equal(new ApplyResult(Started: 0, Stopped: 0, Restarted: 2), Counts(result));
        Assert.Equal(1, _cameras.Began("yard/main"));
        Assert.Equal("two", _cameras.Last("gate/main").Options.Password);
        Assert.Equal("two", _cameras.Last("gate/sub").Options.Password);
    }

    [Fact]
    public async Task A_stream_added_to_a_camera_starts_alone_and_one_taken_away_stops_alone()
    {
        await using MediaCore core = StartedCore(Camera("gate"), Camera("yard"));

        ApplyResult added = await core.ApplyAsync(Config(2, Camera("gate", withSub: true), Camera("yard")));
        UntilSessions(3);
        StandInSession sub = _cameras.Last("gate/sub");
        ApplyResult removed = await core.ApplyAsync(Config(3, Camera("gate"), Camera("yard")));

        Assert.Equal(new ApplyResult(Started: 1, Stopped: 0, Restarted: 0), Counts(added));
        Assert.Equal(new ApplyResult(Started: 0, Stopped: 1, Restarted: 0), Counts(removed));
        Assert.True(sub.Ended);
        Assert.Equal(["gate/main", "yard/main"], Ids(core));
        Assert.Equal(1, _cameras.Began("gate/main"));
        Assert.Equal(1, _cameras.Began("yard/main"));
        Assert.False(_cameras.Last("gate/main").ToldToStop);
    }

    [Fact]
    public async Task A_stream_that_is_not_recorded_is_received_and_writes_nothing()
    {
        await using MediaCore core = StartedCore(Camera("gate", recorded: false));

        Assert.Equal(4, core.Streams[0].FramesReceived);
        Assert.False(core.Streams[0].Recorded);
        Assert.True(core.Streams[0].Cache.Bytes > 0);
        Assert.True(await core.StopAsync().WaitAsync(Soon));
        Assert.Empty(_store.Segments);
    }

    // ---- (a) a change to one camera does not reach another ----

    [Fact]
    public async Task A_session_whose_camera_starts_sending_another_codec_is_ended_and_connected_again_and_recording_resumes()
    {
        await using MediaCore core = Started(NewCore(Config(1, Camera("gate"))));
        StreamPipeline gate = Pipeline(core, "gate");
        StandInSession first = _cameras.Last("gate/main");

        // The camera is set to H.265 in its own web page and keeps the connection: the session goes on, with frames the recorder cannot write.
        _cameras.Names("gate", Bullseye.Media.Domain.VideoCodec.H265);
        first.Deliver(groups: 5, Bullseye.Media.Domain.VideoCodec.H265);
        Until(() => _cameras.Began("gate/main") >= 2, "the recorder did not ask for a new session");
        StandInSession second = _cameras.Last("gate/main");
        second.Deliver(groups: 6);
        Until(() => gate.FramesReceived > 20, "the new session did not deliver");
        await WrittenAsync(core);

        Assert.Equal(2, _cameras.Began("gate/main"));
        Assert.Same(gate, Pipeline(core, "gate"));
        Assert.Contains(_log.At(LogLevel.Warning), line => line.Message.Contains("A new session is asked for", StringComparison.Ordinal));
        StoredSegment last = _store.Segments[^1];
        Assert.True(last.Fragments > 0, "nothing was recorded after the new session began");
        Assert.True(gate.Recorder.Counters.FramesWritten >= 8);
    }

    [Fact]
    public async Task The_recorder_asking_for_a_new_session_never_has_the_writing_thread_run_the_sessions_teardown()
    {
        await using MediaCore core = Started(NewCore(Config(1, Camera("gate"))));
        StandInSession first = _cameras.Last("gate/main");

        _cameras.Names("gate", Bullseye.Media.Domain.VideoCodec.H265);
        first.Deliver(groups: 5, Bullseye.Media.Domain.VideoCodec.H265);
        Until(() => first.StopHeardOn is not null, "the session was not told to stop");

        Assert.DoesNotContain("volume-writer", first.StopHeardOn, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_raised_restart_generation_restarts_that_stream_alone_and_the_same_one_pushed_again_does_not()
    {
        await using MediaCore core = Started(NewCore(Config(1, Camera("gate"), Camera("yard"))));
        StreamPipeline yard = Pipeline(core, "yard");

        ApplyResult restart = await core.ApplyAsync(Config(2, Camera("gate", mainGeneration: 1), Camera("yard")));
        ApplyResult again = await core.ApplyAsync(Config(3, Camera("gate", mainGeneration: 1), Camera("yard")));

        Assert.Equal(new ApplyResult(0, 0, Restarted: 1), Counts(restart));
        Assert.Equal(new ApplyResult(0, 0, 0), Counts(again));
        Assert.Equal(2, _cameras.Began("gate/main"));
        Assert.Equal(1, _cameras.Began("yard/main"));
        Assert.Same(yard, Pipeline(core, "yard"));
    }

    [Fact]
    public void A_stream_is_read_from_the_wire_with_its_restart_generation_and_without_one_it_is_zero()
    {
        var with = new Bullseye.Contracts.Media.StreamSettings { Role = Bullseye.Contracts.Media.StreamRole.Main, Address = "rtsp://192.0.2.1/a", RestartGeneration = 7 };
        var without = new Bullseye.Contracts.Media.StreamSettings { Role = Bullseye.Contracts.Media.StreamRole.Main, Address = "rtsp://192.0.2.1/a" };

        Assert.Equal(7UL, WireMapping.Streams([with], out _)![0].RestartGeneration);
        Assert.Equal(0UL, WireMapping.Streams([without], out _)![0].RestartGeneration);
    }

    [Fact]
    public async Task Changing_one_camera_leaves_the_other_connected_with_its_segment_open_and_no_frame_lost()
    {
        // Segments of an hour: however many frames the yard camera gets to send, none of them reaches a cut by length.
        static CoreConfiguration Hour(CoreConfiguration configuration) => configuration with { SegmentLength = TimeSpan.FromHours(1) };
        await using MediaCore core = Started(NewCore(Hour(Config(1, Camera("gate"), Camera("yard")))));
        StreamPipeline yard = Pipeline(core, "yard");
        StandInSession session = _cameras.Last("yard/main");
        using var enough = new CancellationTokenSource();
        Task delivering = Task.Run(async () =>
        {
            // The yard camera goes on sending while the gate camera is changed three times.
            while (!enough.IsCancellationRequested)
            {
                session.Deliver(groups: 1);
                await Task.Delay(1);
            }
        });

        long before = yard.FramesReceived;
        ApplyResult address = await core.ApplyAsync(Hour(Config(2, Camera("gate", mainPath: "other"), Camera("yard"))));
        ApplyResult login = await core.ApplyAsync(Hour(Config(3, Camera("gate", mainPath: "other", password: Secret), Camera("yard"))));
        ApplyResult removal = await core.ApplyAsync(Hour(Config(4, Camera("yard"))));
        Until(() => yard.FramesReceived > before + 20, "the yard camera stopped delivering");
        await enough.CancelAsync();
        await delivering;
        await WrittenAsync(core);

        Assert.Equal(new ApplyResult(0, 0, Restarted: 1), Counts(address));
        Assert.Equal(new ApplyResult(0, 0, Restarted: 1), Counts(login));
        Assert.Equal(new ApplyResult(0, Stopped: 1, 0), Counts(removal));
        Assert.Same(yard, Pipeline(core, "yard"));
        Assert.Equal(1, _cameras.Began("yard/main"));
        Assert.False(session.ToldToStop);
        Assert.Equal(StreamState.Receiving, yard.State);
        Assert.Equal(0, yard.Reconnects);

        // One segment, still open, and every frame received is in it but the group the recorder still holds.
        StoredSegment segment = Assert.Single(_store.Segments, stored => stored.Id.CameraId == "yard");
        Assert.False(segment.Completed);
        RecorderCounters counters = yard.Recorder.Counters;
        Assert.Equal(0, Dropped(yard));
        Assert.Equal(0, counters.SegmentsCompleted);
        Assert.Equal(yard.FramesReceived - 2, counters.FramesWritten);
        Assert.Equal((yard.FramesReceived / 2) - 1, segment.Fragments);
    }

    [Fact]
    public async Task While_one_camera_takes_its_time_to_stop_the_other_goes_on_being_written()
    {
        _cameras.Behave("gate", StandInBehaviour.HeldUntilReleased);
        await using MediaCore core = Started(NewCore(Config(1, Camera("gate"), Camera("yard")), options: Patient()));
        StreamPipeline yard = Pipeline(core, "yard");
        StandInSession gate = _cameras.Last("gate/main");
        await WrittenAsync(core);
        long before = yard.Recorder.Counters.FramesWritten;

        Task<ApplyResult> applying = core.ApplyAsync(Config(2, Camera("yard")));
        Until(() => gate.ToldToStop, "the gate camera was never told to stop");
        _cameras.Last("yard/main").Deliver(groups: 3);
        await WrittenAsync(core);

        // The apply waits for the gate camera, which the test has not let go, and the yard camera's frames are on disk all the same.
        Assert.False(applying.IsCompleted);
        Assert.Equal(before + 6, yard.Recorder.Counters.FramesWritten);
        gate.Release();
        Assert.Equal(new ApplyResult(0, Stopped: 1, 0), Counts(await applying.WaitAsync(Soon)));
        Assert.Equal(0, Dropped(yard));
        Assert.Empty(_log.At(LogLevel.Error));
    }

    [Fact]
    public async Task While_a_camera_is_connected_to_again_the_other_is_written_inside_every_such_apply()
    {
        static CoreConfiguration Hour(CoreConfiguration configuration) => configuration with { SegmentLength = TimeSpan.FromHours(1) };
        _cameras.Behave("gate", StandInBehaviour.HeldUntilReleased);
        await using MediaCore core = Started(NewCore(Hour(Config(1, Camera("gate"), Camera("yard"))), options: Patient()));
        StreamPipeline yard = Pipeline(core, "yard");
        StandInSession session = _cameras.Last("yard/main");
        CoreConfiguration[] changes =
        [
            Hour(Config(2, Camera("gate", mainPath: "one"), Camera("yard"))),
            Hour(Config(3, Camera("gate", mainPath: "one", password: Secret), Camera("yard"))),
            Hour(Config(4, Camera("gate", mainPath: "two", password: Secret), Camera("yard"))),
        ];

        for (int i = 0; i < changes.Length; i++)
        {
            StandInSession gate = _cameras.Last("gate/main");
            await WrittenAsync(core);
            long before = yard.Recorder.Counters.FramesWritten;

            // The gate camera does not let go until the test says so; the apply waits for it, and the yard camera is written meanwhile.
            Task<ApplyResult> applying = core.ApplyAsync(changes[i]);
            Until(() => gate.ToldToStop, "the gate camera was never told to stop");
            session.Deliver(groups: 3);
            await WrittenAsync(core);
            long inside = yard.Recorder.Counters.FramesWritten;

            Assert.False(applying.IsCompleted, $"apply {i} did not wait for the gate camera");
            Assert.Equal(before + 6, inside);
            gate.Release();
            Assert.Equal(1, (await applying.WaitAsync(Soon)).Restarted);
            Until(() => _cameras.Began("gate/main") == i + 2, "the gate camera did not come back");
        }

        Assert.Same(yard, Pipeline(core, "yard"));
        Assert.Equal(1, _cameras.Began("yard/main"));
        Assert.False(session.ToldToStop);
        Assert.Equal(StreamState.Receiving, yard.State);
        Assert.Equal(0, yard.Reconnects);
        Assert.Equal(0, Dropped(yard));
        await WrittenAsync(core);
        StoredSegment segment = Assert.Single(_store.Segments, stored => stored.Id.CameraId == "yard");
        Assert.False(segment.Completed);
        Assert.Equal(0, yard.Recorder.Counters.SegmentsCompleted);
        Assert.Equal(yard.FramesReceived - 2, yard.Recorder.Counters.FramesWritten);
        _cameras.Last("gate/main").Release();
    }

    // ---- (b) what applies without a new session ----

    [Fact]
    public void A_stream_is_read_from_the_wire_with_its_timestamps_setting_and_without_one_it_is_auto()
    {
        Bullseye.Contracts.Media.StreamSettings Of(Bullseye.Contracts.Media.TimestampPolicy? policy)
        {
            var stream = new Bullseye.Contracts.Media.StreamSettings { Role = Bullseye.Contracts.Media.StreamRole.Main, Address = "rtsp://192.0.2.1/a" };
            if (policy is { } given)
            {
                stream.Timestamps = given;
            }

            return stream;
        }

        TimestampPolicy Read(Bullseye.Contracts.Media.TimestampPolicy? policy) => WireMapping.Streams([Of(policy)], out _)![0].Timestamps;

        Assert.Equal(TimestampPolicy.Auto, Read(null));
        Assert.Equal(TimestampPolicy.Auto, Read(Bullseye.Contracts.Media.TimestampPolicy.Auto));
        Assert.Equal(TimestampPolicy.Camera, Read(Bullseye.Contracts.Media.TimestampPolicy.Camera));
        Assert.Equal(TimestampPolicy.Arrival, Read(Bullseye.Contracts.Media.TimestampPolicy.Arrival));
    }

    [Fact]
    public async Task A_changed_timestamps_setting_reaches_the_running_stream_without_a_new_session()
    {
        await using MediaCore core = StartedCore(Camera("gate", withSub: true));
        StreamPipeline main = Pipeline(core, "gate");
        Assert.Equal(TimestampPolicy.Auto, main.Timelines.Policy);

        CoreCamera changed = new("gate", null, null, [Stream("gate", StreamRole.Main, "main") with { Timestamps = TimestampPolicy.Arrival }, Stream("gate", StreamRole.Sub, "sub")], CoreConfiguration.DefaultRetention);
        ApplyResult result = await core.ApplyAsync(Config(2, changed));

        Assert.Equal(new ApplyResult(0, 0, 0) { Adjusted = 1 }, Counts(result));
        Assert.Equal(TimestampPolicy.Arrival, main.Timelines.Policy);
        Assert.Equal(TimestampPolicy.Auto, Pipeline(core, "gate", StreamRole.Sub).Timelines.Policy);
        Assert.Equal(2, _cameras.Total);
        Assert.Same(main, Pipeline(core, "gate"));
        Assert.Equal(default, Counts(await core.ApplyAsync(Config(3, changed))));
    }

    [Fact]
    public void A_stream_is_read_from_the_wire_with_its_record_audio_flag_and_without_one_it_is_off()
    {
        var stream = new Bullseye.Contracts.Media.StreamSettings { Role = Bullseye.Contracts.Media.StreamRole.Main, Address = "rtsp://192.0.2.1/a" };
        Assert.False(WireMapping.Streams([stream], out _)![0].RecordAudio);

        stream.RecordAudio = true;
        Assert.True(WireMapping.Streams([stream], out _)![0].RecordAudio);
    }

    [Fact]
    public async Task Recording_audio_switched_reaches_the_recorder_without_a_new_session_both_ways()
    {
        await using MediaCore core = StartedCore(Camera("gate", withSub: true));
        StreamPipeline main = Pipeline(core, "gate");
        Assert.False(main.Recorder.RecordAudio);

        CoreCamera on = new("gate", null, null, [Stream("gate", StreamRole.Main, "main") with { RecordAudio = true }, Stream("gate", StreamRole.Sub, "sub")], CoreConfiguration.DefaultRetention);
        ApplyResult switchedOn = await core.ApplyAsync(Config(2, on));

        // D3: read by the recorder when its next segment opens; nothing restarts.
        Assert.Equal(new ApplyResult(0, 0, 0) { Adjusted = 1 }, Counts(switchedOn));
        Assert.True(main.Recorder.RecordAudio);
        Assert.False(Pipeline(core, "gate", StreamRole.Sub).Recorder.RecordAudio);
        Assert.Same(main, Pipeline(core, "gate"));
        Assert.Equal(2, _cameras.Total);

        ApplyResult switchedOff = await core.ApplyAsync(Config(3, Camera("gate", withSub: true)));

        Assert.Equal(new ApplyResult(0, 0, 0) { Adjusted = 1 }, Counts(switchedOff));
        Assert.False(main.Recorder.RecordAudio);
        Assert.Same(main, Pipeline(core, "gate"));
        Assert.Equal(2, _cameras.Total);
    }

    [Fact]
    public async Task A_changed_silence_timeout_reaches_the_running_session_without_a_new_one()
    {
        await using MediaCore core = StartedCore(Camera("gate", withSub: true));
        StandInSession main = _cameras.Last("gate/main");
        StandInSession sub = _cameras.Last("gate/sub");
        Assert.Equal(TimeSpan.FromSeconds(20), main.Options.LiveSilenceTimeout!());

        ApplyResult result = await core.ApplyAsync(Config(2, Camera("gate", withSub: true, mainSilence: TimeSpan.FromSeconds(45))));

        // The session asks for its timeout at every check of its watchdog: this is what it is told from now on.
        Assert.Equal(new ApplyResult(0, 0, 0) { Adjusted = 1 }, Counts(result));
        Assert.Equal(TimeSpan.FromSeconds(45), main.Options.LiveSilenceTimeout!());
        Assert.Equal(TimeSpan.FromSeconds(20), sub.Options.LiveSilenceTimeout!());
        Assert.Equal(TimeSpan.FromSeconds(45), Pipeline(core, "gate").SilenceTimeout);
        Assert.Equal(2, _cameras.Total);
        Assert.False(main.ToldToStop);
        Assert.Equal(default, Counts(await core.ApplyAsync(Config(3, Camera("gate", withSub: true, mainSilence: TimeSpan.FromSeconds(45))))));
    }

    [Fact]
    public async Task A_shorter_segment_length_ends_the_open_segment_at_its_next_keyframe_cleanly_and_without_a_new_session()
    {
        await using MediaCore core = StartedCore(Camera("gate"));
        StreamPipeline gate = Pipeline(core, "gate");
        StandInSession session = _cameras.Last("gate/main");
        session.Deliver(groups: 3);

        // Keyframes every 80 ms. The open segment is 400 ms long by now, which is more than the new length.
        ApplyResult result = await core.ApplyAsync(Config(2, Camera("gate")) with { SegmentLength = TimeSpan.FromMilliseconds(200) });
        session.Deliver(groups: 4);
        await WrittenAsync(core);

        // It ends at its next keyframe, whole and completed; the one after it is cut at the first keyframe 200 ms in.
        Assert.Equal(default, Counts(result));
        Assert.Equal([5, 3], _store.Segments.Select(segment => segment.Fragments));
        Assert.All(_store.Segments, segment => Assert.True(segment.Completed && segment.Disposed));
        Assert.Equal(TimeSpan.FromMilliseconds(200), core.Configuration.SegmentLength);
        Assert.Equal(1, _cameras.Total);
        Assert.Equal(0, Dropped(gate));
        Assert.Equal(16, gate.Recorder.Counters.FramesWritten);
    }

    [Fact]
    public async Task Recording_turned_off_completes_the_segment_and_keeps_the_session_and_turned_on_it_starts_at_a_keyframe()
    {
        await using MediaCore core = StartedCore(Camera("gate"));
        StreamPipeline gate = Pipeline(core, "gate");
        StandInSession session = _cameras.Last("gate/main");

        ApplyResult off = await core.ApplyAsync(Config(2, Camera("gate", recorded: false)));

        Assert.Equal(new ApplyResult(0, 0, 0) { Adjusted = 1 }, Counts(off));
        Assert.False(gate.Recorded);
        StoredSegment first = Assert.Single(_store.Segments);
        Assert.True(first.Completed && first.Disposed);
        Assert.Equal(2, first.Fragments);

        // Still received, for live view; nothing of it is written.
        session.Deliver(groups: 3);
        await WrittenAsync(core);
        Assert.Equal(10, gate.FramesReceived);
        Assert.Equal(4, gate.Recorder.Counters.FramesWritten);
        Assert.Single(_store.Segments);

        ApplyResult on = await core.ApplyAsync(Config(3, Camera("gate")));
        session.DeliverDelta(); // the middle of a group of pictures: nothing a file can start with
        session.Deliver(groups: 2);
        await WrittenAsync(core);

        Assert.Equal(new ApplyResult(0, 0, 0) { Adjusted = 1 }, Counts(on));
        Assert.True(gate.Recorded);
        Assert.Equal(2, _store.Segments.Count);
        Assert.Equal(1, _store.Segments[1].Fragments);
        Assert.Equal(6, gate.Recorder.Counters.FramesWritten);
        Assert.Equal(0, Dropped(gate));
        Assert.Equal(1, _cameras.Total);
        Assert.False(session.ToldToStop);
    }

    [Fact]
    public async Task A_changed_retention_touches_no_stream()
    {
        await using MediaCore core = StartedCore(Camera("gate"));
        var week = new CameraRetention { TotalDays = 7, Tiered = false, HighQualityDays = null };

        ApplyResult result = await core.ApplyAsync(Config(2, Camera("gate", retention: week)) with { SpaceLimitPercent = 80 });

        Assert.Equal(default, Counts(result));
        Assert.Equal(7, core.Configuration.Cameras[0].Retention.TotalDays);
        Assert.Equal(80, core.Configuration.SpaceLimitPercent);
        Assert.Equal(1, _cameras.Total);
        Assert.False(_cameras.Last("gate/main").ToldToStop);
    }

    // ---- (c) a removed camera is let go of whole ----

    [Fact]
    public async Task A_removed_camera_leaves_a_whole_file_holds_nothing_and_can_be_added_again()
    {
        using var volume = new TempDirectory();
        var store = new FileSegmentStore(volume.Path);
        await using MediaCore core = Started(NewCore(Config(1, Camera("gate"), Camera("yard")), store, volumeRoot: volume.Path));
        StreamPipeline yard = Pipeline(core, "yard");
        StandInSession session = _cameras.Last("yard/main");

        ApplyResult removed = await core.ApplyAsync(Config(2, Camera("gate")));

        // All of this holds when the apply returns, with the core still running.
        Assert.Equal(new ApplyResult(0, Stopped: 1, 0), Counts(removed));
        Assert.True(session.Ended);
        Assert.Equal(StreamState.Stopped, yard.State);
        Assert.Equal(0, yard.Feed.QueuedBytes);
        string file = Assert.Single(Directory.GetFiles(Path.Combine(volume.Path, "yard"), "*", SearchOption.AllDirectories));
        Assert.EndsWith(".mp4", file, StringComparison.Ordinal);
        using (FileStream whole = new(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            // Opened with nobody else allowed: the recorder has closed it.
            FragmentScan scan = FragmentReader.Read(whole);
            Assert.False(scan.Truncated);
            Assert.Equal(2, scan.Fragments.Count);
        }

        GapReport report = GapScanner.Scan(volume.Path, TimeSpan.FromMilliseconds(1));
        Assert.DoesNotContain(report.TruncatedFiles.Concat(report.UnreadableFiles), name => name.Contains("yard", StringComparison.Ordinal));
        Assert.Contains(report.Coverage, covered => covered.CameraId == "yard");

        // A frame that comes after the removal is not received and not recorded.
        session.Deliver(groups: 1);
        Assert.Equal(4, yard.FramesReceived);

        // The store no longer counts the segment as being written: it lets it go.
        SegmentEntry entry = Assert.Single(store.List(), listed => listed.Id.CameraId == "yard");
        store.Delete(entry.Id);
        Assert.DoesNotContain(store.List(), listed => listed.Id.CameraId == "yard");

        ApplyResult added = await core.ApplyAsync(Config(3, Camera("gate"), Camera("yard")));
        UntilSessions(3);
        Assert.Equal(new ApplyResult(Started: 1, 0, 0), Counts(added));
        Assert.True(await core.StopAsync().WaitAsync(Soon));
        string again = Assert.Single(Directory.GetFiles(Path.Combine(volume.Path, "yard"), "*", SearchOption.AllDirectories));
        Assert.NotEqual(file, again);
        Assert.DoesNotContain(Directory.GetFiles(volume.Path, "*", SearchOption.AllDirectories), name => name.EndsWith(FileSegmentStore.PartialSuffix, StringComparison.Ordinal));
        Assert.Empty(_log.At(LogLevel.Error));
    }

    [Fact]
    public async Task A_camera_removed_while_it_waits_to_connect_again_stops_at_once_and_never_connects_again()
    {
        _cameras.Behave("yard", StandInBehaviour.Unreachable);
        await using MediaCore core = StartedCore(Camera("gate"));
        await core.ApplyAsync(Config(2, Camera("gate"), Camera("yard")));
        Until(() => _cameras.Attempts("yard/main") >= 1, "the yard camera was never tried");

        // The receiver now waits a second before its next attempt. The removal ends that wait.
        ApplyResult removed = await core.ApplyAsync(Config(3, Camera("gate")));
        int attempts = _cameras.Attempts("yard/main");
        await Task.Delay(TimeSpan.FromMilliseconds(1500));

        Assert.Equal(new ApplyResult(0, Stopped: 1, 0), Counts(removed));
        Assert.Equal(attempts, _cameras.Attempts("yard/main"));
        Assert.Empty(_log.At(LogLevel.Error));
    }

    [Fact]
    public async Task A_removed_camera_whose_receiver_does_not_stop_is_given_up_on_and_its_segment_is_completed_all_the_same()
    {
        _cameras.Behave("yard", StandInBehaviour.Stuck);
        await using MediaCore core = Started(NewCore(
            Config(1, Camera("gate"), Camera("yard")),
            options: Options(receiverStop: TimeSpan.FromSeconds(30), budget: TimeSpan.FromMilliseconds(700))));
        StreamPipeline yard = Pipeline(core, "yard");
        StandInSession stuck = _cameras.Last("yard/main");

        // Allowed 30 s for a receiver, and 0.7 s for a stop in all: the removal is held to the stop's budget.
        ApplyResult removed = await core.ApplyAsync(Config(2, Camera("gate"))).WaitAsync(Soon);
        Assert.Equal(0.7, SecondsWaitedFor("yard/main"), 3);
        stuck.Deliver(groups: 2);
        await WrittenAsync(core);

        Assert.Equal(new ApplyResult(0, Stopped: 1, 0), Counts(removed));
        Assert.Equal(StreamState.Stopped, yard.State);
        Assert.Equal(4, yard.FramesReceived);
        StoredSegment segment = Assert.Single(_store.Segments, stored => stored.Id.CameraId == "yard");
        Assert.True(segment.Completed && segment.Disposed);
        Assert.Equal(2, segment.Fragments);
        LoggedLine error = Assert.Single(_log.At(LogLevel.Error));
        Assert.Contains("yard/main did not stop", error.Message, StringComparison.Ordinal);

        // Added again, it is a new stream; the receiver that hangs is no longer the core's.
        _cameras.Behave("yard", StandInBehaviour.Obedient);
        ApplyResult added = await core.ApplyAsync(Config(3, Camera("gate"), Camera("yard")));
        UntilSessions(3);
        Assert.Equal(new ApplyResult(Started: 1, 0, 0), Counts(added));
        Assert.True(await core.StopAsync().WaitAsync(Soon));
        Assert.Equal(2, _store.Segments.Count(stored => stored.Id.CameraId == "yard" && stored.Completed));
    }

    [Fact]
    public async Task A_removal_waits_no_longer_than_for_a_receiver_when_telling_the_camera_to_stop_holds_the_teller_up()
    {
        _cameras.Behave("yard", StandInBehaviour.BlocksWhoeverStopsIt);
        await using MediaCore core = Started(NewCore(
            Config(1, Camera("gate"), Camera("yard")),
            options: Options(receiverStop: TimeSpan.FromMilliseconds(500), budget: TimeSpan.FromSeconds(5))));

        // Telling the yard camera to stop does not return while the test lasts. The apply returns all the same.
        ApplyResult removed = await core.ApplyAsync(Config(2, Camera("gate"))).WaitAsync(Soon);

        Assert.Equal(1, removed.Stopped);
        Assert.Equal(["gate/main"], Ids(core));
        Assert.Equal(0.5, SecondsWaitedFor("yard/main"), 3);
        await WrittenAsync(core);
        Assert.Contains(_store.Segments, segment => segment.Id.CameraId == "yard" && segment.Completed);
    }

    [Fact]
    public async Task Connecting_again_waits_no_longer_than_for_a_receiver_when_telling_the_camera_to_stop_holds_the_teller_up()
    {
        _cameras.Behave("yard", StandInBehaviour.BlocksWhoeverStopsIt);
        await using MediaCore core = Started(NewCore(
            Config(1, Camera("gate"), Camera("yard")),
            options: Options(receiverStop: TimeSpan.FromMilliseconds(500), budget: TimeSpan.FromSeconds(5))));
        _cameras.Behave("yard", StandInBehaviour.Obedient);

        ApplyResult changed = await core.ApplyAsync(Config(2, Camera("gate"), Camera("yard", mainPath: "other"))).WaitAsync(Soon);
        ApplyResult next = await core.ApplyAsync(Config(3, Camera("gate"), Camera("yard", mainPath: "other"), Camera("barn"))).WaitAsync(Soon);

        Assert.Equal(1, changed.Restarted);
        Assert.Equal(1, next.Started);
        Assert.Equal(0.5, SecondsWaitedFor("yard/main"), 3);
        Until(() => _cameras.Began("yard/main") == 2 && _cameras.Began("barn/main") == 1, "the streams did not start");
    }

    [Fact]
    public async Task A_stop_waits_no_longer_than_for_a_receiver_when_telling_a_camera_to_stop_holds_the_teller_up()
    {
        _cameras.Behave("yard", StandInBehaviour.BlocksWhoeverStopsIt);
        MediaCore core = Started(NewCore(
            Config(1, Camera("gate"), Camera("yard")),
            options: Options(receiverStop: TimeSpan.FromMilliseconds(500), budget: TimeSpan.FromSeconds(5))));

        bool clean = await core.StopAsync().WaitAsync(Soon);
        await core.DisposeAsync();

        Assert.False(clean);
        Assert.Equal(0.5, SecondsWaitedFor("yard/main"), 3);
        Until(() => _cameras.Last("gate/main").Ended, "the gate camera's session did not end");
        Assert.Equal(2, _store.Segments.Count);
        Assert.All(_store.Segments, segment => Assert.True(segment.Completed));
    }

    // ---- (d) the same again, and many in a row ----

    [Fact]
    public async Task Applying_what_already_runs_changes_nothing()
    {
        await using MediaCore core = StartedCore(Camera("gate", password: Secret, withSub: true));
        StreamPipeline[] streams = [.. core.Streams];

        ApplyResult same = await core.ApplyAsync(Config(1, Camera("gate", password: Secret, withSub: true)));
        ApplyResult again = await core.ApplyAsync(Config(2, Camera("gate", password: Secret, withSub: true)));
        await WrittenAsync(core);

        Assert.Equal(default, Counts(same));
        Assert.Equal(default, Counts(again));
        Assert.Equal(2, _cameras.Total);
        Assert.Equal(streams, core.Streams);
        Assert.Equal(2, core.Configuration.Version);
        Assert.All(_store.Segments, segment => Assert.False(segment.Completed));
        Assert.All(streams, stream => Assert.Equal(0, stream.Recorder.Counters.SegmentsCompleted));
    }

    [Fact]
    public async Task A_storm_of_configurations_ends_in_the_last_skips_what_was_overtaken_and_never_interleaves()
    {
        const int Count = 30;
        _cameras.Behave("gate", StandInBehaviour.HeldUntilReleased);
        await using MediaCore core = Started(NewCore(Config(1, Camera("gate"), Camera("yard")), options: Patient()));
        StandInSession yard = _cameras.Last("yard/main");
        StandInSession first = _cameras.Last("gate/main");

        // The first is under way, waiting for the gate camera, which the test holds, when the 29 behind it arrive;
        // of those only the newest is kept. None is awaited before the next is asked for.
        var asked = new List<Task<ApplyResult>>();
        for (int i = 0; i < Count; i++)
        {
            CoreCamera gate = Camera("gate", mainPath: $"path{i % 3}");
            asked.Add(core.ApplyAsync(i % 2 == 0 ? Config(2 + i, gate, Camera("yard"), Camera("barn")) : Config(2 + i, gate, Camera("yard"))));
            if (i == 0)
            {
                Until(() => first.ToldToStop, "the first configuration was never begun");
                _cameras.Behave("gate", StandInBehaviour.Obedient);
            }
        }

        Assert.All(asked, one => Assert.False(one.IsCompleted));
        first.Release();
        ApplyResult[] results = await Task.WhenAll(asked).WaitAsync(Soon);
        await IdleAsync(core);
        Until(() => _cameras.Live("gate/main") == 1, "the gate camera did not come back");

        // It ends in the last.
        Assert.Equal(1 + Count, core.Configuration.Version);
        Assert.Equal(["gate/main", "yard/main"], Ids(core));
        Assert.Equal("rtsp://192.0.2.1/gate/path2", _cameras.Last("gate/main").Options.Address.OriginalString);

        // Two were applied, the first and the last; every caller in between is told so, with what the last one did.
        long[] applied = [.. _log.Lines.Where(line => line.Message.Contains(" applied: ", StringComparison.Ordinal)).Select(line => (long)line.Properties["Version"]!)];
        Assert.Equal([2L, 1 + Count], applied);
        Assert.Equal(new ApplyResult(Started: 1, Stopped: 0, Restarted: 1) { Version = 2 }, results[0]);
        ApplyResult last = results[^1];
        Assert.Equal(new ApplyResult(Started: 0, Stopped: 1, Restarted: 1) { Version = 1 + Count }, last);
        Assert.All(results[1..^1], result => Assert.Equal(last with { Outcome = ApplyOutcome.Superseded }, result));

        // Never two connections to one stream; a stream is connected to again once per apply that ran, not once per push;
        // and the camera nobody changed was never touched.
        Assert.Equal(1, _cameras.MostAtOnce("gate/main"));
        Assert.Equal(2, _log.Lines.Count(line => line.Message.Contains("gate/main is connected to again", StringComparison.Ordinal)));
        Assert.True(_cameras.MostAtOnce("barn/main") <= 1);
        Assert.Equal(0, _cameras.Live("barn/main"));
        Assert.Equal(1, _cameras.Began("yard/main"));
        Assert.False(yard.ToldToStop);
        await WrittenAsync(core);
        Assert.False(Assert.Single(_store.Segments, segment => segment.Id.CameraId == "yard").Completed);
        Assert.Empty(_log.At(LogLevel.Error));
    }

    [Fact]
    public async Task A_configuration_older_than_the_one_that_runs_is_not_applied_and_says_which_version_is_in_effect()
    {
        await using MediaCore core = Started(NewCore(Config(5, Camera("gate"))));

        ApplyResult newer = await core.ApplyAsync(Config(6, Camera("gate"), Camera("yard")));
        UntilSessions(2);
        ApplyResult older = await core.ApplyAsync(Config(3, Camera("gate", mainPath: "other")));
        ApplyResult same = await core.ApplyAsync(Config(6, Camera("gate"), Camera("yard", mainPath: "other")));
        UntilSessions(3);

        Assert.Equal((ApplyOutcome.Applied, 6L, 1), (newer.Outcome, newer.Version, newer.Started));
        Assert.Equal(new ApplyResult(0, 0, 0) { Outcome = ApplyOutcome.OlderVersion, Version = 6 }, older);
        Assert.Equal(1, _cameras.Began("gate/main"));
        Assert.False(_cameras.Last("gate/main").ToldToStop);

        // The same version again is compared like any other: here it says something else, so that is applied.
        Assert.Equal((ApplyOutcome.Applied, 6L, 1), (same.Outcome, same.Version, same.Restarted));
        Assert.Equal(6, core.Configuration.Version);
        Assert.Contains(_log.At(LogLevel.Warning), line => line.Message.Contains("older than version 6", StringComparison.Ordinal));
        await IdleAsync(core);
        Assert.Contains(_log.At(LogLevel.Warning), line => line.Message.Contains("same version", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_configuration_older_than_one_that_waits_its_turn_is_not_applied_either()
    {
        _cameras.Behave("gate", StandInBehaviour.HeldUntilReleased);
        await using MediaCore core = Started(NewCore(Config(1, Camera("gate"), Camera("yard")), options: Patient()));
        StandInSession gate = _cameras.Last("gate/main");

        Task<ApplyResult> applying = core.ApplyAsync(Config(7, Camera("gate", mainPath: "other"), Camera("yard")));
        Until(() => gate.ToldToStop, "the first configuration was never begun");
        _cameras.Behave("gate", StandInBehaviour.Obedient);
        Task<ApplyResult> waiting = core.ApplyAsync(Config(9, Camera("gate", mainPath: "other"), Camera("yard"), Camera("barn")));
        ApplyResult older = await core.ApplyAsync(Config(8, Camera("yard"))).WaitAsync(Soon);
        gate.Release();

        // Version 1 is what runs at that moment; the log says which version the push lost to.
        Assert.Equal(new ApplyResult(0, 0, 0) { Outcome = ApplyOutcome.OlderVersion, Version = 1 }, older);
        LoggedLine warning = Assert.Single(_log.At(LogLevel.Warning), line => line.Message.Contains("older than", StringComparison.Ordinal));
        Assert.Equal((8L, 9L), ((long)warning.Properties["Version"]!, (long)warning.Properties["Newest"]!));
        ApplyResult first = await applying.WaitAsync(Soon);
        ApplyResult second = await waiting.WaitAsync(Soon);
        Assert.Equal((ApplyOutcome.Applied, 7L), (first.Outcome, first.Version));
        Assert.Equal((ApplyOutcome.Applied, 9L, 1), (second.Outcome, second.Version, second.Started));
        Assert.Equal(["barn/main", "gate/main", "yard/main"], Ids(core));
    }

    [Fact]
    public async Task A_configuration_older_than_the_one_being_applied_is_not_applied_either()
    {
        _cameras.Behave("gate", StandInBehaviour.HeldUntilReleased);
        await using MediaCore core = Started(NewCore(Config(1, Camera("gate"), Camera("yard")), options: Patient()));
        StandInSession gate = _cameras.Last("gate/main");

        Task<ApplyResult> applying = core.ApplyAsync(Config(7, Camera("gate", mainPath: "other"), Camera("yard")));
        Until(() => gate.ToldToStop, "the first configuration was never begun");
        _cameras.Behave("gate", StandInBehaviour.Obedient);
        ApplyResult older = await core.ApplyAsync(Config(5, Camera("yard"))).WaitAsync(Soon);
        gate.Release();

        Assert.Equal(ApplyOutcome.OlderVersion, older.Outcome);
        Assert.Equal(7, (await applying.WaitAsync(Soon)).Version);
        await IdleAsync(core);
        Assert.Equal(7, core.Configuration.Version);
        Assert.Equal(["gate/main", "yard/main"], Ids(core));
    }

    [Fact]
    public async Task The_same_version_saying_something_else_is_applied_with_a_warning_and_saying_the_same_it_is_silent()
    {
        await using MediaCore core = StartedCore(Camera("gate"));

        await core.ApplyAsync(Config(1, Camera("gate")));
        await IdleAsync(core);
        Assert.DoesNotContain(_log.At(LogLevel.Warning), line => line.Message.Contains("same version", StringComparison.Ordinal));

        ApplyResult changed = await core.ApplyAsync(Config(1, Camera("gate", mainSilence: TimeSpan.FromSeconds(45))));
        await IdleAsync(core);

        Assert.Equal((ApplyOutcome.Applied, 1), (changed.Outcome, changed.Adjusted));
        LoggedLine warning = Assert.Single(_log.At(LogLevel.Warning), line => line.Message.Contains("same version", StringComparison.Ordinal));
        Assert.Equal(1L, warning.Properties["Version"]);
    }

    [Fact]
    public async Task A_log_sink_that_throws_neither_fails_an_apply_that_took_effect_nor_ends_the_work()
    {
        // The line that says a stream was changed on its session is written after the change; so is the line that says a configuration was applied.
        using var changedLine = new ThrowingLogFactory(_log, throwAt: "keeps its session");
        await using MediaCore core = Started(NewCore(Config(1, Camera("gate")), loggers: changedLine));

        ApplyResult adjusted = await core.ApplyAsync(Config(2, Camera("gate", mainSilence: TimeSpan.FromSeconds(45)))).WaitAsync(Soon);
        ApplyResult next = await core.ApplyAsync(Config(3, Camera("gate", mainSilence: TimeSpan.FromSeconds(45)), Camera("yard"))).WaitAsync(Soon);

        Assert.Equal((ApplyOutcome.Applied, 1, 2L), (adjusted.Outcome, adjusted.Adjusted, adjusted.Version));
        Assert.Equal(1, changedLine.Thrown);
        Assert.Equal(TimeSpan.FromSeconds(45), Pipeline(core, "gate").SilenceTimeout);
        Assert.Equal((ApplyOutcome.Applied, 1, 3L), (next.Outcome, next.Started, next.Version));
        Assert.Equal(3, core.Configuration.Version);
    }

    [Fact]
    public async Task A_log_sink_that_throws_at_the_last_word_of_an_apply_leaves_the_worker_alive()
    {
        using var appliedLine = new ThrowingLogFactory(_log, throwAt: " applied: ");
        await using MediaCore core = Started(NewCore(Config(1, Camera("gate")), loggers: appliedLine));

        ApplyResult first = await core.ApplyAsync(Config(2, Camera("gate"), Camera("yard"))).WaitAsync(Soon);
        ApplyResult second = await core.ApplyAsync(Config(3, Camera("gate"))).WaitAsync(Soon);
        await IdleAsync(core);

        Assert.Equal((ApplyOutcome.Applied, 1), (first.Outcome, first.Started));
        Assert.Equal((ApplyOutcome.Applied, 1), (second.Outcome, second.Stopped));
        Assert.Equal(2, appliedLine.Thrown);
    }

    [Fact]
    public async Task Every_camera_says_which_version_it_runs_and_why_it_does_not_run_what_was_asked()
    {
        await using MediaCore core = StartedCore(Camera("gate"));
        Assert.Equal([new AppliedCamera("gate", 1, null)], core.Cameras);
        var broken = new CoreCamera("gate", "viewer", Secret, [Stream("gate", StreamRole.Main, "main") with { Address = new Uri("http://192.0.2.9/main") }], CoreConfiguration.DefaultRetention);

        ApplyResult result = await core.ApplyAsync(Config(2, Unusable("no stream"), broken, Camera("yard")));
        UntilSessions(2);

        // The configuration in effect is version 2, and two of its cameras do not run it: one runs version 1, one nothing.
        Assert.Equal((ApplyOutcome.Applied, 2L), (result.Outcome, result.Version));
        Assert.Equal(["bad", "gate"], result.Refused.Select(refusal => refusal.CameraId));
        Assert.Equal(2, core.Configuration.Version);
        AppliedCamera[] cameras = [.. core.Cameras];
        Assert.Equal(["bad", "gate", "yard"], cameras.Select(camera => camera.CameraId));
        Assert.Equal([null, 1L, 2L], cameras.Select(camera => camera.RunsVersion));
        Assert.Equal([false, false, true], cameras.Select(camera => camera.AsAsked));
        Assert.Equal(result.Refused.Select(refusal => refusal.Reason), cameras.Take(2).Select(camera => camera.RefusedReason));

        ApplyResult mended = await core.ApplyAsync(Config(3, Camera("gate", mainPath: "other"), Camera("yard")));

        Assert.Empty(mended.Refused);
        Assert.Equal([new AppliedCamera("gate", 3, null), new AppliedCamera("yard", 3, null)], core.Cameras);
    }

    // ---- a stream that stopped for good ----

    [Fact]
    public async Task A_stream_that_stopped_for_good_is_tried_again_only_when_asked_and_no_other_is_touched()
    {
        _cameras.Behave("gate", StandInBehaviour.RejectsLogin);
        await using MediaCore core = Started(NewCore(Config(1, Camera("gate", password: Secret, withSub: true), Camera("yard"))), sessions: 1);
        Until(() => core.Streams.Count(stream => stream.State == StreamState.Stopped) == 2, "the gate camera's streams did not stop");
        StreamPipeline stopped = Pipeline(core, "gate");

        // Nothing tries the login again by itself: not time, and not the same configuration pushed again.
        ApplyResult same = await core.ApplyAsync(Config(2, Camera("gate", password: Secret, withSub: true), Camera("yard")));
        await Task.Delay(TimeSpan.FromMilliseconds(1500));
        Assert.Equal(default, Counts(same));
        Assert.Equal((1, 1), (_cameras.Attempts("gate/main"), _cameras.Attempts("gate/sub")));
        Assert.Equal(0, await core.RetryAsync("yard"));
        Assert.Equal(0, await core.RetryAsync("nobody"));

        _cameras.Behave("gate", StandInBehaviour.Obedient);
        int retried = await core.RetryAsync("gate");
        UntilSessions(3);

        Assert.Equal(2, retried);
        Assert.Equal((2, 2), (_cameras.Attempts("gate/main"), _cameras.Attempts("gate/sub")));
        Assert.NotSame(stopped, Pipeline(core, "gate"));
        Until(() => Pipeline(core, "gate").State == StreamState.Receiving, "the gate camera is not received");
        Assert.Equal(["gate/main", "gate/sub", "yard/main"], Ids(core));
        Assert.Equal(1, _cameras.Began("yard/main"));
        Assert.False(_cameras.Last("yard/main").ToldToStop);
        Assert.Equal(0, await core.RetryAsync("gate"));
        AssertNoLoginInTheLog(Secret, "viewer");

        await core.StopAsync().WaitAsync(Soon);
        await Assert.ThrowsAsync<InvalidOperationException>(() => core.RetryAsync("gate"));
    }

    // ---- measurements ----

    [Fact]
    public async Task What_the_core_does_with_configurations_is_measured_and_no_tag_holds_an_address_or_a_login()
    {
        await using MediaCore core = StartedCore(Camera("gate"), Camera("yard"));
        var counted = new System.Collections.Concurrent.ConcurrentBag<(string Name, double Value, string Tags)>();
        using var listener = new System.Diagnostics.Metrics.MeterListener();
        listener.InstrumentPublished = (instrument, listening) =>
        {
            // Other tests run other cores at the same time, on meters of the same name; the scope is this core.
            if (instrument.Meter.Name == MediaCore.MeterName && ReferenceEquals(instrument.Meter.Scope, core))
            {
                listening.EnableMeasurementEvents(instrument);
            }
        };
        static string Tags(ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            var parts = new List<string>();
            foreach (KeyValuePair<string, object?> tag in tags)
            {
                parts.Add($"{tag.Key}={tag.Value}");
            }

            return string.Join(",", parts);
        }

        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => counted.Add((instrument.Name, value, Tags(tags))));
        listener.SetMeasurementEventCallback<int>((instrument, value, tags, _) => counted.Add((instrument.Name, value, Tags(tags))));
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => counted.Add((instrument.Name, value, Tags(tags))));
        listener.Start();

        await core.ApplyAsync(Config(2, Camera("gate", mainPath: "other"), Camera("yard"), Unusable("an address with a login in it")));
        UntilSessions(3);
        await core.ApplyAsync(Config(3, Camera("gate", mainPath: "other", password: Secret), Camera("yard", mainPath: "other", password: Secret)));
        await core.ApplyAsync(Config(1, Camera("gate")));
        UntilSessions(5);
        Until(() => core.Streams.All(stream => stream.State == StreamState.Receiving), "a stream is not received");
        Assert.Throws<ArgumentException>(() => { _ = core.ApplyAsync(Config(4, Camera("gate")) with { SegmentLength = TimeSpan.Zero }); });
        await IdleAsync(core);
        listener.RecordObservableInstruments();

        double Sum(string name, string tags = "") => counted.Where(one => one.Name == name && one.Tags == tags).Sum(one => one.Value);
        Assert.Equal(2, Sum("bullseye.core.applies", "outcome=applied"));
        Assert.Equal(1, Sum("bullseye.core.applies", "outcome=older_version"));
        Assert.Equal(1, Sum("bullseye.core.applies", "outcome=unusable"));
        Assert.Equal(0, Sum("bullseye.core.applies", "outcome=failed"));
        Assert.Equal(2, counted.Count(one => one.Name == "bullseye.core.apply.duration" && one.Value >= 0));
        Assert.Equal(1, Sum("bullseye.core.stream.restarts", "camera=gate,stream=main,change=address"));
        Assert.Equal(1, Sum("bullseye.core.stream.restarts", "camera=gate,stream=main,change=login"));
        Assert.Equal(1, Sum("bullseye.core.stream.restarts", "camera=yard,stream=main,change=address_and_login"));
        Assert.Equal(1, Sum("bullseye.core.cameras.refused"));
        Assert.Equal(3, Sum("bullseye.core.applied.version"));
        Assert.Equal(0, Sum("bullseye.core.applies.pending"));
        Assert.Equal(2, Sum("bullseye.core.streams", "state=Receiving"));
        Assert.Equal(0, Sum("bullseye.core.streams", "state=Stopped"));
        Assert.All(counted, one =>
        {
            Assert.DoesNotContain("192.0.2", one.Tags, StringComparison.Ordinal);
            Assert.DoesNotContain(Secret, one.Tags, StringComparison.Ordinal);
            Assert.DoesNotContain("viewer", one.Tags, StringComparison.Ordinal);
        });
    }

    // ---- (e) a camera that cannot be used is refused alone ----

    private static CoreCamera Unusable(string what)
    {
        CoreStream good = Stream("bad", StreamRole.Main, "main");
        CoreCamera With(params CoreStream[] streams) => new("bad", null, null, streams, CoreConfiguration.DefaultRetention);
        CoreCamera At(Uri address) => With(good with { Address = address });
        return what switch
        {
            "an address that is not RTSP" => At(new Uri($"http://192.0.2.9/{Secret}")),
            "an address with a login in it" => At(new Uri($"rtsp://viewer:{Secret}@192.0.2.9/main")),
            "an address with a password parameter" => At(new Uri($"rtsp://192.0.2.9/main?user=viewer&password={Secret}")),
            "an address without a host" => At(new Uri("main", UriKind.Relative)),
            "a password without a user name" => new CoreCamera("bad", null, Secret, [good], CoreConfiguration.DefaultRetention),
            "a user name without a password" => new CoreCamera("bad", "viewer", null, [good], CoreConfiguration.DefaultRetention),
            "an empty user name" => new CoreCamera("bad", string.Empty, Secret, [good], CoreConfiguration.DefaultRetention),
            "an id that is no directory name" => new CoreCamera("../Bad Id", null, null, [good], CoreConfiguration.DefaultRetention),
            "an id Windows reserves" => new CoreCamera("nul", null, null, [good], CoreConfiguration.DefaultRetention),
            "no stream" => With(),
            "three streams" => With(good, Stream("bad", StreamRole.Sub, "sub"), Stream("bad", StreamRole.Sub, "third")),
            "one role twice" => With(good, Stream("bad", StreamRole.Main, "again")),
            "a role that does not exist" => With(good with { Role = (StreamRole)7 }),
            "a silence timeout of zero" => With(good with { SilenceTimeout = TimeSpan.Zero }),
            "a silence timeout of a day" => With(good with { SilenceTimeout = TimeSpan.FromDays(1) }),
            _ => throw new ArgumentOutOfRangeException(nameof(what), what, "no such case"),
        };
    }

    [Theory]
    [InlineData("an address that is not RTSP")]
    [InlineData("an address with a login in it")]
    [InlineData("an address with a password parameter")]
    [InlineData("an address without a host")]
    [InlineData("a password without a user name")]
    [InlineData("a user name without a password")]
    [InlineData("an empty user name")]
    [InlineData("an id that is no directory name")]
    [InlineData("an id Windows reserves")]
    [InlineData("no stream")]
    [InlineData("three streams")]
    [InlineData("one role twice")]
    [InlineData("a role that does not exist")]
    [InlineData("a silence timeout of zero")]
    [InlineData("a silence timeout of a day")]
    public async Task A_camera_that_cannot_be_used_is_refused_with_a_reason_and_the_others_in_the_push_are_applied(string what)
    {
        CoreCamera bad = Unusable(what);
        await using MediaCore core = StartedCore(Camera("gate"));

        ApplyResult result = await core.ApplyAsync(Config(2, bad, Camera("gate"), Camera("yard")));
        UntilSessions(2);

        CameraRefusal refusal = Assert.Single(result.Refused);
        Assert.Equal(bad.Id, refusal.CameraId);
        Assert.EndsWith(".", refusal.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, refusal.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("viewer", refusal.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("192.0.2", refusal.Reason, StringComparison.Ordinal);
        Assert.Equal((1, 0, 0, 0), (result.Started, result.Stopped, result.Restarted, result.Adjusted));

        // Nothing of the refused camera runs or is kept; everything else is as asked.
        Assert.Equal(["gate/main", "yard/main"], Ids(core));
        Assert.Equal(["gate", "yard"], core.Configuration.Cameras.Select(camera => camera.Id));
        Assert.Equal(2, core.Configuration.Version);
        Assert.Equal(1, _cameras.Began("gate/main"));
        Assert.Equal(0, _cameras.Attempts($"{bad.Id}/main"));
        LoggedLine error = Assert.Single(_log.At(LogLevel.Error));
        Assert.Equal(bad.Id, error.Properties["Camera"]);
        AssertNoLoginInTheLog(Secret, "viewer");
    }

    [Fact]
    public async Task A_refused_change_to_a_running_camera_leaves_it_running_as_it_was_until_a_usable_one_comes()
    {
        await using MediaCore core = StartedCore(Camera("gate"), Camera("yard"));
        StandInSession gate = _cameras.Last("gate/main");
        var broken = new CoreCamera("gate", "viewer", Secret, [Stream("gate", StreamRole.Main, "main") with { Address = new Uri("http://192.0.2.9/main") }], CoreConfiguration.DefaultRetention);

        ApplyResult refused = await core.ApplyAsync(Config(2, broken, Camera("yard", mainPath: "other")));
        UntilSessions(3);

        // The yard camera's change was applied; the gate camera's was not, in any part.
        Assert.Equal("gate", Assert.Single(refused.Refused).CameraId);
        Assert.Equal((0, 0, 1), (refused.Started, refused.Stopped, refused.Restarted));
        Assert.False(gate.ToldToStop);
        Assert.Equal(1, _cameras.Began("gate/main"));
        CoreCamera kept = core.Configuration.Cameras.Single(camera => camera.Id == "gate");
        Assert.Null(kept.Password);
        Assert.Equal("rtsp://192.0.2.1/gate/main", kept.Streams[0].Address.OriginalString);

        ApplyResult usable = await core.ApplyAsync(Config(3, Camera("gate", password: Secret), Camera("yard", mainPath: "other")));
        UntilSessions(4);

        Assert.Equal(new ApplyResult(0, 0, Restarted: 1), Counts(usable));
        Assert.Equal(Secret, _cameras.Last("gate/main").Options.Password);
        AssertNoLoginInTheLog(Secret, "viewer");
    }

    [Fact]
    public async Task Two_cameras_with_one_id_are_refused_and_what_runs_under_that_id_stays()
    {
        await using MediaCore core = StartedCore(Camera("gate"));

        ApplyResult result = await core.ApplyAsync(Config(2, Camera("gate", mainPath: "one"), Camera("gate", mainPath: "two"), Camera("yard")));
        UntilSessions(2);

        CameraRefusal refusal = Assert.Single(result.Refused);
        Assert.Equal("gate", refusal.CameraId);
        Assert.Contains("more than once", refusal.Reason, StringComparison.Ordinal);
        Assert.Equal((1, 0, 0), (result.Started, result.Stopped, result.Restarted));
        Assert.Equal(1, _cameras.Began("gate/main"));
        Assert.Equal(["gate", "yard"], core.Configuration.Cameras.Select(camera => camera.Id).Order());
    }

    [Fact]
    public async Task A_configuration_whose_shared_part_cannot_be_used_is_refused_whole_and_changes_nothing()
    {
        await using MediaCore core = StartedCore(Camera("gate"));

        await Assert.ThrowsAsync<ArgumentException>(() => core.ApplyAsync(Config(2, Camera("gate", mainPath: "other"), Camera("yard")) with { SegmentLength = TimeSpan.Zero }));
        await Assert.ThrowsAsync<ArgumentException>(() => core.ApplyAsync(Config(3, Camera("yard")) with { GopCacheBytes = 0 }));

        Assert.Equal(1, core.Configuration.Version);
        Assert.Equal(["gate/main"], Ids(core));
        Assert.Equal(1, _cameras.Total);
        Assert.False(_cameras.Last("gate/main").ToldToStop);
    }

    [Fact]
    public async Task A_core_made_with_a_camera_that_cannot_be_used_runs_the_others_and_says_so()
    {
        await using MediaCore core = Started(NewCore(Config(1, Unusable("an address with a login in it"), Camera("gate"))));

        Assert.Equal(["gate/main"], Ids(core));
        Assert.Equal(["gate"], core.Configuration.Cameras.Select(camera => camera.Id));
        LoggedLine error = Assert.Single(_log.At(LogLevel.Error));
        Assert.Equal("bad", error.Properties["Camera"]);
        AssertNoLoginInTheLog(Secret, "viewer");
        Assert.Throws<ArgumentException>(() => NewCore(Config(1, Camera("gate")) with { SegmentLength = TimeSpan.Zero }));
    }

    [Fact]
    public async Task No_log_line_and_nothing_printed_holds_a_login()
    {
        const string Other = "0ther-s3cret";
        await using MediaCore core = StartedCore(Camera("gate", password: Secret, withSub: true), Camera("yard", password: Secret));

        ApplyResult changed = await core.ApplyAsync(Config(2, Camera("gate", password: Other, withSub: true), Camera("yard", password: Secret)));
        ApplyResult removed = await core.ApplyAsync(Config(3, Camera("gate", password: Other, withSub: true)));
        core.LogStatus();
        await core.StopAsync().WaitAsync(Soon);

        Assert.Equal(2, changed.Restarted);
        Assert.Equal(1, removed.Stopped);
        AssertNoLoginInTheLog(Secret, Other, "viewer");
        string printed = $"{core.Configuration} {core.Configuration.Cameras[0]} {changed} {removed}";
        Assert.DoesNotContain(Other, printed, StringComparison.Ordinal);
        Assert.DoesNotContain("viewer", printed, StringComparison.Ordinal);
        Assert.Contains(_log.At(LogLevel.Information), line => line.Message.Contains("login", StringComparison.Ordinal));
    }

    [Fact]
    public void A_camera_never_prints_its_password()
    {
        Assert.DoesNotContain("two", Camera("gate", password: "two").ToString(), StringComparison.Ordinal);
    }

    // ---- (f) a new camera that cannot be reached ----

    [Fact]
    public async Task A_new_camera_that_cannot_be_reached_does_not_hold_up_the_apply_or_the_others_and_keeps_trying()
    {
        _cameras.Behave("dead", StandInBehaviour.Unreachable);
        await using MediaCore core = StartedCore(Camera("gate"));

        ApplyResult result = await core.ApplyAsync(Config(2, Camera("dead", withSub: true), Camera("gate"), Camera("yard")));
        UntilSessions(2);

        Assert.Equal(new ApplyResult(Started: 3, 0, 0), Counts(result));
        Assert.Empty(result.Refused);
        Assert.Equal(StreamState.Receiving, Pipeline(core, "yard").State);
        Assert.Equal(1, _cameras.Began("gate/main"));

        // Its normal loop: it is tried again, and it is recorded once it answers.
        Until(() => _cameras.Attempts("dead/main") >= 2 && _cameras.Attempts("dead/sub") >= 2, "the dead camera was not tried again");
        Assert.Equal(StreamState.Reconnecting, Pipeline(core, "dead").State);
        _cameras.Behave("dead", StandInBehaviour.Obedient);
        Until(() => _cameras.Began("dead/main") == 1 && _cameras.Began("dead/sub") == 1, "the dead camera never came up");
        Until(() => Pipeline(core, "dead").State == StreamState.Receiving, "the dead camera is not received");
        Assert.Empty(_log.At(LogLevel.Error));
    }

    // ---- (g) stopping and applying at the same time ----

    [Fact]
    public async Task A_stop_during_an_apply_ends_the_applys_wait_at_once_and_the_apply_and_the_one_behind_it_say_they_were_not_applied()
    {
        _cameras.Behave("gate", StandInBehaviour.HeldUntilReleased);
        MediaCore core = Started(NewCore(Config(1, Camera("gate"), Camera("yard")), options: Patient()));
        StandInSession gate = _cameras.Last("gate/main");

        // The first apply waits for the gate camera, which the test holds; the second waits behind it.
        Task<ApplyResult> applying = core.ApplyAsync(Config(2, Camera("yard")));
        Until(() => gate.ToldToStop, "the gate camera was never told to stop");
        Task<ApplyResult> behind = core.ApplyAsync(Config(3, Camera("yard"), Camera("barn")));

        Task<bool> stopping = core.StopAsync();

        // Both are answered while the gate camera is still held: the apply did not wait for it any longer.
        await Assert.ThrowsAsync<InvalidOperationException>(() => applying.WaitAsync(Soon));
        await Assert.ThrowsAsync<InvalidOperationException>(() => behind.WaitAsync(Soon));
        Assert.False(gate.Ended);

        // The stop owns every stream now, the one the apply had begun to stop too, and ends them in order.
        gate.Release();
        bool clean = await stopping.WaitAsync(Soon);
        await core.DisposeAsync();

        Assert.True(clean);
        Assert.Equal(1, core.Configuration.Version);
        Assert.Equal(["gate/main", "yard/main"], Ids(core));
        Assert.All(core.Streams, stream => Assert.Equal(StreamState.Stopped, stream.State));
        Assert.Equal(2, _store.Segments.Count);
        Assert.All(_store.Segments, segment => Assert.True(segment.Completed));
        Assert.True(_cameras.Last("yard/main").Ended);
        Assert.Equal(0, _cameras.Attempts("barn/main"));
        Assert.Empty(_log.At(LogLevel.Error));
    }

    [Fact]
    public async Task A_stop_right_after_an_apply_was_asked_for_is_clean_and_leaves_no_stream_running()
    {
        MediaCore core = StartedCore(Camera("gate"), Camera("yard"));

        Task<ApplyResult> applying = core.ApplyAsync(Config(2, Camera("gate", mainPath: "other"), Camera("yard"), Camera("barn")));
        bool clean = await core.StopAsync().WaitAsync(Soon);
        await core.DisposeAsync();

        // Either it was applied before the stop, or it was not applied at all; it is never left half done.
        Exception? refused = await Record.ExceptionAsync(() => applying);
        Assert.True(refused is null or InvalidOperationException, $"{refused}");
        Assert.Equal(refused is null ? 2 : 1, core.Configuration.Version);
        Assert.Equal(refused is null ? 3 : 2, core.Streams.Count);
        Assert.True(clean);
        Assert.True(core.StoppedCleanly);
        Assert.All(core.Streams, stream => Assert.Equal(StreamState.Stopped, stream.State));
        Until(() => _cameras.Live("gate/main") + _cameras.Live("yard/main") + _cameras.Live("barn/main") == 0, "a session outlived the stop");
        Assert.All(_store.Segments, segment => Assert.True(segment.Completed));
        Assert.Empty(_log.At(LogLevel.Error));
    }

    [Fact]
    public async Task An_apply_that_outlasts_the_stop_is_answered_by_the_stop_and_adds_no_stream_once_the_stop_has_taken_its_list()
    {
        // The apply is held up, by a log line that does not return, after its wait and before it changes the set of streams.
        _cameras.Behave("yard", StandInBehaviour.Stuck);
        using var loggers = new GatedLogFactory(_log, holdAt: "yard/main did not stop");
        MediaCore core = Started(NewCore(
            Config(1, Camera("gate"), Camera("yard")),
            options: Options(receiverStop: TimeSpan.FromMilliseconds(300), budget: Minutes),
            loggers: loggers));

        Task<ApplyResult> applying = core.ApplyAsync(Config(2, Camera("gate"), Camera("barn")));
        await loggers.Held.WaitAsync(Soon);
        await core.StopAsync().WaitAsync(Soon);

        // The stop gave it as long as it gives a receiver and went on without it; its caller has been answered.
        await Assert.ThrowsAsync<InvalidOperationException>(() => applying.WaitAsync(Soon));
        Assert.Contains(_log.At(LogLevel.Error), line => line.Message.Contains("still being applied", StringComparison.Ordinal));

        // Let go, it gets to the point where it would change the set of streams, and changes nothing.
        loggers.LetGo();
        Until(() => _log.At(LogLevel.Warning).Count(line => line.Message.Contains("version 2 was not applied", StringComparison.Ordinal)) == 2, "the apply never came back");
        Assert.Equal(["gate/main", "yard/main"], Ids(core));
        Assert.Equal(1, core.Configuration.Version);
        Assert.Equal(0, _cameras.Attempts("barn/main"));
        Until(() => _cameras.Last("gate/main").Ended, "the gate camera's session did not end");
        await core.DisposeAsync();
    }

    [Fact]
    public async Task An_apply_that_has_changed_the_streams_is_answered_before_the_stop_completes()
    {
        // Held after the change, at the line that says so, and before its caller is answered.
        using var loggers = new GatedLogFactory(_log, holdAt: "keeps its session");
        MediaCore core = Started(NewCore(Config(1, Camera("gate")), options: Patient(), loggers: loggers));

        Task<ApplyResult> applying = core.ApplyAsync(Config(2, Camera("gate", mainSilence: TimeSpan.FromSeconds(45))));
        await loggers.Held.WaitAsync(Soon);
        Task<bool> stopping = core.StopAsync();

        // The stop waits for it. (A stop that did not would be done within this time on any machine that is not overloaded;
        // one that does is never done, so this cannot fail by being slow.)
        await Task.WhenAny(stopping, Task.Delay(TimeSpan.FromMilliseconds(300)));
        Assert.False(stopping.IsCompleted);
        loggers.LetGo();
        bool clean = await stopping.WaitAsync(Soon);

        Assert.True(applying.IsCompletedSuccessfully);
        ApplyResult result = await applying;
        Assert.Equal((ApplyOutcome.Applied, 2L, 1), (result.Outcome, result.Version, result.Adjusted));
        Assert.True(clean);
        Assert.Equal(2, core.Configuration.Version);
        await core.DisposeAsync();
    }

    [Fact]
    public async Task An_apply_that_took_effect_is_answered_as_applied_when_the_stop_gives_up_on_the_worker_after_the_swap()
    {
        // Held after the swap, at the line that says so, and before its caller is answered; the stop gives the worker
        // 300 ms and goes on without it. The worker is held until the test lets go, so those 300 ms can only run out.
        using var loggers = new GatedLogFactory(_log, holdAt: "keeps its session");
        MediaCore core = Started(NewCore(Config(1, Camera("gate")), options: Options(receiverStop: TimeSpan.FromMilliseconds(300), budget: Minutes), loggers: loggers));

        Task<ApplyResult> applying = core.ApplyAsync(Config(2, Camera("gate", mainSilence: TimeSpan.FromSeconds(45))));
        await loggers.Held.WaitAsync(Soon);
        await core.StopAsync().WaitAsync(Soon);

        // What runs is version 2, and that is what its caller is told: not "not applied".
        ApplyResult result = await applying.WaitAsync(Soon);
        Assert.Equal((ApplyOutcome.Applied, 2L, 1), (result.Outcome, result.Version, result.Adjusted));
        Assert.Equal(2, core.Configuration.Version);
        Assert.DoesNotContain(_log.At(LogLevel.Warning), line => line.Message.Contains("version 2 was not applied", StringComparison.Ordinal));

        // Let go, the worker says it was applied, once, and never that it was not.
        loggers.LetGo();
        Until(() => _log.Lines.Any(line => line.Message.Contains("Configuration version 2 applied", StringComparison.Ordinal)), "the worker never came back");
        Assert.DoesNotContain(_log.At(LogLevel.Warning), line => line.Message.Contains("version 2 was not applied", StringComparison.Ordinal));
        await core.DisposeAsync();
    }

    [Fact]
    public async Task A_retry_the_worker_has_taken_when_the_stop_begins_starts_nothing_and_says_so()
    {
        _cameras.Behave("dead", StandInBehaviour.RejectsLogin);
        _cameras.Behave("gate", StandInBehaviour.HeldUntilReleased);
        _cameras.Behave("yard", StandInBehaviour.HeldUntilReleased);
        MediaCore core = Started(NewCore(Config(1, Camera("dead"), Camera("gate"), Camera("yard")), options: Patient()), sessions: 2);
        Until(() => Pipeline(core, "dead").State == StreamState.Stopped, "the dead camera's stream did not stop");
        StandInSession gate = _cameras.Last("gate/main");
        StandInSession yard = _cameras.Last("yard/main");

        // The first apply waits for the gate camera. Behind it wait an apply and a retry, which the worker takes together.
        Task<ApplyResult> first = core.ApplyAsync(Config(2, Camera("dead"), Camera("gate", mainPath: "other"), Camera("yard")));
        Until(() => gate.ToldToStop, "the first configuration was never begun");
        _cameras.Behave("gate", StandInBehaviour.Obedient);
        Task<ApplyResult> second = core.ApplyAsync(Config(3, Camera("dead"), Camera("gate", mainPath: "other"), Camera("yard", mainPath: "other")));
        Task<int> retry = core.RetryAsync("dead");
        gate.Release();
        await first.WaitAsync(Soon);

        // Now the second apply waits for the yard camera, and the retry is the worker's next piece of work.
        Until(() => yard.ToldToStop, "the second configuration was never begun");
        _cameras.Behave("dead", StandInBehaviour.Obedient);
        Task<bool> stopping = core.StopAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => second.WaitAsync(Soon));
        await Assert.ThrowsAsync<InvalidOperationException>(() => retry.WaitAsync(Soon));
        yard.Release();
        Assert.True(await stopping.WaitAsync(Soon));
        Assert.Equal(1, _cameras.Attempts("dead/main"));
        Assert.Equal(2, core.Configuration.Version);
        await core.DisposeAsync();
    }

    [Fact]
    public void A_stream_prints_its_address_without_a_login()
    {
        var stream = new CoreStream(StreamRole.Main, new Uri($"rtsp://viewer:{Secret}@192.0.2.9/main?user=viewer&password={Secret}"), TimeSpan.FromSeconds(20), Recorded: true);

        string printed = stream.ToString();

        Assert.DoesNotContain(Secret, printed, StringComparison.Ordinal);
        Assert.DoesNotContain("viewer:", printed, StringComparison.Ordinal);
        Assert.Contains("192.0.2.9/main", printed, StringComparison.Ordinal);
        Assert.Contains("Main", printed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task After_the_stop_nothing_can_be_applied()
    {
        MediaCore core = StartedCore(Camera("gate"));
        await core.StopAsync().WaitAsync(Soon);

        await Assert.ThrowsAsync<InvalidOperationException>(() => core.ApplyAsync(Config(2, Camera("gate"), Camera("yard"))));
        await core.DisposeAsync();
        Assert.Equal(1, _cameras.Total);
    }

    [Fact]
    public async Task Before_the_start_nothing_can_be_applied()
    {
        await using MediaCore core = NewCore(Config(1, Camera("gate")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => core.ApplyAsync(Config(2, Camera("gate"), Camera("yard"))));
        Assert.Equal(1, core.Configuration.Version);
    }

    [Fact]
    public async Task A_kept_camera_keeps_its_session_its_settings_and_its_version_and_says_why()
    {
        await using MediaCore core = StartedCore(Camera("gate", password: Secret), Camera("yard"));
        StreamPipeline gate = Pipeline(core, "gate");

        // The control plane cannot describe the gate camera now: it sends nothing of it and asks for it to be kept.
        ApplyResult result = await core.ApplyAsync(Config(2, Camera("yard", mainPath: "other")), [new CameraHold("gate", "kept for a reason.", Refused: false)]);
        UntilSessions(3);

        Assert.Empty(result.Refused);
        Assert.Equal((2L, 0, 0, 1), (result.Version, result.Started, result.Stopped, result.Restarted));
        Assert.Same(gate, Pipeline(core, "gate"));
        Assert.False(_cameras.Last("gate/main").ToldToStop);
        Assert.Equal(1, _cameras.Began("gate/main"));
        CoreCamera kept = core.Configuration.Cameras.Single(camera => camera.Id == "gate");
        Assert.Equal(("viewer", Secret), (kept.UserName, kept.Password));
        Assert.Equal(2, core.Configuration.Version);
        Assert.Equal([new AppliedCamera("gate", 1, "kept for a reason."), new AppliedCamera("yard", 2, null)], core.Cameras);
    }

    [Fact]
    public async Task A_kept_camera_that_runs_nothing_stays_absent_and_one_also_listed_is_refused_as_two()
    {
        await using MediaCore core = StartedCore(Camera("gate"));

        ApplyResult result = await core.ApplyAsync(
            Config(2, Camera("gate", mainPath: "moved")),
            [new CameraHold("gate", "kept.", Refused: false), new CameraHold("ghost", "kept.", Refused: false)]);
        await IdleAsync(core);

        // Listed and kept at once is one id for two cameras: refused, so the gate camera runs as it ran.
        CameraRefusal refusal = Assert.Single(result.Refused);
        Assert.Equal("gate", refusal.CameraId);
        Assert.Contains("more than once", refusal.Reason, StringComparison.Ordinal);
        Assert.Equal(1, _cameras.Began("gate/main"));
        Assert.Equal(["gate"], core.Configuration.Cameras.Select(camera => camera.Id));
        Assert.Equal("rtsp://192.0.2.1/gate/main", core.Configuration.Cameras[0].Streams[0].Address.OriginalString);
        Assert.Equal(["gate"], core.Cameras.Select(camera => camera.CameraId));
    }

    [Fact]
    public async Task A_camera_refused_before_it_could_be_read_runs_on_as_it_ran_and_is_reported()
    {
        await using MediaCore core = StartedCore(Camera("gate"));

        ApplyResult result = await core.ApplyAsync(Config(2, Camera("yard")), [new CameraHold("gate", "unreadable.", Refused: true), new CameraHold("new", "unreadable too.", Refused: true)]);
        UntilSessions(2);

        Assert.Equal([new CameraRefusal("gate", "unreadable."), new CameraRefusal("new", "unreadable too.")], result.Refused);
        Assert.Equal(1, _cameras.Began("gate/main"));
        Assert.Equal(["gate/main", "yard/main"], Ids(core));
        Assert.Equal(
            [new AppliedCamera("gate", 1, "unreadable."), new AppliedCamera("new", null, "unreadable too."), new AppliedCamera("yard", 2, null)],
            core.Cameras);
    }
}
