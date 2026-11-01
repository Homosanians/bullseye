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
        await using var rig = new RuntimeRig(hardwareDecode: [new CodecDecode("h264", true), new CodecDecode("h265", true), new CodecDecode("av1", false)]);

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
        // No render node here: the driver decodes nothing, and every codec is reported, as software.
        IReadOnlyList<CodecDecode>? found = HardwareCodecProbe.Probe(Path.Combine(Path.GetTempPath(), "no-such-dri", "renderD128"));

        Assert.NotNull(found);
        Assert.Equal([new CodecDecode("h264", false), new CodecDecode("h265", false), new CodecDecode("av1", false)], found);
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
