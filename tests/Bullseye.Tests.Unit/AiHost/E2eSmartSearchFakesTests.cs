using System.Text.Json;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.SmartSearch;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Inference.SmartSearch;
using Bullseye.Ai.Testing;
using Bullseye.Control.Domain.SmartSearch;
using Bullseye.Control.Host.Library;
using Bullseye.Tests.Unit.Ai;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>
/// 1g Task 17: the e2e image's smart search fakes find what the e2e asks of them, on frames drawn like CameraSim's redwalk clip
/// (tools/CameraSim/encode.sh): a red figure in a magenta outline, which colorblob takes for a person and the fake tower reads red, and a
/// static blue car colorblob does not see, found only as a scene. The scores are worded by the score bands of the catalogue's first
/// text model, whose name and version the e2e towers carry (AiComposition), so a scene with the car blacked out by a mask matches nothing.
/// </summary>
public sealed class E2eSmartSearchFakesTests
{
    private const int Width = 640, Height = 360;
    private const string Person = "a person in red", Car = "a blue car";

    /// <summary>The figure's outline and the car, in the sub stream's pixels, as encode.sh draws them (the figure as at 3 s).</summary>
    private static readonly PixelRect Figure = new(106, 10, 70, 170), Parked = new(190, 190, 440, 165);

    private const int Outline = 8;

    [Fact]
    public void The_e2e_towers_carry_the_name_and_version_the_control_hosts_catalogue_reads()
    {
        (string Model, string Version) control = ModelCatalogue.Builtin().TextModels()[0];

        Assert.Equal(control, SmartSearchModelFiles.TextModelVersions(Path.Combine(AppContext.BaseDirectory, "models"))[0]);
        Assert.NotNull(ModelCatalogue.Builtin().ScoreBands(control.Model, control.Version));
    }

    [Theory]
    [InlineData(60)]
    [InlineData(87)]
    [InlineData(128)]
    [InlineData(190)]
    public void The_redwalk_figure_is_a_red_person_and_the_parked_car_a_scene_a_mask_takes_away(byte grey)
    {
        (string model, string version) = ModelCatalogue.Builtin().TextModels()[0];
        ScoreBands bands = ModelCatalogue.Builtin().ScoreBands(model, version)!;
        var family = new FakeSmartSearchFamily(model, version);
        using ITier2Models tower = family.Load(default);
        DecodedFrame frame = Draw(grey, masked: false);

        // Colorblob sees the outline as one person, its box the figure's, and nothing of the blue car.
        using var detector = new ColorBlobDetector(DetectorFactoryTests.ColorBlobEntry);
        Detection person = Assert.Single(detector.Detect(frame, 0.5f));
        Assert.Equal("person", person.Label);
        Assert.True(Box.IoU(person.Box, Fraction(Figure)) > 0.9f);

        // Its crop reads red, and the sentence finds it strongly.
        Tier2Finding crop = Assert.Single(tower.Run(new Tier2Frame(frame, new CutOutArea(Figure, 1f), default) { Target = Figure, Label = "person" }, default));
        Dictionary<string, double> attributes = Attributes(Assert.Single(tower.Conclude([crop]), conclusion => conclusion.Kind == SmartSearchModule.AppearanceKind).ValueJson);
        Assert.Equal("upper_color:red", attributes.Where(pair => pair.Key.StartsWith("upper_color:", StringComparison.Ordinal)).MaxBy(pair => pair.Value).Key);
        Assert.True(attributes["upper_color:red"] >= 0.9);
        Assert.Equal(StrengthWords.Strong, StrengthWords.Of(Cosine(crop.Vector!, Person), bands.For(Person)));
        Assert.Null(StrengthWords.Of(Cosine(crop.Vector!, Car), bands.For(Car)));

        // The whole frame matches the car's sentence, not the figure's; with the car under a mask it matches neither.
        float[] scene = Scene(tower, frame);
        float[] hidden = Scene(tower, Draw(grey, masked: true));
        Assert.Equal(StrengthWords.Strong, StrengthWords.Of(Cosine(scene, Car), bands.For(Car)));
        Assert.Null(StrengthWords.Of(Cosine(scene, Person), bands.For(Person)));
        Assert.Null(StrengthWords.Of(Cosine(hidden, Car), bands.For(Car)));
        Assert.Null(StrengthWords.Of(Cosine(hidden, Person), bands.For(Person)));
    }

    [Fact]
    public void A_sentence_without_a_colour_is_the_constant_part_alone()
    {
        Assert.Equal([0f, 0f, 0f, 1f], FakeColourTextFamily.Of("a person walking"));
        Assert.Equal([0f, 0f, 0f, 1f], FakeColourTextFamily.Of("a grey car"));
        float[] red = FakeColourTextFamily.Of("Red, the jacket.");
        Assert.True(red[0] > 0 && red[1] < 0 && red[2] < 0 && red[3] == 0);
    }

    private static float[] Scene(ITier2Models tower, DecodedFrame frame) =>
        Assert.Single(tower.Run(new Tier2Frame(frame, new CutOutArea(new PixelRect(0, 0, Width, Height), 1f), default) { Scene = true }, default)).Vector!;

    private static double Cosine(float[] picture, string sentence)
    {
        float[] text = FakeColourTextFamily.Of(sentence);
        double dot = 0, a = 0, b = 0;
        for (int i = 0; i < text.Length; i++)
        {
            dot += picture[i] * text[i];
            a += picture[i] * picture[i];
            b += text[i] * text[i];
        }

        return dot / Math.Sqrt(a * b);
    }

    /// <summary>The redwalk frame at 3 s: a flat grey of this level, the figure and the car; the car's area black when masked.</summary>
    private static DecodedFrame Draw(byte grey, bool masked)
    {
        var bgr = new byte[Width * Height * 3];
        for (int i = 0; i < bgr.Length; i++)
        {
            bgr[i] = grey;
        }

        Paint(bgr, Parked, masked ? ((byte)0, (byte)0, (byte)0) : ((byte)255, (byte)0, (byte)0));
        Paint(bgr, Figure, (255, 0, 255));
        Paint(bgr, new PixelRect(Figure.X + Outline, Figure.Y + Outline, Figure.Width - (2 * Outline), Figure.Height - (2 * Outline)), (0, 0, 255));
        return new DecodedFrame(default, Width, Height, bgr, new GreyPlane(0, 0, ReadOnlyMemory<byte>.Empty));
    }

    private static void Paint(byte[] bgr, PixelRect box, (byte B, byte G, byte R) colour)
    {
        for (int y = box.Y; y < box.Y + box.Height; y++)
        {
            for (int x = box.X; x < box.X + box.Width; x++)
            {
                int i = ((y * Width) + x) * 3;
                (bgr[i], bgr[i + 1], bgr[i + 2]) = colour;
            }
        }
    }

    private static Box Fraction(PixelRect box) =>
        new((float)box.X / Width, (float)box.Y / Height, (float)(box.X + box.Width) / Width, (float)(box.Y + box.Height) / Height);

    /// <summary>A crop answer's attributes, <c>{"attributes":{"&lt;attr&gt;":{"&lt;value&gt;":p}}}</c>, by "attr:value".</summary>
    private static Dictionary<string, double> Attributes(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("attributes").EnumerateObject()
            .SelectMany(attribute => attribute.Value.EnumerateObject().Select(value => ($"{attribute.Name}:{value.Name}", value.Value.GetDouble())))
            .ToDictionary(pair => pair.Item1, pair => pair.Item2, StringComparer.Ordinal);
    }
}
