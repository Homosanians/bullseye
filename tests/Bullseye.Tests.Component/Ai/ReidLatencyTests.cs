using System.Diagnostics;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Faces;
using Bullseye.Ai.Inference;
using Bullseye.Ai.Inference.Faces;
using Xunit.Abstractions;

namespace Bullseye.Tests.Component.Ai;

/// <summary>
/// 1h Task 5's benchmark hook: the CPU time per person crop of an OSNet re-ID export through ONNX Runtime on one thread (D22), and that
/// two crops of one picture agree. The file is not in git: set <c>BULLSEYE_REID_MODEL</c> to an export of
/// <c>tools/ModelExport/osnet_reid.py</c>. The figure is this machine's, not the owner's server's.
/// </summary>
public sealed class ReidLatencyTests(ITestOutputHelper output)
{
    private static readonly string? ModelPath = Environment.GetEnvironmentVariable("BULLSEYE_REID_MODEL");

    [ReidModelFact]
    public void An_osnet_export_embeds_a_crop_on_one_cpu_thread()
    {
        ModelEntry entry = new(
            BodyReid.OsnetX025, "local", ReidFamily.Name, Path.GetFileName(ModelPath!), null,
            BodyReid.InputWidth, BodyReid.InputHeight, ModelEntry.StretchResize, ModelEntry.Rgb, 1 / 255f,
            [0.485f, 0.456f, 0.406f], [0.229f, 0.224f, 0.225f], [], [], "MIT", null, "Market-1501, MSMT17", ["onnx"], Task: BodyReid.Task);
        using IBodyEmbedder embedder = ReidFamily.Create(entry, ModelPath!, new DetectorOptions { DeviceOrder = [InferenceRuntimes.Cpu] }, default);

        // A 96 x 240 crop of a striped figure, about a person at 1080p a few metres away.
        const int width = 96, height = 240;
        byte[] crop = new byte[width * height * 3];
        for (int i = 0; i < crop.Length; i++)
        {
            crop[i] = (byte)((i / 3 / width % 40 < 20 ? 200 : 40) + (i % 3 * 10));
        }

        float[] first = embedder.Embed(crop, width, height, default);
        const int runs = 200;
        var clock = Stopwatch.StartNew();
        float[] last = first;
        for (int i = 0; i < runs; i++)
        {
            last = embedder.Embed(crop, width, height, default);
        }

        clock.Stop();
        double perCrop = clock.Elapsed.TotalMilliseconds / runs;
        output.WriteLine($"{entry.Name} on {embedder.Device}: {perCrop:0.00} ms per crop (resize included), {first.Length} values, one thread");
        Assert.Equal(BodyReid.Dim, first.Length);
        Assert.Equal(1, BodyReid.Cosine(BodyReid.Normalise(first), BodyReid.Normalise(last)), 4);
    }
}

/// <summary>Skips unless <c>BULLSEYE_REID_MODEL</c> names an OSNet ONNX file on this machine.</summary>
internal sealed class ReidModelFactAttribute : FactAttribute
{
    public ReidModelFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("BULLSEYE_REID_MODEL") is not { } path || !File.Exists(path))
        {
            Skip = "No re-ID model is in git: set BULLSEYE_REID_MODEL to an osnet_x0_25 ONNX export (tools/ModelExport/osnet_reid.py).";
        }
    }
}
