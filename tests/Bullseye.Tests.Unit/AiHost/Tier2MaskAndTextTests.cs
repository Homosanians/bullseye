using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Paths;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Host;
using Bullseye.Ai.Host.Tier2;
using Bullseye.Ai.Testing;
using Bullseye.Contracts.Ai;
using Bullseye.Tests.Unit.Ai;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Google.Protobuf;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>1g Task 3: privacy masks before any family runs (D17), scene jobs (D7) and the text rpc (D11).</summary>
public sealed class Tier2MaskAndTextTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 8, 10, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _time = new(T0.AddHours(1));
    private readonly Tier2ExecutorTests.FakeRecording _recording = new();
    private readonly FakeTier2Family _plates = new("plates");
    private readonly FakeTextFamily _text = new("smart_search", "fake-text");
    private readonly Tier2ModelPool _pool;
    private readonly Tier2Executor _executor;

    /// <summary>The pixels the family was handed: the frame's size, a copy of its BGR and grey planes, its cut-out and its target.</summary>
    private readonly List<(int Width, int Height, byte[] Bgr, int GreyWidth, byte[] Grey, CutOutArea Area, PixelRect? Target)> _seen = [];

    private AnalysisConfiguration _configuration = new()
    {
        HwDecode = "software",
        Cameras = { new CameraAnalysis { CameraId = "gate", Modules = { "plates", "smart_search" } } },
    };

    public Tier2MaskAndTextTests()
    {
        _plates.OnRun = frame =>
        {
            lock (_seen)
            {
                _seen.Add((frame.Frame.Width, frame.Frame.Height, frame.Frame.Bgr.ToArray(), frame.Frame.Grey.Width, frame.Frame.Grey.Pixels.ToArray(), frame.Area, frame.Target));
            }
        };
        _pool = new Tier2ModelPool([_plates], new Tier2Limits(), _time, NullLogger.Instance, residentBytes: () => 0, textFamilies: [_text]);
        _executor = new Tier2Executor(_pool, _recording, _ => new FakeDecoder(), new Tier2ExecutorTests.FakeJpeg(), () => _configuration, new Tier2Limits(), _time, NullLogger.Instance);
    }

    public void Dispose() => _pool.Dispose();

    [Fact]
    public async Task A_masked_area_is_black_before_any_family_sees_the_frame()
    {
        // The top-left quarter of the picture is masked; the track stands in the middle, clear of it.
        Tier2Job job = Job(moments: [1000]);
        job.PrivacyMasks.Add(Polygon(0f, 0f, 0.25f, 0f, 0.25f, 0.25f, 0f, 0.25f));
        job.MaskRevision = "rev-1";

        Tier2Reply reply = await _executor.RunAsync(job, default);

        Assert.Equal(Tier2States.Done, reply.State);
        var seen = Assert.Single(_seen);

        // The fake decoder fills a frame with its unit's number: 1.0 s is unit 10.
        Assert.Equal(0, Bgr(seen, 10, 10));
        Assert.Equal(0, Bgr(seen, 479, 269));
        Assert.Equal(10, Bgr(seen, 481, 271));
        Assert.Equal(10, Bgr(seen, 1900, 1000));
        Assert.Equal(0, seen.Grey[(5 * seen.GreyWidth) + 5]);
        Assert.Equal(10, seen.Grey[(80 * seen.GreyWidth) + 150]);
    }

    [Fact]
    public async Task Where_the_aspects_differ_both_readings_of_a_mask_are_black()
    {
        // A 4:3 sub stream on a 16:9 main: the sub may be the whole field squeezed or its centred crop, so the mask is laid both ways.
        Tier2Job job = Job(moments: [1000]);
        job.SubWidth = 640;
        job.SubHeight = 480;
        job.PrivacyMasks.Add(Polygon(0f, 0f, 0.25f, 0f, 0.25f, 1f, 0f, 1f));

        await _executor.RunAsync(job, default);

        var seen = Assert.Single(_seen);

        // Read as the crop, the mask's 0 to 0.25 is 0.125 to 0.3125 of the main picture: 240 to 600 px.
        Assert.Equal(0, Bgr(seen, 100, 500));
        Assert.Equal(0, Bgr(seen, 590, 500));
        Assert.Equal(10, Bgr(seen, 610, 500));
    }

    [Fact]
    public async Task A_track_half_under_masks_at_every_moment_is_skipped_and_counted()
    {
        // The left half of the picture is masked; the track's box (0.4 to 0.6) is half under it at both moments.
        Tier2Job job = Job(moments: [1000, 2000]);
        job.PrivacyMasks.Add(Polygon(0f, 0f, 0.5f, 0f, 0.5f, 1f, 0f, 1f));

        Tier2Reply reply = await _executor.RunAsync(job, default);

        Assert.Equal(Tier2States.Done, reply.State);
        Assert.Equal(Tier2Reasons.SkippedMasked, reply.Reason);
        Assert.Empty(reply.Enrichments);
        Assert.Equal(0, _plates.Loads);
        Assert.Equal(0, _plates.Runs);
        Assert.Empty(_recording.Windows);
        Assert.Equal(1, _pool.SkippedMaskedOf("plates"));
        Assert.Equal(1, _pool.Status().Single(m => m.Module == "plates").JobsDoneTotal);
    }

    [Fact]
    public async Task A_track_clear_of_the_masks_at_one_moment_is_run_on_masked_frames()
    {
        // Under the mask at 1 s, clear of it at 2 s: the job runs, and every frame is masked.
        Tier2Job job = Job(moments: [1000, 2000]);
        job.BoxPath = ByteString.CopyFrom(PathCodec.WriteBoxes([(1000, new Box(0.1f, 0.4f, 0.3f, 0.6f)), (2000, new Box(0.7f, 0.4f, 0.9f, 0.6f))]));
        job.PrivacyMasks.Add(Polygon(0f, 0f, 0.5f, 0f, 0.5f, 1f, 0f, 1f));

        Tier2Reply reply = await _executor.RunAsync(job, default);

        Assert.Equal(Tier2States.Done, reply.State);
        Assert.Equal(string.Empty, reply.Reason);
        Assert.Equal(2, _seen.Count);
        Assert.All(_seen, seen => Assert.Equal(0, Bgr(seen, 900, 500)));
        Assert.Equal(0, _pool.SkippedMaskedOf("plates"));
    }

    [Fact]
    public async Task Every_answer_names_the_mask_revision_its_job_ran_with()
    {
        // 1g Task 11: the control host stores what the job was masked with, not what the camera has when the answer comes back.
        Tier2Job run = Job(moments: [1000]);
        run.MaskRevision = "rev-2";
        run.JobId = "job-2";
        Tier2Job skipped = Job(moments: [1000, 2000]);
        skipped.PrivacyMasks.Add(Polygon(0f, 0f, 0.5f, 0f, 0.5f, 1f, 0f, 1f));
        skipped.MaskRevision = "rev-3";
        skipped.JobId = "job-3";
        Tier2Job refused = Job(moments: [1000]);
        refused.Module = "nothing_known";
        refused.MaskRevision = "rev-4";
        refused.JobId = "job-4";

        Assert.Equal("rev-2", (await _executor.RunAsync(run, default)).MaskRevision);
        Tier2Reply masked = await _executor.RunAsync(skipped, default);
        Assert.Equal((Tier2Reasons.SkippedMasked, "rev-3"), (masked.Reason, masked.MaskRevision));
        Tier2Reply refusal = await _executor.RunAsync(refused, default);
        Assert.Equal((Tier2States.Refused, "rev-4"), (refusal.State, refusal.MaskRevision));
        Assert.Equal(string.Empty, (await _executor.RunAsync(Job(moments: [1000]), default)).MaskRevision);
    }

    [Fact]
    public async Task An_older_control_host_without_masks_still_runs_jobs()
    {
        Tier2Reply reply = await _executor.RunAsync(Job(moments: [1000]), default);

        Assert.Equal(Tier2States.Done, reply.State);
        Assert.Single(reply.Enrichments);
        var seen = Assert.Single(_seen);
        Assert.Equal(10, Bgr(seen, 10, 10));
        Assert.Equal(10, Bgr(seen, 960, 540));
    }

    [Fact]
    public async Task A_scene_job_reads_one_moment_and_the_whole_frame()
    {
        // A scene (D7): no object, no path, one moment; even on a camera whose offset is unmeasured, one frame is run.
        Tier2Job job = Job(moments: [1000]);
        job.ObjectId = string.Empty;
        job.BoxPath = ByteString.Empty;
        job.WidenMs = 500;

        Tier2Reply reply = await _executor.RunAsync(job, default);

        Assert.Equal(Tier2States.Done, reply.State);
        var seen = Assert.Single(_seen);
        Assert.Equal(new PixelRect(0, 0, 1920, 1080), seen.Area.Source);
        Assert.Equal(384f / 1920, seen.Area.Scale);
        Assert.Null(seen.Target);
        Assert.Single(_recording.Windows);
    }

    [Fact]
    public async Task A_job_whose_object_is_gone_keeps_the_square_cut_out()
    {
        // A plates job with no path (its object gone) is not a scene: the centred square stays, capped by the family.
        Tier2Job job = Job(moments: [1000]);
        job.BoxPath = ByteString.Empty;

        await _executor.RunAsync(job, default);

        var seen = Assert.Single(_seen);
        Assert.Equal(seen.Area.Source.Width, seen.Area.Source.Height);
        Assert.Equal(800, seen.Area.Source.Width);
    }

    [Fact]
    public async Task EmbedText_refuses_while_the_module_is_off()
    {
        _configuration = new AnalysisConfiguration { HwDecode = "software", Cameras = { new CameraAnalysis { CameraId = "gate", Modules = { "plates" } } } };

        TextEmbedReply off = await _executor.EmbedTextAsync(new TextEmbedRequest { Text = "a man in a red jacket", Model = "fake-text" }, default);
        TextEmbedReply unknown = await _executor.EmbedTextAsync(new TextEmbedRequest { Text = "a man in a red jacket", Model = "other" }, default);
        TextEmbedReply empty = await _executor.EmbedTextAsync(new TextEmbedRequest { Text = " ", Model = "fake-text" }, default);

        Assert.Equal(Tier2Reasons.ModuleOff, off.Refused);
        Assert.Empty(off.Vector);
        Assert.Equal(Tier2Reasons.NoModel, unknown.Refused);
        Assert.Equal(Tier2Reasons.Invalid, empty.Refused);
        Assert.Equal(0, _text.Loads);
    }

    [Fact]
    public async Task EmbedText_loads_the_text_model_once_and_unloads_it_after_idle()
    {
        TextEmbedReply first = await _executor.EmbedTextAsync(new TextEmbedRequest { Text = "a red car", Model = "fake-text" }, default);
        TextEmbedReply second = await _executor.EmbedTextAsync(new TextEmbedRequest { Text = "красная машина", Model = "fake-text" }, default);

        Assert.Equal(string.Empty, first.Refused);
        Assert.Equal("fake-text", first.Model);
        Assert.Equal("1", first.ModelVersion);
        Assert.Equal(1.0, Math.Sqrt(first.Vector.Sum(v => (double)v * v)), 4);
        Assert.NotEqual(first.Vector, second.Vector);
        Assert.Equal(1, _text.Loads);

        // A text model is not a module of its own: the worker's modules and their job counts stay as they were.
        Assert.Equal(["plates"], _pool.Modules);
        Assert.Equal(0, _pool.Status().Single().JobsDoneTotal);

        _time.Advance(TimeSpan.FromSeconds(119));
        Assert.Equal(0, _text.Unloads);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, _text.Unloads);

        await _executor.EmbedTextAsync(new TextEmbedRequest { Text = "a red car", Model = "fake-text" }, default);
        Assert.Equal(2, _text.Loads);
    }

    [Fact]
    public async Task EmbedText_of_a_model_that_fails_is_refused_and_loaded_afresh()
    {
        _text.Throws = new InvalidOperationException("broken");

        TextEmbedReply failed = await _executor.EmbedTextAsync(new TextEmbedRequest { Text = "a red car", Model = "fake-text" }, default);

        Assert.Equal(Tier2Reasons.Unavailable, failed.Refused);
        Assert.Equal(1, _text.Unloads);

        _text.Throws = null;
        TextEmbedReply again = await _executor.EmbedTextAsync(new TextEmbedRequest { Text = "a red car", Model = "fake-text" }, default);
        Assert.Equal(string.Empty, again.Refused);
        Assert.Equal(2, _text.Loads);
    }

    [Fact]
    public async Task Without_an_executor_a_sentence_is_refused_unavailable()
    {
        using var directory = new TempDirectory();
        using var queue = new ResultQueue();
        var service = new AiHostService(directory.Path, queue, "0000000000010123456789abcdef0123", NullLogger.Instance);

        TextEmbedReply reply = await service.EmbedText(new TextEmbedRequest { Text = "a red car", Model = "fake-text" }, new AiHostServiceTests.FakeCallContext());

        Assert.Equal(Tier2Reasons.Unavailable, reply.Refused);
    }

    private static byte Bgr((int Width, int Height, byte[] Bgr, int GreyWidth, byte[] Grey, CutOutArea Area, PixelRect? Target) seen, int x, int y) =>
        seen.Bgr[(((y * seen.Width) + x) * 3) + 1];

    private static MaskPolygon Polygon(params float[] xy)
    {
        var polygon = new MaskPolygon();
        polygon.Xy.AddRange(xy);
        return polygon;
    }

    private static Tier2Job Job(long[] moments)
    {
        var job = new Tier2Job
        {
            JobId = "job-1",
            Module = "plates",
            CameraId = "gate",
            ObjectId = "obj-1",
            Klass = "detection",
            FromUnixMs = T0.AddSeconds(1).ToUnixTimeMilliseconds(),
            ToUnixMs = T0.AddSeconds(3).ToUnixTimeMilliseconds(),
            SubWidth = 640,
            SubHeight = 360,
            PathStartUnixMs = T0.ToUnixTimeMilliseconds(),
            BoxPath = ByteString.CopyFrom(PathCodec.WriteBoxes([(0, new Box(0.4f, 0.4f, 0.6f, 0.6f))])),
        };
        job.MomentsUnixMs.AddRange(moments.Select(ms => T0.AddMilliseconds(ms).ToUnixTimeMilliseconds()));
        return job;
    }
}
