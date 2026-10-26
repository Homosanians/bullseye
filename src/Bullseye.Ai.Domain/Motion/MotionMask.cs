using Bullseye.Ai.Domain.Zones;

namespace Bullseye.Ai.Domain.Motion;

/// <summary>
/// The camera's motion-mask zones drawn on the grey plane: a pixel is masked when its centre lies in any
/// of the polygons. Server motion clears masked pixels before it counts the change.
/// </summary>
public sealed class MotionMask
{
    private readonly Polygon[] _polygons;
    private readonly bool[] _masked;

    private MotionMask(Polygon[] polygons, int width, int height)
    {
        _polygons = polygons;
        Width = width;
        Height = height;
        _masked = new bool[width * height];

        int unmasked = 0;
        for (int y = 0; y < height; y++)
        {
            float fy = (y + 0.5f) / height;
            for (int x = 0; x < width; x++)
            {
                float fx = (x + 0.5f) / width;
                bool masked = false;
                foreach (Polygon polygon in polygons)
                {
                    if (polygon.Contains(fx, fy))
                    {
                        masked = true;
                        break;
                    }
                }

                _masked[(y * width) + x] = masked;
                unmasked += masked ? 0 : 1;
            }
        }

        UnmaskedCount = unmasked;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>The pixels that count; the changed share is a share of these.</summary>
    public int UnmaskedCount { get; }

    internal ReadOnlySpan<bool> Masked => _masked;

    /// <summary>Draws <paramref name="masks"/> (the camera's motion_mask zones; none for an empty list) on a plane of this size.</summary>
    public static MotionMask From(IReadOnlyList<Polygon> masks, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(masks);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        return new MotionMask([.. masks], width, height);
    }

    public bool IsMasked(int x, int y) => _masked[(y * Width) + x];

    /// <summary>The same polygons drawn on another plane size; this mask itself when the size is the same.</summary>
    public MotionMask ForSize(int width, int height) =>
        width == Width && height == Height ? this : From(_polygons, width, height);
}
