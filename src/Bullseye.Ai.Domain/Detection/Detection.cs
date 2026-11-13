namespace Bullseye.Ai.Domain.Detection;

/// <summary>A box in fractions of the frame (0..1): the top left corner and the bottom right one.</summary>
public readonly record struct Box(float X1, float Y1, float X2, float Y2)
{
    public float Width => X2 - X1;

    public float Height => Y2 - Y1;

    /// <summary>The bottom centre of the box: the point that is tested against a zone, never the overlap.</summary>
    public (float X, float Y) GroundPoint => ((X1 + X2) / 2f, Y2);

    /// <summary>
    /// Where the camera's own move puts the box in the picture: a zoom by <paramref name="scale"/> about the middle of the
    /// picture (0.5, 0.5), which moves the centre away from the middle and multiplies the size, then a move by <paramref name="dx"/> and
    /// <paramref name="dy"/> (fractions of the frame).
    /// </summary>
    public Box Shifted(float dx, float dy, float scale)
    {
        float cx = 0.5f + (scale * (((X1 + X2) / 2f) - 0.5f)) + dx, cy = 0.5f + (scale * (((Y1 + Y2) / 2f) - 0.5f)) + dy;
        float halfWidth = Width * scale / 2f, halfHeight = Height * scale / 2f;
        return new Box(cx - halfWidth, cy - halfHeight, cx + halfWidth, cy + halfHeight);
    }

    /// <summary>The area of the overlap over the area of the union; 0 for boxes that do not overlap, and for empty ones.</summary>
    public static float IoU(Box a, Box b)
    {
        float width = Math.Min(a.X2, b.X2) - Math.Max(a.X1, b.X1);
        float height = Math.Min(a.Y2, b.Y2) - Math.Max(a.Y1, b.Y1);
        if (width <= 0f || height <= 0f)
        {
            return 0f;
        }

        float overlap = width * height;
        float union = (a.Width * a.Height) + (b.Width * b.Height) - overlap;
        return union <= 0f ? 0f : overlap / union;
    }
}

/// <summary>One thing a detector found: its box, score, label and the sub-label of the class it was mapped from.</summary>
public readonly record struct Detection(Box Box, float Score, string Label, string? SubLabel);
