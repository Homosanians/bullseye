using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Media.Retention;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// The control surface of serve mode without the transport, over a real core on stand-in cameras and a clock that only
/// the test moves. Waits are for things the cameras do, never for time to pass.
/// </summary>
public sealed class MediaControlTests : IAsyncDisposable
{
    private const string Password = "p-6d21-made-up-password";
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    private readonly TempDirectory _directory = new();
    private readonly InMemorySegmentStore _store = new();
    private readonly RecordedLog _log = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 14, 9, 0, 0, TimeSpan.Zero));
    private readonly SegmentIndex _index;
    private readonly MediaCore _core;
    private readonly AppliedConfigurationFile _saved;
    private readonly PreviewStreams _previews;
    private readonly MediaControl _control;
    private RetentionReport? _report;
    private int _sessions;

    public MediaControlTests()
    {
        _index = SegmentIndex.OpenOrRebuild(Path.Combine(_directory.Path, SegmentIndex.FileName), _store, _time, out _, fill: false, verify: false);
        _core = new MediaCore("volume", CoreConfiguration.Empty, _store, new RecordedLogFactory(_log), _time, static () => 0, new MediaCoreOptions { Sessions = Session, Index = _index });
        _saved = new AppliedConfigurationFile(Path.Combine(_directory.Path, AppliedConfigurationFile.FileName), new SecretBox(new byte[32], SecretPurposes.AppliedConfiguration));
        _previews = new PreviewStreams(_core.Services, _time, _log);
        _control = new MediaControl(_core, _saved, _previews, () => _report, _log, _time, ServeStart.Clean);
    }

    public async ValueTask DisposeAsync()
    {
        _stuck.TrySetResult();
        await _previews.DisposeAsync();
        await _core.DisposeAsync();
        _index.Dispose();
        _directory.Dispose();
    }

    private const string FirstOutageId = "0123456789abcdef";
    private const string SecondOutageId = "fedcba9876543210";

    /// <summary>A control whose journal holds two outages not yet acknowledged (and the one the start works out from the run before).</summary>
    private async Task<(MediaControl Control, RunJournalService Journal)> ControlWithOutagesAsync()
    {
        DateTimeOffset before = _time.GetUtcNow().AddHours(-3);
        string path = Path.Combine(_directory.Path, RunJournalFile.FileName);
        Outage First() => new(FirstOutageId, before.AddHours(-2), before.AddHours(-1), OutageReason.LostPower, null, null);
        Outage Second() => new(SecondOutageId, before.AddMinutes(-30), before.AddMinutes(-20), OutageReason.Updated, "1.0.0+old", "1.0.1+new");
        RunJournalFile.Write(path, new RunJournal(before, "1.0.0+old", "boot-a", before, [First(), Second()]));
        var journal = new RunJournalService(path, _time, "1.0.1+new", "boot-a");
        await journal.StartAsync(CancellationToken.None);
        var control = new MediaControl(_core, _saved, _previews, () => _report, _log, _time, ServeStart.Clean) { Journal = journal };
        return (control, journal);
    }

    [Fact]
    public async Task The_status_lists_the_outages_not_yet_acknowledged()
    {
        (MediaControl control, RunJournalService journal) = await ControlWithOutagesAsync();
        using (journal)
        {
            Wire.StatusReply status = control.Status();

            Assert.Equal(journal.Pending.Select(outage => outage.Id), status.Outages.Select(outage => outage.Id));
            Assert.Equal([FirstOutageId, SecondOutageId], status.Outages.Select(outage => outage.Id).Take(2));
            Wire.Outage updated = status.Outages[1];
            Assert.Equal((Wire.OutageReason.Updated, "1.0.0+old", "1.0.1+new"), (updated.Reason, updated.FromVersion, updated.ToVersion));
            Assert.Equal((journal.Pending[1].StartUtc.ToUnixTimeMilliseconds(), journal.Pending[1].EndUtc.ToUnixTimeMilliseconds()), (updated.StartUnixMs, updated.EndUnixMs));
            Assert.Equal(Wire.OutageReason.LostPower, status.Outages[0].Reason);
            await journal.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Acknowledging_an_outage_takes_it_out_of_the_status()
    {
        (MediaControl control, RunJournalService journal) = await ControlWithOutagesAsync();
        using (journal)
        {
            int before = control.Status().Outages.Count;

            control.AcknowledgeOutages(new Wire.AcknowledgeOutagesRequest { Ids = { FirstOutageId } });

            Wire.StatusReply status = control.Status();
            Assert.Equal(before - 1, status.Outages.Count);
            Assert.DoesNotContain(status.Outages, outage => outage.Id == FirstOutageId);
            Assert.Contains(status.Outages, outage => outage.Id == SecondOutageId);
            await journal.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Acknowledging_an_unknown_id_changes_nothing()
    {
        (MediaControl control, RunJournalService journal) = await ControlWithOutagesAsync();
        using (journal)
        {
            string[] before = [.. control.Status().Outages.Select(outage => outage.Id)];

            control.AcknowledgeOutages(new Wire.AcknowledgeOutagesRequest { Ids = { "0000000000000000" } });

            Assert.Equal(before, control.Status().Outages.Select(outage => outage.Id));
            await journal.StopAsync(CancellationToken.None);
        }
    }

    private void Start()
    {
        _core.Start();
        Assert.True(SpinWait.SpinUntil(() => _index.IsComplete, Soon), "the index was never reconciled");
    }

    /// <summary>Four seconds of video with a keyframe a second (with 2 s segments, one closed segment and an open one); a path that ends in "dead" refuses the login instead, one in "silent" sends nothing.</summary>
    private RtspSessionRunner Session(RtspStreamOptions options, RtspStreamCallbacks callbacks) => async cancellation =>
    {
        if (options.Address.AbsolutePath.EndsWith("dead", StringComparison.Ordinal))
        {
            return new RtspSessionEnd(RtspEndReason.AuthenticationFailed, 0, "the camera answered 401");
        }

        if (options.Address.AbsolutePath.EndsWith("chatty", StringComparison.Ordinal))
        {
            // A camera that repeats an address with a login in what it says.
            return new RtspSessionEnd(RtspEndReason.AuthenticationFailed, 0, $"see rtsp://viewer:{Password}@192.0.2.1/x?password={Password}");
        }

        if (options.Address.AbsolutePath.EndsWith("refused", StringComparison.Ordinal))
        {
            // A camera that turns down the stream's SETUP every time; the receiver keeps trying, so the stream never stops for good.
            return new RtspSessionEnd(RtspEndReason.Refused, 0, "SETUP answered 454 Session Not Found");
        }

        if (options.Address.AbsolutePath.EndsWith("refusedonce", StringComparison.Ordinal))
        {
            // Refused the first time; the next session is set up and played, and then no picture comes.
            if (Interlocked.Increment(ref _refusalsOnce) == 1)
            {
                return new RtspSessionEnd(RtspEndReason.Refused, 0, "SETUP answered 454 Session Not Found");
            }

            callbacks.Tracks(new RtspStreamTracks(VideoCodec.H264, null));
            _setUpAfterRefusal.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
        }

        if (options.Address.AbsolutePath.EndsWith("silent", StringComparison.Ordinal))
        {
            // Connected, and no picture ever comes.
            callbacks.Tracks(new RtspStreamTracks(VideoCodec.H264, null));
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
        }

        // A path that ends in "opus" has stereo Opus audio beside its video.
        callbacks.Tracks(new RtspStreamTracks(
            VideoCodec.H264,
            options.Address.AbsolutePath.EndsWith("opus", StringComparison.Ordinal) ? new RtspAudioTrack("OPUS", 48000, OpusDepacketizer.Head(2)) { Channels = 2 } : null));
        for (int frame = 0; frame < 100; frame++)
        {
            callbacks.Video(frame % 25 == 0 ? Key(frame * F) : Delta(frame * F));
        }

        Interlocked.Increment(ref _sessions);
        if (options.Address.AbsolutePath.EndsWith("stuck", StringComparison.Ordinal))
        {
            // Told to stop, it does not until the test lets it go: a camera whose connection hangs on the way out.
            await _stuck.Task;
            return new RtspSessionEnd(RtspEndReason.Canceled, 100, "let go");
        }

        await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
        return new RtspSessionEnd(RtspEndReason.Canceled, 100, "never reached");
    };

    private readonly TaskCompletionSource _stuck = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _setUpAfterRefusal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _refusalsOnce;

    private void UntilSessions(int count) => Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref _sessions) >= count, Soon), $"fewer than {count} sessions");

    private static Wire.CameraSettings Camera(string id, string path = "main", bool login = false) => new()
    {
        Id = id,
        UserName = login ? "viewer" : string.Empty,
        Password = login ? Password : string.Empty,
        Retention = new Wire.RetentionSettings { TotalDays = 30 },
        Streams = { new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = $"rtsp://192.0.2.1/{id}/{path}", SilenceSeconds = 20, Recorded = true } },
    };

    private static Wire.DesiredConfiguration Desired(long version, params Wire.CameraSettings[] cameras)
    {
        var desired = new Wire.DesiredConfiguration { Version = version, SegmentSeconds = 2, SpaceLimitPercent = 90, GlobalRetention = new Wire.RetentionSettings { TotalDays = 30 } };
        desired.Cameras.AddRange(cameras);
        return desired;
    }

    [Fact]
    public void The_status_names_why_frames_were_dropped()
    {
        var stream = new StreamStatus("porch", StreamRole.Main, StreamState.Receiving, null, 0, 0, default, 0, 8, 0, null)
        {
            SlowDisk = new SlowDiskState(false, null, null, 0, FramesDroppedSlowDisk: 5, FramesDroppedTooLarge: 2, FramesDroppedWriterStopped: 1, 0, null),
        };

        Wire.StreamStatus wired = MediaControl.Wired(stream);

        Assert.Equal((5L, 2L, 1L), (wired.FramesDroppedSlowDisk, wired.FramesDroppedTooLarge, wired.FramesDroppedWriterStopped));
    }

    [Fact]
    public void The_status_carries_the_write_queue_use()
    {
        Assert.True(_core.Budget.TryReserve(StreamRole.Main, 1234, out WriteQueueReservation? held));
        try
        {
            WriteQueueUsage budget = _core.Budget.Snapshot();

            Wire.StatusReply status = _control.Status();

            Assert.Equal((budget.UsedBytes, budget.TotalBytes), (status.WriteQueueUsedBytes, status.WriteQueueBudgetBytes));
            Assert.Equal(1234, status.WriteQueueUsedBytes);
            Assert.True(status.WriteQueueBudgetBytes > 0);
        }
        finally
        {
            held.Release();
        }
    }

    [Fact]
    public void The_status_carries_the_disk_write_totals()
    {
        _core.DiskWrites.Wrote(_core.DiskWrites.Start());
        DiskWriteTotals totals = _core.DiskWrites.Snapshot();

        Wire.StatusReply status = _control.Status();

        Assert.Equal((totals.Writes, totals.Seconds), (status.DiskWrites, status.DiskWriteSeconds));
        Assert.True(status.DiskWrites >= 1);
    }

    [Fact]
    public async Task The_status_reports_the_audio_a_stream_carries()
    {
        Start();

        await _control.ApplyAsync(Desired(1, Camera("porch", path: "opus")));
        UntilSessions(1);

        Wire.StreamStatus stream = Assert.Single(_control.Status().Streams);
        Assert.Equal(("OPUS", 48000, 2, 0L), (stream.AudioCodec, stream.AudioSampleRate, stream.AudioChannels, stream.AudioFramesDropped));
    }

    [Fact]
    public async Task Applying_starts_the_cameras_saves_what_runs_and_the_status_reports_them()
    {
        Start();

        Wire.ApplyReply reply = await _control.ApplyAsync(Desired(4, Camera("gate", login: true)));
        UntilSessions(1);

        Assert.Equal((4L, Wire.ApplyOutcome.Applied, 1, 0, 0), (reply.AppliedVersion, reply.Outcome, reply.StreamsStarted, reply.StreamsStopped, reply.StreamsRestarted));
        Assert.Empty(reply.Refused);
        CoreConfiguration saved = _saved.Load()!;
        Assert.Equal(4, saved.Version);
        Assert.Equal(("viewer", Password), (saved.Cameras[0].UserName, saved.Cameras[0].Password));

        Wire.StatusReply status = _control.Status();
        Assert.Equal((4L, Wire.ContractRevision.Current, _time.GetUtcNow().ToUnixTimeMilliseconds()), (status.AppliedVersion, status.ContractRevision, status.StartedUnixMs));
        Wire.StreamStatus stream = Assert.Single(status.Streams);
        Assert.Equal(("gate", Wire.StreamRole.Main, Wire.StreamStatusState.Receiving, "avc1.64001F", 640), (stream.CameraId, stream.Role, stream.State, stream.Codec, stream.Width));
        Assert.Equal(25, stream.FramesPerSecond, precision: 3);
        Assert.Equal(1, stream.GopSeconds, precision: 3);
        Assert.True(stream.FramesReceived > 0);
        Assert.True(stream.FramesWritten <= stream.FramesReceived);
        Assert.Equal(At(99 * F).ToUtc().ToUnixTimeMilliseconds(), stream.LastFrameUnixMs);
        Assert.Equal((string.Empty, 0, 0, 0L), (stream.AudioCodec, stream.AudioSampleRate, stream.AudioChannels, stream.AudioFramesDropped));
        Wire.CameraState camera = Assert.Single(status.Cameras);
        Assert.Equal(("gate", 4L, string.Empty), (camera.CameraId, camera.RunsVersion, camera.RefusedReason));
        Assert.Empty(status.Alerts);
        Assert.Null(status.Storage);
    }

    [Fact]
    public async Task A_configuration_whose_shared_part_cannot_be_run_changes_nothing_is_not_saved_and_says_why_plainly()
    {
        Start();
        await _control.ApplyAsync(Desired(4, Camera("gate")));
        Wire.DesiredConfiguration broken = Desired(5, Camera("gate"), Camera("yard"));
        broken.SegmentSeconds = 601;

        ArgumentException refused = await Assert.ThrowsAsync<ArgumentException>(() => _control.ApplyAsync(broken));

        Assert.Equal("The segment length must be between 2 and 600 seconds.", refused.Message);
        Assert.Equal(4, _control.Status().AppliedVersion);
        Assert.Equal(["gate"], _core.Configuration.Cameras.Select(camera => camera.Id));
        Assert.Equal(4, _saved.Load()!.Version);
    }

    [Fact]
    public async Task A_camera_that_cannot_be_run_is_refused_alone_and_the_rest_is_applied_and_saved()
    {
        Start();
        Wire.CameraSettings bad = Camera("bad");
        bad.Streams[0].Address = $"rtsp://viewer:{Password}@192.0.2.1/bad";

        Wire.ApplyReply reply = await _control.ApplyAsync(Desired(4, Camera("gate"), Camera("../escape"), bad));
        UntilSessions(1);

        Assert.Equal((Wire.ApplyOutcome.Applied, 4L), (reply.Outcome, reply.AppliedVersion));
        Assert.Equal(["../escape", "bad"], reply.Refused.Select(refusal => refusal.CameraId).Order(StringComparer.Ordinal));
        Assert.All(reply.Refused, refusal => Assert.DoesNotContain(Password, refusal.Reason, StringComparison.Ordinal));
        Assert.Equal(["gate"], _saved.Load()!.Cameras.Select(camera => camera.Id));
        Assert.Contains(_control.Status().Cameras, camera => camera.CameraId == "bad" && !camera.HasRunsVersion && camera.RefusedReason.Length > 0);
    }

    [Fact]
    public async Task A_kept_camera_runs_on_with_its_login_and_is_saved_as_it_runs_and_reported_with_its_version()
    {
        Start();
        await _control.ApplyAsync(Desired(4, Camera("gate", login: true), Camera("yard")));
        UntilSessions(2);
        StreamPipeline gate = _core.Streams.Single(stream => stream.CameraId == "gate");

        // The control plane cannot open the gate camera's login any more: it lists it as kept and changes the yard camera.
        Wire.DesiredConfiguration next = Desired(5, Camera("yard", path: "moved"));
        next.KeptCameras.Add("gate");
        Wire.ApplyReply reply = await _control.ApplyAsync(next);
        UntilSessions(3);

        Assert.Equal((Wire.ApplyOutcome.Applied, 0, 0, 1), (reply.Outcome, reply.StreamsStarted, reply.StreamsStopped, reply.StreamsRestarted));
        Assert.Empty(reply.Refused);
        Assert.Same(gate, _core.Streams.Single(stream => stream.CameraId == "gate"));
        CoreConfiguration saved = _saved.Load()!;
        Assert.Equal(5, saved.Version);
        CoreCamera kept = saved.Cameras.Single(camera => camera.Id == "gate");
        Assert.Equal(("viewer", Password, "rtsp://192.0.2.1/gate/main"), (kept.UserName, kept.Password, kept.Streams[0].Address.OriginalString));
        Wire.CameraState state = _control.Status().Cameras.Single(camera => camera.CameraId == "gate");
        Assert.Equal((4L, WireMapping.KeptReason), (state.RunsVersion, state.RefusedReason));
    }

    [Fact]
    public async Task What_became_of_each_push_and_each_save_is_measured_on_the_cores_meter()
    {
        using var readings = new Bullseye.Tests.Unit.ControlHost.MeterReadings(_core.Meter);
        Start();
        await _control.ApplyAsync(Desired(4, Camera("gate")));
        await _control.ApplyAsync(Desired(3, Camera("gate")));
        Wire.DesiredConfiguration broken = Desired(5);
        broken.Version = 0;
        await Assert.ThrowsAsync<ArgumentException>(() => _control.ApplyAsync(broken));
        readings.Collect();

        Assert.Equal((1L, 1L, 1L), (readings.Sum("bullseye.serve.pushes", "outcome", "applied"), readings.Sum("bullseye.serve.pushes", "outcome", "older_version"), readings.Sum("bullseye.serve.pushes", "outcome", "refused")));
        Assert.Equal(1, readings.Sum("bullseye.serve.saves", "outcome", "saved"));
        Assert.Equal(0, readings.Last("bullseye.serve.previews"));
    }

    [Fact]
    public async Task An_older_version_is_answered_with_the_one_that_runs_and_is_not_saved()
    {
        Start();
        await _control.ApplyAsync(Desired(6, Camera("gate")));

        Wire.ApplyReply reply = await _control.ApplyAsync(Desired(5, Camera("yard")));

        Assert.Equal((Wire.ApplyOutcome.OlderVersion, 6L, 0), (reply.Outcome, reply.AppliedVersion, reply.StreamsStarted));
        Assert.Equal(["gate"], _saved.Load()!.Cameras.Select(camera => camera.Id));
    }

    [Fact]
    public async Task A_core_that_does_not_run_cannot_be_applied_to_and_says_so_as_not_ready()
    {
        await Assert.ThrowsAsync<MediaCoreNotReadyException>(() => _control.ApplyAsync(Desired(4, Camera("gate"))));
        Assert.Null(_saved.Load());
    }

    [Fact]
    public async Task Coverage_and_segments_come_from_the_index_in_unix_milliseconds()
    {
        Start();
        await _control.ApplyAsync(Desired(4, Camera("gate")));
        long from = StartUtc.ToUnixTimeMilliseconds();
        var asked = new Wire.SegmentsRequest { CameraId = "gate", Role = Wire.StreamRole.Main, FromUnixMs = from, ToUnixMs = from + 60_000 };
        Assert.True(SpinWait.SpinUntil(() => _control.Segments(asked).Segments.Count >= 2, Soon));

        Wire.SegmentsReply segments = _control.Segments(asked);
        Wire.CoverageReply coverage = _control.Coverage(new Wire.CoverageRequest { CameraId = "gate", FromUnixMs = from, ToUnixMs = from + 60_000 });

        Assert.Equal((from, 2_000L, false), (segments.Segments[0].StartUnixMs, segments.Segments[0].DurationMs, segments.Segments[0].Open));
        Assert.True(segments.Segments[^1].Open);
        Assert.Equal([Wire.StreamRole.Main, Wire.StreamRole.Sub], coverage.Streams.Select(stream => stream.Role));
        Assert.Equal(from, Assert.Single(coverage.Streams[0].Ranges).StartUnixMs);
        Assert.Empty(coverage.Streams[1].Ranges);
        Assert.Throws<ArgumentException>(() => _control.Coverage(new Wire.CoverageRequest { CameraId = "../escape", FromUnixMs = 0, ToUnixMs = 1 }));
        Assert.Throws<ArgumentException>(() => _control.Coverage(new Wire.CoverageRequest { CameraId = "gate", FromUnixMs = 2, ToUnixMs = 1 }));
        Assert.Throws<ArgumentException>(() => _control.Segments(new Wire.SegmentsRequest { CameraId = "gate", FromUnixMs = 0, ToUnixMs = 1 }));
    }

    /// <summary>A closed segment of "yard" written straight into the index: starting <paramref name="startSeconds"/> after the harness's start.</summary>
    private void Indexed(StreamRole role, double startSeconds, double seconds, long bytes = 1_000)
    {
        var id = new SegmentId("yard", role, StartUtc.AddSeconds(startSeconds));
        _index.Opened(id, 100);
        _index.Grown(id, bytes, (long)(seconds * S), new KeyframeEntry(0, 100));
        _index.Closed(id);
    }

    private Wire.CoverageReply CoverageOf(double fromSeconds, double toSeconds) => _control.Coverage(new Wire.CoverageRequest
    {
        CameraId = "yard",
        FromUnixMs = StartUtc.AddSeconds(fromSeconds).ToUnixTimeMilliseconds(),
        ToUnixMs = StartUtc.AddSeconds(toSeconds).ToUnixTimeMilliseconds(),
    });

    private static (double Start, double End)[] Seconds(IEnumerable<Wire.TimeRange> ranges) =>
        [.. ranges.Select(range => ((range.StartUnixMs - StartUtc.ToUnixTimeMilliseconds()) / 1000.0, (range.EndUnixMs - StartUtc.ToUnixTimeMilliseconds()) / 1000.0))];

    private static Wire.FootageDaysRequest DaysAsked(params long[] boundariesUnixMs)
    {
        var request = new Wire.FootageDaysRequest { CameraId = "yard" };
        request.BoundariesUnixMs.AddRange(boundariesUnixMs);
        return request;
    }

    [Fact]
    public void Footage_days_of_two_days_have_both_roles_in_each_in_unix_milliseconds()
    {
        long day = 86_400_000;
        long start = StartUtc.ToUnixTimeMilliseconds();
        Indexed(StreamRole.Main, 0, 60);
        Indexed(StreamRole.Main, 300, 60);

        Wire.FootageDaysReply reply = _control.FootageDays(DaysAsked(start, start + day, start + (2 * day)));

        Assert.Equal(2, reply.Days.Count);
        Assert.All(reply.Days, d => Assert.Equal([Wire.StreamRole.Main, Wire.StreamRole.Sub], d.Streams.Select(stream => stream.Role)));
        Wire.FootageDayStream main = reply.Days[0].Streams[0];
        Assert.Equal((120_000L, 1, 0L, start, start + 360_000), (main.RecordedMs, main.Holes, main.DroppedMs, main.FirstUnixMs, main.LastUnixMs));
        Assert.Equal((0L, 0L, 0L), (reply.Days[0].Streams[1].RecordedMs, reply.Days[0].Streams[1].FirstUnixMs, reply.Days[1].Streams[0].RecordedMs));
    }

    [Fact]
    public void Footage_days_refuse_boundaries_that_are_few_many_equal_or_negative()
    {
        long start = StartUtc.ToUnixTimeMilliseconds();
        long[] many = [.. Enumerable.Range(0, 33).Select(i => start + (i * 1_000L))];
        long[] exactly32 = [.. many.Take(32)];

        Assert.Throws<ArgumentException>(() => _control.FootageDays(DaysAsked(start)));
        Assert.Throws<ArgumentException>(() => _control.FootageDays(DaysAsked()));
        Assert.Throws<ArgumentException>(() => _control.FootageDays(DaysAsked(many)));
        Assert.Throws<ArgumentException>(() => _control.FootageDays(DaysAsked(start, start)));
        Assert.Throws<ArgumentException>(() => _control.FootageDays(DaysAsked(start + 1_000, start)));
        Assert.Throws<ArgumentException>(() => _control.FootageDays(DaysAsked(-1, start)));
        Assert.Throws<ArgumentException>(() => _control.FootageDays(new Wire.FootageDaysRequest { CameraId = "../escape", BoundariesUnixMs = { 0, 1 } }));
        Assert.Equal(31, _control.FootageDays(DaysAsked(exactly32)).Days.Count);
    }

    [Fact]
    public void A_drop_is_a_hole_in_its_streams_coverage_also_inside_one_segment_and_where_neighbours_would_be_joined()
    {
        Indexed(StreamRole.Main, 0, 60);
        Indexed(StreamRole.Main, 60.5, 59.5);
        Indexed(StreamRole.Sub, 0, 120);
        _index.Dropped(new DropRange("yard", StreamRole.Main, StartUtc.AddSeconds(20), StartUtc.AddSeconds(30), DropCause.WriterBehind));
        _index.Dropped(new DropRange("yard", StreamRole.Main, StartUtc.AddSeconds(60), StartUtc.AddSeconds(60.5), DropCause.StorageFailure));

        Wire.CoverageReply coverage = CoverageOf(0, 120);

        Assert.Equal([(0, 20), (30, 60), (60.5, 120)], Seconds(coverage.Streams[0].Ranges));
        Assert.Equal([(0, 120)], Seconds(coverage.Streams[1].Ranges));
        Assert.Equal([Wire.DropCause.WriterBehind, Wire.DropCause.StorageFailure], coverage.Drops.Select(drop => drop.Cause));
        Assert.All(coverage.Drops, drop => Assert.Equal(Wire.StreamRole.Main, drop.Role));
    }

    [Fact]
    public void A_stall_splits_the_range_of_its_stream_only_and_is_not_told_as_a_drop_and_a_segment_without_gaps_is_as_before()
    {
        Indexed(StreamRole.Main, 0, 60);
        Indexed(StreamRole.Sub, 0, 60);
        Indexed(StreamRole.Main, 60, 60);
        _index.Dropped(new DropRange("yard", StreamRole.Main, StartUtc.AddSeconds(20), StartUtc.AddSeconds(21.5), DropCause.Stall));

        Wire.CoverageReply coverage = CoverageOf(0, 120);

        Assert.Equal([(0, 20), (21.5, 120)], Seconds(coverage.Streams[0].Ranges));
        Assert.Equal([(0, 60)], Seconds(coverage.Streams[1].Ranges));
        Assert.Empty(coverage.Drops);
    }

    [Fact]
    public void A_camera_that_went_quiet_for_23_seconds_between_two_files_is_a_hole_of_main_alone_that_sub_covers_and_the_next_footage_starts_after_it()
    {
        // The box's nvt, 2026-10-25: a file of main ends 55.001 s in, the camera is quiet, and the next
        // file begins 78.343 s in (13:40:06.386 and 13:40:29.729 on the clock). Sub is written throughout,
        // and main stalled for under a second twice more in the second file.
        Indexed(StreamRole.Main, 0, 55.001);
        Indexed(StreamRole.Main, 78.343, 61.589);
        Indexed(StreamRole.Sub, 7, 64.5);
        Indexed(StreamRole.Sub, 71.5, 64.5);
        _index.Dropped(new DropRange("yard", StreamRole.Main, StartUtc.AddSeconds(107), StartUtc.AddSeconds(107.9), DropCause.Stall));

        Wire.CoverageReply coverage = CoverageOf(0, 200);

        Assert.Equal([(0, 55.001), (78.343, 107), (107.9, 139.932)], Seconds(coverage.Streams[0].Ranges));
        Assert.Equal([(7, 136)], Seconds(coverage.Streams[1].Ranges));
        Assert.Empty(coverage.Drops);
        // The next footage of main from inside the hole, and from the last second of the file before it.
        Assert.Equal([(78.343, 107)], Seconds(NextOf(60).Ranges));
        Assert.Equal([(54.0, 55.001)], Seconds(NextOf(54).Ranges));
        Assert.Equal([(78.343, 107)], Seconds(NextOf(55.5).Ranges));
    }

    [Fact]
    public void Coverage_and_drops_are_clipped_to_the_range_asked_oldest_first_and_a_camera_away_is_a_hole_without_a_drop()
    {
        Indexed(StreamRole.Main, 0, 60);
        Indexed(StreamRole.Main, 300, 60);
        _index.Dropped(new DropRange("yard", StreamRole.Main, StartUtc.AddSeconds(50), StartUtc.AddSeconds(70), DropCause.WriterBehind));

        Wire.CoverageReply coverage = CoverageOf(10, 330);

        Assert.Equal([(10, 50), (300, 330)], Seconds(coverage.Streams[0].Ranges));
        Assert.Equal([(50, 70)], Seconds(coverage.Drops.Select(drop => drop.Range)));
        Assert.Equal([(55, 60)], Seconds(CoverageOf(55, 60).Drops.Select(drop => drop.Range)));
    }

    [Fact]
    public void The_media_core_answers_coverage_for_any_range_the_31_day_cap_is_the_control_hosts()
    {
        Indexed(StreamRole.Main, 0, 60);
        Indexed(StreamRole.Main, 399 * 86_400.0, 60);

        Wire.CoverageReply coverage = CoverageOf(-86_400, 400 * 86_400.0);

        Assert.Equal([(0, 60), (399 * 86_400.0, (399 * 86_400.0) + 60)], Seconds(coverage.Streams[0].Ranges));
    }

    private Wire.FootageReply NextOf(double afterSeconds, int count = 1, Wire.StreamRole role = Wire.StreamRole.Main) => _control.NextFootage(new Wire.NextFootageRequest
    {
        CameraId = "yard",
        Role = role,
        AfterUnixMs = StartUtc.AddSeconds(afterSeconds).ToUnixTimeMilliseconds(),
        Count = count,
    });

    private Wire.FootageReply PreviousOf(double beforeSeconds, int count = 1) => _control.PreviousFootage(new Wire.PreviousFootageRequest
    {
        CameraId = "yard",
        Role = Wire.StreamRole.Main,
        BeforeUnixMs = StartUtc.AddSeconds(beforeSeconds).ToUnixTimeMilliseconds(),
        Count = count,
    });

    [Fact]
    public void Next_and_previous_footage_come_from_the_index_in_unix_milliseconds_however_far_apart()
    {
        Indexed(StreamRole.Main, 0, 60);
        Indexed(StreamRole.Main, 60, 60);
        Indexed(StreamRole.Main, 300 * 86_400.0, 60);

        Assert.Equal([(0, 120)], Seconds(NextOf(-86_400).Ranges));
        Assert.Equal([(0, 120), (300 * 86_400.0, (300 * 86_400.0) + 60)], Seconds(NextOf(-86_400, count: 2).Ranges));
        Assert.Equal([(300 * 86_400.0, (300 * 86_400.0) + 60)], Seconds(NextOf(120).Ranges));
        Assert.Equal([(0, 120)], Seconds(PreviousOf(300 * 86_400.0).Ranges));
        Assert.Empty(NextOf((300 * 86_400.0) + 60).Ranges);
        Assert.Empty(PreviousOf(0).Ranges);
        Assert.Empty(NextOf(-86_400, role: Wire.StreamRole.Sub).Ranges);
    }

    [Fact]
    public void A_drop_is_a_hole_in_next_and_previous_footage_as_in_coverage()
    {
        Indexed(StreamRole.Main, 0, 60);
        Indexed(StreamRole.Main, 300, 60);
        _index.Dropped(new DropRange("yard", StreamRole.Main, StartUtc.AddSeconds(300), StartUtc.AddSeconds(310), DropCause.WriterBehind));
        _index.Dropped(new DropRange("yard", StreamRole.Main, StartUtc.AddSeconds(50), StartUtc.AddSeconds(60), DropCause.StorageFailure));

        // A moment inside the drop: the footage starts again after it, not at the moment.
        Assert.Equal([(310, 360)], Seconds(NextOf(305).Ranges));
        Assert.Equal([(310, 360)], Seconds(NextOf(100).Ranges));
        Assert.Equal([(0, 50)], Seconds(PreviousOf(200).Ranges));
        Assert.Equal([(0, 50), (310, 360)], Seconds(NextOf(-10, count: 2).Ranges));
    }

    [Fact]
    public void A_range_a_drop_takes_whole_leaves_the_next_range_to_answer_with()
    {
        Indexed(StreamRole.Main, 0, 60);
        Indexed(StreamRole.Main, 300, 60);
        _index.Dropped(new DropRange("yard", StreamRole.Main, StartUtc, StartUtc.AddSeconds(60), DropCause.WriterBehind));

        Assert.Equal([(300, 360)], Seconds(NextOf(-10).Ranges));
    }

    [Fact]
    public void Ranges_that_drops_take_whole_are_read_past_so_an_empty_answer_means_no_footage_that_way()
    {
        // Three ranges dropped whole, then footage: more than the one range over the count that one read asks for.
        for (int i = 0; i < 4; i++)
        {
            Indexed(StreamRole.Main, i * 300, 60);
        }

        for (int i = 0; i < 3; i++)
        {
            _index.Dropped(new DropRange("yard", StreamRole.Main, StartUtc.AddSeconds(i * 300), StartUtc.AddSeconds((i * 300) + 60), DropCause.StorageFailure));
        }

        Assert.Equal([(900, 960)], Seconds(NextOf(-10).Ranges));
        Assert.Equal([(900, 960)], Seconds(NextOf(-10, count: 3).Ranges));
        Assert.Empty(PreviousOf(900).Ranges);
        Assert.Equal([(900, 960)], Seconds(PreviousOf(2_000, count: 2).Ranges));
        Assert.Empty(NextOf(960).Ranges);
    }

    [Fact]
    public void More_dropped_ranges_than_the_lookup_reads_past_is_unavailable_never_an_empty_answer()
    {
        int dropped = MediaControl.FootagePasses * 2;
        for (int i = 0; i <= dropped; i++)
        {
            Indexed(StreamRole.Main, i * 300, 60);
        }

        for (int i = 0; i < dropped; i++)
        {
            _index.Dropped(new DropRange("yard", StreamRole.Main, StartUtc.AddSeconds(i * 300), StartUtc.AddSeconds((i * 300) + 60), DropCause.StorageFailure));
        }

        Assert.Throws<MediaCoreNotReadyException>(() => NextOf(-10));
    }

    [Fact]
    public void The_extent_is_each_streams_oldest_start_and_newest_end()
    {
        Assert.Empty(_control.Extent(new Wire.ExtentRequest { CameraId = "yard" }).Streams);
        Indexed(StreamRole.Main, 0, 60);
        Indexed(StreamRole.Main, 300 * 86_400.0, 60);

        Wire.StreamExtent extent = Assert.Single(_control.Extent(new Wire.ExtentRequest { CameraId = "yard" }).Streams);

        Assert.Equal(Wire.StreamRole.Main, extent.Role);
        Assert.Equal([(0, (300 * 86_400.0) + 60)], Seconds([extent.Range]));
    }

    [Theory]
    [InlineData("../escape", Wire.StreamRole.Main, 0, 1)]
    [InlineData("yard", Wire.StreamRole.Unspecified, 0, 1)]
    [InlineData("yard", Wire.StreamRole.Main, -1, 1)]
    [InlineData("yard", Wire.StreamRole.Main, 0, 0)]
    [InlineData("yard", Wire.StreamRole.Main, 0, 11)]
    public void A_footage_lookup_that_cannot_be_used_is_refused(string camera, Wire.StreamRole role, long atUnixMs, int count)
    {
        Assert.Throws<ArgumentException>(() => _control.NextFootage(new Wire.NextFootageRequest { CameraId = camera, Role = role, AfterUnixMs = atUnixMs, Count = count }));
        Assert.Throws<ArgumentException>(() => _control.PreviousFootage(new Wire.PreviousFootageRequest { CameraId = camera, Role = role, BeforeUnixMs = atUnixMs, Count = count }));
    }

    [Fact]
    public void An_extent_of_an_id_that_is_not_a_directory_name_is_refused()
    {
        Assert.Throws<ArgumentException>(() => _control.Extent(new Wire.ExtentRequest { CameraId = "../escape" }));
    }

    [Fact]
    public void Holes_are_cut_out_of_ranges_and_what_they_cover_whole_is_gone()
    {
        DateTimeOffset At(double seconds) => StartUtc.AddSeconds(seconds);
        TimeRange[] ranges = [new(At(0), At(10)), new(At(20), At(30)), new(At(40), At(50))];

        IReadOnlyList<TimeRange> left = MediaControl.Without(ranges, [new TimeRange(At(5), At(25)), new TimeRange(At(40), At(50)), new TimeRange(At(27), At(28))]);

        Assert.Equal([new(At(0), At(5)), new(At(25), At(27)), new(At(28), At(30))], left);
        Assert.Same(ranges, MediaControl.Without(ranges, []));
    }

    [Fact]
    public async Task The_segment_being_written_is_listed_open_with_the_size_the_index_has_and_turns_closed_when_its_stream_ends()
    {
        Start();
        await _control.ApplyAsync(Desired(4, Camera("gate")));
        long from = StartUtc.ToUnixTimeMilliseconds();
        var asked = new Wire.SegmentsRequest { CameraId = "gate", Role = Wire.StreamRole.Main, FromUnixMs = from, ToUnixMs = from + 60_000 };
        Assert.True(SpinWait.SpinUntil(() => _control.Segments(asked).Segments.Count >= 2, Soon));
        Wire.Segment open = _control.Segments(asked).Segments[^1];
        Assert.True(open.Open);
        Assert.Equal(_index.Find(new SegmentId("gate", StreamRole.Main, DateTimeOffset.FromUnixTimeMilliseconds(open.StartUnixMs)))!.SizeBytes, open.SizeBytes);

        // The camera is removed: its stream's session ends, and the recorder completes its segment.
        await _control.ApplyAsync(Desired(5));
        Assert.True(SpinWait.SpinUntil(() => !_control.Segments(asked).Segments[^1].Open, Soon), "the segment never closed");

        Wire.Segment closed = _control.Segments(asked).Segments[^1];
        Assert.Equal(open.StartUnixMs, closed.StartUnixMs);
        Assert.False(closed.Open);
        Assert.True(closed.SizeBytes >= open.SizeBytes);
    }

    [Fact]
    public void Segments_are_not_answered_at_all_while_the_index_does_not_account_for_everything_on_the_volume()
    {
        // The control plane gives a deleted camera's id out again when both its streams list no segment: an empty
        // answer before the index has read the volume would lose that camera's footage to a new camera of that id.
        var asked = new Wire.SegmentsRequest { CameraId = "gone", Role = Wire.StreamRole.Main, FromUnixMs = 0, ToUnixMs = 1_000 };
        Assert.False(_index.IsComplete);

        Assert.Throws<MediaCoreNotReadyException>(() => _control.Segments(asked));

        _index.AddMissing(_store);
        Wire.SegmentsReply complete = _control.Segments(asked);
        Assert.Empty(complete.Segments);
        Assert.False(complete.IndexIncomplete);
    }

    [Fact]
    public void Segments_asked_for_by_playback_while_the_index_is_incomplete_are_those_indexed_so_far_and_say_so()
    {
        _index.Opened(new SegmentId("gate", StreamRole.Main, StartUtc), 100);
        long from = StartUtc.ToUnixTimeMilliseconds();
        var asked = new Wire.SegmentsRequest { CameraId = "gate", Role = Wire.StreamRole.Main, FromUnixMs = from, ToUnixMs = from + 60_000, AcceptIncomplete = true };
        Assert.False(_index.IsComplete);

        Wire.SegmentsReply partial = _control.Segments(asked);
        Assert.Single(partial.Segments);
        Assert.True(partial.IndexIncomplete);

        _index.AddMissing(_store);
        Assert.False(_control.Segments(asked).IndexIncomplete);
    }

    private static Wire.SegmentsRequest YardMain(double fromSeconds, TimeSpan to, bool acceptIncomplete = true) => new()
    {
        CameraId = "yard",
        Role = Wire.StreamRole.Main,
        FromUnixMs = StartUtc.AddSeconds(fromSeconds).ToUnixTimeMilliseconds(),
        ToUnixMs = StartUtc.Add(to).ToUnixTimeMilliseconds(),
        AcceptIncomplete = acceptIncomplete,
    };

    [Fact]
    public void Segments_of_a_range_that_ends_by_the_moment_the_index_lacks_nothing_before_are_whole_while_the_reconcile_runs()
    {
        // A clip of earlier footage right after a restart: the start-up reconcile has not listed the volume yet.
        Indexed(StreamRole.Main, 0, 10);
        Indexed(StreamRole.Main, 10, 10);
        _index.MarkWholeBefore(StartUtc.AddSeconds(20));
        Assert.True(_index.Verify());
        Assert.False(_index.IsComplete);

        Wire.SegmentsReply whole = _control.Segments(YardMain(0, TimeSpan.FromSeconds(20)));

        Assert.False(whole.IndexIncomplete);
        Assert.Equal(2, whole.Segments.Count);
    }

    [Fact]
    public void A_segment_retention_is_removing_is_left_out_for_a_reader_of_footage_and_kept_for_the_release_of_an_id()
    {
        Indexed(StreamRole.Main, 0, 10);
        Indexed(StreamRole.Main, 10, 10);
        _index.AddMissing(_store);
        _index.Removing(new SegmentId("yard", StreamRole.Main, StartUtc));

        Wire.SegmentsReply clip = _control.Segments(YardMain(0, TimeSpan.FromSeconds(20)));
        Wire.SegmentsReply release = _control.Segments(YardMain(0, TimeSpan.FromSeconds(20), acceptIncomplete: false));

        Assert.Equal([StartUtc.AddSeconds(10).ToUnixTimeMilliseconds()], clip.Segments.Select(segment => segment.StartUnixMs));
        Assert.Equal(2, release.Segments.Count);
    }

    [Fact]
    public void Segments_of_a_range_that_ends_after_the_moment_are_flagged_as_before()
    {
        Indexed(StreamRole.Main, 0, 10);
        Indexed(StreamRole.Main, 10, 10);
        _index.MarkWholeBefore(StartUtc.AddSeconds(20));
        Assert.True(_index.Verify());

        Wire.SegmentsReply partial = _control.Segments(YardMain(0, TimeSpan.FromSeconds(20) + TimeSpan.FromMilliseconds(1)));

        Assert.True(partial.IndexIncomplete);
        Assert.Equal(2, partial.Segments.Count);
    }

    [Fact]
    public void Segments_are_flagged_while_the_index_vouches_for_no_moment_because_its_file_was_not_checked_yet()
    {
        Indexed(StreamRole.Main, 0, 10);
        _index.MarkWholeBefore(StartUtc.AddSeconds(20));

        // The file is checked page by page beside the recording after the start; until then nothing is vouched for.
        Assert.True(_control.Segments(YardMain(0, TimeSpan.FromSeconds(10))).IndexIncomplete);
    }

    [Fact]
    public void A_caller_that_takes_no_partial_list_still_gets_no_answer_before_the_reconcile_whatever_the_moment()
    {
        // The release of a deleted camera's id asks without accept_incomplete: an empty list says nothing until the whole
        // volume is listed, so its guard is not loosened by the moment, even for a range that ends before it.
        _index.MarkWholeBefore(StartUtc.AddSeconds(20));
        Assert.True(_index.Verify());

        Assert.Throws<MediaCoreNotReadyException>(() => _control.Segments(YardMain(0, TimeSpan.FromSeconds(10), acceptIncomplete: false)));
        Assert.Throws<MediaCoreNotReadyException>(() => _control.Segments(new Wire.SegmentsRequest { CameraId = "gone", Role = Wire.StreamRole.Main, FromUnixMs = 0, ToUnixMs = StartUtc.AddDays(1).ToUnixTimeMilliseconds() }));
    }

    [Fact]
    public void Retention_is_reported_as_storage_and_its_alerts_by_the_contracts_kinds()
    {
        _index.AddMissing(_store);
        _report = new RetentionReport(
            _time.GetUtcNow(),
            Deleted: 3,
            DeletedBytes: 300,
            DeleteFailures: 2,
            LimitBytes: 9_000,
            UsedBytes: 4_000,
            FilesystemBytes: null,
            [
                new RetentionAlert(RetentionAlertKind.PolicyInvalid, "retention.total_days") { CameraId = "gate" },
                new RetentionAlert(RetentionAlertKind.LimitUnreachable, "storage.space_limit"),
                new RetentionAlert(RetentionAlertKind.LimitNotMet, "storage.space_limit"),
                new RetentionAlert(RetentionAlertKind.LockedExceedsLimit, "storage.space_limit"),
                new RetentionAlert(RetentionAlertKind.SnapshotRowInvalid, "segments") { CameraId = "yard" },
                new RetentionAlert(RetentionAlertKind.FilesystemFigureInvalid, "filesystem"),
            ],
            FilesystemUnreadable: true)
        {
            SpaceSkipped = true,
            MarginCapped = true,
            CamerasWithFootage = ["gate", "old"],
        };

        Wire.StatusReply status = _control.Status();

        Assert.Equal((9_000L, 4_000L, false, true, true, 2), (status.Storage.LimitBytes, status.Storage.UsedBytes, status.Storage.HasFilesystemBytes, status.Storage.SpaceSkipped, status.Storage.MarginCapped, status.Storage.DeleteFailures));
        Assert.False(status.Storage.HasReachDays);
        Assert.True(status.CamerasWithFootageKnown);
        Assert.Equal(["gate", "old"], status.CamerasWithFootage);
        Assert.Equal(
            [
                ("filesystem-unreadable", Wire.AlertSeverity.Warning, string.Empty),
                ("retention-delete-failed", Wire.AlertSeverity.Error, string.Empty),
                ("retention-policy-invalid", Wire.AlertSeverity.Error, "gate"),
                ("retention-limit-unreachable", Wire.AlertSeverity.Warning, string.Empty),
                ("retention-limit-not-met", Wire.AlertSeverity.Error, string.Empty),
                ("retention-locked-exceeds-limit", Wire.AlertSeverity.Error, string.Empty),
                ("index-row-invalid", Wire.AlertSeverity.Warning, "yard"),
            ],
            status.Alerts.Select(alert => (alert.Kind, alert.Severity, alert.CameraId)));
        Assert.All(status.Alerts, alert => Assert.Equal(_time.GetUtcNow().ToUnixTimeMilliseconds(), alert.SinceUnixMs));
        Assert.False(status.Storage.LimitCapped);
    }

    [Fact]
    public void The_event_target_alert_says_stream_by_stream_how_far_event_footage_reaches_and_by_how_much_it_is_short()
    {
        RetentionAlert[] alerts =
        [
            new(RetentionAlertKind.EventTargetNotMet, "retention.event_lq_days") { CameraId = "gate", Stream = StreamRole.Sub, MinimumDays = 30, EventReachDays = 12.04 },
            new(RetentionAlertKind.EventTargetNotMet, "retention.event_hq_days") { CameraId = "gate", Stream = StreamRole.Main, MinimumDays = 7, EventReachDays = 4.46 },
        ];

        string message = MediaControl.EventTargetMessage(alerts);

        Assert.Contains("high quality about 4.5 days of the 7 asked, 2.5 days short; low quality about 12 days of the 30 asked, 18 days short", message, StringComparison.Ordinal);
        Assert.Contains("keep event footage fewer days", message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_event_target_alert_of_a_share_says_how_far_event_footage_reaches_within_it()
    {
        RetentionAlert alert = new(RetentionAlertKind.EventTargetNotMet, "retention.event_space_percent") { CameraId = "gate", Stream = StreamRole.Main, EventReachDays = 2.24 };

        string message = MediaControl.EventTargetMessage([alert]);

        Assert.Contains("within its share of the space", message, StringComparison.Ordinal);
        Assert.Contains("high quality reaches about 2.2 days", message, StringComparison.Ordinal);
        Assert.Contains("lower the share", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_capped_limit_reaches_the_status_as_storage_and_raises_limit_unreachable_with_the_figures_whatever_its_form(bool explicitLimit)
    {
        // The real executor over this test's index and store: what it reports is what the status says.
        _index.AddMissing(_store);
        CoreConfiguration configuration = CoreConfiguration.Empty with { Version = 1, SpaceLimitBytes = explicitLimit ? 1_800_000_000_000 : null, SpaceLimitPercent = 90 };
        using var executor = new RetentionExecutor(
            _index,
            _store,
            work =>
            {
                work();
                return true;
            },
            () => configuration,
            () => new VolumeFigures(TotalBytes: 2_000_000_000_000, FreeBytes: 410_000_000_000),
            _time,
            _log,
            new RetentionExecutorOptions { MinReserveBytes = 0, ReserveShare = 0 });
        _report = await executor.RunOnceAsync(CancellationToken.None);

        Wire.StatusReply status = _control.Status();

        Assert.True(status.Storage.LimitCapped);
        Wire.Alert alert = Assert.Single(status.Alerts, a => a.Kind == "retention-limit-unreachable");
        string asked = explicitLimit ? "1.80 TB" : "90% of the disk (1.80 TB)";
        Assert.Equal($"The space limit is {asked}, but this disk holds at most 410 GB of recordings, so 410 GB is used.", alert.Message);
        Assert.Equal(Wire.AlertSeverity.Warning, alert.Severity);
    }

    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(950_000_000_000L, "950 GB")]
    [InlineData(12_340_000_000L, "12.3 GB")]
    [InlineData(1_800_000_000_000L, "1.80 TB")]
    public void Bytes_are_said_in_the_web_apps_decimal_units(long bytes, string said)
    {
        Assert.Equal(said, MediaControl.Bytes(bytes));
    }

    [Fact]
    public void Without_the_figures_the_unreachable_limit_is_said_without_them()
    {
        var report = new RetentionReport(_time.GetUtcNow(), 0, 0, 0, LimitBytes: null, UsedBytes: 0, FilesystemBytes: null, [], FilesystemUnreadable: false);

        Assert.Equal("The space limit is more than the recordings location can hold, so the smaller figure is used.", MediaControl.LimitUnreachableMessage(report));
    }

    [Fact]
    public void Every_kind_the_status_can_raise_is_in_the_contracts_list()
    {
        string proto = File.ReadAllText(Bullseye.Tests.Unit.Contracts.SolutionFiles.File("src", "Bullseye.Contracts", "media_core.proto"));
        string source = File.ReadAllText(Bullseye.Tests.Unit.Contracts.SolutionFiles.File("src", "Bullseye.Media.Host", "MediaControl.cs"));
        string[] raised = [.. System.Text.RegularExpressions.Regex.Matches(source, "\\(\"([a-z]+(?:-[a-z]+)+)\", Wire\\.AlertSeverity").Select(match => match.Groups[1].Value).Distinct()];

        Assert.NotEmpty(raised);
        Assert.All(raised, kind => Assert.Contains(kind + ",", proto.Replace(kind + ".", kind + ",", StringComparison.Ordinal), StringComparison.Ordinal));
    }

    [Fact]
    public void The_space_held_by_cases_reaches_the_status_and_an_unknown_part_only_cases_keep_stays_absent()
    {
        _index.AddMissing(_store);
        _report = new RetentionReport(_time.GetUtcNow(), 0, 0, 0, 9_000, 0, 50_000, [], FilesystemUnreadable: false) { LockedBytes = 7_300, CasesOnlyBytes = 2_100 };
        Wire.StorageStatus known = _control.Status().Storage;
        Assert.Equal((7_300L, true, 2_100L), (known.LockedBytes, known.HasCasesOnlyBytes, known.CasesOnlyBytes));

        _report = _report with { CasesOnlyBytes = null };
        Wire.StorageStatus filling = _control.Status().Storage;
        Assert.Equal((7_300L, false), (filling.LockedBytes, filling.HasCasesOnlyBytes));
    }

    [Fact]
    public async Task An_alert_keeps_the_time_it_was_first_seen_and_a_new_one_starts_again()
    {
        _index.AddMissing(_store);
        _report = new RetentionReport(_time.GetUtcNow(), 0, 0, 1, 9_000, 0, 50_000, [], FilesystemUnreadable: false);
        long first = _time.GetUtcNow().ToUnixTimeMilliseconds();
        Assert.Equal(first, Assert.Single(_control.Status().Alerts).SinceUnixMs);

        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(first, Assert.Single(_control.Status().Alerts).SinceUnixMs);

        _report = _report with { DeleteFailures = 0 };
        Assert.Empty(_control.Status().Alerts);
        _report = _report with { DeleteFailures = 1 };
        Assert.Equal(_time.GetUtcNow().ToUnixTimeMilliseconds(), Assert.Single(_control.Status().Alerts).SinceUnixMs);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_start_with_an_unreadable_saved_configuration_says_so_until_one_is_applied_and_saved()
    {
        await using var previews = new PreviewStreams(_core.Services, _time, _log);
        var control = new MediaControl(_core, _saved, previews, () => null, _log, _time, new ServeStart(SavedConfigurationUnreadable: true, IndexSetAside: null));
        Start();
        Wire.Alert alert = Assert.Single(control.Status().Alerts);
        Assert.Equal(("saved-configuration-unreadable", Wire.AlertSeverity.Error), (alert.Kind, alert.Severity));

        await control.ApplyAsync(Desired(1, Camera("gate")));

        Assert.Empty(control.Status().Alerts);
    }

    [Fact]
    public void A_set_aside_index_is_said_for_an_hour_and_while_it_is_incomplete()
    {
        var control = new MediaControl(_core, _saved, _previews, () => null, _log, _time, new ServeStart(false, "index.sqlite.unusable-1"));
        Assert.Equal("index-rebuilt", Assert.Single(control.Status().Alerts).Kind);

        _index.AddMissing(_store);
        _time.Advance(TimeSpan.FromMinutes(59));
        Assert.Equal("index-rebuilt", Assert.Single(control.Status().Alerts).Kind);
        _time.Advance(TimeSpan.FromMinutes(2));
        Assert.Empty(control.Status().Alerts);
    }

    [Fact]
    public async Task A_stream_that_stopped_for_good_is_reported_and_can_be_tried_again()
    {
        Start();
        Wire.CameraSettings door = Camera("door", path: "dead");
        await _control.ApplyAsync(Desired(1, door));
        Assert.True(SpinWait.SpinUntil(() => _core.Streams.Single().State == StreamState.Stopped, Soon));

        Wire.StatusReply status = _control.Status();
        Assert.Equal(Wire.StreamStatusState.Stopped, Assert.Single(status.Streams).State);
        Wire.Alert stopped = Assert.Single(status.Alerts);
        Assert.Equal(("stream-stopped", "door"), (stopped.Kind, stopped.CameraId));
        Assert.Contains("AuthenticationFailed", stopped.Message, StringComparison.Ordinal);

        Wire.RetryCameraReply retried = await _control.RetryCameraAsync(new Wire.RetryCameraRequest { CameraId = "door" });
        Assert.Equal(1, retried.StreamsRestarted);
        Assert.Throws<ArgumentException>(() => _control.RetryCameraAsync(new Wire.RetryCameraRequest { CameraId = "../x" }).GetAwaiter().GetResult());
    }

    [Fact]
    public async Task What_a_camera_says_when_it_stops_reaches_the_status_without_a_login()
    {
        Start();
        await _control.ApplyAsync(Desired(1, Camera("door", path: "chatty")));
        Assert.True(SpinWait.SpinUntil(() => _core.Streams.Single().State == StreamState.Stopped, Soon));

        Wire.Alert stopped = Assert.Single(_control.Status().Alerts);

        Assert.Equal("stream-stopped", stopped.Kind);
        Assert.DoesNotContain(Password, stopped.Message, StringComparison.Ordinal);
        Assert.Contains("192.0.2.1/x", stopped.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Frames_larger_than_the_write_queue_budget_raise_their_own_alert_for_the_camera()
    {
        Start();
        Wire.DesiredConfiguration desired = Desired(1, Camera("gate"));
        desired.WriteQueueBudgetBytes = 16;
        await _control.ApplyAsync(desired);
        UntilSessions(1);

        Wire.Alert alert = Assert.Single(_control.Status().Alerts, alert => alert.Kind == "write-queue-budget-too-small");

        Assert.Equal(("gate", Wire.AlertSeverity.Warning), (alert.CameraId, alert.Severity));

        // Named as a control-plane user finds it, not by a key of the recorder-only file.
        Assert.Contains("write-queue budget in the recorder settings", alert.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("storage.", alert.Message, StringComparison.Ordinal);
        _time.Advance(MediaControl.AlertLinger + TimeSpan.FromSeconds(1));
        Assert.DoesNotContain(_control.Status().Alerts, alert => alert.Kind == "write-queue-budget-too-small");
    }

    [Fact]
    public async Task A_camera_whose_clock_is_corrected_has_an_info_alert_that_clears_when_the_clock_comes_right()
    {
        Start();
        await _control.ApplyAsync(Desired(1, Camera("gate")));
        UntilSessions(1);
        Assert.DoesNotContain(_control.Status().Alerts, alert => alert.Kind == "camera-clock-rate-corrected");
        StreamTimeline timeline = _core.Streams.Single().Timelines.Video;
        uint rtp = 1_000;
        int frame = 0;

        // The camera's clock runs at half the speed of real time; after the first window the media core knows.
        for (int i = 0; i < 25 * 170; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(40));
            rtp += 1_800;
            timeline.Map(rtp, frame++ % 25 == 0);
        }

        Wire.Alert alert = Assert.Single(_control.Status().Alerts, alert => alert.Kind == "camera-clock-rate-corrected");
        Assert.Equal(("gate", Wire.AlertSeverity.Info), (alert.CameraId, alert.Severity));
        Assert.Contains("gate/main", alert.Message, StringComparison.Ordinal);
        Assert.Contains("0.50× real time", alert.Message, StringComparison.Ordinal);
        Assert.Equal(ClockCorrectionMode.RateCorrected, Assert.Single(_core.Status()).ClockCorrection.Mode);

        // The stream says so too, with the rate as a figure: the control plane logs it once per stream from these.
        Wire.StreamStatus wired = Assert.Single(_control.Status().Streams);
        Assert.Equal(Wire.StreamClockCorrection.RateCorrected, wired.ClockCorrection);
        Assert.Equal(0.5, wired.ClockMediaSecondsPerSecond, 2);

        // The clock comes right, and after a few minutes of it the correction ends and the alert with it.
        for (int i = 0; i < 25 * 360; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(40));
            rtp += 3_600;
            timeline.Map(rtp, frame++ % 25 == 0);
        }

        Assert.DoesNotContain(_control.Status().Alerts, alert => alert.Kind == "camera-clock-rate-corrected");
        Wire.StreamStatus right = Assert.Single(_control.Status().Streams);
        Assert.Equal(Wire.StreamClockCorrection.Unspecified, right.ClockCorrection);
        Assert.False(right.HasClockMediaSecondsPerSecond);
    }

    [Fact]
    public async Task A_save_that_fails_after_the_apply_is_answered_applied_and_said_until_a_save_works()
    {
        string blocker = Path.Combine(_directory.Path, "not-a-directory");
        await File.WriteAllBytesAsync(blocker, [1]);
        var saved = new AppliedConfigurationFile(Path.Combine(blocker, AppliedConfigurationFile.FileName), new SecretBox(new byte[32], SecretPurposes.AppliedConfiguration));
        var control = new MediaControl(_core, saved, _previews, () => null, _log, _time, ServeStart.Clean);
        Start();

        Wire.ApplyReply reply = await control.ApplyAsync(Desired(1, Camera("gate")));

        Assert.Equal(Wire.ApplyOutcome.Applied, reply.Outcome);
        Wire.Alert alert = Assert.Single(control.Status().Alerts);
        Assert.Equal(("configuration-not-saved", Wire.AlertSeverity.Warning), (alert.Kind, alert.Severity));
        File.Delete(blocker);
        await control.ApplyAsync(Desired(2, Camera("gate")));
        Assert.Empty(control.Status().Alerts);
    }

    [Fact]
    public async Task A_preview_measures_its_streams_without_recording_them_and_says_why_one_did_not_connect()
    {
        Start();
        var request = new Wire.PreviewRequest
        {
            PreviewId = "p0123456789abcdef",
            UserName = "viewer",
            Password = Password,
            WaitSeconds = 5,
            LifetimeSeconds = 60,
            Streams =
            {
                new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = "rtsp://192.0.2.1/ok", SilenceSeconds = 20, Recorded = true },
                new Wire.StreamSettings { Role = Wire.StreamRole.Sub, Address = "rtsp://192.0.2.1/dead", SilenceSeconds = 20 },
            },
        };

        // The clock is not moved: the answer comes because both streams were measured or ended, not because the wait ran out.
        Wire.PreviewReply reply = await _control.StartPreviewAsync(request, CancellationToken.None).WaitAsync(Soon);

        Assert.Equal((true, "avc1.64001F", 640, 360), (reply.Streams[0].Connected, reply.Streams[0].Codec, reply.Streams[0].Width, reply.Streams[0].Height));
        Assert.Equal(1, reply.Streams[0].GopSeconds, precision: 3);
        Assert.Equal(25, reply.Streams[0].FramesPerSecond, precision: 3);
        Assert.False(reply.Streams[1].Connected);
        Assert.Contains("login", reply.Streams[1].Problem, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(_previews.Find("p0123456789abcdef", StreamRole.Main));
        Assert.Empty(_store.Segments);
        Assert.Empty(_control.Status().Streams);

        await _control.StopPreviewAsync("p0123456789abcdef");
        Assert.Null(_previews.Find("p0123456789abcdef", StreamRole.Main));
        await _control.StopPreviewAsync("p0123456789abcdef");
    }

    [Fact]
    public async Task A_preview_that_shows_nothing_is_answered_when_its_wait_is_over_and_stops_by_itself_after_its_lifetime()
    {
        Start();
        var request = new Wire.PreviewRequest
        {
            PreviewId = "slow",
            WaitSeconds = 3,
            LifetimeSeconds = 30,
            Streams = { new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = "rtsp://192.0.2.1/silent" } },
        };
        Task<Wire.PreviewReply> answer = _control.StartPreviewAsync(request, CancellationToken.None);
        await AdvanceWhenWaitingAsync(TimeSpan.FromSeconds(3));
        Wire.PreviewReply reply = await answer.WaitAsync(Soon);

        Assert.False(reply.Streams[0].Connected);
        Assert.Contains("did not send a picture", reply.Streams[0].Problem, StringComparison.Ordinal);
        Assert.NotNull(_previews.Find("slow", StreamRole.Main));

        _time.Advance(TimeSpan.FromSeconds(27));
        Assert.True(SpinWait.SpinUntil(() => _previews.Find("slow", StreamRole.Main) is null, Soon));
    }

    [Fact]
    public async Task A_preview_whose_camera_refuses_the_stream_says_so_instead_of_waiting_for_a_picture()
    {
        Start();
        var request = new Wire.PreviewRequest
        {
            PreviewId = "refusing",
            WaitSeconds = 4,
            LifetimeSeconds = 30,
            Streams = { new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = "rtsp://192.0.2.1/refused" } },
        };
        Task<Wire.PreviewReply> answer = _control.StartPreviewAsync(request, CancellationToken.None);

        // Both the first reconnect wait (the session was refused) and the preview's own wait must be armed before the clock moves.
        var armed = new HashSet<TimeSpan>();
        while (!armed.Contains(TimeSpan.FromSeconds(1)) || !armed.Contains(TimeSpan.FromSeconds(4)))
        {
            armed.Add(await _time.NextDelayAsync());
        }

        _time.Advance(TimeSpan.FromSeconds(4));
        Wire.PreviewReply reply = await answer.WaitAsync(Soon);

        string problem = reply.Streams[0].Problem;
        Assert.False(reply.Streams[0].Connected);
        Assert.DoesNotContain("did not send a picture", problem, StringComparison.Ordinal);
        Assert.Contains("refused", problem, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("454 Session Not Found", problem, StringComparison.Ordinal);
        Assert.Null(_previews.Find("refusing", StreamRole.Main)!.StoppedReason);
    }

    [Fact]
    public async Task A_refusal_is_forgotten_once_a_later_session_is_set_up_so_a_silent_stream_says_no_picture_came()
    {
        Start();
        var request = new Wire.PreviewRequest
        {
            PreviewId = "laterok",
            WaitSeconds = 4,
            LifetimeSeconds = 30,
            Streams = { new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = "rtsp://192.0.2.1/refusedonce" } },
        };
        Task<Wire.PreviewReply> answer = _control.StartPreviewAsync(request, CancellationToken.None);

        var armed = new HashSet<TimeSpan>();
        while (!armed.Contains(TimeSpan.FromSeconds(1)) || !armed.Contains(TimeSpan.FromSeconds(4)))
        {
            armed.Add(await _time.NextDelayAsync());
        }

        // The reconnect wait runs out, and the second session is set up; then the preview's own wait runs out.
        _time.Advance(TimeSpan.FromSeconds(1));
        await _setUpAfterRefusal.Task.WaitAsync(Soon);
        _time.Advance(TimeSpan.FromSeconds(3));
        Wire.PreviewReply reply = await answer.WaitAsync(Soon);

        Assert.False(reply.Streams[0].Connected);
        Assert.Contains("did not send a picture", reply.Streams[0].Problem, StringComparison.Ordinal);
        Assert.DoesNotContain("454", reply.Streams[0].Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_preview_started_again_under_its_id_replaces_the_one_that_ran_and_its_old_expiry_leaves_the_new_one_alone()
    {
        Start();
        var request = new Wire.PreviewRequest
        {
            PreviewId = "again",
            WaitSeconds = 5,
            LifetimeSeconds = 10,
            Streams = { new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = "rtsp://192.0.2.1/ok" } },
        };
        await _control.StartPreviewAsync(request, CancellationToken.None).WaitAsync(Soon);
        StreamPipeline first = _previews.Find("again", StreamRole.Main)!;
        _time.Advance(TimeSpan.FromSeconds(6));

        request.LifetimeSeconds = 60;
        await _control.StartPreviewAsync(request, CancellationToken.None).WaitAsync(Soon);
        StreamPipeline second = _previews.Find("again", StreamRole.Main)!;
        _time.Advance(TimeSpan.FromSeconds(5));

        Assert.NotSame(first, second);
        Assert.Equal(StreamState.Stopped, first.State);
        Assert.Same(second, _previews.Find("again", StreamRole.Main));
        Assert.Equal(1, _previews.Count);
    }

    private static Wire.PreviewRequest Preview(string id, string path = "ok") => new()
    {
        PreviewId = id,
        WaitSeconds = 5,
        LifetimeSeconds = 600,
        Streams = { new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = $"rtsp://192.0.2.1/{id}/{path}" } },
    };

    [Fact]
    public async Task A_fifth_preview_is_refused_and_starts_nothing_while_one_that_runs_may_be_started_again()
    {
        Start();
        for (int i = 0; i < PreviewStreams.MaxPreviews; i++)
        {
            await _control.StartPreviewAsync(Preview($"p{i}"), CancellationToken.None).WaitAsync(Soon);
        }

        UntilSessions(PreviewStreams.MaxPreviews);
        int sessions = Volatile.Read(ref _sessions);

        PreviewLimitException refused = await Assert.ThrowsAsync<PreviewLimitException>(() => _control.StartPreviewAsync(Preview("p9"), CancellationToken.None));

        Assert.Equal(PreviewStreams.LimitMessage, refused.Message);
        Assert.Equal(PreviewStreams.MaxPreviews, _previews.Count);
        Assert.Null(_previews.Find("p9", StreamRole.Main));
        Assert.Equal(sessions, Volatile.Read(ref _sessions));
        Assert.All(Enumerable.Range(0, PreviewStreams.MaxPreviews), i => Assert.NotNull(_previews.Find($"p{i}", StreamRole.Main)));

        // Starting a running id again replaces it in its own place.
        await _control.StartPreviewAsync(Preview("p0"), CancellationToken.None).WaitAsync(Soon);
        Assert.Equal(PreviewStreams.MaxPreviews, _previews.Count);
    }

    [Fact]
    public async Task What_a_camera_says_when_it_ends_a_preview_never_reaches_the_problem_which_is_one_of_the_fixed_texts()
    {
        Start();

        Wire.PreviewReply reply = await _control.StartPreviewAsync(Preview("talker", "chatty"), CancellationToken.None).WaitAsync(Soon);

        string problem = Assert.Single(reply.Streams).Problem;
        Assert.Equal("The camera refused the login for this stream.", problem);
        Assert.DoesNotContain(Password, problem, StringComparison.Ordinal);
        Assert.DoesNotContain("192.0.2.1", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task While_a_running_preview_is_replaced_its_place_is_kept_for_it_and_a_new_id_is_refused()
    {
        Start();
        await _control.StartPreviewAsync(Preview("p0", "stuck"), CancellationToken.None).WaitAsync(Soon);
        for (int i = 1; i < PreviewStreams.MaxPreviews; i++)
        {
            await _control.StartPreviewAsync(Preview($"p{i}"), CancellationToken.None).WaitAsync(Soon);
        }

        // The old p0 does not end at once: its replacement waits, and p0 runs nothing meanwhile.
        Task<Wire.PreviewReply> replacing = _control.StartPreviewAsync(Preview("p0"), CancellationToken.None);
        Assert.True(SpinWait.SpinUntil(() => _previews.Find("p0", StreamRole.Main) is null, Soon), "the old p0 never left");

        await Assert.ThrowsAsync<PreviewLimitException>(() => _control.StartPreviewAsync(Preview("p9"), CancellationToken.None));
        _stuck.TrySetResult();
        await replacing.WaitAsync(Soon);

        Assert.Equal(PreviewStreams.MaxPreviews, _previews.Count);
        Assert.NotNull(_previews.Find("p0", StreamRole.Main));
        Assert.Null(_previews.Find("p9", StreamRole.Main));
    }

    [Fact]
    public async Task Of_two_new_ids_started_at_once_with_one_place_left_one_runs_and_the_other_is_refused()
    {
        Start();
        for (int i = 0; i < PreviewStreams.MaxPreviews - 1; i++)
        {
            await _control.StartPreviewAsync(Preview($"p{i}"), CancellationToken.None).WaitAsync(Soon);
        }

        Task<Wire.PreviewReply>[] both = [Task.Run(() => _control.StartPreviewAsync(Preview("p8"), CancellationToken.None)), Task.Run(() => _control.StartPreviewAsync(Preview("p9"), CancellationToken.None))];
        await Task.WhenAny(Task.WhenAll(both), Task.Delay(Soon));

        Assert.Equal(1, both.Count(task => task.IsCompletedSuccessfully));
        Assert.IsType<PreviewLimitException>(Assert.Single(both, task => task.IsFaulted).Exception!.InnerException);
        Assert.Equal(PreviewStreams.MaxPreviews, _previews.Count);
    }

    [Fact]
    public async Task A_preview_whose_caller_gives_up_before_the_answer_is_stopped()
    {
        Start();
        using var cancel = new CancellationTokenSource();
        Task<Wire.PreviewReply> answer = _control.StartPreviewAsync(Preview("gone", "silent"), cancel.Token);
        Assert.True(SpinWait.SpinUntil(() => _previews.Find("gone", StreamRole.Main) is not null, Soon));

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => answer.WaitAsync(Soon));
        Assert.Null(_previews.Find("gone", StreamRole.Main));
        Assert.Equal(0, _previews.Count);
    }

    [Theory]
    [InlineData("../escape", "rtsp://192.0.2.1/ok")]
    [InlineData("p1", "rtsp://viewer:" + Password + "@192.0.2.1/ok")]
    [InlineData("p1", "not an address")]
    public async Task A_preview_that_cannot_be_used_is_refused_and_starts_nothing(string id, string address)
    {
        var request = new Wire.PreviewRequest { PreviewId = id, Streams = { new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = address } } };

        ArgumentException refused = await Assert.ThrowsAsync<ArgumentException>(() => _control.StartPreviewAsync(request, CancellationToken.None));

        Assert.DoesNotContain(Password, refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, _previews.Count);
    }

    /// <summary>A control whose deletion of a deleted camera's footage is recorded, not done.</summary>
    private (MediaControl Control, List<(string Camera, IReadOnlyList<LockedRange> Keep, bool DryRun)> Asked) DeletingControl()
    {
        var asked = new List<(string, IReadOnlyList<LockedRange>, bool)>();
        var control = new MediaControl(_core, _saved, _previews, () => _report, _log, _time, ServeStart.Clean)
        {
            CameraFootage = (camera, keep, dryRun, _) =>
            {
                asked.Add((camera, keep, dryRun));
                return Task.FromResult(new CameraFootageDeletion(3, 300, 1, 100, 0, 1, 100));
            },
        };
        return (control, asked);
    }

    [Fact]
    public async Task Deleting_a_deleted_camera_s_footage_names_it_by_its_id_and_keeps_the_case_ranges()
    {
        (MediaControl control, var asked) = DeletingControl();
        var request = new Wire.DeleteCameraFootageRequest { CameraId = "nvt-3", DryRun = true };
        request.Keep.Add(new Wire.LockedRange { CameraId = "nvt-3", StartUnixMs = 1_000, EndUnixMs = 2_000 });

        Wire.DeleteCameraFootageReply reply = await control.DeleteCameraFootageAsync(request, CancellationToken.None);

        (string camera, IReadOnlyList<LockedRange> keep, bool dryRun) = Assert.Single(asked);
        Assert.Equal(("nvt-3", true), (camera, dryRun));
        Assert.Equal([new LockedRange("nvt-3", DateTimeOffset.FromUnixTimeMilliseconds(1_000), DateTimeOffset.FromUnixTimeMilliseconds(1_999))], keep);
        Assert.Equal((3, 300L, 1, 100L, 0, 1, 100L), (reply.Segments, reply.DeletedBytes, reply.KeptSegments, reply.KeptBytes, reply.DeleteFailures, reply.LeftSegments, reply.LeftBytes));
    }

    [Theory]
    [InlineData("")]
    [InlineData("../gate")]
    [InlineData("gate/../yard")]
    public async Task Deleting_footage_under_an_id_that_is_not_a_camera_id_is_refused(string id)
    {
        (MediaControl control, var asked) = DeletingControl();

        await Assert.ThrowsAsync<ArgumentException>(() => control.DeleteCameraFootageAsync(new Wire.DeleteCameraFootageRequest { CameraId = id }, CancellationToken.None));

        Assert.Empty(asked);
    }

    [Fact]
    public async Task Deleting_footage_with_a_kept_range_of_another_camera_or_of_no_length_is_refused()
    {
        (MediaControl control, var asked) = DeletingControl();
        var other = new Wire.DeleteCameraFootageRequest { CameraId = "nvt-3" };
        other.Keep.Add(new Wire.LockedRange { CameraId = "gate", StartUnixMs = 1_000, EndUnixMs = 2_000 });
        var empty = new Wire.DeleteCameraFootageRequest { CameraId = "nvt-3" };
        empty.Keep.Add(new Wire.LockedRange { CameraId = "nvt-3", StartUnixMs = 2_000, EndUnixMs = 2_000 });

        await Assert.ThrowsAsync<ArgumentException>(() => control.DeleteCameraFootageAsync(other, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => control.DeleteCameraFootageAsync(empty, CancellationToken.None));

        Assert.Empty(asked);
    }

    [Fact]
    public async Task Deleting_the_footage_of_a_camera_that_runs_is_refused_and_nothing_is_asked()
    {
        Start();
        await _control.ApplyAsync(Desired(1, Camera("gate")));
        (MediaControl control, var asked) = DeletingControl();

        await Assert.ThrowsAsync<ArgumentException>(() => control.DeleteCameraFootageAsync(new Wire.DeleteCameraFootageRequest { CameraId = "gate" }, CancellationToken.None));

        Assert.Empty(asked);
    }

    [Fact]
    public async Task A_media_core_without_recordings_cannot_delete_footage_now()
    {
        await Assert.ThrowsAsync<MediaCoreNotReadyException>(() => _control.DeleteCameraFootageAsync(new Wire.DeleteCameraFootageRequest { CameraId = "nvt-3" }, CancellationToken.None));
    }

    /// <summary>Moves the clock once the code under test waits on it, never before.</summary>
    private async Task AdvanceWhenWaitingAsync(TimeSpan by)
    {
        while (await _time.NextDelayAsync() != by)
        {
        }

        _time.Advance(by);
    }
}
