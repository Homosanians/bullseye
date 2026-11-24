namespace Bullseye.Ai.Domain.Faces;

/// <summary>A point in a frame's pixels: a face landmark.</summary>
public readonly record struct FacePoint(float X, float Y);

/// <summary>
/// A similarity transform (scale, rotation, shift; no reflection) from a frame's pixels to the aligned crop's:
/// <c>x' = A x - B y + Tx</c>, <c>y' = B x + A y + Ty</c>, OpenCV's 2 x 3 matrix <c>[[A, -B, Tx], [B, A, Ty]]</c>.
/// </summary>
public readonly record struct Similarity(double A, double B, double Tx, double Ty)
{
    /// <summary>How much it scales: above 1 the face is enlarged.</summary>
    public double Scale => Math.Sqrt((A * A) + (B * B));
}

/// <summary>
/// The five-point alignment of the 1h spike (<c>faces_bench.py align</c>, as insightface's <c>norm_crop</c>): the least-squares similarity
/// taking the detector's five landmarks (eyes, nose, mouth corners) onto ArcFace's 112 px template, then one warp of the frame's original
/// pixels into the crop, bilinear, black outside the frame (OpenCV's <c>warpAffine</c> defaults). The crop is cut straight from the decoded
/// main-stream frame: never from the detector's scaled-down canvas, never from an enlarged or enhanced copy. A face smaller than 112 px
/// is enlarged by this geometry alone, as the spike measured it (V4); nothing adds detail. Pure.
/// </summary>
public static class FaceAlign
{
    /// <summary>The aligned crop's side, in pixels: the embedders' input.</summary>
    public const int Size = 112;

    /// <summary>ArcFace's five-point template for a 112 px crop (insightface; OpenCV's <c>alignCrop</c>).</summary>
    public static IReadOnlyList<FacePoint> Template { get; } =
    [
        new(38.2946f, 51.6963f), new(73.5318f, 51.5014f), new(56.0252f, 71.7366f), new(41.5493f, 92.3655f), new(70.7299f, 92.2041f),
    ];

    /// <summary>The transform taking <paramref name="landmarks"/> (the frame's pixels) onto <see cref="Template"/>.</summary>
    public static Similarity ToTemplate(IReadOnlyList<FacePoint> landmarks) => Estimate(landmarks, Template);

    /// <summary>
    /// The least-squares similarity taking <paramref name="from"/> onto <paramref name="to"/>: Umeyama's estimate, which in two dimensions
    /// has this closed form. Pure.
    /// </summary>
    /// <exception cref="ArgumentException">The lists differ in length, have fewer than two points, or the points all coincide.</exception>
    public static Similarity Estimate(IReadOnlyList<FacePoint> from, IReadOnlyList<FacePoint> to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        int n = from.Count;
        if (n < 2 || to.Count != n)
        {
            throw new ArgumentException("The alignment needs two lists of the same points, at least two.", nameof(to));
        }

        double fx = 0, fy = 0, tx = 0, ty = 0;
        for (int i = 0; i < n; i++)
        {
            fx += from[i].X;
            fy += from[i].Y;
            tx += to[i].X;
            ty += to[i].Y;
        }

        fx /= n;
        fy /= n;
        tx /= n;
        ty /= n;
        double spread = 0, dot = 0, cross = 0;
        for (int i = 0; i < n; i++)
        {
            double sx = from[i].X - fx, sy = from[i].Y - fy, dx = to[i].X - tx, dy = to[i].Y - ty;
            spread += (sx * sx) + (sy * sy);
            dot += (sx * dx) + (sy * dy);
            cross += (sx * dy) - (sy * dx);
        }

        if (spread <= 0)
        {
            throw new ArgumentException("The landmarks all lie on one point.", nameof(from));
        }

        double a = dot / spread, b = cross / spread;
        return new Similarity(a, b, tx - ((a * fx) - (b * fy)), ty - ((b * fx) + (a * fy)));
    }

    /// <summary>The aligned crop of the face at <paramref name="landmarks"/> in a packed BGR24 frame: <see cref="Size"/> squared BGR pixels.</summary>
    public static byte[] Align(ReadOnlySpan<byte> bgr, int width, int height, IReadOnlyList<FacePoint> landmarks)
    {
        byte[] crop = new byte[Size * Size * 3];
        Warp(bgr, width, height, ToTemplate(landmarks), crop);
        return crop;
    }

    /// <summary>
    /// Fills <paramref name="crop"/> (<see cref="Size"/> squared, packed BGR) from the frame through <paramref name="transform"/>: each crop
    /// pixel is sampled where the inverse transform puts it in the frame, between its four nearest pixels, those outside the frame black.
    /// </summary>
    /// <exception cref="ArgumentException">A buffer is shorter than its size, or the transform has no inverse.</exception>
    public static void Warp(ReadOnlySpan<byte> bgr, int width, int height, Similarity transform, Span<byte> crop)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (bgr.Length < width * height * 3 || crop.Length < Size * Size * 3)
        {
            throw new ArgumentException("A buffer is shorter than its size.", nameof(crop));
        }

        double det = (transform.A * transform.A) + (transform.B * transform.B);
        if (det <= 0 || !double.IsFinite(det))
        {
            throw new ArgumentException("The transform has no inverse.", nameof(transform));
        }

        // The inverse of [[A, -B], [B, A]] is [[A, B], [-B, A]] / (A^2 + B^2).
        double ia = transform.A / det, ib = transform.B / det;
        int stride = width * 3;
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                double dx = x - transform.Tx, dy = y - transform.Ty;
                double sx = (ia * dx) + (ib * dy);
                double sy = (-ib * dx) + (ia * dy);
                int x0 = (int)Math.Floor(sx), y0 = (int)Math.Floor(sy);
                double wx = sx - x0, wy = sy - y0;
                int at = ((y * Size) + x) * 3;
                for (int c = 0; c < 3; c++)
                {
                    double top = (Pixel(bgr, stride, width, height, x0, y0, c) * (1 - wx)) + (Pixel(bgr, stride, width, height, x0 + 1, y0, c) * wx);
                    double bottom = (Pixel(bgr, stride, width, height, x0, y0 + 1, c) * (1 - wx)) + (Pixel(bgr, stride, width, height, x0 + 1, y0 + 1, c) * wx);
                    crop[at + c] = (byte)Math.Clamp(Math.Round((top * (1 - wy)) + (bottom * wy)), 0, 255);
                }
            }
        }
    }

    private static byte Pixel(ReadOnlySpan<byte> bgr, int stride, int width, int height, int x, int y, int channel) =>
        x < 0 || y < 0 || x >= width || y >= height ? (byte)0 : bgr[(y * stride) + (x * 3) + channel];
}
