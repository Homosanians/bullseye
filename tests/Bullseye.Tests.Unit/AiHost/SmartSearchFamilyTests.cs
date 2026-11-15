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
        // Task 6's shape: one "appearance" answer per kept crop, nothing else.
        Assert.All(reply.Enrichments, e => Assert.Equal(SmartSearchModule.AppearanceKind, e.Kind));
        Assert.Equal(2, reply.Enrichments.Count);
        Assert.All(reply.Enrichments, crop =>
        {
            Assert.Equal(4, crop.Vector.Count);
            Assert.Equal(1.0, Math.Sqrt(crop.Vector.Sum(v => (double)v * v)), 5);
            Assert.Equal("fake-embed", crop.VectorModel);
            Assert.Equal("1", crop.VectorModelVersion);
            Assert.Equal("fake-embed", crop.Model);
            Assert.Equal("1", crop.ModelVersion);
            Assert.InRange(crop.Confidence, 0.0, 1.0);
            Assert.All(Attributes(crop.ValueJson).Keys, key => Assert.Matches("^(upper_color|lower_color):", key));
        });

        // Each crop keeps its own moment.
        Assert.Equal(2, reply.Enrichments.Select(crop => crop.AtUnixMs).Distinct().Count());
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

        Tier2Conclusion[] crops = Appearances(TrackVector.Conclude(found, 224));

        Assert.Equal([1, 2, 3], crops.Select(c => c.Finding));
        Assert.All(crops, crop => Assert.Equal(found[crop.Finding].Vector, crop.Vector));

        // Confidence is the crop's quality: its size against the tower's input.
        Assert.Equal(40.0 / 224, crops[0].Confidence, 6);
        Assert.Equal(1.0, TrackVector.Quality(new PixelRect(0, 0, 300, 500), 224), 6);
    }

    [Fact]
    public void A_crops_quality_is_measured_against_its_own_towers_input()
    {
        // MobileCLIP2-S0 takes 256 px: the same 224 px crop is full quality for SigLIP 2 and less for it.
        Tier2Finding[] found = [Crop([1f, 0f, 0f, 0f], new PixelRect(0, 0, 224, 224))];

        Assert.Equal(1.0, Assert.Single(Appearances(TrackVector.Conclude(found, 224))).Confidence, 6);
        Assert.Equal(224.0 / 256, Assert.Single(Appearances(TrackVector.Conclude(found, 256))).Confidence, 6);
    }

    [Fact]
    public void A_box_with_no_pixels_in_the_frame_answers_no_finding_and_never_the_whole_frame()
    {
        DecodedFrame frame = Frame(64, 64, (_, _) => (128, 128, 128));
        using ITier2Models models = _family.Load(default);
        var outside = new PixelRect(80, 10, 20, 20);
        var empty = new PixelRect(10, 10, 0, 30);

        Assert.Empty(models.Run(new Tier2Frame(frame, new CutOutArea(new PixelRect(0, 0, 64, 64), 1f), T0) { Target = outside, Label = "person" }, default));
        Assert.Empty(models.Run(new Tier2Frame(frame, new CutOutArea(new PixelRect(0, 0, 64, 64), 1f), T0) { Target = empty, Label = "person" }, default));
        Assert.Empty(_family.Parts);
    }

    [Fact]
    public void An_attribute_seen_on_one_crop_only_keeps_that_crops_probability()
    {
        Tier2Finding[] found =
        [
            Crop([1f, 0f, 0f, 0f], new PixelRect(0, 0, 40, 80), Upper(("red", 0.9), ("blue", 0.1))),
            Crop([0f, 1f, 0f, 0f], new PixelRect(0, 0, 40, 80), Upper(("red", 0.05), ("blue", 0.95))),
        ];

        Tier2Conclusion[] crops = Appearances(TrackVector.Conclude(found, 224));

        // Each crop answers its own probabilities: red stays 0.9 on the first, never blended with the second's.
        Assert.Equal(2, crops.Length);
        Assert.Equal(0.9, Attributes(crops[0].ValueJson)["upper_color:red"], 6);
        Assert.DoesNotContain("upper_color:red", Attributes(crops[1].ValueJson).Keys);
        Assert.Equal(0.95, Attributes(crops[1].ValueJson)["upper_color:blue"], 6);
    }

    [Fact]
    public void Zero_shot_attributes_pick_red_for_a_red_synthetic_crop()
    {
        // A grey frame with a person-sized red box (BGR 30, 30, 220) on it.
        DecodedFrame frame = Frame(64, 64, (x, y) => x is >= 16 and < 40 && y is >= 8 and < 56 ? ((byte)30, (byte)30, (byte)220) : ((byte)128, (byte)128, (byte)128));
        var box = new PixelRect(16, 8, 24, 48);
        using ITier2Models models = _family.Load(default);

        IReadOnlyList<Tier2Finding> found = models.Run(new Tier2Frame(frame, new CutOutArea(box, 1f), T0) { Target = box, Label = "person" }, default);
        Dictionary<string, double> attributes = Attributes(Assert.Single(Appearances(models.Conclude(found))).ValueJson);

        Assert.Equal("upper_color:red", attributes.Where(pair => pair.Key.StartsWith("upper_color:", StringComparison.Ordinal)).MaxBy(pair => pair.Value).Key);

        // A person's colours only: the vehicle's attribute is not asked of a person.
        Assert.DoesNotContain(attributes.Keys, key => key.StartsWith("color:", StringComparison.Ordinal));
    }

    [Fact]
    public void Attributes_below_the_floor_are_not_answered()
    {
        Tier2Finding[] found = [Crop([1f, 0f, 0f, 0f], new PixelRect(0, 0, 40, 80), Upper(("red", 0.5), ("blue", 0.3), ("green", 0.19), ("black", 0.01)))];

        Dictionary<string, double> attributes = Attributes(Assert.Single(Appearances(TrackVector.Conclude(found, 224))).ValueJson);

        Assert.Equal(["upper_color:blue", "upper_color:red"], attributes.Keys.Order(StringComparer.Ordinal));
        Assert.All(attributes.Values, probability => Assert.True(probability >= SmartSearchModule.AttributeFloor));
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
        Enrichment scene = Assert.Single(reply.Enrichments);
        Assert.Equal(SmartSearchModule.SceneKind, scene.Kind);
        Assert.Equal(4, scene.Vector.Count);
        Assert.Equal("{}", scene.ValueJson);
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

        string[] attributes = [.. reply.Enrichments.SelectMany(e => Attributes(e.ValueJson).Keys).Select(key => key.Split(':')[0]).Distinct()];
        Assert.Equal(["color"], attributes);
    }

    [Fact]
    public void Small_crops_are_scaled_up_to_fill_the_input_as_the_spike_measured()
    {
        // The plan's "crops are never upscaled" was reversed (Task 4 review): the spike scaled small crops up, and padding them cost
        // 7 to 8 points of R@10 on 64 px tall people. A white 20 x 40 crop fills the input's height: 112 x 224, centred, the rest the
        // mean's grey (0 after normalising).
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
                Assert.InRange(i % 224, 56, 167);
            }
            else
            {
                Assert.Equal(0f, red[i], 0.01f);
            }
        }

        Assert.Equal(112 * 224, drawn);
        Assert.Equal(5.6, EmbedInput.ScaleOf(new PixelRect(0, 0, 20, 40), 224), 6);

        // A larger part is scaled down to fit, keeping its aspect.
        Assert.Equal(0.5, EmbedInput.ScaleOf(new PixelRect(0, 0, 448, 200), 224), 6);
    }

    [Fact]
    public void A_scaled_up_crop_is_sampled_between_its_pixels()
    {
        // Two columns, black and white, scaled up 4 times: OpenCV's centre-aligned bilinear ramps between them.
        DecodedFrame frame = Frame(2, 1, (x, _) => x == 0 ? ((byte)0, (byte)0, (byte)0) : ((byte)255, (byte)255, (byte)255));
        float[] input = new float[8 * 8 * 3];
        float[] zero = [0f, 0f, 0f];
        float[] one = [1f, 1f, 1f];

        EmbedInput.Fill(frame.Bgr.Span, 2, 1, new PixelRect(0, 0, 2, 1), 8, input, zero, one);

        // Row 4 holds the 8 x 4 picture's middle; its pixels at x = 0, 3, 4, 7 are 0, 0.375, 0.625, 1.
        Span<float> row = input.AsSpan(4 * 8, 8);
        Assert.Equal(0f, row[0], 0.001f);
        Assert.Equal(0.375f, row[3], 0.001f);
        Assert.Equal(0.625f, row[4], 0.001f);
        Assert.Equal(1f, row[7], 0.001f);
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

    /// <summary>A crop answer's attributes as Task 6 reads them: <c>{"attributes":{"&lt;attr&gt;":{"&lt;value&gt;":p}}}</c>, by "attr:value".</summary>
    private static Dictionary<string, double> Attributes(string valueJson)
    {
        using JsonDocument document = JsonDocument.Parse(valueJson);
        var answer = new Dictionary<string, double>(StringComparer.Ordinal);
        if (document.RootElement.TryGetProperty("attributes", out JsonElement attributes))
        {
            foreach (JsonProperty attribute in attributes.EnumerateObject())
            {
                foreach (JsonProperty value in attribute.Value.EnumerateObject())
                {
                    answer[$"{attribute.Name}:{value.Name}"] = value.Value.GetDouble();
                }
            }
        }

        return answer;
    }

    private static Tier2Conclusion[] Appearances(IReadOnlyList<Tier2Conclusion> conclusions) =>
        [.. conclusions.Where(c => c.Kind == SmartSearchModule.AppearanceKind)];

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
