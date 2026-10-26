using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Inference;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Component.Ai;

/// <summary>
/// Each shipped entry on ONNX Runtime, with its real model file (<c>BULLSEYE_TEST_MODELS</c>; skipped without it). The frame is
/// one of the owner's person-only clip when the clips are on this machine; it is never written anywhere.
/// </summary>
public class OnnxDetectorTests
{
    private const string PersonClip = "person_walks_by_and_walks_away.mp4";

    public static TheoryData<string> ShippedModels => DetectorRig.ShippedModels;

    [ModelsTheory]
    [MemberData(nameof(ShippedModels))]
    public void The_cpu_ep_loads_the_model_and_detects_on_a_frame(string model)
    {
        using IDetector detector = DetectorRig.Load(model, [InferenceRuntimes.Cpu]);

        Assert.Equal("cpu", detector.Device);
        Assert.Equal(model, detector.Model);
        Assert.Equal(DetectorRig.Entry(model).Family, detector.Family);
        Assert.Empty(((IDeviceReport)detector).RefusedDevices);
        if (ClipFrame() is not { } frame)
        {
            // Without the clips, the model still has to run on a frame, but there is nothing to find.
            Assert.NotNull(detector.Detect(Blank(), 0.1f));
            return;
        }

        IReadOnlyList<Detection> found = detector.Detect(frame, 0.1f);
        Detection person = Assert.Single(found, d => d.Label == "person" && d.Score >= 0.5f);
        Assert.All(found, d => Assert.True(d.Box.X1 >= 0 && d.Box.Y1 >= 0 && d.Box.X2 <= 1 && d.Box.Y2 <= 1 && d.Box.X2 > d.Box.X1 && d.Box.Y2 > d.Box.Y1));
        Assert.InRange(person.Box.Height, 0.05f, 0.9f);
    }

    [ModelsTheory]
    [MemberData(nameof(ShippedModels))]
    public void Without_the_openvino_plugin_the_detector_runs_on_the_cpu_and_says_so(string model)
    {
        var log = new ListLogger();

        // D1's whole order, in an image with no OpenVINO (the default CPU-only image, or arm64).
        using IDetector detector = DetectorRig.Load(model, DetectorOptions.DefaultDeviceOrder, log, openVino: null);

        Assert.Equal("cpu", detector.Device);
        IReadOnlyList<string> refused = ((IDeviceReport)detector).RefusedDevices;
        Assert.Equal(2, refused.Count);
        Assert.StartsWith("openvino-gpu: ", refused[0], StringComparison.Ordinal);
        Assert.StartsWith("openvino-cpu: ", refused[1], StringComparison.Ordinal);
        Assert.All(refused, reason => Assert.Contains("OpenVINO plugin library", reason, StringComparison.Ordinal));
        Assert.Equal(3, log.Lines.Count(line => line.Level == LogLevel.Warning));
        Assert.Contains(log.Lines, line => line.Level == LogLevel.Warning && line.Message.Contains("runs on cpu", StringComparison.Ordinal));
    }

    [ModelsTheory]
    [MemberData(nameof(ShippedModels))]
    public void Two_runs_on_one_frame_give_the_same_boxes(string model)
    {
        using IDetector detector = DetectorRig.Load(model, [InferenceRuntimes.Cpu]);
        DecodedFrame frame = ClipFrame() ?? Blank();

        IReadOnlyList<Detection> first = [.. detector.Detect(frame, 0.1f)];
        IReadOnlyList<Detection> second = [.. detector.Detect(frame, 0.1f)];

        Assert.Equal(first, second);
    }

    [ModelsTheory(needsOpenVino: true)]
    [MemberData(nameof(ShippedModels))]
    public void Ort_cpu_and_openvino_cpu_give_the_same_detections_through_one_decoder(string model)
    {
        // The  seam: two runtimes, the same tensors, one decoder.
        DecodedFrame frame = ClipFrame() ?? Blank();
        using IDetector cpu = DetectorRig.Load(model, [InferenceRuntimes.Cpu]);
        using IDetector openVino = DetectorRig.Load(model, [InferenceRuntimes.OpenVinoCpu], openVino: DetectorRig.OpenVinoLibrary);

        Assert.Equal("openvino-cpu", openVino.Device);
        IReadOnlyList<Detection> expected = [.. cpu.Detect(frame, 0.3f).OrderByDescending(d => d.Score)];
        IReadOnlyList<Detection> actual = [.. openVino.Detect(frame, 0.3f).OrderByDescending(d => d.Score)];
        Assert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Label, actual[i].Label);
            Assert.Equal(expected[i].Score, actual[i].Score, 0.02f);
            Assert.True(Box.IoU(expected[i].Box, actual[i].Box) > 0.95f);
        }
    }

    /// <summary>The frame at 4 s of the owner's person-only clip (one person, crossing the garden), or null without the clips.</summary>
    private static DecodedFrame? ClipFrame()
    {
        string clip = Path.Combine(DetectorRig.ClipsDirectory, PersonClip);
        return File.Exists(clip) && DetectorRig.Ffmpeg is not null ? DetectorRig.Frames(clip, 5).Skip(20).First() : null;
    }

    private static DecodedFrame Blank()
    {
        byte[] bgr = new byte[640 * 360 * 3];
        Array.Fill(bgr, (byte)90);
        return new DecodedFrame(DateTimeOffset.UnixEpoch, 640, 360, bgr, default);
    }
}
