using System.Diagnostics.Metrics;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Detection.Decoders;
using Bullseye.Ai.Inference;
using Bullseye.Ai.Testing;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.Ai;

public sealed class DetectorFactoryTests : IDisposable
{
    /// <summary>The colorblob entry as the e2e image registers it (<c>colorblob.models.json</c>).</summary>
    public static readonly ModelEntry ColorBlobEntry = new(
        "colorblob", "1", ColorBlobFamily.FamilyName, null, null, 640, 360, ModelEntry.StretchResize, ModelEntry.Bgr, 1f, null, null, [],
        [new ClassMapping(ColorBlobDetector.Magenta, "magenta", "person", null), new ClassMapping(ColorBlobDetector.Cyan, "cyan", "vehicle", "car")],
        "Bullseye's own test code", null, "None", ["fake"]);

    private readonly string _directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "bullseye-factory-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Each_entry_is_built_by_its_own_family_with_its_own_decoder()
    {
        // The ONNX family holds one decoder per family name, and hands each entry the decoder of its own family.
        var onnx = new OnnxDetectorFamily(new DetectorOptions(), NullLogger.Instance);
        Assert.Equal(["yolox", "yolo", "yolo-e2e", "detr", "detr-post"], onnx.Families);
        foreach (string family in onnx.Families)
        {
            Assert.Equal(family, onnx.DecoderFor(family).Family);
        }

        Assert.Throws<DetectorLoadException>(() => onnx.DecoderFor("colorblob"));

        // The factory sends each entry to the family that serves it.
        var first = new StubFamily("stub-a");
        var second = new StubFamily("stub-b");
        DetectorFactory factory = Factory([first, second], Json(Stub("one", "stub-a")), Json(Stub("two", "stub-b")));

        using IDetector one = factory.Load("one", CancellationToken.None);
        using IDetector two = factory.Load("two", CancellationToken.None);

        Assert.Equal(["one"], first.Built);
        Assert.Equal(["two"], second.Built);
        Assert.Equal("stub-a", one.Family);
        Assert.Equal("stub-b", two.Family);
    }

    [Fact]
    public void Two_registered_families_are_swapped_at_runtime_by_the_setting()
    {
        var stub = new StubFamily("stub");
        DetectorFactory factory = Factory([new ColorBlobFamily(), stub], Json(Stub("stub-model", "stub")));

        // detection.model names the colorblob entry, then the stub's: the old detector is unloaded, the new one loaded.
        IDetector detector = factory.Load("colorblob", CancellationToken.None);
        Assert.Equal("colorblob", detector.Model);
        Assert.Equal("colorblob", detector.Family);
        Assert.Equal("fake", detector.Device);
        Assert.Equal("person", Assert.Single(detector.Detect(WalkerFrames.At(4), 0.1f)).Label);
        detector.Dispose();

        detector = factory.Load("stub-model", CancellationToken.None);
        Assert.Equal("stub-model", detector.Model);
        Assert.Equal("stub", detector.Family);
        Detection found = Assert.Single(detector.Detect(WalkerFrames.At(4), 0.1f));
        Assert.Equal("person", found.Label);
        Assert.Equal(1, stub.Decoder.Calls);
        detector.Dispose();
    }

    [Fact]
    public void A_refused_or_unknown_name_is_refused_with_its_reason()
    {
        DetectorFactory factory = Factory([new ColorBlobFamily()], Json(Stub("orphan", "no-such-family")));

        DetectorLoadException refused = Assert.Throws<DetectorLoadException>(() => factory.Load("orphan", CancellationToken.None));
        Assert.Contains("no-such-family", refused.Message, StringComparison.Ordinal);
        DetectorLoadException unknown = Assert.Throws<DetectorLoadException>(() => factory.Load("nothing", CancellationToken.None));
        Assert.Contains("nothing", unknown.Message, StringComparison.Ordinal);
        Assert.Equal(["colorblob", "orphan"], factory.Known.Select(e => e.Name));
    }

    [Fact]
    public void The_loaded_gauge_follows_the_detector_across_a_switch()
    {
        using var meter = new Meter("test.detector." + Guid.NewGuid().ToString("N"));
        var metrics = new DetectorMetrics(meter);
        using var listener = new MeterListener();
        int loaded = -1;
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter == meter && instrument.Name == "bullseye.ai.model.loaded")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<int>((_, value, _, _) => loaded = value);
        listener.Start();
        var stub = new StubFamily("stub");
        DetectorFactory factory = Factory([new ColorBlobFamily(), stub], metrics, Json(Stub("stub-model", "stub")));

        listener.RecordObservableInstruments();
        Assert.Equal(0, loaded);
        IDetector old = factory.Load("colorblob", CancellationToken.None);
        IDetector next = factory.Load("stub-model", CancellationToken.None);
        old.Dispose();
        listener.RecordObservableInstruments();
        Assert.Equal(1, loaded);
        next.Dispose();
        listener.RecordObservableInstruments();
        Assert.Equal(0, loaded);
    }

    [Fact]
    public void A_detector_opened_for_a_test_leaves_the_cameras_state_alone()
    {
        using var meter = new Meter("test.detector." + Guid.NewGuid().ToString("N"));
        var metrics = new DetectorMetrics(meter);
        using var listener = new MeterListener();
        int loaded = -1;
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter == meter && instrument.Name == "bullseye.ai.model.loaded")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<int>((_, value, _, _) => loaded = value);
        listener.Start();
        DetectorFactory factory = Factory([new ColorBlobFamily()], metrics);
        using IDetector cameras = factory.Load("colorblob", CancellationToken.None);

        IDetector test = factory.Open("colorblob", CancellationToken.None);
        test.Dispose();

        listener.RecordObservableInstruments();
        Assert.Equal(1, loaded);
        Assert.Empty(factory.RefusedDevices);
        Assert.Throws<DetectorLoadException>(() => factory.Open("nothing", CancellationToken.None));
    }

    [Fact]
    public void A_replays_own_model_leaves_the_live_models_refused_devices_and_load_metrics_alone()
    {
        using var meter = new Meter("test.detector." + Guid.NewGuid().ToString("N"));
        var metrics = new DetectorMetrics(meter);
        using var listener = new MeterListener();
        int loaded = -1;
        int loadTimes = 0;
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter == meter && instrument.Name is "bullseye.ai.model.loaded" or "bullseye.ai.model.load_duration")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<int>((_, value, _, _) => loaded = value);
        listener.SetMeasurementEventCallback<double>((_, _, _, _) => loadTimes++);
        listener.Start();
        var refusing = new StubFamily("stub", refused: ["openvino-gpu: no device"]);
        DetectorFactory factory = Factory([new ColorBlobFamily(), refusing], metrics, Json(Stub("stub-model", "stub")));
        using var worker = new Bullseye.Ai.Host.InferenceWorker(factory, metrics, TimeProvider.System, NullLogger.Instance);
        IDetector live = factory.Load("colorblob", CancellationToken.None);
        int liveLoads = loadTimes;

        using IDetector own = worker.LoadOwn("stub-model", CancellationToken.None);

        Assert.Equal("stub-model", own.Model);
        Assert.Empty(factory.RefusedDevices);
        Assert.Equal(liveLoads, loadTimes);

        // With live's model unloaded the gauge reads 0, though the replay's own model is still open.
        live.Dispose();
        listener.RecordObservableInstruments();
        Assert.Equal(0, loaded);
    }

    [Fact]
    public void Two_families_that_claim_one_name_are_refused()
    {
        Assert.Throws<ArgumentException>(() => Factory([new StubFamily("same"), new StubFamily("same")]));
    }

    private DetectorFactory Factory(IReadOnlyList<IDetectorFamily> families, params string[] entries) => Factory(families, null, entries);

    private DetectorFactory Factory(IReadOnlyList<IDetectorFamily> families, DetectorMetrics? metrics, params string[] entries)
    {
        File.WriteAllText(Path.Combine(_directory, ModelRegistry.FileName), $$"""{ "models": [ {{string.Join(",", entries)}} ] }""");
        string user = Directory.CreateDirectory(Path.Combine(_directory, "user")).FullName;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "colorblob.models.json"), Path.Combine(user, ModelRegistry.FileName), overwrite: true);

        // The colorblob entry comes in as a user entry, as the e2e image registers it.
        ModelRegistry registry = ModelRegistry.Load(_directory, user, families, NullLogger.Instance);
        return new DetectorFactory(registry, families, metrics, TimeProvider.System, NullLogger.Instance);
    }

    private static ModelEntry Stub(string name, string family) => ColorBlobEntry with { Name = name, Family = family, Runtimes = ["stub"] };

    private static readonly System.Text.Json.JsonSerializerOptions CamelCase = new() { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };

    private static string Json(ModelEntry entry) => System.Text.Json.JsonSerializer.Serialize(entry, CamelCase);

    /// <summary>A second family for the tests: its detector runs its own decoder on a made-up output with one person in it.</summary>
    private sealed class StubFamily(string family, IReadOnlyList<string>? refused = null) : IDetectorFamily
    {
        public List<string> Built { get; } = [];

        public StubDecoder Decoder { get; } = new(family);

        public IReadOnlyList<string> Families { get; } = [family];

        public bool UsesModelFile => false;

        public IDetector Create(ModelEntry entry, string modelsDirectory, CancellationToken cancellation)
        {
            Built.Add(entry.Name);
            return new StubDetector(entry, Decoder, refused ?? []);
        }
    }

    private sealed class StubDecoder(string family) : IOutputDecoder
    {
        public int Calls { get; private set; }

        public string Family => family;

        public void Decode(IReadOnlyList<OutputTensor> outputs, ModelEntry entry, float floor, List<RawDetection> into)
        {
            Calls++;
            into.Add(new RawDetection(outputs[0].Values.Span[0], 10, 50, 100, 0.8f, ColorBlobDetector.Magenta));
        }
    }

    private sealed class StubDetector(ModelEntry entry, IOutputDecoder decoder, IReadOnlyList<string> refused) : IDetector, IDeviceReport
    {
        public IReadOnlyList<string> RefusedDevices => refused;

        private static readonly float[] Output = [10f];

        public string Model => entry.Name;

        public string ModelVersion => entry.Version;

        public string Family => decoder.Family;

        public string Device => "stub";

        public int InputWidth => entry.InputWidth;

        public int InputHeight => entry.InputHeight;

        public IReadOnlyList<Detection> Detect(DecodedFrame frame, float floor)
        {
            var raw = new List<RawDetection>();
            decoder.Decode([new OutputTensor("out", DecoderFixture.Dims(1, 1), Output)], entry, floor, raw);
            var found = new List<Detection>();
            new LabelMap(entry.Classes).MapInto(raw, Letterbox.For(frame.Width, frame.Height, entry.InputWidth, entry.InputHeight, entry.Resize), found);
            return found;
        }

        public void Dispose()
        {
        }
    }
}
