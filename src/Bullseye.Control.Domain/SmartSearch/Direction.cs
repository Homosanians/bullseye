using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Tier2;

namespace Bullseye.Control.Domain.SmartSearch;

/// <summary>
/// Which way a track went, as the camera sees it (1g D3, D5's <c>direction</c>), from its stored paths (D8): towards or away when its box
/// grew or shrank by <see cref="Growth"/>, else by its ground point's travel: left or right across the picture, towards or away down or up
/// it, still when it travelled less than <see cref="MoveDistance"/>. Without a ground-point path, the bottom middle of each box stands for
/// it. Pure.
/// </summary>
public static class Direction
{
    public const string Towards = "towards", Away = "away", Left = "left", Right = "right", Still = "still";

    /// <summary>How far, as a fraction of the picture, the ground point must travel from the first record to the last to count as moving.</summary>
    public const float MoveDistance = 0.05f;

    /// <summary>
    /// How much the box's area must grow from the first record to the last (or shrink by its inverse) to say towards (away). A person
    /// crossing the picture changes little; one walking up to the camera grows several times.
    /// </summary>
    public const double Growth = 1.5;

    /// <summary>The track's direction, or null when its paths hold fewer than two records (nothing to tell a way from).</summary>
    /// <param name="boxPath">The box path as stored (D8: a version byte, then int32 ms and four uint16 fractions per box).</param>
    /// <param name="groundPointPath">The ground-point path as stored (D8: a version byte, then int32 ms and two uint16 fractions per point).</param>
    public static string? Of(byte[]? boxPath, byte[]? groundPointPath)
    {
        IReadOnlyList<(int Ms, float X1, float Y1, float X2, float Y2)> boxes = Tier2Moments.Boxes(boxPath);
        IReadOnlyList<GroundPoint> points = groundPointPath is null ? [] : GroundTravel.Read(groundPointPath);
        if (points.Count < 2)
        {
            points = [.. boxes.Select(box => new GroundPoint(box.Ms, (box.X1 + box.X2) / 2, box.Y2))];
        }

        if (points.Count < 2)
        {
            return null;
        }

        if (boxes.Count >= 2)
        {
            double first = Area(boxes[0]), last = Area(boxes[^1]);
            if (first > 0 && last > 0)
            {
                double ratio = last / first;
                if (ratio >= Growth)
                {
                    return Towards;
                }

                if (ratio <= 1 / Growth)
                {
                    return Away;
                }
            }
        }

        float dx = points[^1].X - points[0].X, dy = points[^1].Y - points[0].Y;
        if (MathF.Max(MathF.Abs(dx), MathF.Abs(dy)) < MoveDistance)
        {
            return Still;
        }

        return MathF.Abs(dx) >= MathF.Abs(dy) ? (dx < 0 ? Left : Right) : (dy > 0 ? Towards : Away);
    }

    private static double Area((int Ms, float X1, float Y1, float X2, float Y2) box) => Math.Max(0f, box.X2 - box.X1) * (double)Math.Max(0f, box.Y2 - box.Y1);
}
