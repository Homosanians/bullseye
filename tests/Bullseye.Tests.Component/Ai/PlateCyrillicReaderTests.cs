using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Plates;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Inference;
using Bullseye.Ai.Inference.Plates;
using Bullseye.Control.Domain.Settings;
using Bullseye.Tools.PlateFixtures;
using Xunit.Abstractions;

namespace Bullseye.Tests.Component.Ai;

/// <summary>
/// The full-Cyrillic reader (easyocr-cyrillic-g2) beside cct-xs-v2 on the real files, over plates the fixtures' renderer draws
/// (<c>tools/PlateFixtures</c>) with texts generated from the formats' own sets. The renderer draws Latin strokes only, so the Mongolian
/// plates here hold only its Latin-twin letters: they check the reader's input, output and decoding end to end, not its Cyrillic. The
/// files are not in git: <c>BULLSEYE_PLATE_MODELS</c> must hold cct_xs_v2_global.onnx and easyocr-cyrillic-g2.onnx (searched below it).
/// No real plate is involved.
/// </summary>
public sealed class PlateCyrillicReaderTests(ITestOutputHelper output)
{
    private const int Count = 120;

    /// <summary>
    /// The regression pin on the real reader: a Russian plate cct-xs-v2 fits today reads exactly the same with the Cyrillic reader
    /// installed and Mongolia's format on beside Russia's.
    /// </summary>
    [PlateCyrillicFact]
    public void Russian_plates_read_the_same_with_the_cyrillic_reader_installed()
    {
        PlateFormat russian = PlateFormats.Builtin.Single(format => format.Id == "ru-car");
        using ITier2Models today = Family(sequence: false).Load(default);
        using ITier2Models installed = Family(sequence: true).Load(default);
        var random = new Random(20261116);
        int fitted = 0, exact = 0, unfitted = 0, mongolian = 0;
        for (int i = 0; i < Count; i++)
        {
            string text = string.Concat(russian.Templates[i % 2].Select(set => set[random.Next(set.Length)]));
            Tier2Frame frame = Frame(Spaced(text, 6), 24 + (i % 25), random, """["ru-car", "mn-car"]""");
            Tier2Finding[] before = [.. today.Run(frame, default)];
            Tier2Finding[] after = [.. installed.Run(frame, default)];
            if (before is [{ } read] && Format(read.ValueJson) == "ru-car")
            {
                fitted++;
                exact += Text(read.ValueJson) == text ? 1 : 0;
                Assert.Equal(read.ValueJson, Assert.Single(after).ValueJson);
                Assert.Equal(read.Confidence, after[0].Confidence);
                continue;
            }

            // A Russian plate cct-xs-v2 fits no format is put to the Cyrillic reader: it must not come back as a Mongolian plate.
            unfitted++;
            mongolian += after is [{ } other] && Format(other.ValueJson) == "mn-car" ? 1 : 0;
        }

        output.WriteLine($"ru-car: {fitted}/{Count} fitted by cct-xs-v2, {exact} exact, each read the same with the Cyrillic reader installed; of the {unfitted} unfitted, {mongolian} read as mn-car");
        Assert.True(fitted > Count / 2, $"{fitted} of {Count} fitted.");
        Assert.Equal(0, mongolian);
    }

    /// <summary>Mongolian-shaped plates of Latin-twin letters: cct-xs-v2 cannot read the format, so the Cyrillic reader reads them.</summary>
    [PlateCyrillicFact]
    public void The_cyrillic_reader_reads_rendered_plates_of_a_format_cct_cannot_read()
    {
        PlateFormat mongolian = PlateFormats.Builtin.Single(format => format.Id == "mn-car");
        const string Twins = "ABEKMHPCTYX";
        using ITier2Models models = Family(sequence: true).Load(default);
        var random = new Random(20261117);
        int exact = 0, wrong = 0;
        for (int i = 0; i < Count; i++)
        {
            string text = string.Concat(mongolian.Templates[0].Select(set => set.Length == 10 ? set[random.Next(10)] : Twins[random.Next(Twins.Length)]));
            Tier2Frame frame = Frame(Spaced(text, 4), 24 + (i % 25), random, """["mn-car"]""");
            if (models.Run(frame, default) is [{ } read] && Format(read.ValueJson) == "mn-car")
            {
                bool right = Text(read.ValueJson) == text;
                exact += right ? 1 : 0;
                wrong += right ? 0 : 1;
            }
        }

        output.WriteLine($"mn-car (Latin twins): {exact}/{Count} exact, {wrong} fitted wrongly");
        Assert.True(exact >= MeasuredExact - Tolerance, $"{exact} of {Count} exact, measured {MeasuredExact}.");
        Assert.True(wrong <= MeasuredWrong + Tolerance, $"{wrong} of {Count} fitted wrongly, measured {MeasuredWrong}.");
    }

    /// <summary>What the second test measured on the build PC (2026-11-16, CPU), and how far a run may stray from it.</summary>
    private const int MeasuredExact = 93, MeasuredWrong = 4, Tolerance = 6;

    private static PlateTier2Family Family(bool sequence)
    {
        string folder = PlateCyrillicFactAttribute.Folder!;
        IReadOnlyList<ModelEntry> catalogue = PlateModelFiles.Entries(Path.Combine(AppContext.BaseDirectory, "models"));
        ModelEntry reader = catalogue.Single(entry => entry.Name == PlateOcrFamily.CalibratedModel);
        ModelEntry cyrillic = catalogue.Single(entry => entry.Family == PlateCtcFamily.Name);
        var options = new DetectorOptions { DeviceOrder = [InferenceRuntimes.Cpu] };
        return new PlateTier2Family(cancellation => new PlateStages(new WholePlate(), PlateOcrFamily.Create(reader, Checked(folder, reader), options, cancellation))
        {
            SequenceReaders = sequence ? [PlateCtcFamily.Lazy(cyrillic, Checked(folder, cyrillic), options)] : [],
        });
    }

    /// <summary>The text with a gap after its first <paramref name="main"/> characters, as the renderer spaces a plate.</summary>
    private static string Spaced(string text, int main) => text.Length > main ? text[..main] + " " + text[main..] : text;

    /// <summary>The plate drawn on a grey frame with a margin round it, the plate's box the whole plate.</summary>
    private static Tier2Frame Frame(string spaced, int height, Random random, string formats)
    {
        RgbImage plate = PlateRenderer.RenderPlate(spaced, height, random);
        PlateRenderer.Finish(plate, 0.8 + (random.NextDouble() * 0.4), random.Next(2), random.NextDouble() * 6, random);
        int margin = height, width = plate.Width + (2 * margin), frameHeight = plate.Height + (2 * margin);
        byte[] bgr = new byte[width * frameHeight * 3];
        Array.Fill(bgr, (byte)110);
        for (int y = 0; y < plate.Height; y++)
        {
            for (int x = 0; x < plate.Width; x++)
            {
                int from = ((y * plate.Width) + x) * 3, to = (((y + margin) * width) + x + margin) * 3;
                (bgr[to], bgr[to + 1], bgr[to + 2]) = (plate.Pixels[from + 2], plate.Pixels[from + 1], plate.Pixels[from]);
            }
        }

        var frame = new DecodedFrame(DateTimeOffset.UnixEpoch, width, frameHeight, bgr, new GreyPlane(16, 16, new byte[16 * 16]));
        var area = new CutOutArea(new PixelRect(margin, margin, plate.Width, plate.Height), 1);
        return new Tier2Frame(frame, area, frame.At) { Settings = new Dictionary<string, string> { [SettingPaths.PlateFormats] = formats } };
    }

    private static string Checked(string folder, ModelEntry entry)
    {
        string path = Directory.EnumerateFiles(folder, entry.File!, SearchOption.AllDirectories).First();
        using FileStream stream = File.OpenRead(path);
        Assert.Equal(entry.Sha256, Convert.ToHexStringLower(SHA256.HashData(stream)));
        return path;
    }

    private static string Text(string valueJson) => JsonDocument.Parse(valueJson).RootElement.GetProperty("text").GetString() ?? string.Empty;

    private static string Format(string valueJson) => JsonDocument.Parse(valueJson).RootElement.GetProperty("format").GetString() ?? string.Empty;

    /// <summary>Finds the plate the frame was drawn round: the cut-out itself.</summary>
    private sealed class WholePlate : IPlateFinder
    {
        public string Model => "whole";

        public string ModelVersion => "1";

        public string Device => "fake";

        public IReadOnlyList<PlateBox> Find(DecodedFrame frame, CutOutArea area, CancellationToken cancellation) => [new PlateBox(area.Source, 1)];

        public void Dispose()
        {
        }
    }
}

/// <summary>A fact over cct-xs-v2's and the Cyrillic reader's real files, skipped when they are not on this machine (<c>BULLSEYE_PLATE_MODELS</c>).</summary>
internal sealed class PlateCyrillicFactAttribute : FactAttribute
{
    public PlateCyrillicFactAttribute()
    {
        if (Folder is null)
        {
            Skip = "The plate model files are not in git: set BULLSEYE_PLATE_MODELS to a folder holding cct_xs_v2_global.onnx and easyocr-cyrillic-g2.onnx.";
        }
    }

    public static string? Folder =>
        Environment.GetEnvironmentVariable("BULLSEYE_PLATE_MODELS") is { Length: > 0 } path && Directory.Exists(path)
        && Directory.EnumerateFiles(path, "cct_xs_v2_global.onnx", SearchOption.AllDirectories).Any()
        && Directory.EnumerateFiles(path, "easyocr-cyrillic-g2.onnx", SearchOption.AllDirectories).Any()
            ? path
            : null;
}
