using Bullseye.Ai.Decode;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Host;
using Bullseye.Contracts.Ai;
using Bullseye.Diagnostics;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>Task 17: the AI host's status says how each camera decodes, what the box decodes in hardware, and its own CPU.</summary>
public class AiStatusFiguresTests
{
    private static readonly string NoRenderNode = Path.Combine(Path.GetTempPath(), "no-such-dri", "renderD128");

    private static readonly Microsoft.Extensions.Logging.ILogger NullLogger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    [Fact]
    public async Task The_status_names_each_camera_s_decode_path()
    {
        RuntimeRig rig = null!;
        rig = new RuntimeRig(decoders: camera => new PathDecoder(new RuntimeRig.SceneDecoder(camera, rig), camera == "gate" ? "vaapi" : "software"));
        await using (rig)
        {
            await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate"), RuntimeRig.Camera("yard"), RuntimeRig.Camera("drive")));

            // gate and yard have opened their decoders; drive has had no format yet.
            rig.PumpUnits("gate", 0, 0.5);
            rig.PumpUnits("yard", 0, 0.5);

            AiStatusReply status = rig.Runtime.GetStatus();
            Assert.Equal("vaapi", status.Cameras.Single(c => c.CameraId == "gate").DecodePath);
            Assert.Equal("software", status.Cameras.Single(c => c.CameraId == "yard").DecodePath);
            Assert.Equal(string.Empty, status.Cameras.Single(c => c.CameraId == "drive").DecodePath);
        }
    }

    [Fact]
    public async Task The_status_follows_a_decoder_that_fell_back_to_software()
    {
        PathDecoder? decoder = null;
        RuntimeRig rig = null!;
        rig = new RuntimeRig(decoders: camera => decoder = new PathDecoder(new RuntimeRig.SceneDecoder(camera, rig), "vaapi"));
        await using (rig)
        {
            await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate")));
            rig.PumpUnits("gate", 0, 0.5);
            Assert.Equal("vaapi", rig.Runtime.GetStatus().Cameras.Single().DecodePath);

            decoder!.Path = "software";
            rig.PumpUnits("gate", 0.5, 1);

            Assert.Equal("software", rig.Runtime.GetStatus().Cameras.Single().DecodePath);
        }
    }

    [Fact]
    public async Task The_status_carries_what_the_codec_probe_found()
    {
        await using var rig = new RuntimeRig(hardwareDecode: HardwareCodecs.Of([new CodecDecode("h264", true), new CodecDecode("h265", true), new CodecDecode("av1", false)]));

        AiStatusReply status = rig.Runtime.GetStatus();

        Assert.Equal(
            [("h264", true), ("h265", true), ("av1", false)],
            status.HardwareDecode.Select(codec => (codec.Codec, codec.Hardware)));
    }

    [Fact]
    public async Task Without_a_probe_the_status_lists_no_codec()
    {
        await using var rig = new RuntimeRig();

        Assert.Empty(rig.Runtime.GetStatus().HardwareDecode);
    }

    [Fact]
    public void The_codec_probe_reports_what_the_driver_decodes()
    {
        // No render node: the driver decodes nothing, and every codec is reported, as software.
        IReadOnlyList<CodecDecode>? found = HardwareCodecProbe.Probe(NoRenderNode, () => true, null);

        Assert.NotNull(found);
        Assert.Equal([new CodecDecode("h264", false), new CodecDecode("h265", false), new CodecDecode("av1", false)], found);
    }

    [Fact]
    public void Without_FFmpeg_the_codec_probe_measures_nothing()
    {
        Assert.Null(HardwareCodecProbe.Probe(NoRenderNode, () => false, null));
    }

    [Fact]
    public void The_probe_samples_are_in_the_assembly()
    {
        string[] names = typeof(HardwareCodecProbe).Assembly.GetManifestResourceNames();

        Assert.All(HardwareCodecProbe.Codecs, codec => Assert.Contains(HardwareCodecProbe.SampleName(codec), names));
    }

    [Fact]
    public async Task A_probe_that_finishes_reports_what_it_found()
    {
        var codecs = new HardwareCodecs();
        Assert.Null(codecs.Found);

        await codecs.Start(() => [new CodecDecode("h264", true)], TimeSpan.FromSeconds(10), TimeProvider.System, NullLogger);

        Assert.Equal([new CodecDecode("h264", true)], codecs.Found);
    }

    [Fact]
    public async Task A_probe_that_throws_leaves_the_codecs_not_reported_and_says_so()
    {
        var logs = new ControlHost.CapturedLogs();
        var codecs = new HardwareCodecs();

        await codecs.Start(() => throw new EntryPointNotFoundException("av_hwdevice_ctx_create"), TimeSpan.FromSeconds(10), TimeProvider.System, logs.CreateLogger("Bullseye.Ai.Host"));

        Assert.Null(codecs.Found);
        ControlHost.CapturedLogs.Line line = Assert.Single(logs.Lines);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, line.Level);
        Assert.Contains("EntryPointNotFoundException", line.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_probe_past_its_bound_is_given_up_and_its_late_answer_not_used()
    {
        var time = new ManualTimeProvider(RuntimeRig.Start);
        var logs = new ControlHost.CapturedLogs();
        using var stuck = new ManualResetEventSlim(false);
        using var finished = new ManualResetEventSlim(false);
        var codecs = new HardwareCodecs();

        Task settled = codecs.Start(
            () =>
            {
                stuck.Wait();
                finished.Set();
                return [new CodecDecode("h264", true)];
            },
            TimeSpan.FromSeconds(10),
            time,
            logs.CreateLogger("Bullseye.Ai.Host"));
        time.Advance(TimeSpan.FromSeconds(10));
        await settled;
        stuck.Set();
        Assert.True(finished.Wait(TimeSpan.FromSeconds(30)));

        Assert.Null(codecs.Found);
        Assert.Contains("did not finish within 10 s", Assert.Single(logs.Lines).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_status_reports_the_process_cpu_once_two_readings_are_apart()
    {
        var time = new ManualTimeProvider(RuntimeRig.Start);
        TimeSpan used = TimeSpan.Zero;
        var cpu = new CpuMeter(time, () => used, () => null, processors: 4);
        await using var rig = new RuntimeRig(time, cpu: cpu);

        AiStatusReply first = rig.Runtime.GetStatus();
        time.Advance(TimeSpan.FromSeconds(10));
        used = TimeSpan.FromSeconds(8);
        AiStatusReply second = rig.Runtime.GetStatus();

        Assert.False(first.HasProcessCpuPercent);
        Assert.True(second.HasProcessCpuPercent);

        // 8 s of CPU over 10 s on 4 CPUs: a fifth of the machine.
        Assert.Equal(20, second.ProcessCpuPercent, 6);
    }

    /// <summary>A decoder that says it runs on <see cref="Path"/>, as the FFmpeg one does after its device opened or fell back.</summary>
    private sealed class PathDecoder(IDecoder inner, string path) : IDecoder
    {
        public string Path { get; set; } = path;

        public long Failures => inner.Failures;

        public void Open(StreamFormat format, int analysisWidth) => inner.Open(format, analysisWidth);

        public DecodedFrame? Decode(in EncodedUnit unit) => inner.Decode(unit);

        public void Flush() => inner.Flush();

        public void Dispose() => inner.Dispose();
    }
}
