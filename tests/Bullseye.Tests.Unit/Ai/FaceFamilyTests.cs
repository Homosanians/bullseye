using System.Text.Json;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Faces;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Testing;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// 1h Task 4: the face family over <see cref="FakeFaceFamily"/>: the least face size, the refusal of an enhanced picture, the best three
/// crops by quality and their unit vectors. Synthetic faces only: a patch whose red is the face's id and whose green and blue checks set
/// its sharpness.
/// </summary>
public sealed class FaceFamilyTests
{
    private const int Width = 320, Height = 240;
    private static readonly DateTimeOffset T0 = new(2026, 11, 23, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_least_size_is_the_catalogue_s_setting()
    {
        Assert.Equal(SettingPaths.FaceMinSize, FaceModule.MinSizeSetting);
        Assert.Equal(0, FaceTier2Family.MinSize(new Dictionary<string, string>()));
        Assert.Equal(32, FaceTier2Family.MinSize(new Dictionary<string, string> { [SettingPaths.FaceMinSize] = "32" }));
    }

    [Fact]
    public void A_face_below_min_size_is_not_embedded()
    {
        var small = new PixelRect(20, 20, 24, 24);
        var large = new PixelRect(120, 20, 40, 40);
        var family = new FakeFaceFamily { Faces = [new FakeFace(small, 0.9), new FakeFace(large, 0.9)] };
        using ITier2Models models = family.Load(default);
        byte[] bgr = new byte[Width * Height * 3];
        FakeFaceFamily.Paint(bgr, Width, small, id: 10, contrast: 40);
        FakeFaceFamily.Paint(bgr, Width, large, id: 20, contrast: 40);

        IReadOnlyList<Tier2Finding> found = models.Run(Frame(bgr, minSize: "32"), default);
        IReadOnlyList<Tier2Conclusion> answer = models.Conclude(found);

        Tier2Finding face = Assert.Single(found);
        Assert.Equal(large, face.Crop);
        Assert.Equal(40, JsonDocument.Parse(face.ValueJson).RootElement.GetProperty("size_px").GetInt32());
        Assert.Single(answer);
        Assert.Single(family.Aligned);
    }

    [Fact]
    public void An_input_flagged_enhanced_is_refused()
    {
        var rect = new PixelRect(100, 60, 112, 112);
        var family = new FakeFaceFamily { Faces = [new FakeFace(rect, 0.9)] };
        using ITier2Models models = family.Load(default);
        byte[] bgr = new byte[Width * Height * 3];
        FakeFaceFamily.Paint(bgr, Width, rect, id: 10, contrast: 40);

        IReadOnlyList<Tier2Finding> found = models.Run(Frame(bgr) with { Enhanced = true }, default);

        Assert.Empty(found);
        Assert.Empty(models.Conclude(found));
        Assert.Equal(0, family.Detections);
        Assert.Empty(family.Aligned);
    }

    [Fact]
    public void The_best_three_crops_by_quality_are_embedded()
    {
        var rect = new PixelRect(100, 60, 112, 112);
        var family = new FakeFaceFamily { Faces = [new FakeFace(rect, 0.9)] };
        using ITier2Models models = family.Load(default);

        // One face per frame, the same person, sharper in frames 3, 4 and 1 (in that order).
        byte[] contrasts = [1, 3, 2, 5, 4];
        var found = new List<Tier2Finding>();
        foreach (byte contrast in contrasts)
        {
            byte[] bgr = new byte[Width * Height * 3];
            FakeFaceFamily.Paint(bgr, Width, rect, id: 50, contrast: contrast);
            found.AddRange(models.Run(Frame(bgr), default));
        }

        IReadOnlyList<Tier2Conclusion> answer = models.Conclude(found);

        Assert.Equal(5, found.Count);
        Assert.Equal([3, 4, 1], answer.Select(conclusion => conclusion.Finding));
        Assert.Equal(FaceModule.BestCrops, family.Aligned.Count);
        double[] quality = [.. found.Select(finding => JsonDocument.Parse(finding.ValueJson).RootElement.GetProperty("quality").GetDouble())];
        Assert.True(quality[3] > quality[4] && quality[4] > quality[1] && quality[1] > quality[2] && quality[2] > quality[0]);
    }

    [Fact]
    public void Vectors_are_unit_length()
    {
        var rect = new PixelRect(100, 60, 112, 112);
        var family = new FakeFaceFamily { Faces = [new FakeFace(rect, 0.9)] };
        using ITier2Models models = family.Load(default);
        var found = new List<Tier2Finding>();
        foreach (byte id in new byte[] { 40, 90 })
        {
            byte[] bgr = new byte[Width * Height * 3];
            FakeFaceFamily.Paint(bgr, Width, rect, id, contrast: 40);
            found.AddRange(models.Run(Frame(bgr), default));
        }

        IReadOnlyList<Tier2Conclusion> answer = models.Conclude(found);

        Assert.Equal(2, answer.Count);
        Assert.All(answer, conclusion =>
        {
            float[] vector = Assert.IsType<float[]>(conclusion.Vector);
            Assert.Equal(FakeFaceFamily.Dimensions, vector.Length);
            Assert.Equal(1.0, Math.Sqrt(vector.Sum(v => (double)v * v)), 5);
        });

        // A face's vector is its id's, so the same synthetic person gives the same vector; the vectors carry the embedder's name.
        Assert.Equal(1.0, Cosine(FakeFaceFamily.VectorOf(40), answer.Single(c => c.Finding == 0).Vector!), 5);
        Assert.Equal(1.0, Cosine(FakeFaceFamily.VectorOf(90), answer.Single(c => c.Finding == 1).Vector!), 5);
        Assert.True(Cosine(FakeFaceFamily.VectorOf(40), FakeFaceFamily.VectorOf(90)) < 0.5);
        Assert.Equal(FakeFaceFamily.EmbedModel, models.Model);
    }

    [Fact]
    public void The_job_s_cancellation_stops_the_embedding()
    {
        var rect = new PixelRect(100, 60, 112, 112);
        var family = new FakeFaceFamily { Faces = [new FakeFace(rect, 0.9)] };
        using ITier2Models models = family.Load(default);
        byte[] bgr = new byte[Width * Height * 3];
        FakeFaceFamily.Paint(bgr, Width, rect, id: 10, contrast: 40);
        IReadOnlyList<Tier2Finding> found = models.Run(Frame(bgr), default);

        Assert.ThrowsAny<OperationCanceledException>(() => models.Conclude(found, new CancellationToken(canceled: true)));
        Assert.Empty(family.Aligned);
    }

    private static double Cosine(float[] a, float[] b) => a.Zip(b, (x, y) => (double)x * y).Sum();

    private static Tier2Frame Frame(byte[] bgr, string? minSize = null)
    {
        var frame = new DecodedFrame(T0, Width, Height, bgr, new GreyPlane(8, 8, new byte[64]));
        var settings = new Dictionary<string, string>(StringComparer.Ordinal);
        if (minSize is not null)
        {
            settings[FaceModule.MinSizeSetting] = minSize;
        }

        return new Tier2Frame(frame, CutOut.Around(new Box(0.25f, 0.2f, 0.75f, 0.9f), Width, Height, FaceModule.DetectorInput), T0)
        {
            Settings = settings,
            Target = new PixelRect(10, 10, 300, 220),
            Label = "person",
        };
    }
}
