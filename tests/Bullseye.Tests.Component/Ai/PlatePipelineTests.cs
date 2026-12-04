using System.Security.Cryptography;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Plates;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Inference;
using Bullseye.Ai.Inference.Plates;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Tools.PlateFixtures;
using Xunit.Abstractions;

namespace Bullseye.Tests.Component.Ai;

/// <summary>
/// The plate family end to end on the picks' real files (oim-v9t-384 into fpo-cct-xs-v2) over the synthetic set the models were chosen on, rendered
/// here from the same seed (<c>tools/PlateFixtures</c>: seed 1, 500 vehicle pictures of 640 x 480, plates 10 to 60 px). The files are not
/// in git: set <c>BULLSEYE_PLATE_MODELS</c> to a folder holding them (searched below it), for example
/// <c>BULLSEYE_PLATE_MODELS=&lt;folder&gt; dotnet test tests/Bullseye.Tests.Component --filter PlatePipelineTests</c>.
/// No real plate is involved.
/// </summary>
public sealed class PlatePipelineTests(ITestOutputHelper output)
{
    private const string DetectorName = "oim-v9t-384";
    private const string ReaderName = "fpo-cct-xs-v2";
    private const int Count = 500, Width = 640, Height = 480, MinPlate = 10, MaxPlate = 60;

    /// <summary>
    /// What this pair measured with cct-xs-v2 and the renderer's made-up formats decoded (2026-11-10, CPU): 350 of 500 exact, 397 folded
    ///. The figure with cct-xs-v1 and no formats, when the models were chosen, was 348 exact, 409
    /// folded: the formats turn doubtful reads of a wrong shape into reads of unknown format (kept, unsure) rather than near misses. The
    /// pipeline must stay within a few reads of it. Since a read of unknown format needs two frames of its job to agree (2026-12-02), each
    /// one-frame job here keeps only reads that fit a format, so folded fell to exact: 350 and 350, the 47 unknown-format reads that matched
    /// folded no longer kept. Reading tilted plates levelled as well changed neither.
    /// </summary>
    private const int MeasuredFolded = 350, MeasuredExact = 350, Tolerance = 10;

    [PlateModelsFact]
    public void The_plate_pipeline_reads_rendered_plates_as_well_as_task_1_measured()
    {
        string folder = PlateModelsFactAttribute.Folder!;
        IReadOnlyList<ModelEntry> catalogue = PlateModelFiles.Entries(Path.Combine(AppContext.BaseDirectory, "models"));
        ModelEntry detector = catalogue.Single(entry => entry.Name == DetectorName);
        ModelEntry reader = catalogue.Single(entry => entry.Name == ReaderName);
        var options = new DetectorOptions { DeviceOrder = [InferenceRuntimes.Cpu] };
        var family = new PlateTier2Family(
            cancellation => new PlateStages(
                PlateDetectorFamily.Create(detector, Checked(folder, detector), options, cancellation),
                PlateOcrFamily.Create(reader, Checked(folder, reader), options, cancellation)),
            RenderedFormats());
        using ITier2Models models = family.Load(default);

        int exact = 0, folded = 0;
        var reads = new List<(double Confidence, bool Right)>();
        for (int i = 0; i < Count; i++)
        {
            int plateHeight = MinPlate + (int)Math.Round((MaxPlate - MinPlate) * (i / (double)(Count - 1)));
            PlateSample sample = PlateRenderer.RenderVehicle(1, i, Width, Height, plateHeight);
            DecodedFrame frame = Bgr(sample.Image);

            // The first measurement handed the whole picture to the detector and read every plate, whatever its height.
            var area = new CutOutArea(new PixelRect(0, 0, Width, Height), PlateModule.DetectorInput / (float)Width);
            IReadOnlyList<Tier2Finding> found = models.Run(new Tier2Frame(frame, area, frame.At), default);
            IReadOnlyList<Tier2Conclusion> concluded = models.Conclude(found);
            // The consensus row, which the event, lists and alerts follow (the vote, first, is the raw record).
            string text = concluded is [_, { } read] ? Text(read.ValueJson) : string.Empty;
            if (concluded is [_, { } kept])
            {
                reads.Add((kept.Confidence, text == sample.Text));
            }

            exact += text == sample.Text ? 1 : 0;
            folded += EnrichmentText.Fold(text) == EnrichmentText.Fold(sample.Text) ? 1 : 0;
        }

        output.WriteLine($"exact {exact}/{Count} (measured: {MeasuredExact}), folded {folded}/{Count} (measured: {MeasuredFolded}) on {models.Device}");

        // plates.min_confidence against the consensus read's confidence (the lowest character's; an unknown-format read is marked low by its
        // format at ingest since 2026-11-16, no longer held below 0.5 here, so these figures want measuring again).
        // cct-xs-v1 without formats (2026-11-10, CPU): 0.50 kept 417 (83 % right), 0.60 kept 395 (86 %), 0.90 kept 330 (91 %).
        // cct-xs-v2 with the made-up formats (2026-11-10, CPU): 0.50 kept 343 (342 right), 0.60 kept 340 (339), 0.70 kept 337 (336),
        // 0.80 kept 330 (all right), 0.90 kept 318 (all), 0.95 kept 308 (all). The default (0.6) is the owner's call.
        // With tilted plates also read levelled (2026-12-02): the same, but 0.90 kept 319 (all right).
        foreach (double threshold in new[] { 0.50, 0.60, 0.70, 0.80, 0.90, 0.95 })
        {
            (double Confidence, bool Right)[] kept = [.. reads.Where(read => read.Confidence >= threshold)];
            output.WriteLine($">= {threshold:0.00}: kept {kept.Length}, right {kept.Count(read => read.Right)} ({(kept.Length == 0 ? 0 : 100.0 * kept.Count(read => read.Right) / kept.Length):0}%)");
        }

        Assert.True(folded >= MeasuredFolded - Tolerance, $"Folded {folded}/{Count}, measured {MeasuredFolded}.");
        Assert.True(exact >= MeasuredExact - Tolerance, $"Exact {exact}/{Count}, measured {MeasuredExact}.");
    }

    /// <summary>
    /// What two-frame jobs over the same rendered plates keep with no format enabled (every read of unknown format), measured
    /// 2026-12-02 on CPU over the 250 larger plates (35 px and up): 169 jobs kept an unknown-format read, 168 of them
    /// right when folded.
    /// </summary>
    private const int MeasuredUnknownKept = 169, MeasuredUnknownRight = 168;

    [PlateModelsFact]
    public void A_two_frame_job_keeps_an_unknown_format_read_its_frames_agree_on()
    {
        string folder = PlateModelsFactAttribute.Folder!;
        IReadOnlyList<ModelEntry> catalogue = PlateModelFiles.Entries(Path.Combine(AppContext.BaseDirectory, "models"));
        ModelEntry detector = catalogue.Single(entry => entry.Name == DetectorName);
        ModelEntry reader = catalogue.Single(entry => entry.Name == ReaderName);
        var options = new DetectorOptions { DeviceOrder = [InferenceRuntimes.Cpu] };
        var family = new PlateTier2Family(
            cancellation => new PlateStages(
                PlateDetectorFamily.Create(detector, Checked(folder, detector), options, cancellation),
                PlateOcrFamily.Create(reader, Checked(folder, reader), options, cancellation)),
            RenderedFormats());
        using ITier2Models models = family.Load(default);
        var settings = new Dictionary<string, string>(StringComparer.Ordinal) { [PlateModule.FormatsSetting] = "[]" };

        int kept = 0, right = 0;
        for (int i = Count / 2; i < Count; i++)
        {
            int plateHeight = MinPlate + (int)Math.Round((MaxPlate - MinPlate) * (i / (double)(Count - 1)));
            PlateSample sample = PlateRenderer.RenderVehicle(1, i, Width, Height, plateHeight);
            DecodedFrame frame = Bgr(sample.Image);
            var area = new CutOutArea(new PixelRect(0, 0, Width, Height), PlateModule.DetectorInput / (float)Width);

            // The same picture twice: two frames of a still car, which read alike.
            List<Tier2Finding> found = [];
            for (int k = 0; k < 2; k++)
            {
                found.AddRange(models.Run(new Tier2Frame(frame, area, frame.At) { Settings = settings }, default));
            }

            if (models.Conclude(found) is [{ } read, ..])
            {
                Assert.Contains("\"format\":\"unknown\"", read.ValueJson, StringComparison.Ordinal);
                kept++;
                right += EnrichmentText.Fold(Text(read.ValueJson)) == EnrichmentText.Fold(sample.Text) ? 1 : 0;
            }
        }

        output.WriteLine($"two-frame jobs keeping an unknown-format read: {kept} (measured: {MeasuredUnknownKept}), right when folded {right} (measured: {MeasuredUnknownRight})");
        Assert.True(kept >= MeasuredUnknownKept - Tolerance, $"Kept {kept}, measured {MeasuredUnknownKept}.");
        Assert.True(right >= MeasuredUnknownRight - Tolerance, $"Right {right}, measured {MeasuredUnknownRight}.");
    }

    /// <summary>
    /// The renderer's made-up formats (<see cref="PlateRenderer.Formats"/>, no jurisdiction's) as plate formats, all on: the formats are
    /// data, so a set of invented plates gets invented formats and the decoding is measured as the product runs it.
    /// </summary>
    private static IReadOnlyList<PlateFormat> RenderedFormats()
    {
        IEnumerable<string> formats = PlateRenderer.Formats.Select((layout, i) => $$"""
            {
              "id": "zz-made{{i}}", "country": "ZZ", "kind": "car", "script": "latin", "source": "invented for a test", "enabledByDefault": true,
              "layout": { "lines": 1, "aspect": 4, "regionBox": "none" },
              "sets": [ { "name": "L", "characters": "ABCDEFGHIJKLMNOPQRSTUVWXYZ" }, { "name": "D", "characters": "0123456789" } ],
              "fold": [],
              "fields": [ { "name": "main", "pattern": [{{string.Join(", ", layout.Where(c => c != ' ').Select(c => $"\"{c}\""))}}] } ]
            }
            """);
        return PlateFormats.Parse($$"""{"version": 2, "formats": [{{string.Join(", ", formats)}}]}""");
    }

    private static string Checked(string folder, ModelEntry entry)
    {
        string path = Directory.EnumerateFiles(folder, entry.File!, SearchOption.AllDirectories).First();
        using FileStream stream = File.OpenRead(path);
        Assert.Equal(entry.Sha256, Convert.ToHexStringLower(SHA256.HashData(stream)));
        return path;
    }

    private static string Text(string valueJson) =>
        System.Text.Json.JsonDocument.Parse(valueJson).RootElement.GetProperty("text").GetString() ?? string.Empty;

    private static DecodedFrame Bgr(RgbImage image)
    {
        byte[] bgr = new byte[image.Pixels.Length];
        for (int p = 0; p < bgr.Length; p += 3)
        {
            bgr[p] = image.Pixels[p + 2];
            bgr[p + 1] = image.Pixels[p + 1];
            bgr[p + 2] = image.Pixels[p];
        }

        return new DecodedFrame(DateTimeOffset.UnixEpoch, image.Width, image.Height, bgr, new GreyPlane(160, 120, new byte[160 * 120]));
    }
}

/// <summary>A fact over the plate picks' real files, skipped when they are not on this machine (<c>BULLSEYE_PLATE_MODELS</c>).</summary>
internal sealed class PlateModelsFactAttribute : FactAttribute
{
    public PlateModelsFactAttribute()
    {
        if (Folder is null)
        {
            Skip = "The plate model files are not in git: set BULLSEYE_PLATE_MODELS to a folder holding yolo-v9-t-384-license-plates-end2end.onnx and cct_xs_v2_global.onnx.";
        }
    }

    public static string? Folder =>
        Environment.GetEnvironmentVariable("BULLSEYE_PLATE_MODELS") is { Length: > 0 } path && Directory.Exists(path)
        && Directory.EnumerateFiles(path, "yolo-v9-t-384-license-plates-end2end.onnx", SearchOption.AllDirectories).Any()
        && Directory.EnumerateFiles(path, "cct_xs_v2_global.onnx", SearchOption.AllDirectories).Any()
            ? path
            : null;
}
