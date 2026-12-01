using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Domain.Faces;

/// <summary>
/// The head crop of a person's box: its top <see cref="Share"/>, widened, so a near face keeps its pixels on the
/// detector's canvas where the whole box would be shrunk onto it. The normal pass and the measurement (<see cref="FaceMeasure"/>) read the
/// same crop. Pure.
/// </summary>
public static class FaceHead
{
    /// <summary>The share of the person's box, from its top, the head crop takes.</summary>
    public const double Share = 0.3;

    /// <summary>How much the head crop is widened on each side, as a share of the person box's width (a turned or leaning head).</summary>
    public const double Widen = 0.25;

    /// <summary>How far above the person's box the head crop reaches, as a share of its height (a box that clips the top of the head).</summary>
    public const double Above = 0.1;

    /// <summary>The head crop of a person's box in the frame's pixels, inside the frame; null when none of it is.</summary>
    public static PixelRect? Region(PixelRect person, int width, int height)
    {
        int widen = (int)Math.Round(person.Width * Widen);
        int above = (int)Math.Round(person.Height * Above);
        int x1 = Math.Clamp(person.X - widen, 0, width), y1 = Math.Clamp(person.Y - above, 0, height);
        int x2 = Math.Clamp(person.Right + widen, 0, width), y2 = Math.Clamp(person.Y + (int)Math.Round(person.Height * Share), 0, height);
        return x2 > x1 && y2 > y1 ? new PixelRect(x1, y1, x2 - x1, y2 - y1) : null;
    }
}
