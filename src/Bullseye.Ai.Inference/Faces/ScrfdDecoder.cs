using Bullseye.Ai.Domain.Faces;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Inference.Faces;

/// <summary>One stride's outputs of SCRFD: per anchor a score, four distances and five points' offsets, all in strides.</summary>
public sealed record ScrfdLevel(int Stride, float[] Scores, float[] Boxes, float[] Points);

/// <summary>
/// SCRFD's outputs as faces (the 1h spike's <c>Detector.decode_scrfd</c>, as insightface's <c>scrfd.py</c>): at each stride (8, 16, 32)
/// the canvas is a grid of cells with <see cref="Anchors"/> anchors at each cell's top left corner; a box is the anchor's point less and
/// plus its four distances times the stride, a landmark the point plus its offset times the stride. Anchors at or above
/// <see cref="ScoreFloor"/> are kept, overlaps above <see cref="NmsOverlap"/> dropped, and the rest brought back from the canvas to the
/// frame. Pure.
/// </summary>
public static class ScrfdDecoder
{
    /// <summary>The anchors per cell of the insightface packs' SCRFD models.</summary>
    public const int Anchors = 2;

    /// <summary>The least score a face is kept at: the spike's (and insightface's) 0.5, at which SCRFD-500M found the owner's faces (V4).</summary>
    public const float ScoreFloor = 0.5f;

    /// <summary>The overlap (intersection over union) above which a weaker box of the same face is dropped: the spike's 0.4.</summary>
    public const float NmsOverlap = 0.4f;

    /// <summary>The faces, best first, in the frame's pixels.</summary>
    /// <param name="levels">The model's outputs, one per stride.</param>
    /// <param name="side">The canvas's side, in pixels.</param>
    /// <param name="scale">The scale the region was drawn on the canvas at (<see cref="FaceCanvas.For"/>).</param>
    /// <param name="region">Where in the frame the canvas's top left came from.</param>
    /// <exception cref="ArgumentException">An output is shorter than its grid.</exception>
    public static IReadOnlyList<FaceBox> Decode(IReadOnlyList<ScrfdLevel> levels, int side, float scale, PixelRect region)
    {
        ArgumentNullException.ThrowIfNull(levels);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(side);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);
        var found = new List<(float X1, float Y1, float X2, float Y2, float Score, float[] Points)>();
        foreach (ScrfdLevel level in levels)
        {
            int cells = side / level.Stride;
            int count = cells * cells * Anchors;
            if (level.Scores.Length < count || level.Boxes.Length < count * 4 || level.Points.Length < count * 10)
            {
                throw new ArgumentException($"SCRFD's stride {level.Stride} output is shorter than its {cells} x {cells} grid.", nameof(levels));
            }

            for (int i = 0; i < count; i++)
            {
                float score = level.Scores[i];
                if (!(score >= ScoreFloor))
                {
                    continue;
                }

                int cell = i / Anchors;
                float cx = cell % cells * level.Stride, cy = cell / cells * level.Stride;
                ReadOnlySpan<float> box = level.Boxes.AsSpan(i * 4, 4);
                float[] points = new float[10];
                for (int p = 0; p < 5; p++)
                {
                    points[2 * p] = cx + (level.Points[(i * 10) + (2 * p)] * level.Stride);
                    points[(2 * p) + 1] = cy + (level.Points[(i * 10) + (2 * p) + 1] * level.Stride);
                }

                found.Add((cx - (box[0] * level.Stride), cy - (box[1] * level.Stride), cx + (box[2] * level.Stride), cy + (box[3] * level.Stride), score, points));
            }
        }

        found.Sort((a, b) => b.Score.CompareTo(a.Score));
        var kept = new List<(float X1, float Y1, float X2, float Y2, float Score, float[] Points)>();
        foreach (var face in found)
        {
            if (kept.TrueForAll(other => Overlap(face.X1, face.Y1, face.X2, face.Y2, other.X1, other.Y1, other.X2, other.Y2) <= NmsOverlap))
            {
                kept.Add(face);
            }
        }

        var faces = new List<FaceBox>(kept.Count);
        foreach (var face in kept)
        {
            int x1 = region.X + (int)MathF.Round(face.X1 / scale), y1 = region.Y + (int)MathF.Round(face.Y1 / scale);
            int x2 = region.X + (int)MathF.Round(face.X2 / scale), y2 = region.Y + (int)MathF.Round(face.Y2 / scale);
            if (x2 <= x1 || y2 <= y1)
            {
                continue;
            }

            var landmarks = new FacePoint[5];
            for (int p = 0; p < 5; p++)
            {
                landmarks[p] = new FacePoint(region.X + (face.Points[2 * p] / scale), region.Y + (face.Points[(2 * p) + 1] / scale));
            }

            faces.Add(new FaceBox(new PixelRect(x1, y1, x2 - x1, y2 - y1), face.Score, landmarks));
        }

        return faces;
    }

    private static float Overlap(float ax1, float ay1, float ax2, float ay2, float bx1, float by1, float bx2, float by2)
    {
        float w = MathF.Max(0, MathF.Min(ax2, bx2) - MathF.Max(ax1, bx1));
        float h = MathF.Max(0, MathF.Min(ay2, by2) - MathF.Max(ay1, by1));
        float inter = w * h;
        float union = ((ax2 - ax1) * (ay2 - ay1)) + ((bx2 - bx1) * (by2 - by1)) - inter;
        return union <= 0 ? 0 : inter / union;
    }
}
