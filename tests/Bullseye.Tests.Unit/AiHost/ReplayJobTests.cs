using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Host;
using Bullseye.Ai.Host.Replay;
using Bullseye.Ai.Host.Tier2;
using Bullseye.Contracts.Ai;
using Bullseye.Tests.Unit.Ai;
using Bullseye.Tests.Unit.Media;
using WireMotionChange = Bullseye.Contracts.Ai.MotionChange;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>
/// The AI host's analysis replay: a recorded span through the camera's own decode gate, pipeline and the live worker, with its
/// verdicts sent back by the second and nothing kept.
/// </summary>
public class ReplayJobTests
{
    private static Box[] Walking(double s) => s switch
    {
        >= 1 and < 6 => [PipelineRig.Walker(0.05 + ((s - 1) * 0.1))],
        >= 10 and < 15 => [PipelineRig.Walker(0.6 - ((s - 10) * 0.08))],
        _ => [],
    };

    // A camera event's span: someone walks in, someone stands in view past the second event's end, someone walks by with
    // nothing to wake the camera.
    private static Box[] EventScene(double s) => s switch
    {
        >= 3 and < 7 => [PipelineRig.Walker(0.05 + ((s - 3) * 0.1))],
        >= 15 and < 24 => [PipelineRig.Walker(0.6)],
        >= 26 and < 29 => [PipelineRig.Walker(0.1 + ((s - 26) * 0.1))],
        _ => [],
    };

    [Fact]
    public Task A_replay_of_a_span_gives_the_same_tracks_as_live_analysis_of_the_same_frames() =>
        SameAsLiveAsync(RuntimeRig.Camera("gate", rateFps: 5, motionSource: "server"), Walking, [(0, 20)], [], serverMotion: true);

    [Fact]
    public Task A_replay_of_a_camera_event_span_gives_the_same_tracks_as_live_analysis_of_the_same_frames() =>
        // Each wake comes in the middle of a group of pictures (keyframes each second): live and replay seek back to its keyframe.
        SameAsLiveAsync(RuntimeRig.Camera("gate", rateFps: 2, motionSource: "camera"), EventScene, [(0, 3.4), (3.4, 15), (15, 30)], [(3.35, 8), (14.95, 22)], serverMotion: false);

    [Fact]
    public Task A_replay_with_a_motion_lookback_gives_the_same_tracks_as_live_analysis_of_the_same_frames()
    {
        // The lookback frames go through the worker ahead of the frame that woke it, in time order, live as in the replay.
        CameraAnalysis camera = RuntimeRig.Camera("gate", rateFps: 5, motionSource: "server");
        camera.MotionLookbackSeconds = 1;
        return SameAsLiveAsync(camera, MotionLookbackTests.FastCar, [(0, 6)], [], serverMotion: true);
    }

    [Fact]
    public async Task A_lookback_frame_says_motion_lookback_at_its_own_time_once()
    {
        CameraAnalysis camera = RuntimeRig.Camera("gate", rateFps: 5, motionSource: "server");
        camera.MotionLookbackSeconds = 1;
        using var rig = new ReplayRig { Scene = MotionLookbackTests.FastCar };
        rig.Recording.Add(0, 6);

        await rig.RunAsync(ReplayRig.Request(camera, 0, 6));

        List<TraceRecord> gates = [.. rig.Records.Where(r => r.Stage == TraceCodes.Stage.Gate)];
        List<TraceRecord> lookback = [.. gates.Where(r => r.Code == "motion_lookback")];
        Assert.NotEmpty(lookback);
        Assert.All(lookback, r => Assert.Equal(1, r.Value));
        Assert.True(lookback.Max(r => r.AtUnixMs) < gates.First(r => r.Code == "motion").AtUnixMs);
        Assert.Equal(gates.Count, gates.Select(r => r.AtUnixMs).Distinct().Count());
        Assert.All(lookback, r => Assert.Contains(rig.Records, d => d.Stage == TraceCodes.Stage.Detector && d.AtUnixMs == r.AtUnixMs));
    }

    // The same units, settings and wakes through the live runner (fed so that each frame's detections are back before the next
    // unit) and through the replay: the same track changes and motion changes, track numbers by order of appearance, no picture.
    private static async Task SameAsLiveAsync(CameraAnalysis camera, Func<double, Box[]> scene, (double From, double To)[] segments, (double At, double Until)[] wakes, bool serverMotion)
    {
        var time = new ManualTimeProvider(RuntimeRig.Start);
        List<string> liveTracks, liveMotions;
        await using (var live = new RuntimeRig(time) { PacedBursts = true })
        {
            await live.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", camera));
            live.Scenes["gate"] = scene;
            foreach ((double from, double to) in segments)
            {
                foreach ((double at, double until) in wakes.Where(w => w.At < from && w.At >= from - 0.1))
                {
                    time.Advance(RuntimeRig.Start.AddSeconds(at) - time.GetUtcNow());
                    live.Runtime.Trigger(new TriggerRequest { CameraId = "gate", UntilUnixMs = ReplayRig.Ms(until), Source = "camera", Kind = "motion" });
                }

                live.PumpSettled("gate", from, to, time);
            }

            Assert.Equal(0, live.Runtime.Runner("gate")!.Status().ShedFramesTotal);

            // The camera stops: its live tracks end, as the replay's do at the end of its footage.
            await live.Runtime.ApplyAsync(RuntimeRig.Configuration(2, "blob-a"));
            live.SettleResults();
            liveTracks = Normalised(live.Tracks("gate"));
            lock (live.Received)
            {
                liveMotions = [.. live.Received.Where(r => r.Motion is not null).Select(r => r.Motion.ToString())];
            }
        }

        using var rig = new ReplayRig { Scene = scene };
        foreach ((double from, double to) in segments)
        {
            rig.Recording.Add(from, to);
        }

        await rig.RunAsync(ReplayRig.Request(camera, segments[0].From, segments[^1].To, wakes: wakes));

        Assert.Equal(ReplayStates.Done, rig.End?.State);
        List<string> replayTracks = Normalised([.. rig.Sink.Tracks.Select(report => CameraRunner.ToWire(report, "replay"))]);
        List<string> replayMotions = [.. rig.Sink.Motions.Select(change => new WireMotionChange { CameraId = "gate", Started = change.Started, AtUnixMs = change.At.ToUnixTimeMilliseconds() }.ToString())];
        Assert.NotEmpty(liveTracks);
        Assert.Equal(serverMotion, liveMotions.Count > 0);
        Assert.Equal(liveTracks, replayTracks);
        Assert.Equal(liveMotions, replayMotions);
    }

    private static List<string> Normalised(List<TrackChange> changes)
    {
        var numbers = new Dictionary<string, int>();
        return
        [
            .. changes.Select(change =>
            {
                TrackChange copy = change.Clone();
                if (!numbers.TryGetValue(copy.TrackId, out int number))
                {
                    number = numbers.Count + 1;
                    numbers[copy.TrackId] = number;
                }

                copy.TrackId = "track " + number;
                copy.BestFrameJpeg = Google.Protobuf.ByteString.Empty;
                return copy.ToString();
            }),
        ];
    }

    [Fact]
    public async Task A_wake_feeds_frames_from_the_keyframe_before_it_as_live_seeks_back()
    {
        using var rig = new ReplayRig();
        rig.Recording.Add(0, 4);

        // Keyframes at 0, 1, 2 and 3 s; the camera event at 1.45 s.
        await rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate", motionSource: "camera"), 0, 4, wakes: [(1.45, 2.5)]));

        Assert.Equal(ReplayRig.At(1), rig.Decoded[0].At);
        Assert.True(rig.Decoded[0].Keyframe);
        Assert.Equal(rig.Decoded.Count, rig.Decoded.Select(u => u.Sequence).Distinct().Count());

        // The units the gate had skipped before the wake and the seek back decoded say so.
        List<TraceRecord> decode = [.. rig.Records.Where(r => r.Stage == TraceCodes.Stage.Decode)];
        Assert.All(decode.Where(r => r.AtUnixMs >= ReplayRig.Ms(1) && r.AtUnixMs < ReplayRig.Ms(1.5)), r => Assert.Equal("decoded", r.Code));
        Assert.All(decode.Where(r => r.AtUnixMs < ReplayRig.Ms(1)), r => Assert.Equal("skipped", r.Code));
        Assert.Equal(decode.Count, decode.Select(r => r.AtUnixMs).Distinct().Count());
    }

    [Fact]
    public async Task A_replay_reads_only_through_a_range_grant_for_that_camera_and_span()
    {
        using var rig = new ReplayRig();
        rig.Recording.Add(0, 6);

        await rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 3, 5, preroll: 2));
        await rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 3, 5, preroll: 2, stream: ReplayJob.MainScaled));

        Assert.Equal(
            [
                new RecordedWindow("gate", ReplayRig.At(1), ReplayRig.At(5), TimeSpan.Zero, "grant-for-gate", RecordedRole.Sub),
                new RecordedWindow("gate", ReplayRig.At(1), ReplayRig.At(5), TimeSpan.Zero, "grant-for-gate", RecordedRole.Main),
            ],
            rig.Recording.Windows);
    }

    [Fact]
    public async Task A_replay_numbers_its_tracks_from_one()
    {
        var time = new ManualTimeProvider(RuntimeRig.Start);
        await using var live = new RuntimeRig(time);
        await live.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate")));
        live.Scenes["gate"] = Walking;
        live.PumpSettled("gate", 0, 8, time);
        live.SettleResults();
        Assert.EndsWith(":1", live.Tracks("gate")[0].TrackId);

        using var rig = new ReplayRig(worker: live.Runtime.Worker) { Scene = Walking };
        rig.Recording.Add(0, 20);
        await rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 20));

        Assert.Equal([1L, 2L], rig.Sink.Tracks.Select(t => t.Number).Distinct());
        Assert.Contains(rig.Records, r => r.Stage == TraceCodes.Stage.Track && r.Track == 1);

        // The host's own count goes on where live left it.
        live.PumpSettled("gate", 8, 20, time);
        live.SettleResults();
        Assert.EndsWith(":2", live.Tracks("gate").Last().TrackId);
    }

    [Fact]
    public async Task Nothing_from_a_replay_reaches_the_result_queue()
    {
        await using var live = new RuntimeRig();
        await live.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a"));
        using var rig = new ReplayRig(worker: live.Runtime.Worker) { Scene = Walking };
        rig.Recording.Add(0, 20);

        await rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 20));

        Assert.NotEmpty(rig.Sink.Tracks);
        Assert.NotEmpty(rig.Sink.Motions);
        Assert.Equal(0, live.Results.Offered);
        Assert.Equal(0, rig.Sink.Encodes);
        Assert.All(rig.Sink.Tracks, t => Assert.Empty(t.BestFrameJpeg));
    }

    [Fact]
    public async Task Records_before_the_span_are_not_sent()
    {
        using var rig = new ReplayRig { Scene = Walking };
        rig.Recording.Add(0, 8);

        await rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 3, 8, preroll: 3));

        Assert.Equal(ReplayRig.At(0), rig.Decoded[0].At);
        Assert.NotEmpty(rig.Records);
        Assert.All(rig.Records, r => Assert.True(r.AtUnixMs >= ReplayRig.Ms(3), $"a {r.Stage} record at {r.AtUnixMs}, before the span"));

        // The track the pre-roll picked up is known from the span's first second.
        Assert.Contains(rig.Records, r => r.Stage == TraceCodes.Stage.Tracker && r.Track > 0 && r.AtUnixMs < ReplayRig.Ms(4));
    }

    [Fact]
    public async Task A_camera_event_camera_replays_only_the_frames_live_would_have_decoded()
    {
        using var rig = new ReplayRig { Scene = Walking };
        rig.Recording.Add(0, 5);

        await rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate", motionSource: "camera"), 0, 5));

        Assert.Empty(rig.Decoded);
        List<TraceRecord> records = rig.Records;
        Assert.Equal(50, records.Count);
        Assert.All(records, r => Assert.Equal((TraceCodes.Stage.Decode, "skipped"), (r.Stage, r.Code)));
    }

    [Fact]
    public async Task Wakes_are_applied_at_their_times()
    {
        using var rig = new ReplayRig();
        rig.Recording.Add(0, 6);

        await rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate", motionSource: "camera"), 0, 6, wakes: [(2, 3), (4.2, 4.5)]));

        List<TraceRecord> gates = [.. rig.Records.Where(r => r.Stage == TraceCodes.Stage.Gate && r.Code == "trigger")];
        Assert.NotEmpty(gates);
        Assert.All(gates, r => Assert.True(
            (r.AtUnixMs >= ReplayRig.Ms(2) && r.AtUnixMs < ReplayRig.Ms(3)) || (r.AtUnixMs >= ReplayRig.Ms(4) && r.AtUnixMs < ReplayRig.Ms(4.5)),
            $"a trigger at {r.AtUnixMs} outside both wakes"));
        Assert.Contains(gates, r => r.AtUnixMs >= ReplayRig.Ms(4.2));
        Assert.DoesNotContain(rig.Decoded, u => u.At < ReplayRig.At(2) || (u.At >= ReplayRig.At(3) && u.At < ReplayRig.At(4)) || u.At >= ReplayRig.At(4.5));
    }

    [Fact]
    public async Task A_second_replay_is_refused_busy()
    {
        using var rig = new ReplayRig();
        rig.Recording.Add(0, 5);
        rig.Recording.PartGate = new SemaphoreSlim(0);
        Task first = rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 5));
        ReplayRig.Until(() => rig.Recording.Windows.Count == 1, "the first replay to read");

        var second = new List<ReplayBatch>();
        await rig.Service.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 5), batch =>
        {
            second.Add(batch);
            return Task.CompletedTask;
        }, CancellationToken.None);

        ReplayBatch refused = Assert.Single(second);
        Assert.Equal((ReplayStates.Failed, ReplayReasons.Busy), (refused.End.State, refused.End.Reason));

        rig.Recording.PartGate.Release(100);
        await first.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(ReplayStates.Done, rig.End?.State);
        Assert.Single(rig.Recording.Windows);
    }

    [Fact]
    public async Task A_cancelled_replay_leaves_no_frame_in_the_worker()
    {
        // The worker is never stepped: the replay's first due frame waits in its slot.
        using var rig = new ReplayRig(startWorker: false) { Scene = Walking };
        _ = rig.Worker.UseModelAsync("blob-a");
        rig.Worker.Step();
        rig.Recording.Add(0, 10);
        using var cancel = new CancellationTokenSource();
        Task run = rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate", motionSource: "server"), 0, 10), cancel.Token);
        ReplayRig.Until(() => rig.DecodedNow().Any(u => u.At >= ReplayRig.At(1)), "a frame with someone in it");

        await cancel.CancelAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(5));

        // The worker finds no frame: it never loads the model to run one.
        while (rig.Worker.Step())
        {
        }

        Assert.Empty(rig.Factory.Loads);
        Assert.False(rig.Service.Running);
        Assert.Null(rig.End);
        int decoded = rig.Decoded.Count;
        Assert.True(decoded < 100, "the replay went on decoding after it was cancelled");
    }

    [Fact]
    public async Task A_settings_change_during_a_replay_does_not_reach_it()
    {
        var time = new ManualTimeProvider(RuntimeRig.Start);
        await using var live = new RuntimeRig(time);
        CameraAnalysis camera = RuntimeRig.Camera("gate");
        await live.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", camera));
        using var rig = new ReplayRig(worker: live.Runtime.Worker) { Scene = Walking };
        rig.Recording.Add(0, 10);
        rig.Recording.PartGate = new SemaphoreSlim(1);
        ReplayRequest request = ReplayRig.Request(camera, 0, 10);
        Task run = rig.RunAsync(request);
        ReplayRig.Until(() => rig.DecodedNow().Count >= 20, "the replay's first part");

        // Another admin saves: live gets its new settings; the request's camera is changed under the replay too.
        CameraAnalysis saved = RuntimeRig.Camera("gate");
        saved.MinScore = 0.8;
        await live.Runtime.ApplyAsync(RuntimeRig.Configuration(2, "blob-a", saved));
        request.Camera.MinScore = 0.8;
        rig.Recording.PartGate.Release(100);
        await run.WaitAsync(TimeSpan.FromSeconds(30));

        List<TraceRecord> detector = [.. rig.Records.Where(r => r.Stage == TraceCodes.Stage.Detector)];
        Assert.NotEmpty(detector);
        Assert.All(detector, r => Assert.Equal(0.5f, r.Line, 3));
        Assert.All(detector, r => Assert.Equal("detected", r.Code));
        Assert.Contains(detector, r => r.AtUnixMs >= ReplayRig.Ms(5));
    }

    [Fact]
    public async Task A_gap_in_the_footage_is_shown_and_the_replay_goes_on()
    {
        using var rig = new ReplayRig { Scene = s => [PipelineRig.Walker(0.05 + (s * 0.03))] };
        rig.Recording.Add(0, 3);
        rig.Recording.Add(8, 12);

        await rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 12));

        TraceRecord gap = Assert.Single(rig.Records, r => r.Stage == TraceCodes.Stage.Gap);
        Assert.Equal(ReplayRig.Ms(2.9), gap.AtUnixMs);
        Assert.Equal(5.1f, gap.Value, 2);
        Assert.Equal("no_footage", gap.Code);
        Assert.Equal(ReplayStates.Done, rig.End?.State);

        // The unit after the gap breaks the timeline, as live marks a loss; the replay goes on after it.
        Assert.True(rig.Decoded.First(u => u.At >= ReplayRig.At(8)).TimelineBroke);
        Assert.Contains(rig.Records, r => r.Stage == TraceCodes.Stage.Detector && r.AtUnixMs >= ReplayRig.Ms(8));

        // The track from before the gap ends: one after it is a new one.
        Assert.Contains(rig.Records, r => r.Stage == TraceCodes.Stage.Track && r.Code == "ended" && r.AtUnixMs < ReplayRig.Ms(8.5));
        Assert.True(rig.Sink.Tracks.Select(t => t.Number).Distinct().Count() >= 2);
    }

    [Fact]
    public async Task Missing_footage_ends_with_the_media_core_reason()
    {
        using var none = new ReplayRig();
        none.Recording.Reason = "gone";
        await none.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 5));
        Assert.Equal((ReplayStates.Failed, "gone"), (none.End!.State, none.End.Reason));
        Assert.Contains(none.Records, r => r.Stage == TraceCodes.Stage.Gap && r.AtUnixMs == ReplayRig.Ms(0));

        using var part = new ReplayRig();
        part.Recording.Add(2, 5);
        part.Recording.Reason = "start_gone";
        await part.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 5));
        Assert.Equal((ReplayStates.Done, "start_gone"), (part.End!.State, part.End.Reason));

        using var broken = new ReplayRig();
        broken.Recording.Fails = new Grpc.Core.RpcException(new Grpc.Core.Status(Grpc.Core.StatusCode.Unavailable, "no media core"));
        await broken.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 5));
        Assert.Equal((ReplayStates.Failed, ReplayReasons.Unavailable), (broken.End!.State, broken.End.Reason));
    }

    [Fact]
    public async Task The_media_cores_busy_reads_are_not_another_replay()
    {
        using var rig = new ReplayRig();
        rig.Recording.Reason = "busy";

        await rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 5));

        Assert.Equal((ReplayStates.Failed, ReplayReasons.ReadBusy), (rig.End!.State, rig.End.Reason));
    }

    [Fact]
    public async Task A_fault_in_the_pipeline_ends_the_replay_failed_as_the_pipeline_not_the_decoder()
    {
        using var rig = new ReplayRig { Scene = Walking };
        rig.Sink.Throws = true;
        rig.Recording.Add(0, 10);

        await rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 10));

        Assert.Equal((ReplayStates.Failed, ReplayReasons.Pipeline), (rig.End!.State, rig.End.Reason));
        Assert.True(rig.DecodedNow().Count < 100, "the replay went on after its pipeline failed");
        Assert.False(rig.Service.Running);
    }

    [Fact]
    public async Task The_first_batch_names_the_stream_and_the_decoded_size()
    {
        using var rig = new ReplayRig { Scene = Walking };
        rig.Recording.Add(0, 3);

        await rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 3));

        ReplayStart start = rig.Footage[0].Start;
        Assert.Equal(new ReplayStart { Stream = ReplayJob.Sub, Width = SceneRenderer.Width, Height = SceneRenderer.Height, Model = "blob-a", ModelVersion = "1" }, start);
        Assert.All(rig.Footage.Skip(1), batch => Assert.Null(batch.Start));
    }

    [Fact]
    public async Task Main_full_sends_each_due_frame_whole_and_in_four_tiles()
    {
        using var sub = new ReplayRig { Scene = Walking };
        sub.Recording.Add(0, 4);
        await sub.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 4, stream: ReplayJob.Sub));
        using var full = new ReplayRig { Scene = Walking };
        full.Recording.Add(0, 4);
        await full.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 4, stream: ReplayJob.MainFull));

        Assert.Equal(ReplayStates.Done, full.End!.State);
        Assert.All(sub.Factory.Built[0].Seen.CountBy(at => at), seen => Assert.Equal(1, seen.Value));
        Assert.NotEmpty(full.Factory.Built[0].Seen);
        Assert.All(full.Factory.Built[0].Seen.CountBy(at => at), seen => Assert.Equal(5, seen.Value));
        Assert.Contains(full.Records, r => r.Stage == TraceCodes.Stage.Track);
    }

    [Fact]
    public async Task Each_stream_is_decoded_at_its_width()
    {
        using var rig = new ReplayRig();
        rig.Recording.Add(0, 1);
        rig.LiveFormats["gate"] = new Bullseye.Ai.Domain.Decode.StreamFormat("h264", 384, 216, ReadOnlyMemory<byte>.Empty, []);

        await rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 1, stream: ReplayJob.Sub));
        await rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 1, stream: ReplayJob.MainScaled));
        await rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("other"), 0, 1, stream: ReplayJob.MainScaled));
        await rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 1, stream: ReplayJob.MainFull));

        // The recording is 640 wide: sub at the analysis width, main scaled to live's sub width (or the analysis width with no
        // live camera), main at its own.
        Assert.Equal([512, 384, 512, 640], rig.OpenedAt);
    }

    [Fact]
    public async Task Batches_hold_one_second_of_footage()
    {
        using var rig = new ReplayRig { Scene = Walking };
        rig.Recording.Add(0, 10);

        await rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 2, 7, preroll: 2));

        List<ReplayBatch> seconds = [.. rig.Footage.Where(b => b.End is null)];
        Assert.Equal([3, 4, 5, 6, 7], seconds.Select(b => (b.ReachedUnixMs - ReplayRig.Ms(0)) / 1000));

        // A second holds its start, not its end; the span's last one holds its end too (the read takes the unit at the end).
        Assert.All(seconds, batch => Assert.All(batch.Records, r =>
            Assert.True(
                r.AtUnixMs >= batch.ReachedUnixMs - 1000 && (r.AtUnixMs < batch.ReachedUnixMs || r.AtUnixMs == ReplayRig.Ms(7)),
                $"a record at {r.AtUnixMs} in the batch up to {batch.ReachedUnixMs}")));
        Assert.All(seconds, batch => Assert.Contains(batch.Records, r => r.Stage == TraceCodes.Stage.Decode));
        Assert.Equal(ReplayRig.Ms(7), rig.Batches[^1].ReachedUnixMs);
    }

    [Fact]
    public void A_second_past_the_batch_limit_goes_in_more_batches()
    {
        var recorder = new ReplayTraceRecorder(ReplayRig.At(0), ReplayRig.At(2), 0.5f);
        for (int i = 0; i < ReplayTraceRecorder.MaxRecordsPerBatch + 10; i++)
        {
            recorder.Gate(ReplayRig.At(0.5), GateCause.Motion, due: true);
        }

        recorder.Gate(ReplayRig.At(1.5), GateCause.Rate, due: false);

        List<ReplayBatch> batches = [.. recorder.TakeAll()];
        Assert.Equal([ReplayTraceRecorder.MaxRecordsPerBatch, 10, 1], batches.Select(b => b.Records.Count));
        Assert.Equal([ReplayRig.Ms(1), ReplayRig.Ms(1), ReplayRig.Ms(2)], batches.Select(b => b.ReachedUnixMs));
    }

    [Fact]
    public void A_motion_record_says_whether_the_picture_was_settling_active_or_quiet()
    {
        var recorder = new ReplayTraceRecorder(ReplayRig.At(0), ReplayRig.At(1), 0.5f);
        byte[] cells = [1, 2, 3];
        recorder.Motion(ReplayRig.At(0.1), new Bullseye.Ai.Domain.Motion.MotionSample(0.2f, 0.01f, Active: true, Settling: true, cells));
        recorder.Motion(ReplayRig.At(0.2), new Bullseye.Ai.Domain.Motion.MotionSample(0.2f, 0.01f, Active: true, Settling: false, cells));
        recorder.Motion(ReplayRig.At(0.3), new Bullseye.Ai.Domain.Motion.MotionSample(0.001f, 0.01f, Active: false, Settling: false, ReadOnlyMemory<byte>.Empty));

        // The detector's buffer is reused: the record keeps its own copy.
        cells[0] = 9;

        List<TraceRecord> records = [.. recorder.TakeAll().SelectMany(b => b.Records)];
        Assert.Equal(["settling", "active", "quiet"], records.Select(r => r.Code));
        Assert.Equal([1, 2, 3], records[0].Cells.ToByteArray());
        Assert.True(records[2].Cells.IsEmpty);
        Assert.Equal((0.2f, 0.01f), (records[1].Value, records[1].Line));
    }
}
