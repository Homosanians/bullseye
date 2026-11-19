using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Feed;
using Bullseye.Ai.Host;
using Bullseye.Contracts.Ai;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.AiHost;

public class AnalysisRuntimeTests
{
    private static TriggerRequest Trigger(string camera, double untilSeconds) =>
        new() { CameraId = camera, UntilUnixMs = RuntimeRig.Start.AddSeconds(untilSeconds).ToUnixTimeMilliseconds(), Source = "camera", Kind = "motion" };

    /// <summary>A walker crosses camera <paramref name="camera"/> from <paramref name="from"/> s, under a trigger, until its track is reported.</summary>
    private static TrackChange Walk(RuntimeRig rig, string camera, double from)
    {
        rig.Scenes[camera] = s => RuntimeRig.Walking(s, from, from + 8);
        rig.Runtime.Trigger(Trigger(camera, from + 60));
        rig.Pump(camera, from, from + 3);
        long after = RuntimeRig.Start.AddSeconds(from).ToUnixTimeMilliseconds();
        RuntimeRig.Until(() => rig.Tracks(camera).Any(t => t.Phase == "confirmed" && t.StartUnixMs >= after), camera + "'s confirmed track");
        return Assert.Single(rig.Tracks(camera), t => t.Phase == "confirmed" && t.StartUnixMs >= after);
    }

    [Fact]
    public void A_motion_event_sensitivity_of_zero_from_an_older_control_host_takes_the_wake_sensitivity()
    {
        CameraAnalysis camera = RuntimeRig.Camera("gate");
        camera.MotionSensitivity = 70;

        Bullseye.Ai.Domain.Pipeline.CameraSettings? settings = AnalysisRuntime.Parse(camera, out string? problem);

        Assert.Null(problem);
        Assert.Equal((70, 70), (settings!.MotionSensitivity, settings.MotionEventSensitivity));

        // Both unset: both take the default.
        camera.MotionSensitivity = 0;
        Assert.Equal((50, 50), (AnalysisRuntime.Parse(camera, out _)!.MotionSensitivity, AnalysisRuntime.Parse(camera, out _)!.MotionEventSensitivity));
    }

    [Fact]
    public void A_motion_event_sensitivity_is_carried_on_its_own_and_one_out_of_range_is_refused()
    {
        CameraAnalysis camera = RuntimeRig.Camera("gate");
        camera.MotionEventSensitivity = 20;

        Assert.Equal((50, 20), (AnalysisRuntime.Parse(camera, out _)!.MotionSensitivity, AnalysisRuntime.Parse(camera, out _)!.MotionEventSensitivity));

        camera.MotionEventSensitivity = 101;
        Assert.Null(AnalysisRuntime.Parse(camera, out string? problem));
        Assert.Contains("motion_event_sensitivity", problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, true, false, false, false, "Server", false)]
    [InlineData(false, false, true, false, false, "Camera", false)]
    [InlineData(false, false, false, true, false, "Camera", false)]
    [InlineData(false, true, false, true, false, "Both", false)]
    [InlineData(false, true, true, true, false, "Both", false)]
    [InlineData(true, false, false, false, false, "Camera", true)]
    [InlineData(true, false, false, false, true, "Server", true)]
    public void The_wake_fields_decide_what_wakes_the_detector_over_the_motion_source(bool always, bool motion, bool cameraEvents, bool sound, bool measure, string source, bool runsAlways)
    {
        // motion_source says "both" for an older AI host; the wake fields are what this one reads.
        CameraAnalysis camera = RuntimeRig.Camera("gate", motionSource: "both");
        (camera.WakeAlways, camera.WakeMotion, camera.WakeCameraEvents, camera.WakeSound, camera.MeasureMotion) = (always, motion, cameraEvents, sound, measure);

        Bullseye.Ai.Domain.Pipeline.CameraSettings settings = AnalysisRuntime.Parse(camera, out string? problem)!;

        Assert.Null(problem);
        Assert.Equal((source, runsAlways), (settings.MotionSource.ToString(), settings.Always));
    }

    [Theory]
    [InlineData("server", "Server")]
    [InlineData("camera", "Camera")]
    [InlineData("both", "Both")]
    public void A_control_host_from_before_the_wake_fields_is_read_by_its_motion_source(string motionSource, string source)
    {
        Bullseye.Ai.Domain.Pipeline.CameraSettings settings = AnalysisRuntime.Parse(RuntimeRig.Camera("gate", motionSource: motionSource), out _)!;

        Assert.Equal((source, false), (settings.MotionSource.ToString(), settings.Always));
    }

    [Fact]
    public void The_motion_lookback_is_taken_in_seconds_and_refused_out_of_0_to_3()
    {
        CameraAnalysis camera = RuntimeRig.Camera("gate");
        Assert.Equal(0, AnalysisRuntime.Parse(camera, out _)!.MotionLookbackSeconds);

        camera.MotionLookbackSeconds = 1.5;
        Assert.Equal(1.5, AnalysisRuntime.Parse(camera, out _)!.MotionLookbackSeconds);

        camera.MotionLookbackSeconds = 3.5;
        Assert.Null(AnalysisRuntime.Parse(camera, out string? problem));
        Assert.Contains("motion_lookback_seconds", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Always_with_another_wake_is_refused()
    {
        CameraAnalysis camera = RuntimeRig.Camera("gate");
        (camera.WakeAlways, camera.WakeSound) = (true, true);

        Assert.Null(AnalysisRuntime.Parse(camera, out string? problem));
        Assert.Contains("wake_always", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Turning_a_camera_off_ends_its_tracks_and_removes_it_from_the_feed()
    {
        await using var rig = new RuntimeRig();
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate"), RuntimeRig.Camera("yard")));
        Assert.Equal(["gate", "yard"], rig.Feeds.Set.Order());
        TrackChange confirmed = Walk(rig, "gate", 0);

        CameraAnalysis off = RuntimeRig.Camera("gate");
        off.Detector = false;
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(2, "blob-a", off, RuntimeRig.Camera("yard")));

        Assert.Equal(["yard"], rig.Feeds.Set);
        RuntimeRig.Until(() => rig.Tracks("gate").Any(t => t.Phase == "ended"), "the ended change");
        TrackChange ended = rig.Tracks("gate").Single(t => t.Phase == "ended");
        Assert.Equal(confirmed.TrackId, ended.TrackId);
        Assert.NotEqual(0, ended.EndUnixMs);
        Assert.Null(rig.Runtime.Runner("gate"));
        Assert.Equal("off", rig.Runtime.GetStatus().Cameras.Single(c => c.CameraId == "gate").Feed);
    }

    [Fact]
    public async Task Applying_an_unchanged_camera_again_keeps_its_tracks_and_a_change_ends_them()
    {
        await using var rig = new RuntimeRig();
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate")));
        Walk(rig, "gate", 0);

        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(2, "blob-a", RuntimeRig.Camera("gate")));
        rig.Pump("gate", 3, 4);
        Assert.DoesNotContain(rig.Tracks("gate"), t => t.Phase == "ended");

        CameraAnalysis stricter = RuntimeRig.Camera("gate");
        stricter.MinScore = 0.7;
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(3, "blob-a", stricter));
        rig.Pump("gate", 4, 5);
        RuntimeRig.Until(() => rig.Tracks("gate").Any(t => t.Phase == "ended"), "the ended change");
        Assert.Single(rig.Tracks("gate"), t => t.Phase == "ended");
    }

    [Fact]
    public async Task The_model_loads_at_the_first_trigger_and_unloads_after_ten_idle_minutes()
    {
        var time = new ManualTimeProvider(RuntimeRig.Start);
        await using var rig = new RuntimeRig(time);
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate")));

        // A still picture: nothing triggers tier 0, so nothing loads.
        rig.Pump("gate", 0, 3);
        Assert.Empty(rig.Factory.Loads);
        Assert.False(rig.Runtime.GetStatus().ModelLoaded);

        rig.Runtime.Trigger(Trigger("gate", 5));
        rig.Pump("gate", 3, 6);
        Assert.Equal(["blob-a"], rig.Factory.Loads);
        Assert.True(rig.Runtime.GetStatus().ModelLoaded);

        time.Advance(InferenceWorker.IdleUnload - TimeSpan.FromSeconds(1));
        Assert.Equal(1, rig.Factory.Live);
        time.Advance(TimeSpan.FromSeconds(1));
        RuntimeRig.Until(() => rig.Factory.Live == 0, "the idle unload");
        RuntimeRig.Until(() => !rig.Runtime.GetStatus().ModelLoaded, "the status to say so");
        Assert.Equal("blob-a", rig.Runtime.GetStatus().Model);
    }

    [Fact]
    public async Task A_decoder_that_fails_marks_the_camera_and_others_continue()
    {
        await using var rig = new RuntimeRig(decoders: camera => camera == "bad" ? new BrokenDecoder() : null);
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("bad"), RuntimeRig.Camera("good")));

        rig.Feeds.Get("bad").Write(new FeedItem.Format(new StreamFormat(StreamFormat.H264, 640, 360, new byte[] { 1 }, [new byte[] { 0, 0, 0, 1, 0x67 }])));
        rig.Feeds.Get("bad").Write(new FeedItem.Unit(new EncodedUnit(1, RuntimeRig.Start, true, false, new byte[] { 1 })));
        RuntimeRig.Until(() => rig.Runtime.Runner("bad")!.Failed, "the bad camera's decoder to fail");

        Walk(rig, "good", 0);
        AiStatusReply status = rig.Runtime.GetStatus();
        Assert.Equal("decoder failed", status.Cameras.Single(c => c.CameraId == "bad").Feed);
        Assert.Equal("open", status.Cameras.Single(c => c.CameraId == "good").Feed);
    }

    [Fact]
    public async Task Status_reports_the_device_the_model_the_start_id_and_per_camera_figures()
    {
        await using var rig = new RuntimeRig();
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate", rateFps: 4)));
        Walk(rig, "gate", 0);

        AiStatusReply status = rig.Runtime.GetStatus();

        Assert.Equal("fake", status.Device);
        Assert.Equal("blob-a", status.Model);
        Assert.Equal("1", status.ModelVersion);
        Assert.True(status.ModelLoaded);
        Assert.Equal(RuntimeRig.StartId, status.StartId);
        Assert.Equal(["blob-a", "blob-b"], status.Models.Select(m => m.Name));
        CameraAnalysisStatus camera = Assert.Single(status.Cameras);
        Assert.Equal("gate", camera.CameraId);
        Assert.Equal(4, camera.RateInForce);
        Assert.Equal("open", camera.Feed);
        Assert.InRange(camera.DecodedFps, 9.5, 10.5);
        Assert.True(camera.InferenceMs > 0);
        Assert.True(camera.DecodeMsPerFrame >= 0);
        Assert.False(camera.PtzAway);
    }

    [Fact]
    public async Task Changing_detection_model_ends_live_tracks_unloads_the_old_model_and_loads_the_new_one_through_its_own_family()
    {
        await using var rig = new RuntimeRig();
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate")));
        TrackChange confirmed = Walk(rig, "gate", 0);

        ApplyAnalysisReply reply = await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(2, "blob-b", RuntimeRig.Camera("gate")));
        rig.Pump("gate", 3, 4);

        Assert.Equal(string.Empty, reply.RefusedModel);
        RuntimeRig.Until(() => rig.Tracks("gate").Any(t => t.Phase == "ended"), "the ended change");
        TrackChange ended = Assert.Single(rig.Tracks("gate"), t => t.Phase == "ended");
        Assert.Equal(confirmed.TrackId, ended.TrackId);
        Assert.Equal("blob-a", ended.Model);
        Assert.Equal(["blob-a", "blob-b"], rig.Factory.Loads);
        Assert.True(rig.Factory.Built[0].Disposed);
        Assert.Equal("fam-b", rig.Factory.Built[1].Family);
        Assert.False(rig.Factory.Built[1].Disposed);
        Assert.Equal("blob-b", rig.Runtime.GetStatus().Model);

        // A name no entry has is refused, and the model in force stays.
        ApplyAnalysisReply refused = await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(3, "no-such-model", RuntimeRig.Camera("gate")));
        Assert.Equal("no-such-model", refused.RefusedModel);
        Assert.Equal("blob-b", rig.Runtime.GetStatus().Model);
        Assert.Equal(1, rig.Factory.Live);
    }

    [Fact]
    public async Task Tracks_after_a_switch_carry_the_new_model_and_version_and_earlier_results_keep_theirs()
    {
        await using var rig = new RuntimeRig();
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate")));
        TrackChange before = Walk(rig, "gate", 0);
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(2, "blob-b", RuntimeRig.Camera("gate")));

        TrackChange after = Walk(rig, "gate", 20);

        Assert.All(rig.Tracks("gate").Where(t => t.TrackId == before.TrackId), t => Assert.Equal(("blob-a", "1"), (t.Model, t.ModelVersion)));
        Assert.NotEqual(before.TrackId, after.TrackId);
        Assert.All(rig.Tracks("gate").Where(t => t.TrackId == after.TrackId), t => Assert.Equal(("blob-b", "2"), (t.Model, t.ModelVersion)));
    }

    [Fact]
    public async Task Track_ids_carry_the_site_id_and_the_start_id()
    {
        await using var rig = new RuntimeRig();
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate"), RuntimeRig.Camera("yard")));

        TrackChange first = Walk(rig, "gate", 0);
        TrackChange second = Walk(rig, "yard", 0);

        // n counts across every camera from the start of the process.
        Assert.Equal("site:" + RuntimeRig.StartId + ":1", first.TrackId);
        Assert.Equal("site:" + RuntimeRig.StartId + ":2", second.TrackId);
        Assert.NotEmpty(first.BoxPath);
        Assert.NotEqual(0, first.BestFrameAtUnixMs);
        Assert.False(first.BestFrameJpeg.IsEmpty);
    }

    [Fact]
    public async Task A_hw_decode_push_changes_the_camera_s_decoder_and_it_keeps_decoding()
    {
        await using var rig = new RuntimeRig();
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate")));
        Walk(rig, "gate", 0);

        AnalysisConfiguration software = RuntimeRig.Configuration(2, "blob-a", RuntimeRig.Camera("gate"));
        software.HwDecode = "software";
        await rig.Runtime.ApplyAsync(software);
        rig.Pump("gate", 3, 6);

        Assert.Equal([("gate", Bullseye.Ai.Decode.HardwareDecode.Auto), ("gate", Bullseye.Ai.Decode.HardwareDecode.Software)], rig.DecodersMade);
        Assert.False(rig.Runtime.Runner("gate")!.Failed);
        Assert.Equal("open", rig.Runtime.GetStatus().Cameras.Single().Feed);

        // The camera's feed and its tracks go on: only its decoder changed.
        Assert.DoesNotContain(rig.Tracks("gate"), t => t.Phase == "ended");
        Assert.Contains(rig.Tracks("gate"), t => t.Phase == "updated" && t.EndUnixMs == 0 && t.StartUnixMs > 0);
    }

    [Fact]
    public async Task The_analysis_width_is_the_model_s_input_width()
    {
        await using var rig = new RuntimeRig();
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate")));

        Walk(rig, "gate", 0);

        // blob-a's entry takes 512 px; the stream is 640 wide, so it is scaled down to the model's width.
        Assert.Equal([FakeDetectorFactory.EntryA.InputWidth], rig.OpenWidths("gate"));
    }

    [Fact]
    public async Task A_model_switch_to_another_input_width_changes_the_decode_width()
    {
        await using var rig = new RuntimeRig();
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate")));
        Walk(rig, "gate", 0);

        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(2, "blob-b", RuntimeRig.Camera("gate")));
        rig.Pump("gate", 3, 4);

        Assert.Equal([FakeDetectorFactory.EntryA.InputWidth, FakeDetectorFactory.EntryB.InputWidth], rig.OpenWidths("gate"));
        Assert.False(rig.Runtime.Runner("gate")!.Failed);
    }

    [Fact]
    public async Task A_camera_whose_decoding_takes_a_large_share_is_advised_in_its_status_to_lower_its_sub_stream()
    {
        var time = new ManualTimeProvider(RuntimeRig.Start);
        RuntimeRig rig = null!;
        rig = new RuntimeRig(time, decoders: camera => camera == "gate" ? new SlowDecoder(new RuntimeRig.SceneDecoder(camera, rig), time) : null);
        await using (rig)
        {
            await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate"), RuntimeRig.Camera("yard")));

            // Both send 25 fps; gate takes 2 s of the box's time per frame, yard none that the clock sees.
            rig.PumpUnits("gate", 0, 2, fps: 25);
            rig.PumpUnits("yard", 0, 1, fps: 25);

            AiStatusReply status = rig.Runtime.GetStatus();
            Assert.True(status.Cameras.Single(c => c.CameraId == "gate").LowerSubFpsAdvised);
            Assert.False(status.Cameras.Single(c => c.CameraId == "yard").LowerSubFpsAdvised);
        }
    }

    [Fact]
    public async Task With_no_registry_entry_known_a_wide_stream_is_decoded_at_the_capped_width()
    {
        await using var rig = new RuntimeRig(factory: new FakeDetectorFactory { DefaultModel = null });
        rig.FormatWidth = 3840;
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, string.Empty, RuntimeRig.Camera("gate")));

        rig.Pump("gate", 0, 1);

        Assert.Equal([AnalysisRuntime.UnknownModelWidth], rig.OpenWidths("gate"));
    }

    [Fact]
    public async Task After_a_switch_that_timed_out_the_decode_width_follows_the_model_the_worker_loaded()
    {
        var time = new ManualTimeProvider(RuntimeRig.Start);
        await using var rig = new RuntimeRig(time);
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate")));
        rig.Runtime.Trigger(Trigger("gate", 2));
        rig.Pump("gate", 0, 1);
        Assert.Equal(["blob-a"], rig.Factory.Loads);

        // blob-b's load outlasts the switch wait: the push says it failed, and the cameras keep blob-a's width.
        using var slow = new ManualResetEventSlim(false);
        rig.Factory.LoadGates["blob-b"] = slow;
        Task<ApplyAnalysisReply> apply = rig.Runtime.ApplyAsync(RuntimeRig.Configuration(2, "blob-b", RuntimeRig.Camera("gate")));
        for (int step = 0; step < 1000 && !apply.IsCompleted; step++)
        {
            time.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(5);
        }

        Assert.Equal("blob-b", (await apply).RefusedModel);
        Assert.Equal([FakeDetectorFactory.EntryA.InputWidth], rig.OpenWidths("gate"));

        // The load finishes after all: the cameras decode at the width of the model the worker has, not of the last push.
        slow.Set();
        RuntimeRig.Until(() => rig.Runtime.GetStatus() is { Model: "blob-b", ModelLoaded: true }, "blob-b to load");

        // The width follows on the thread pool once the load is done: a unit at a time until the decoder opens again (bounded).
        for (int unit = 10; unit < 50 && rig.OpenWidths("gate").Count < 2; unit++)
        {
            rig.Pump("gate", unit / 10.0, (unit + 1) / 10.0);
        }

        Assert.Equal([FakeDetectorFactory.EntryA.InputWidth, FakeDetectorFactory.EntryB.InputWidth], rig.OpenWidths("gate"));
    }

    [Fact]
    public async Task A_camera_whose_decoder_failed_decodes_again_after_a_hw_decode_push()
    {
        int made = 0;
        await using var rig = new RuntimeRig(decoders: _ => Interlocked.Increment(ref made) == 1 ? new BrokenDecoder() : null);
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate")));
        RuntimeRig.MemoryFeed feed = rig.Feeds.Get("gate");
        feed.Write(new FeedItem.Format(new StreamFormat(StreamFormat.H264, 640, 360, new byte[] { 1 }, [new byte[] { 0, 0, 0, 1, 0x67 }])));
        feed.Write(new FeedItem.Unit(new EncodedUnit(1000, RuntimeRig.Start, true, false, new byte[] { 1 })));
        RuntimeRig.Until(() => rig.Runtime.Runner("gate")!.Failed, "the decoder to fail");

        AnalysisConfiguration software = RuntimeRig.Configuration(2, "blob-a", RuntimeRig.Camera("gate"));
        software.HwDecode = "software";
        await rig.Runtime.ApplyAsync(software);

        Walk(rig, "gate", 0);
        Assert.False(rig.Runtime.Runner("gate")!.Failed);
        Assert.Equal("open", rig.Runtime.GetStatus().Cameras.Single().Feed);
    }

    [Fact]
    public async Task A_refused_model_ends_tracks_at_most_once_and_a_later_push_keeps_them()
    {
        await using var rig = new RuntimeRig(factory: new FakeDetectorFactory("blob-b"));
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate")));
        Walk(rig, "gate", 0);

        ApplyAnalysisReply first = await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(2, "blob-b", RuntimeRig.Camera("gate")));
        TrackChange second = Walk(rig, "gate", 20);
        int ended = rig.Tracks("gate").Count(t => t.Phase == "ended");
        int loads = rig.Factory.Loads.Count;

        ApplyAnalysisReply again = await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(3, "blob-b", RuntimeRig.Camera("gate")));
        rig.Pump("gate", 23, 25);

        Assert.Equal("blob-b", first.RefusedModel);
        Assert.Equal("blob-b", again.RefusedModel);
        Assert.InRange(ended, 0, 1);
        Assert.Equal(ended, rig.Tracks("gate").Count(t => t.Phase == "ended"));
        Assert.DoesNotContain(rig.Tracks("gate"), t => t.TrackId == second.TrackId && t.Phase == "ended");
        Assert.Equal(loads, rig.Factory.Loads.Count);
        Assert.Equal("blob-a", rig.Runtime.GetStatus().Model);
    }

    [Fact]
    public async Task A_model_refused_for_want_of_its_file_loads_when_the_configuration_comes_again_after_the_file()
    {
        await using var rig = new RuntimeRig(factory: new FakeDetectorFactory("blob-b"));
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate")));
        Walk(rig, "gate", 0);
        ApplyAnalysisReply refused = await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(2, "blob-b", RuntimeRig.Camera("gate")));

        // The control host sent the file (the registry is read again), then the same configuration again.
        rig.Factory.Refused.Remove("blob-b");
        rig.Factory.Generation++;
        ApplyAnalysisReply again = await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(2, "blob-b", RuntimeRig.Camera("gate")));

        Assert.Equal("blob-b", refused.RefusedModel);
        Assert.Equal(string.Empty, again.RefusedModel);
        Assert.Equal("blob-b", rig.Runtime.GetStatus().Model);
    }

    [Fact]
    public async Task Too_small_detections_are_counted_per_camera_on_the_meter()
    {
        await using var rig = new RuntimeRig();
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate"), RuntimeRig.Camera("yard")));
        rig.Scenes["gate"] = s => [new Bullseye.Ai.Domain.Detection.Box((float)(0.1 + (s * 0.05)), 0.78f, (float)(0.3 + (s * 0.05)), 0.795f)];
        rig.Runtime.Trigger(Trigger("gate", 60));
        rig.Pump("gate", 0, 3);
        rig.Pump("yard", 0, 1);

        var seen = new Dictionary<string, long>();
        using var listener = new System.Diagnostics.Metrics.MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (ReferenceEquals(instrument.Meter, rig.Meter) && instrument.Name == "bullseye.ai.detect.too_small")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            foreach (KeyValuePair<string, object?> tag in tags)
            {
                if (tag.Key == "camera")
                {
                    seen[(string)tag.Value!] = value;
                }
            }
        });
        listener.Start();
        RuntimeRig.Until(
            () =>
            {
                listener.RecordObservableInstruments();
                return seen.GetValueOrDefault("gate") > 0;
            },
            "a too-small count for gate");

        Assert.Equal(0, seen["yard"]);
        Assert.Empty(rig.Tracks("gate"));
    }

    [Fact]
    public async Task A_feed_that_ends_ends_the_camera_s_tracks()
    {
        await using var rig = new RuntimeRig();
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate")));
        TrackChange confirmed = Walk(rig, "gate", 0);

        rig.Feeds.Get("gate").Write(new FeedItem.Ended("camera_gone"));

        RuntimeRig.Until(() => rig.Tracks("gate").Any(t => t.Phase == "ended"), "the ended change");
        Assert.Equal(confirmed.TrackId, rig.Tracks("gate").Single(t => t.Phase == "ended").TrackId);
        RuntimeRig.Until(() => rig.Runtime.GetStatus().Cameras.Single().Feed == "ended: camera_gone", "the status to name the end");
    }

    [Fact]
    public async Task A_ptz_state_sent_before_the_camera_runs_applies_when_it_starts()
    {
        await using var rig = new RuntimeRig();
        rig.Runtime.SetPtzState(new PtzStateRequest { CameraId = "gate", AtHome = false, Moving = false });
        CameraAnalysis ptz = RuntimeRig.Camera("gate");
        ptz.Ptz = true;
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", ptz));

        TrackChange confirmed = Walk(rig, "gate", 0);

        Assert.True(confirmed.PtzAway);
        Assert.True(rig.Runtime.GetStatus().Cameras.Single().PtzAway);
    }

    [Fact]
    public async Task An_empty_model_name_runs_the_registry_s_default_and_the_status_names_it()
    {
        await using var rig = new RuntimeRig();
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, string.Empty, RuntimeRig.Camera("gate")));

        TrackChange confirmed = Walk(rig, "gate", 0);

        Assert.Equal("blob-a", confirmed.Model);
        Assert.Equal("blob-a", rig.Runtime.GetStatus().Model);
    }

    [Fact]
    public async Task A_decoder_error_is_kept_and_shown_in_the_camera_s_status()
    {
        await using var rig = new RuntimeRig(decoders: _ => new Ai.FakeDecoder());
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate")));
        RuntimeRig.MemoryFeed feed = rig.Feeds.Get("gate");
        feed.Write(new FeedItem.Format(new StreamFormat(StreamFormat.H264, 640, 360, new byte[] { 1 }, [new byte[] { 0, 0, 0, 1, 0x67 }])));
        feed.Write(new FeedItem.Unit(new EncodedUnit(1, RuntimeRig.Start, true, false, new byte[] { 1 })));
        feed.Write(new FeedItem.Unit(new EncodedUnit(2, RuntimeRig.Start.AddMilliseconds(100), false, false, ReadOnlyMemory<byte>.Empty)));

        RuntimeRig.Until(() => rig.Runtime.Runner("gate")!.LastDecoderError is not null, "the decoder's error");
        Assert.Contains("unit 2", rig.Runtime.Runner("gate")!.LastDecoderError, StringComparison.Ordinal);
        Assert.Contains("unit 2", rig.Runtime.GetStatus().Cameras.Single().Feed, StringComparison.Ordinal);
        Assert.False(rig.Runtime.Runner("gate")!.Failed);
    }

    private sealed class BrokenDecoder : IDecoder
    {
        public string Path => "fake";

        public long Failures => 0;

        public void Open(StreamFormat format, int analysisWidth)
        {
        }

        public DecodedFrame? Decode(in EncodedUnit unit) => throw new InvalidDataException("A broken decoder.");

        public void Flush()
        {
        }

        public void Dispose()
        {
        }
    }

    /// <summary>A decoder that moves the clock on by 2 s for each unit, as a camera far too costly to decode does.</summary>
    private sealed class SlowDecoder(IDecoder inner, ManualTimeProvider time) : IDecoder
    {
        public string Path => inner.Path;

        public long Failures => inner.Failures;

        public void Open(StreamFormat format, int analysisWidth) => inner.Open(format, analysisWidth);

        public DecodedFrame? Decode(in EncodedUnit unit)
        {
            time.Advance(TimeSpan.FromSeconds(2));
            return inner.Decode(unit);
        }

        public void Flush() => inner.Flush();

        public void Dispose() => inner.Dispose();
    }
}
