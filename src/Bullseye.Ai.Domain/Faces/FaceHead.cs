using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Domain.Faces;

/// <summary>
/// The head crop of a person's box: its top <see cref="Share"/>, widened, so a near face keeps its pixels on the
/// detector's canvas where the whole box would be shrunk onto it. A box cut at the picture's bottom is shorter than the person, so the
/// crop reaches down by the box's width too (<see cref="WidthReach"/>). The normal pass and the measurement (<see cref="FaceMeasure"/>)
/// read the same crop. Pure.
/// </summary>
public static class FaceHead
{
    /// <summary>The share of the person's box, from its top, the head crop takes.</summary>
    public const double Share = 0.3;

    /// <summary>How much the head crop is widened on each side, as a share of the person box's width (a turned or leaning head).</summary>
    public const double Widen = 0.25;

    /// <summary>How far above the person's box the head crop reaches, as a share of its height (a box that clips the top of the head).</summary>
    public const double Above = 0.1;

    /// <summary>
    /// How far below its top the head crop of a box cut at the bottom reaches at least, as a share of the box's width: a person's box is
    /// about a third as wide as they are tall and their face about an eighth, so the chin lies within half the width; 0.8 leaves room for
    /// a box without arms. Cut at the feet, at the knees or at the chest, the width stays the person's while the height does not.
    /// </summary>
    public const double WidthReach = 0.8;

    /// <summary>How near the picture's edge (a fraction) a box side must be to count as cut: the control host's <c>Tier2Moments.EdgeMargin</c>.</summary>
    public const float EdgeMargin = 0.005f;

    /// <summary>Whether the person's box reaches the picture's bottom edge: a person nearest the camera, their feet out of the picture.</summary>
    public static bool CutAtBottom(PixelRect person, int height) => person.Bottom >= (1 - EdgeMargin) * height;

    /// <summary>
    /// Whether the person stands upright enough for the head to lie at the box's top: a box at least <see cref="FaceModule.UprightRatio"/>
    /// times as tall as wide, or, cut at the picture's bottom, at least as tall as wide (only the visible top part shows; a person lying
    /// there is wider than tall).
    /// </summary>
    public static bool Upright(PixelRect person, int height) =>
        person.Height >= (CutAtBottom(person, height) ? 1.0 : FaceModule.UprightRatio) * person.Width;

    /// <summary>The head crop of a person's box in the frame's pixels, inside the frame; null when none of it is.</summary>
    public static PixelRect? Region(PixelRect person, int width, int height)
    {
        int widen = (int)Math.Round(person.Width * Widen);
        int above = (int)Math.Round(person.Height * Above);
        int reach = (int)Math.Round(person.Height * Share);
        if (CutAtBottom(person, height))
        {
            reach = Math.Max(reach, (int)Math.Round(person.Width * WidthReach));
        }

        int x1 = Math.Clamp(person.X - widen, 0, width), y1 = Math.Clamp(person.Y - above, 0, height);
        int x2 = Math.Clamp(person.Right + widen, 0, width), y2 = Math.Clamp(person.Y + reach, 0, height);
        return x2 > x1 && y2 > y1 ? new PixelRect(x1, y1, x2 - x1, y2 - y1) : null;
    }
}
