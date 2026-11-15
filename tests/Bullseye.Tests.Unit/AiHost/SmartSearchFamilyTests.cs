using System.Text.Json;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Paths;
using Bullseye.Ai.Domain.SmartSearch;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Host;
using Bullseye.Ai.Host.Tier2;
using Bullseye.Ai.Inference.SmartSearch;
using Bullseye.Ai.Testing;
using Bullseye.Contracts.Ai;
using Bullseye.Tests.Unit.Ai;
using Bullseye.Tests.Unit.Media;
using Google.Protobuf;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>1g Task 4: the smart search family, its per-crop vectors and best-crop attributes (D3), zero-shot colours (D6) and its towers.</summary>
public sealed class SmartSearchFamilyTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 8, 10, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _time = new(T0.AddHours(1));
    private readonly Tier2ExecutorTests.FakeRecording _recording = new();
    private readonly FakeSmartSearchFamily _family = new();
    private readonly Tier2ModelPool _pool;
    private readonly Tier2Executor _executor;

    public SmartSearchFamilyTests()
    {
        var configuration = new AnalysisConfiguration
        {
            HwDecode = "software",
            Cameras = { new CameraAnalysis { CameraId = "gate", Modules = { "smart_search" } } },
        };
        _pool = new Tier2ModelPool([_family], new Tier2Limits(), _time, NullLogger.Instance, residentBytes: () => 0);
        _executor = new Tier2Executor(_pool, _recording, _ => new FakeDecoder(), new Tier2ExecutorTests.FakeJpeg(), () => configuration, new Tier2Limits(), _time, NullLogger.Instance);
    }

    public void Dispose() => _pool.Dispose();

    [Fact]
    public async Task Vectors_are_unit_length_and_carry_model_and_version()
    {
        Tier2Reply reply = await _executor.RunAsync(Job("person", moments: [1000, 2000]), default);

        Assert.Equal(Tier2States.Done, reply.State);
        Enrichment[] images = [.. reply.Enrichments.Where(e => e.Kind == SmartSearchModule.ImageKind)];
        Assert.Equal(2, images.Length);
        Assert.All(images, image =>
        {
            Assert.Equal(4, image.Vector.Count);
            Assert.Equal(1.0, Math.Sqrt(image.Vector.Sum(v => (double)v * v)), 5);
            Assert.Equal("fake-embed", image.VectorModel);
            Assert.Equal("1", image.VectorModelVersion);
            Assert.Equal("fake-embed", image.Model);
        });

        // Each crop keeps its own moment; an attribute carries no vector.
        Assert.Equal(2, images.Select(image => image.AtUnixMs).Distinct().Count());
        Assert.All(reply.Enrichments.Where(e => e.Kind == SmartSearchModule.AttributeKind), attribute => Assert.Empty(attribute.Vector));
        Assert.Contains(reply.Figures, figure => figure.Id == "object_jobs" && figure.Value == 1);
    }

    [Fact]
    public void Each_of_the_best_k_crops_gets_its_own_vector_and_none_is_averaged()
    {
        // Four crops, the largest three kept, each with the vector it was found with.
        Tier2Finding[] found =
        [
            Crop([1f, 0f, 0f, 0f], new PixelRect(0, 0, 10, 10)),
            Crop([0f, 1f, 0f, 0f], new PixelRect(0, 0, 40, 40)),
            Crop([0f, 0f, 1f, 0f], new PixelRect(0, 0, 30, 30)),
            Crop([0f, 0f, 0f, 1f], new PixelRect(0, 0, 20, 20)),
        ];

        Tier2Conclusion[] images = [.. TrackVector.Conclude(found).Where(c => c.Kind == SmartSearchModule.ImageKind)];

        Assert.Equal([1, 2, 3], images.Select(c => c.Finding));
        Assert.All(images, image => Assert.Equal(found[image.Finding].Vector, image.Vector));
    }

    [Fact]
    public void An_attribute_seen_on_one_crop_only_keeps_that_crops_probability()
    {
        Tier2Finding[] found =
        [
            Crop([1f, 0f, 0f, 0f], new PixelRect(0, 0, 40, 80), Upper(("red", 0.9), ("blue", 0.1))),
            Crop([0f, 1f, 0f, 0f], new PixelRect(0, 0, 40, 80), Upper(("red", 0.05), ("blue", 0.95))),
        ];

        Dictionary<string, Tier2Conclusion> attributes = Attributes(TrackVector.Conclude(found));

        Assert.Equal(0.9, attributes["upper_color:red"].Confidence, 6);
        Assert.Equal(0, attributes["upper_color:red"].Finding);
        Assert.Equal(0.95, attributes["upper_color:blue"].Confidence, 6);
        Assert.Equal(1, attributes["upper_color:blue"].Finding);
    }

    [Fact]
    public void Zero_shot_attributes_pick_red_for_a_red_synthetic_crop()
    {
        // A grey frame with a person-sized red box (BGR 30, 30, 220) on it.
        DecodedFrame frame = Frame(64, 64, (x, y) => x is >= 16 and < 40 && y is >= 8 and < 56 ? ((byte)30, (byte)30, (byte)220) : ((byte)128, (byte)128, (byte)128));
        var box = new PixelRect(16, 8, 24, 48);
        using ITier2Models models = _family.Load(default);

        IReadOnlyList<Tier2Finding> found = models.Run(new Tier2Frame(frame, new CutOutArea(box, 1f), T0) { Target = box, Label = "person" }, default);
        Dictionary<string, Tier2Conclusion> attributes = Attributes(models.Conclude(found));

        string best = attributes.Values.Where(c => Value(c).Attribute == "upper_color").MaxBy(c => c.Confidence) is { } top ? Value(top).Value : "none";
        Assert.Equal("red", best);

        // A person's colours only: the vehicle's attribute is not asked of a person.
        Assert.DoesNotContain(attributes.Keys, key => key.StartsWith("color:", StringComparison.Ordinal));
    }

    [Fact]
    public void Attributes_below_the_floor_are_not_answered()
    {
        Tier2Finding[] found = [Crop([1f, 0f, 0f, 0f], new PixelRect(0, 0, 40, 80), Upper(("red", 0.5), ("blue", 0.3), ("green", 0.19), ("black", 0.01)))];

        Dictionary<string, Tier2Conclusion> attributes = Attributes(TrackVector.Conclude(found));

        Assert.Equal(["upper_color:blue", "upper_color:red"], attributes.Keys.Order(StringComparer.Ordinal));
        Assert.All(attributes.Values, attribute => Assert.True(attribute.Confidence >= SmartSearchModule.AttributeFloor));
    }

    [Fact]
    public async Task A_scene_job_answers_one_vector_and_no_attributes()
    {
        // A scene: no object, no box path, no label, one moment.
        Tier2Job job = Job(string.Empty, moments: [1000]);
        job.ObjectId = string.Empty;
        job.BoxPath = ByteString.Empty;

        Tier2Reply reply = await _executor.RunAsync(job, default);

        Assert.Equal(Tier2States.Done, reply.State);
        Enrichment image = Assert.Single(reply.Enrichments);
        Assert.Equal(SmartSearchModule.ImageKind, image.Kind);
        Assert.Equal(4, image.Vector.Count);
        Assert.Equal(new PixelRect(0, 0, 1920, 1080), Assert.Single(_family.Parts));
        Assert.Contains(reply.Figures, figure => figure.Id == "scene_jobs" && figure.Value == 1);
    }

    [Fact]
    public async Task A_tracks_job_whose_path_is_gone_answers_no_vector()
    {
        Tier2Job job = Job("person", moments: [1000]);
        job.BoxPath = ByteString.Empty;

        Tier2Reply reply = await _executor.RunAsync(job, default);

        Assert.Empty(reply.Enrichments);
        Assert.Empty(_family.Parts);
    }

    [Fact]
    public async Task A_vehicles_job_answers_the_vehicles_attributes()
    {
        Tier2Reply reply = await _executor.RunAsync(Job("vehicle", moments: [1000]), default);

        string[] attributes = [.. reply.Enrichments.Where(e => e.Kind == SmartSearchModule.AttributeKind)
            .Select(e => JsonDocument.Parse(e.ValueJson).RootElement.GetProperty("attribute").GetString()!).Distinct()];
        Assert.Equal(["color"], attributes);
    }

    [Fact]
    public void Crops_are_never_upscaled()
    {
        // A white 20 x 40 crop: drawn at its own size in the middle of 224, the rest the mean's grey (0 after normalising).
        DecodedFrame frame = Frame(100, 100, (_, _) => (255, 255, 255));
        float[] input = new float[224 * 224 * 3];
        float[] half = [0.5f, 0.5f, 0.5f];

        EmbedInput.Fill(frame.Bgr.Span, 100, 100, new PixelRect(10, 10, 20, 40), 224, input, half, half);

        Span<float> red = input.AsSpan(0, 224 * 224);
        int drawn = 0;
        for (int i = 0; i < red.Length; i++)
        {
            if (red[i] > 0.9f)
            {
                drawn++;
                int x = i % 224, y = i / 224;
                Assert.InRange(x, 102, 121);
                Assert.InRange(y, 92, 131);
            }
            else
            {
                Assert.Equal(0f, red[i], 0.01f);
            }
        }

        Assert.Equal(20 * 40, drawn);

        // A larger part is scaled down to fit, keeping its aspect.
        Assert.Equal(0.5, EmbedInput.ScaleOf(new PixelRect(0, 0, 448, 200), 224), 6);
        Assert.Equal(1.0, EmbedInput.ScaleOf(new PixelRect(0, 0, 20, 40), 224), 6);
    }

    [Fact]
    public void The_text_and_image_towers_share_model_version()
    {
        ModelEntry image = Entry("siglip2-b16-224-image", SmartSearchModule.ImageTask, "v1");
        ModelEntry text = Entry("siglip2-b16-224-text", SmartSearchModule.TextTask, "v1");

        SmartSearchModelFiles.Paired(image, text);
        Assert.Throws<DetectorLoadException>(() => SmartSearchModelFiles.Paired(image, text with { Version = "v2" }));
        Assert.Throws<DetectorLoadException>(() => SmartSearchModelFiles.Paired(image, text with { EmbedModel = "mobileclip2-s0" }));
    }

    [Fact]
    public void The_shipped_towers_of_each_model_share_one_version()
    {
        ModelEntry[] entries = [.. Bullseye.Ai.Inference.Plates.PlateModelFiles.Entries(Path.Combine(AppContext.BaseDirectory, "models"))
            .Where(entry => entry.Task is SmartSearchModule.ImageTask or SmartSearchModule.TextTask)];

        Assert.NotEmpty(entries);
        foreach (IGrouping<string?, ModelEntry> model in entries.GroupBy(entry => entry.EmbedModel))
        {
            ModelEntry image = Assert.Single(model, entry => entry.Task == SmartSearchModule.ImageTask);
            ModelEntry text = Assert.Single(model, entry => entry.Task == SmartSearchModule.TextTask);
            SmartSearchModelFiles.Paired(image, text);
        }
    }

    [Fact]
    public void A_zero_vector_or_a_value_not_finite_is_refused()
    {
        Assert.Throws<ArgumentException>(() => TrackVector.Unit([0f, 0f]));
        Assert.Throws<ArgumentException>(() => TrackVector.Unit([float.NaN, 1f]));
        Assert.Equal([0.6f, 0.8f], TrackVector.Unit([3f, 4f]));
    }

    private static ModelEntry Entry(string name, string task, string version) =>
        new(name, version, task == SmartSearchModule.ImageTask ? SmartSearchModelFiles.ImageFamily : SmartSearchModelFiles.TextFamily, name + ".onnx", new string('a', 64),
            224, 224, ModelEntry.LetterboxResize, ModelEntry.Rgb, 1f / 255, [0.5f, 0.5f, 0.5f], [0.5f, 0.5f, 0.5f], ["vector"], [], "Apache-2.0", null, "WebLI", ["onnx"],
            Task: task, EmbedModel: "siglip2-b16-224");

    private static Tier2Finding Crop(float[] vector, PixelRect crop, IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>>? attributes = null) =>
        TrackVector.Finding(vector, attributes ?? new Dictionary<string, IReadOnlyDictionary<string, double>>(), crop);

    private static Dictionary<string, IReadOnlyDictionary<string, double>> Upper(params (string Value, double Probability)[] values) =>
        new() { ["upper_color"] = values.ToDictionary(v => v.Value, v => v.Probability) };

    private static Dictionary<string, Tier2Conclusion> Attributes(IReadOnlyList<Tier2Conclusion> conclusions) =>
        conclusions.Where(c => c.Kind == SmartSearchModule.AttributeKind).ToDictionary(c => $"{Value(c).Attribute}:{Value(c).Value}");

    private static (string Attribute, string Value) Value(Tier2Conclusion conclusion)
    {
        using JsonDocument document = JsonDocument.Parse(conclusion.ValueJson);
        return (document.RootElement.GetProperty("attribute").GetString()!, document.RootElement.GetProperty("value").GetString()!);
    }

    private static DecodedFrame Frame(int width, int height, Func<int, int, (byte B, byte G, byte R)> pixel)
    {
        byte[] bgr = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                (byte b, byte g, byte r) = pixel(x, y);
                int at = ((y * width) + x) * 3;
                (bgr[at], bgr[at + 1], bgr[at + 2]) = (b, g, r);
            }
        }

        return new DecodedFrame(T0, width, height, bgr, new GreyPlane(8, 8, new byte[64]));
    }

    private static Tier2Job Job(string label, long[] moments)
    {
        var job = new Tier2Job
        {
            JobId = "job-1",
            Module = "smart_search",
            CameraId = "gate",
            ObjectId = "obj-1",
            Klass = "detection",
            Label = label,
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
