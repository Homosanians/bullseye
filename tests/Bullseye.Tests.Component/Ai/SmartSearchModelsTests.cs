using System.Security.Cryptography;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.SmartSearch;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Inference;
using Bullseye.Ai.Inference.Plates;
using Bullseye.Ai.Inference.SmartSearch;
using Microsoft.ML.OnnxRuntime;

namespace Bullseye.Tests.Component.Ai;

/// <summary>
/// 1g Task 4: one smoke test per picked model on its real files (SigLIP 2 B/16-224 and the MobileCLIP2-S0 fallback). The files are
/// not in git: set <c>BULLSEYE_SMART_SEARCH_MODELS</c> to a folder holding the four shipped files (searched below it), for example
/// <c>BULLSEYE_SMART_SEARCH_MODELS=.superpowers/spike-1g/t4/ship dotnet test tests/Bullseye.Tests.Component --filter SmartSearchModelsTests</c>.
/// The expected ids are what the upstream tokenizers gave (Hugging Face's for SigLIP 2, open_clip's for MobileCLIP2), through
/// <c>tools/ModelExport/smart_search.py ids</c>.
/// </summary>
public sealed class SmartSearchModelsTests
{
    public static TheoryData<string, string, long[]> Ids => new()
    {
        { "siglip2-b16-224", "a person in a red jacket", [235250, 1552, 575, 476, 3118, 12350, 1] },
        { "siglip2-b16-224", "человек в красной куртке", [2102, 127114, 975, 12077, 55315, 8434, 10980, 5726, 1] },
        { "siglip2-b16-224", "A Black SUV parked by the gate", [235250, 2656, 96652, 52487, 731, 573, 13639, 1] },
        { "siglip2-b16-224", "Ёжик в тумане, 2 часа ночи", [235874, 189256, 975, 13709, 218781, 235269, 235248, 235284, 80899, 152285, 1] },
        // Typed text as phones and editors write it: guillemets, dashes, a smart apostrophe and quotes, the ellipsis, № and a no-break space.
        { "siglip2-b16-224", "куртка «Adidas» — красная", [156005, 2312, 18754, 235481, 2062, 12077, 58891, 1] },
        { "siglip2-b16-224", "man’s red jacket", [1066, 235349, 235256, 3118, 12350, 1] },
        { "siglip2-b16-224", "“red car” – parked… №5", [235366, 854, 1226, 235369, 1157, 52487, 235417, 22168, 235308, 1] },
        { "siglip2-b16-224", "дом №7 — «синий» фургон, 18:00", [17933, 22168, 235324, 2062, 2312, 2937, 6120, 235481, 192811, 113795, 235269, 235248, 235274, 235321, 235292, 235276, 235276, 1] },
        { "siglip2-b16-224", "красная машина", [9106, 58891, 236338, 2176, 85923, 1] },
        { "mobileclip2-s0", "a person in a red jacket", [49406, 320, 2533, 530, 320, 736, 6164, 49407] },
        { "mobileclip2-s0", "A Black SUV parked by the gate", [49406, 320, 1449, 15985, 16487, 638, 518, 3302, 49407] },
        { "mobileclip2-s0", "it's 2 o'clock, isn't it", [49406, 585, 568, 273, 334, 262, 6716, 267, 2923, 713, 585, 49407] },
    };

    [SmartSearchModelsTheory]
    [MemberData(nameof(Ids))]
    public void The_tokenizer_gives_the_upstream_ids(string model, string sentence, long[] expected)
    {
        (ModelEntry entry, string path) = Tower(model, SmartSearchModule.TextTask);
        using var session = new InferenceSession(path);
        TextTokenizer tokenizer = TextTokenizer.Parse(session.ModelMetadata.CustomMetadataMap[TextTokenizer.MetadataKey]);

        long[] ids = tokenizer.Encode(sentence);

        Assert.Equal(entry.InputWidth, ids.Length);
        Assert.Equal(expected, ids.Take(expected.Length));
        Assert.All(ids.Skip(expected.Length), id => Assert.Equal(0, id));
    }

    [SmartSearchModelsTheory]
    [InlineData("siglip2-b16-224", "a red car", "a blue car")]
    [InlineData("siglip2-b16-224", "красная машина", "синяя машина")]
    [InlineData("mobileclip2-s0", "a red car", "a blue car")]
    public void A_red_picture_is_nearer_a_red_sentence_than_a_blue_one(string model, string red, string blue)
    {
        var options = new DetectorOptions { DeviceOrder = [InferenceRuntimes.Cpu] };
        (ModelEntry imageEntry, string imagePath) = Tower(model, SmartSearchModule.ImageTask);
        (ModelEntry textEntry, string textPath) = Tower(model, SmartSearchModule.TextTask);
        SmartSearchModelFiles.Paired(imageEntry, textEntry);
        using IImageTower image = ImageEmbedFamily.Create(imageEntry, imagePath, options, default);
        using ITextEmbedModel text = TextEmbedder.Create(textEntry, textPath, options, null, default);

        DecodedFrame frame = Solid(320, 240, b: 30, g: 30, r: 210);
        float[] picture = TrackVector.Unit(image.Embed(frame, new PixelRect(0, 0, 320, 240), default));
        double toRed = TrackVector.Dot(picture, TrackVector.Unit(text.Embed(red, default)));
        double toBlue = TrackVector.Dot(picture, TrackVector.Unit(text.Embed(blue, default)));

        Assert.Equal(textEntry.Version, text.ModelVersion);
        Assert.Equal(image.ModelVersion, text.ModelVersion);
        Assert.True(toRed > toBlue, $"red {toRed:F3}, blue {toBlue:F3}");
    }

    [SmartSearchModelsTheory]
    [InlineData("siglip2-b16-224")]
    [InlineData("mobileclip2-s0")]
    public void Zero_shot_reads_red_on_a_red_vehicle(string model)
    {
        var options = new DetectorOptions { DeviceOrder = [InferenceRuntimes.Cpu] };
        (ModelEntry entry, string path) = Tower(model, SmartSearchModule.ImageTask);
        using IImageTower image = ImageEmbedFamily.Create(entry, path, options, default);

        float[] vector = TrackVector.Unit(image.Embed(Solid(320, 200, b: 30, g: 30, r: 210), new PixelRect(0, 0, 320, 200), default));
        IReadOnlyDictionary<string, double> colours = image.Attributes.Probabilities(vector, "vehicle")["color"];

        Assert.Equal("red", colours.MaxBy(pair => pair.Value).Key);
    }

    /// <summary>
    /// The C# preprocessing against the spike bench's (<c>to_input</c>: OpenCV's letterbox, INTER_AREA down and INTER_LINEAR up) on
    /// the same synthetic pictures, larger and smaller than the input, so the spike's recall and bands carry over. The bench's vectors are in
    /// <c>image-parity.json</c> beside the files (<c>.superpowers/t4/parity.py</c>, local); the test is skipped without it.
    /// </summary>
    [SmartSearchModelsTheory(needsParity: true)]
    [InlineData("siglip2-b16-224", 448, 448, 0.999)]
    [InlineData("siglip2-b16-224", 1920, 1080, 0.99)]
    [InlineData("mobileclip2-s0", 448, 448, 0.999)]
    [InlineData("mobileclip2-s0", 1920, 1080, 0.99)]
    [InlineData("siglip2-b16-224", 80, 160, 0.99)]
    [InlineData("mobileclip2-s0", 80, 160, 0.99)]
    public void The_image_vector_matches_the_spikes_preprocessing(string model, int width, int height, double least)
    {
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(SmartSearchModelsTheoryAttribute.Parity!));
        float[] expected = [.. document.RootElement.GetProperty($"{model} {width}x{height}").EnumerateArray().Select(value => value.GetSingle())];
        (ModelEntry entry, string path) = Tower(model, SmartSearchModule.ImageTask);
        using IImageTower image = ImageEmbedFamily.Create(entry, path, new DetectorOptions { DeviceOrder = [InferenceRuntimes.Cpu] }, default);

        byte[] bgr = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int at = ((y * width) + x) * 3;
                (bgr[at + 2], bgr[at + 1], bgr[at]) = ((byte)(((x * 7) + (y * 3)) % 256), (byte)(((x * 3) + (y * 5)) % 256), (byte)((x + (y * 11)) % 256));
            }
        }

        var frame = new DecodedFrame(DateTimeOffset.UnixEpoch, width, height, bgr, new GreyPlane(8, 8, new byte[64]));
        double cosine = TrackVector.Dot(TrackVector.Unit(image.Embed(frame, new PixelRect(0, 0, width, height), default)), expected);

        Assert.True(cosine >= least, $"cosine {cosine:F4}");
    }

    private static (ModelEntry Entry, string Path) Tower(string model, string task)
    {
        ModelEntry entry = PlateModelFiles.Entries(Path.Combine(AppContext.BaseDirectory, "models")).Single(each => each.EmbedModel == model && each.Task == task);
        string path = Directory.EnumerateFiles(SmartSearchModelsTheoryAttribute.Folder!, entry.File!, SearchOption.AllDirectories).First();
        using FileStream stream = File.OpenRead(path);
        Assert.Equal(entry.Sha256, Convert.ToHexStringLower(SHA256.HashData(stream)));
        return (entry, path);
    }

    private static DecodedFrame Solid(int width, int height, byte b, byte g, byte r)
    {
        byte[] bgr = new byte[width * height * 3];
        for (int i = 0; i < bgr.Length; i += 3)
        {
            (bgr[i], bgr[i + 1], bgr[i + 2]) = (b, g, r);
        }

        return new DecodedFrame(DateTimeOffset.UnixEpoch, width, height, bgr, new GreyPlane(8, 8, new byte[64]));
    }
}

/// <summary>A theory over the smart search picks' real files, skipped when they are not on this machine (<c>BULLSEYE_SMART_SEARCH_MODELS</c>).</summary>
internal sealed class SmartSearchModelsTheoryAttribute : TheoryAttribute
{
    public SmartSearchModelsTheoryAttribute(bool needsParity = false)
    {
        if (Folder is null)
        {
            Skip = "The smart search model files are not in git: set BULLSEYE_SMART_SEARCH_MODELS to a folder holding siglip2-b16-224-*.onnx and mobileclip2-s0-*.onnx.";
        }
        else if (needsParity && Parity is null)
        {
            Skip = "The spike bench's reference vectors are not beside the model files: put image-parity.json there (.superpowers/t4/parity.py).";
        }
    }

    /// <summary>The spike bench's image vectors of the parity pictures, beside the model files; null when they are not there.</summary>
    public static string? Parity =>
        Folder is { } folder ? Directory.EnumerateFiles(folder, "image-parity.json", SearchOption.AllDirectories).FirstOrDefault() : null;

    public static string? Folder =>
        Environment.GetEnvironmentVariable("BULLSEYE_SMART_SEARCH_MODELS") is { Length: > 0 } path && Directory.Exists(path)
        && Directory.EnumerateFiles(path, "siglip2-b16-224-text.onnx", SearchOption.AllDirectories).Any()
        && Directory.EnumerateFiles(path, "mobileclip2-s0-image.onnx", SearchOption.AllDirectories).Any()
            ? path
            : null;
}
