using Bullseye.Ai.Domain.Faces;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// 1h Task 4: the face quality rules of the spike's V2 (size, sharpness, pose, times the detector's score). The reference values are the
/// spike's <c>pose_score</c> and <c>rule_quality</c> run on the same inputs (<c>tools/Tier2Spike/bench/faces_bench.py</c>, PR 370).
/// </summary>
public sealed class FaceQualityTests
{
    [Fact]
    public void Pose_is_the_spike_s_yaw_plus_roll()
    {
        FacePoint[] points = [new(100.3f, 80.1f), new(140.7f, 82.5f), new(121.2f, 105.0f), new(104.9f, 125.3f), new(137.6f, 126.8f)];

        Assert.Equal(0.09284542500972748, FaceQuality.Pose(points), 5);
        Assert.InRange(FaceQuality.Pose(FaceAlign.Template), 0.0, 0.02);
    }

    [Fact]
    public void The_score_is_the_spike_s_rule()
    {
        // faces_bench.py rule_quality(68, 150.0, pose_score(kps), 0.8).
        Assert.Equal(0.18143091499805453, FaceQuality.Score(68, 150.0, 0.09284542500972748, 0.8), 9);

        // Each part is clipped to 0..1: a face of 24 px or less, or a pose of 1 or more, scores 0; sharpness above 300 counts as 300.
        Assert.Equal(0.0, FaceQuality.Score(24, 1000, 0, 1));
        Assert.Equal(0.0, FaceQuality.Score(112, 1000, 1.2, 1));
        Assert.Equal(0.9, FaceQuality.Score(200, 1000, 0, 0.9), 9);
    }

    [Fact]
    public void Sharpness_is_the_variance_of_the_grey_crop_s_laplacian()
    {
        const int size = FaceAlign.Size;

        // A flat crop has none.
        Assert.Equal(0.0, FaceQuality.Sharpness(Stripes(size, 128, 128), size));

        // Columns alternating a and b: every pixel's Laplacian is 2(b - a) or 2(a - b), the border reflected (OpenCV's default), so the
        // variance is (2(b - a))^2.
        Assert.Equal(510.0 * 510.0, FaceQuality.Sharpness(Stripes(size, 0, 255), size), 6);
        Assert.Equal(100.0, FaceQuality.Sharpness(Stripes(size, 100, 105), size), 6);
    }

    private static byte[] Stripes(int size, byte a, byte b)
    {
        byte[] bgr = new byte[size * size * 3];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                byte value = x % 2 == 0 ? a : b;
                int at = ((y * size) + x) * 3;
                bgr[at] = bgr[at + 1] = bgr[at + 2] = value;
            }
        }

        return bgr;
    }
}
