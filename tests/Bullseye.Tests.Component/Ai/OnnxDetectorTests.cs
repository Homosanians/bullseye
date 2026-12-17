using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Inference;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Component.Ai;

/// <summary>
/// Each shipped entry on ONNX Runtime, with its real model file (<c>BULLSEYE_TEST_MODELS</c>). The tests that look at what the
/// model finds use a frame of the owner's person-only clip and are skipped, with the reason, without the clips; the frame is
/// never written anywhere.
/// </summary>
public sealed class OnnxDetectorTests : IDisposable
{
    private const string PersonClip = "person_walks_by_and_walks_away.mp4";

    private readonly string _scratch = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "bullseye-onnx-" + Guid.NewGuid().ToString("N"))).FullName;

    public static TheoryData<string> ShippedModels => DetectorRig.ShippedModels;

    public void Dispose() => Directory.Delete(_scratch, recursive: true);

    [ModelsTheory(needsClips: true)]
    [MemberData(nameof(ShippedModels))]
    public void The_cpu_ep_loads_the_model_and_detects_on_a_frame(string model)
    {
        using IDetector detector = DetectorRig.Load(model, [InferenceRuntimes.Cpu]);

        Assert.Equal("cpu", detector.Device);
        Assert.Equal(model, detector.Model);
        Assert.Equal(DetectorRig.Entry(model).Family, detector.Family);
        Assert.Empty(((IDeviceReport)detector).RefusedDevices);
        IReadOnlyList<Detection> found = detector.Detect(ClipFrame(), 0.1f);
        Detection person = Assert.Single(found, d => d.Label == "person" && d.Score >= 0.5f);
        Assert.All(found, d => Assert.True(d.Box.X1 >= 0 && d.Box.Y1 >= 0 && d.Box.X2 <= 1 && d.Box.Y2 <= 1 && d.Box.X2 > d.Box.X1 && d.Box.Y2 > d.Box.Y1));
        Assert.InRange(person.Box.Height, 0.05f, 0.9f);
    }

    [ModelsTheory]
    [MemberData(nameof(ShippedModels))]
    public void Without_the_openvino_plugin_the_detector_runs_on_the_cpu_and_says_so(string model)
    {
        var log = new ListLogger();
        var family = new OnnxDetectorFamily(new DetectorOptions { OpenVinoLibrary = null }, log);

        // The whole provider order, in an image with no OpenVINO (the default CPU-only image, or arm64).
        using (IDetector detector = DetectorRig.Load(model, family))
        {
            Assert.Equal("cpu", detector.Device);
            IReadOnlyList<string> refused = ((IDeviceReport)detector).RefusedDevices;
            Assert.Equal(2, refused.Count);
            Assert.StartsWith("openvino-gpu: ", refused[0], StringComparison.Ordinal);
            Assert.StartsWith("openvino-cpu: ", refused[1], StringComparison.Ordinal);
            Assert.All(refused, reason => Assert.Contains("OpenVINO plugin library", reason, StringComparison.Ordinal));
        }

        Assert.Equal(3, log.Lines.Count(line => line.Level == LogLevel.Warning));
        Assert.Contains(log.Lines, line => line.Level == LogLevel.Warning && line.Message.Contains("runs on cpu", StringComparison.Ordinal));

        // Loaded again after an idle unload: the same fallback is said once per process, then only at Debug.
        using (IDetector again = DetectorRig.Load(model, family))
        {
            Assert.Equal(2, ((IDeviceReport)again).RefusedDevices.Count);
        }

        Assert.Equal(3, log.Lines.Count(line => line.Level == LogLevel.Warning));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("no-such-dir/libonnxruntime_providers_cuda.so")]
    public void Without_the_cuda_provider_library_the_cuda_device_is_refused_naming_the_image_that_has_it(string? library)
    {
        IInferenceRuntime cuda = InferenceRuntimes.For(InferenceRuntimes.Cuda, new DetectorOptions { CudaLibrary = library })!;
        using var session = new Microsoft.ML.OnnxRuntime.SessionOptions();

        var refused = Assert.Throws<InferenceRuntimeUnavailableException>(() => cuda.Configure(session, DetectorRig.ShippedEntries[0]));

        Assert.Equal("This image has no CUDA runtime; the -cuda image has it.", refused.Message);
    }

    [ModelsTheory]
    [MemberData(nameof(ShippedModels))]
    public void The_cuda_order_without_the_cuda_provider_runs_on_the_cpu_and_says_why(string model)
    {
        var log = new ListLogger();
        var family = new OnnxDetectorFamily(new DetectorOptions { DeviceOrder = [InferenceRuntimes.Cuda, InferenceRuntimes.Cpu], CudaLibrary = null }, log);

        // The cuda image's order where the provider is not there: the AI host still detects, on the CPU, and the reason is reported.
        using IDetector detector = DetectorRig.Load(model, family);

        Assert.Equal("cpu", detector.Device);
        Assert.Equal(["cuda: This image has no CUDA runtime; the -cuda image has it."], ((IDeviceReport)detector).RefusedDevices);
        Assert.Contains(log.Lines, line => line.Level == LogLevel.Warning && line.Message.Contains("runs on cpu", StringComparison.Ordinal));
    }

    [ModelsTheory(needsClips: true)]
    [MemberData(nameof(ShippedModels))]
    public void Two_runs_on_one_frame_give_the_same_boxes(string model)
    {
        using IDetector detector = DetectorRig.Load(model, [InferenceRuntimes.Cpu]);
        DecodedFrame frame = ClipFrame();

        IReadOnlyList<Detection> first = [.. detector.Detect(frame, 0.1f)];
        IReadOnlyList<Detection> second = [.. detector.Detect(frame, 0.1f)];

        Assert.NotEmpty(first);
        Assert.Equal(first, second);
    }

    [ModelsTheory(needsOpenVino: true, needsClips: true)]
    [MemberData(nameof(ShippedModels))]
    public void Ort_cpu_and_openvino_cpu_give_the_same_detections_through_one_decoder(string model)
    {
        // The runtime seam: two runtimes, the same tensors, one decoder.
        DecodedFrame frame = ClipFrame();
        using IDetector cpu = DetectorRig.Load(model, [InferenceRuntimes.Cpu]);
        using IDetector openVino = DetectorRig.Load(model, [InferenceRuntimes.OpenVinoCpu], openVino: DetectorRig.OpenVinoLibrary);

        Assert.Equal("openvino-cpu", openVino.Device);
        IReadOnlyList<Detection> expected = [.. cpu.Detect(frame, 0.3f).OrderByDescending(d => d.Score)];
        IReadOnlyList<Detection> actual = [.. openVino.Detect(frame, 0.3f).OrderByDescending(d => d.Score)];
        Assert.NotEmpty(expected);
        Assert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Label, actual[i].Label);
            Assert.Equal(expected[i].Score, actual[i].Score, 0.02f);
            Assert.True(Box.IoU(expected[i].Box, actual[i].Box) > 0.95f);
        }
    }

    [ModelsTheory(needsOpenVino: true)]
    [MemberData(nameof(ShippedModels))]
    public void An_openvino_cache_that_cannot_be_made_refuses_openvino_and_runs_on_the_cpu(string model)
    {
        // A file where the cache folder should be: the folder cannot be made.
        string blocked = Path.Combine(_scratch, "ov-cache");
        File.WriteAllText(blocked, "not a folder");
        var family = new OnnxDetectorFamily(
            new DetectorOptions { DeviceOrder = [InferenceRuntimes.OpenVinoCpu, InferenceRuntimes.Cpu], OpenVinoLibrary = DetectorRig.OpenVinoLibrary, CacheDirectory = blocked },
            NullLogger.Instance);

        using IDetector detector = DetectorRig.Load(model, family);

        Assert.Equal("cpu", detector.Device);
        Assert.Contains("cache", Assert.Single(((IDeviceReport)detector).RefusedDevices), StringComparison.Ordinal);
    }

    [ModelsFact(needsClips: true)]
    public void The_default_runs_a_sixteen_by_nine_frame_at_640_by_384_and_finds_the_person_where_640_by_640_does()
    {
        // The same file both ways: its input is dynamic, so the entry without a stride is today's 640 x 640 letterbox.
        ModelEntry entry = DetectorRig.Entry("yolo26n");
        Assert.Equal(32, entry.Stride);
        DecodedFrame frame = ClipFrame();
        Assert.Equal((640, 384), Letterbox.InputFor(frame.Width, frame.Height, entry.InputWidth, entry.InputHeight, entry.Stride));
        var family = new OnnxDetectorFamily(new DetectorOptions { DeviceOrder = [InferenceRuntimes.Cpu] }, NullLogger.Instance);
        using IDetector rect = family.Create(entry, DetectorRig.ModelsDirectory!, CancellationToken.None);
        using IDetector square = family.Create(entry with { Stride = 0 }, DetectorRig.ModelsDirectory!, CancellationToken.None);

        Detection expected = Assert.Single(square.Detect(frame, 0.1f), d => d.Label == "person" && d.Score >= 0.5f);
        Detection actual = Assert.Single(rect.Detect(frame, 0.1f), d => d.Label == "person" && d.Score >= 0.5f);

        Assert.True(Box.IoU(expected.Box, actual.Box) > 0.9f, $"{expected.Box} against {actual.Box}");
        Assert.Equal(expected.Score, actual.Score, 0.1f);

        // A frame of another size between two of this one: each size keeps its own input, and the first gives the same again.
        var portrait = new DecodedFrame(frame.At, 360, 640, new byte[360 * 640 * 3], frame.Grey);
        _ = rect.Detect(portrait, 0.1f);

        // 704 x 576 runs at 640 x 544, a square frame at 640 x 640; more sizes than are kept drop the oldest and still run.
        Assert.Equal((640, 544), Letterbox.InputFor(704, 576, entry.InputWidth, entry.InputHeight, entry.Stride));
        Assert.All(rect.Detect(new DecodedFrame(frame.At, 704, 576, new byte[704 * 576 * 3], frame.Grey), 0.1f), d => Assert.InRange(d.Box.Y2, 0f, 1f));
        _ = rect.Detect(new DecodedFrame(frame.At, 640, 640, new byte[640 * 640 * 3], frame.Grey), 0.1f);
        for (int extra = 0; extra < 20; extra++)
        {
            _ = rect.Detect(new DecodedFrame(frame.At, 320 + (extra * 8), 240, new byte[(320 + (extra * 8)) * 240 * 3], frame.Grey), 0.1f);
        }

        Assert.Equal(actual, Assert.Single(rect.Detect(frame, 0.1f), d => d.Label == "person" && d.Score >= 0.5f));
    }

    [ModelsFact]
    public void A_stride_on_a_model_of_one_fixed_input_size_is_refused_at_load()
    {
        ModelEntry fixedSize = DetectorRig.Entry("yolo26s");
        var family = new OnnxDetectorFamily(new DetectorOptions { DeviceOrder = [InferenceRuntimes.Cpu] }, NullLogger.Instance);

        DetectorLoadException refused = Assert.Throws<DetectorLoadException>(() => family.Create(fixedSize with { Stride = 32 }, DetectorRig.ModelsDirectory!, CancellationToken.None));

        Assert.Contains("needs a dynamic height and width", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>The frame at 4 s of the owner's person-only clip: one person, crossing the garden.</summary>
    private static DecodedFrame ClipFrame() => DetectorRig.Frames(Path.Combine(DetectorRig.ClipsDirectory, PersonClip), 5).Skip(20).First();
}
