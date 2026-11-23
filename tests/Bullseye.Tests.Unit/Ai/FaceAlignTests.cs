using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Faces;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Testing;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// 1h Task 4: the five-point alignment to ArcFace's 112 px template. The reference values are the spike's own <c>similarity()</c>
/// (Umeyama, as insightface's alignment) run on the same points (<c>tools/Tier2Spike/bench/faces_bench.py</c>, PR 370).
/// </summary>
public sealed class FaceAlignTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 23, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_transform_is_the_spike_s_for_the_same_points()
    {
        FacePoint[] points = [new(100.3f, 80.1f), new(140.7f, 82.5f), new(121.2f, 105.0f), new(104.9f, 125.3f), new(137.6f, 126.8f)];

        Similarity m = FaceAlign.ToTemplate(points);

        // faces_bench.py similarity(kps, ARCFACE_DST): [[0.8957664, 0.0150073, -53.867687], [-0.0150073, 0.8957664, -19.390194]].
        Assert.Equal(0.8957664, m.A, 5);
        Assert.Equal(-0.0150073, m.B, 5);
        Assert.Equal(-53.867687, m.Tx, 3);
        Assert.Equal(-19.390194, m.Ty, 3);
    }

    [Fact]
    public void A_face_twice_the_template_s_size_maps_at_half_scale()
    {
        FacePoint[] points = [.. FaceAlign.Template.Select(p => new FacePoint((p.X * 2) + 300, (p.Y * 2) + 200))];

        Similarity m = FaceAlign.ToTemplate(points);

        Assert.Equal(0.5, m.A, 6);
        Assert.Equal(0.0, m.B, 6);
        Assert.Equal(-150.0, m.Tx, 3);
        Assert.Equal(-100.0, m.Ty, 3);
    }

    [Fact]
    public void Alignment_resamples_from_the_original_pixels_and_never_upscales()
    {
        // A 224 px face whose landmarks are twice the template's: each aligned pixel (x, y) is the original frame's (2x + 300, 2y + 200).
        // The frame holds a one-pixel pattern that any scaled-down copy (the detector's canvas) would blur away.
        const int width = 800, height = 600;
        byte[] bgr = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int at = ((y * width) + x) * 3;
                bgr[at] = (byte)((x * 7) + (y * 13));
                bgr[at + 1] = (byte)((x + y) % 2 == 0 ? 30 : 220);
                bgr[at + 2] = (byte)(x ^ y);
            }
        }

        var face = new PixelRect(300, 200, 224, 224);
        var family = new FakeFaceFamily { Faces = [new FakeFace(face, 0.9)] };
        using ITier2Models models = family.Load(default);
        var frame = new Tier2Frame(
            new DecodedFrame(T0, width, height, bgr, new GreyPlane(8, 8, new byte[64])),
            CutOut.Around(new Bullseye.Ai.Domain.Detection.Box(0.3f, 0.3f, 0.7f, 0.9f), width, height, FaceModule.DetectorInput),
            T0) { Target = new PixelRect(250, 150, 330, 420) };
        Assert.True(frame.Area.Scale < 1f);

        IReadOnlyList<Tier2Finding> found = models.Run(frame, default);
        models.Conclude(found);

        byte[] aligned = Assert.Single(family.Aligned);
        Assert.Equal(FaceAlign.Size * FaceAlign.Size * 3, aligned.Length);
        for (int y = 0; y < FaceAlign.Size; y += 5)
        {
            for (int x = 0; x < FaceAlign.Size; x += 3)
            {
                int source = ((((2 * y) + 200) * width) + (2 * x) + 300) * 3;
                int target = ((y * FaceAlign.Size) + x) * 3;
                Assert.Equal(bgr[source], aligned[target]);
                Assert.Equal(bgr[source + 1], aligned[target + 1]);
                Assert.Equal(bgr[source + 2], aligned[target + 2]);
            }
        }

        // The detector's canvas is never larger than the region it is handed: a small region keeps its own pixels, a large one is scaled down.
        Assert.Equal((128, 1f), FaceCanvas.For(100, 120, FaceModule.DetectorInput));
        (int side, float scale) = FaceCanvas.For(900, 600, FaceModule.DetectorInput);
        Assert.Equal(FaceModule.DetectorInput, side);
        Assert.Equal(320f / 900f, scale, 5);
    }

    [Fact]
    public void Pixels_outside_the_frame_are_black()
    {
        const int width = 64, height = 64;
        byte[] bgr = Enumerable.Repeat((byte)200, width * height * 3).ToArray();
        byte[] aligned = new byte[FaceAlign.Size * FaceAlign.Size * 3];

        // The template's points at half size, shifted so the face's top left lies outside the frame: aligned (0, 0) is the frame's
        // (-20, -20), aligned (111, 111) its (35.5, 35.5).
        FacePoint[] points = [.. FaceAlign.Template.Select(p => new FacePoint((p.X / 2) - 20, (p.Y / 2) - 20))];
        FaceAlign.Warp(bgr, width, height, FaceAlign.ToTemplate(points), aligned);

        Assert.Equal(0, aligned[0]);
        Assert.Equal(200, aligned[(((FaceAlign.Size - 1) * FaceAlign.Size) + FaceAlign.Size - 1) * 3]);
    }
}
