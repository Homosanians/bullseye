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
/// 1f Task 11: the plate family end to end on the picks' real files (oim-v9t-384 into fpo-cct-xs-v1) over Task 1's synthetic set, rendered
/// here from the same seed (<c>tools/PlateFixtures</c>: seed 1, 500 vehicle pictures of 640 x 480, plates 10 to 60 px). The files are not
/// in git: set <c>BULLSEYE_PLATE_MODELS</c> to a folder holding them (searched below it), for example
/// <c>BULLSEYE_PLATE_MODELS=.superpowers/models-1f-task1 dotnet test tests/Bullseye.Tests.Component --filter PlatePipelineTests</c>.
/// No real plate is involved.
/// </summary>
public sealed class PlatePipelineTests(ITestOutputHelper output)
{
    private const string DetectorName = "oim-v9t-384";
    private const string ReaderName = "fpo-cct-xs-v1";
    private const int Count = 500, Width = 640, Height = 480, MinPlate = 10, MaxPlate = 60;

    /// <summary>
    /// Task 1's end-to-end figure for this pair (the 1f spike notes, "End to end"): 409 of 500 folded (Q4), 348
    /// exact, in Python with OpenCV's resize. The C# pipeline must reach it within a few reads (its resize rounds a little differently).
    /// </summary>
    private const int Task1Folded = 409, Task1Exact = 348, Tolerance = 10;

    [PlateModelsFact]
    public void The_plate_pipeline_reads_rendered_plates_as_well_as_task_1_measured()
    {
        string folder = PlateModelsFactAttribute.Folder!;
        IReadOnlyList<ModelEntry> catalogue = PlateModelFiles.Entries(Path.Combine(AppContext.BaseDirectory, "models"));
        ModelEntry detector = catalogue.Single(entry => entry.Name == DetectorName);
        ModelEntry reader = catalogue.Single(entry => entry.Name == ReaderName);
        var options = new DetectorOptions { DeviceOrder = [InferenceRuntimes.Cpu] };
        var family = new PlateTier2Family(cancellation => new PlateStages(
            PlateDetectorFamily.Create(detector, Checked(folder, detector), options, cancellation),
            PlateOcrFamily.Create(reader, Checked(folder, reader), options, cancellation)));
        using ITier2Models models = family.Load(default);

        int exact = 0, folded = 0;
        var reads = new List<(double Confidence, bool Right)>();
        for (int i = 0; i < Count; i++)
        {
            int plateHeight = MinPlate + (int)Math.Round((MaxPlate - MinPlate) * (i / (double)(Count - 1)));
            PlateSample sample = PlateRenderer.RenderVehicle(1, i, Width, Height, plateHeight);
            DecodedFrame frame = Bgr(sample.Image);

            // Task 1 handed the whole picture to the detector and read every plate, whatever its height.
            var area = new CutOutArea(new PixelRect(0, 0, Width, Height), PlateModule.DetectorInput / (float)Width);
            IReadOnlyList<Tier2Finding> found = models.Run(new Tier2Frame(frame, area, frame.At), default);
            IReadOnlyList<Tier2Conclusion> concluded = models.Conclude(found);
            string text = concluded is [{ } read] ? Text(read.ValueJson) : string.Empty;
            if (concluded is [{ } kept])
            {
                reads.Add((kept.Confidence, text == sample.Text));
            }

            exact += text == sample.Text ? 1 : 0;
            folded += EnrichmentText.Fold(text) == EnrichmentText.Fold(sample.Text) ? 1 : 0;
        }

        output.WriteLine($"exact {exact}/{Count} (Task 1: {Task1Exact}), folded {folded}/{Count} (Task 1: {Task1Folded}) on {models.Device}");

        // plates.min_confidence against the read's confidence (the lowest character's), beside Task 1's on the mean character's:
        // >= 0.80 kept 424 (82 % right), >= 0.90 kept 408 (85 %), >= 0.95 kept 377 (88 %). Measured here (2026-11-10, CPU) on the lowest:
        // 0.50 kept 417 (83 %), 0.60 kept 395 (86 %), 0.70 kept 375 (88 %), 0.80 kept 356 (89 %), 0.90 kept 330 (91 %), 0.95 kept 302 (92 %).
        // So 0.90 keeps fewer and surer reads than Task 1's 0.90 did; about 0.60 keeps what it kept. The default is the owner's call.
        foreach (double threshold in new[] { 0.50, 0.60, 0.70, 0.80, 0.90, 0.95 })
        {
            (double Confidence, bool Right)[] kept = [.. reads.Where(read => read.Confidence >= threshold)];
            output.WriteLine($">= {threshold:0.00}: kept {kept.Length}, right {kept.Count(read => read.Right)} ({(kept.Length == 0 ? 0 : 100.0 * kept.Count(read => read.Right) / kept.Length):0}%)");
        }

        Assert.True(folded >= Task1Folded - Tolerance, $"Folded {folded}/{Count}, Task 1 measured {Task1Folded}.");
        Assert.True(exact >= Task1Exact - Tolerance, $"Exact {exact}/{Count}, Task 1 measured {Task1Exact}.");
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
            Skip = "The plate model files are not in git: set BULLSEYE_PLATE_MODELS to a folder holding yolo-v9-t-384-license-plates-end2end.onnx and cct_xs_v1_global.onnx.";
        }
    }

    public static string? Folder =>
        Environment.GetEnvironmentVariable("BULLSEYE_PLATE_MODELS") is { Length: > 0 } path && Directory.Exists(path)
        && Directory.EnumerateFiles(path, "yolo-v9-t-384-license-plates-end2end.onnx", SearchOption.AllDirectories).Any()
        && Directory.EnumerateFiles(path, "cct_xs_v1_global.onnx", SearchOption.AllDirectories).Any()
            ? path
            : null;
}
