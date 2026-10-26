using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Frames;

namespace Bullseye.Ai.Domain.BestFrame;

public static class BestFrameScorer
{
    /// <summary>The box area (a fraction of the frame) from which the area factor stops growing.</summary>
    public const float FullAreaFraction = 0.05f;

    /// <summary>How near the frame edge (a fraction) a box side must be to count as touching it.</summary>
    public const float EdgeMargin = 0.005f;

    /// <summary>The relative sharpness is bounded, so one lucky frame cannot dominate.</summary>
    public const float MaxRelativeSharpness = 2f;

    /// <summary>D15: score × area factor × relative sharpness; × 0.5 when the box touches the frame edge.</summary>
    public static float Score(float detectorScore, Box box, float sharpness, float trackMedianSharpness)
    {
        if (!float.IsFinite(box.X1) || !float.IsFinite(box.Y1) || !float.IsFinite(box.X2) || !float.IsFinite(box.Y2)
            || !float.IsFinite(detectorScore) || float.IsNaN(sharpness) || float.IsNaN(trackMedianSharpness))
        {
            return 0f;
        }

        float area = Math.Max(0f, box.Width) * Math.Max(0f, box.Height);
        float areaFactor = MathF.Sqrt(Math.Clamp(area / FullAreaFraction, 0f, 1f));
        float relative = trackMedianSharpness <= 0f
            ? 1f
            : Math.Clamp(sharpness / trackMedianSharpness, 0f, MaxRelativeSharpness);
        float edge = TouchesEdge(box) ? 0.5f : 1f;
        return detectorScore * areaFactor * relative * edge;
    }

    /// <summary>Variance of a 3 × 3 Laplacian over the box on the grey plane; 0 when the box is under 3 × 3 pixels.</summary>
    public static float Sharpness(GreyPlane plane, Box box)
    {
        if (plane.Width < 3 || plane.Height < 3)
        {
            return 0f;
        }

        ReadOnlySpan<byte> pixels = plane.Pixels.Span;
        int x1 = Math.Clamp((int)MathF.Floor(box.X1 * plane.Width), 0, plane.Width - 1);
        int x2 = Math.Clamp((int)MathF.Ceiling(box.X2 * plane.Width), 0, plane.Width);
        int y1 = Math.Clamp((int)MathF.Floor(box.Y1 * plane.Height), 0, plane.Height - 1);
        int y2 = Math.Clamp((int)MathF.Ceiling(box.Y2 * plane.Height), 0, plane.Height);

        // The kernel needs a neighbour on every side, so the border row and column of the picture are skipped.
        int left = Math.Max(x1, 1), right = Math.Min(x2, plane.Width - 1);
        int top = Math.Max(y1, 1), bottom = Math.Min(y2, plane.Height - 1);
        if (right <= left || bottom <= top)
        {
            return 0f;
        }

        double sum = 0, sumSquares = 0;
        long count = 0;
        for (int y = top; y < bottom; y++)
        {
            int row = y * plane.Width;
            for (int x = left; x < right; x++)
            {
                int index = row + x;
                int laplacian = pixels[index - 1] + pixels[index + 1] + pixels[index - plane.Width] + pixels[index + plane.Width] - (4 * pixels[index]);
                sum += laplacian;
                sumSquares += (double)laplacian * laplacian;
                count++;
            }
        }

        double mean = sum / count;
        return (float)Math.Max(0d, (sumSquares / count) - (mean * mean));
    }

    private static bool TouchesEdge(Box box) =>
        box.X1 <= EdgeMargin || box.Y1 <= EdgeMargin || box.X2 >= 1f - EdgeMargin || box.Y2 >= 1f - EdgeMargin;
}
