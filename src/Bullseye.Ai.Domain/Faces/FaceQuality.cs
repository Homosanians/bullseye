namespace Bullseye.Ai.Domain.Faces;

/// <summary>
/// The parts of a face's quality, each 0 to 1: its height, its sharpness, how frontal it is and the detector's score. Stored with the face
/// (<c>factors</c>), so the control host can say which part made a face unclear.
/// </summary>
public sealed record FaceQualityFactors(double Size, double Sharpness, double Frontal, double Detector)
{
    /// <summary>The quality: the four parts multiplied.</summary>
    public double Score => Size * Sharpness * Frontal * Detector;
}

/// <summary>
/// The face quality rules of the 1h spike (V2, <c>faces_bench.py rule_quality</c>): size <c>(h - 24) / 88</c>, sharpness (the variance of
/// the grey aligned crop's Laplacian / 300) and pose (<c>1 - (yaw + roll)</c> from the five landmarks), each clipped to 0..1, multiplied,
/// times the detector's score. No model: on the spike's public set they ranked faces as the embedders' own agreement does (Spearman 0.80
/// for every embedder). It decides which <see cref="FaceModule.BestCrops"/> crops of a track are embedded. The constants are the
/// spike's, from a public set; real crops from the server's cameras may want another sharpness scale, still to be measured. Pure.
/// </summary>
public static class FaceQuality
{
    /// <summary>A face this many pixels high or less scores 0 for size.</summary>
    public const double SizeFloor = 24;

    /// <summary>A face this many pixels high or more scores 1 for size: the aligned crop's side.</summary>
    public const double SizeFull = FaceAlign.Size;

    /// <summary>The Laplacian variance at which a crop counts as fully sharp.</summary>
    public const double SharpnessScale = 300;

    /// <summary>The eye line's tilt, in degrees, that counts as a whole pose's worth.</summary>
    public const double RollScale = 45;

    /// <summary>The quality, 0 to 1.</summary>
    /// <param name="height">The face's height in the frame's pixels (the detector's box).</param>
    /// <param name="sharpness">The aligned crop's <see cref="Sharpness"/>.</param>
    /// <param name="pose">The landmarks' <see cref="Pose"/>.</param>
    /// <param name="detector">The detector's score.</param>
    public static double Score(double height, double sharpness, double pose, double detector) => Factors(height, sharpness, pose, detector).Score;

    /// <summary>The quality's four parts, each 0 to 1; their product is <see cref="Score"/>.</summary>
    public static FaceQualityFactors Factors(double height, double sharpness, double pose, double detector) => new(
        Math.Clamp((height - SizeFloor) / (SizeFull - SizeFloor), 0, 1),
        Math.Clamp(sharpness / SharpnessScale, 0, 1),
        Math.Max(0, 1 - pose),
        Math.Clamp(detector, 0, 1));

    /// <summary>
    /// 0 for a frontal face, rising with yaw (the nose's offset from the eyes' midline over the eye distance) and roll (the eye line's
    /// tilt over <see cref="RollScale"/> degrees). The landmarks are the detector's five, left eye first.
    /// </summary>
    public static double Pose(IReadOnlyList<FacePoint> landmarks)
    {
        ArgumentNullException.ThrowIfNull(landmarks);
        if (landmarks.Count < 3)
        {
            throw new ArgumentException("The pose needs the eyes and the nose.", nameof(landmarks));
        }

        FacePoint left = landmarks[0], right = landmarks[1], nose = landmarks[2];
        double eyeX = right.X - left.X, eyeY = right.Y - left.Y;
        double eye = Math.Sqrt((eyeX * eyeX) + (eyeY * eyeY)) + 1e-6;
        double yaw = Math.Abs(nose.X - ((left.X + right.X) / 2.0)) / eye;
        double roll = Math.Abs(Math.Atan2(eyeY, eyeX) * 180.0 / Math.PI) / RollScale;
        return yaw + roll;
    }

    /// <summary>
    /// The variance of the Laplacian of the grey crop (OpenCV's <c>cvtColor</c> to grey, then <c>Laplacian</c> with its 3 x 3 aperture and
    /// reflected border): how much fine detail the crop holds.
    /// </summary>
    /// <param name="bgr">The crop, packed BGR, <paramref name="size"/> squared.</param>
    public static double Sharpness(ReadOnlySpan<byte> bgr, int size)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 2);
        if (bgr.Length < size * size * 3)
        {
            throw new ArgumentException("The crop is shorter than its size.", nameof(bgr));
        }

        int[] grey = new int[size * size];
        for (int i = 0; i < grey.Length; i++)
        {
            // OpenCV's fixed-point BT.601 weights (B 1868, G 9617, R 4899 of 2^14), rounded.
            grey[i] = ((bgr[i * 3] * 1868) + (bgr[(i * 3) + 1] * 9617) + (bgr[(i * 3) + 2] * 4899) + 8192) >> 14;
        }

        double sum = 0, squares = 0;
        for (int y = 0; y < size; y++)
        {
            int up = Reflect(y - 1, size), down = Reflect(y + 1, size);
            for (int x = 0; x < size; x++)
            {
                int left = Reflect(x - 1, size), right = Reflect(x + 1, size);
                int laplacian = grey[(up * size) + x] + grey[(down * size) + x] + grey[(y * size) + left] + grey[(y * size) + right] - (4 * grey[(y * size) + x]);
                sum += laplacian;
                squares += (double)laplacian * laplacian;
            }
        }

        double n = (double)size * size;
        double mean = sum / n;
        return Math.Max(0, (squares / n) - (mean * mean));
    }

    /// <summary>OpenCV's default border (<c>BORDER_REFLECT_101</c>): -1 reads 1, n reads n - 2.</summary>
    private static int Reflect(int i, int n) => i < 0 ? -i : i >= n ? (2 * n) - 2 - i : i;
}
