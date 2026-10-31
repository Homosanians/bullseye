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
}
