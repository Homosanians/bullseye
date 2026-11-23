using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Faces;
using Bullseye.Ai.Domain.SmartSearch;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Testing;

/// <summary>A synthetic face the fake detector finds: its box in the frame's pixels and its score.</summary>
public sealed record FakeFace(PixelRect Rect, double Score);

/// <summary>
/// The faces family with no model (1h Task 4), for tests: the real <see cref="FaceTier2Family"/> (least size, alignment, quality, best
/// three, unit vectors) over a fake detector that finds <see cref="Faces"/> wherever they lie in the region it is handed, their landmarks the
/// template's fitted to the box, and a fake embedder whose vector is fixed by a synthetic face id: the aligned crop's mean red, as
/// <see cref="Paint"/> paints it. No real face anywhere.
/// </summary>
public sealed class FakeFaceFamily : ITier2Family
{
    /// <summary>The fake embedder's name, which its vectors carry.</summary>
    public const string EmbedModel = "fake-face-embed";

    /// <summary>The fake vectors' length (the picks' 512).</summary>
    public const int Dimensions = 512;

    private readonly FaceTier2Family _family;
    private int _detections;

    public FakeFaceFamily()
    {
        _family = new FaceTier2Family(_ => new FaceStages(new Detector(this), new Embedder(this)));
    }

    /// <summary>The faces in every frame.</summary>
    public IReadOnlyList<FakeFace> Faces { get; init; } = [];

    /// <summary>How many times the detector ran.</summary>
    public int Detections => Volatile.Read(ref _detections);

    /// <summary>The aligned crops the embedder was handed, in order.</summary>
    public List<byte[]> Aligned { get; } = [];

    public string ModuleId => _family.ModuleId;

    public int InputSize => _family.InputSize;

    public ITier2Models Load(CancellationToken cancellation) => _family.Load(cancellation);

    /// <summary>
    /// Paints a synthetic face on a packed BGR frame: red is its <paramref name="id"/>, green and blue columns alternate
    /// <paramref name="contrast"/> above and below 128, so a higher contrast is a sharper face.
    /// </summary>
    public static void Paint(byte[] bgr, int width, PixelRect face, byte id, byte contrast)
    {
        ArgumentNullException.ThrowIfNull(bgr);
        for (int y = face.Y; y < face.Bottom; y++)
        {
            for (int x = face.X; x < face.Right; x++)
            {
                byte value = (byte)((x - face.X) % 2 == 0 ? 128 + contrast : 128 - contrast);
                int at = ((y * width) + x) * 3;
                bgr[at] = value;
                bgr[at + 1] = value;
                bgr[at + 2] = id;
            }
        }
    }

    /// <summary>The unit vector of a synthetic face id: the same for every crop of it.</summary>
    public static float[] VectorOf(int id)
    {
        var random = new Random(id);
        float[] vector = new float[Dimensions];
        for (int i = 0; i < vector.Length; i++)
        {
            vector[i] = (float)((random.NextDouble() * 2) - 1);
        }

        return TrackVector.Unit(vector);
    }

    private sealed class Detector(FakeFaceFamily owner) : IFaceDetector
    {
        public string Model => "fake-face-detect";

        public string ModelVersion => "1";

        public string Device => "fake";

        public IReadOnlyList<FaceBox> Detect(DecodedFrame frame, PixelRect region, CancellationToken cancellation)
        {
            Interlocked.Increment(ref owner._detections);
            return [.. owner.Faces
                .Where(face => face.Rect.X >= region.X && face.Rect.Y >= region.Y && face.Rect.Right <= region.Right && face.Rect.Bottom <= region.Bottom)
                .OrderByDescending(face => face.Score)
                .Select(face => new FaceBox(
                    face.Rect,
                    face.Score,
                    [.. FaceAlign.Template.Select(point => new FacePoint(
                        face.Rect.X + (point.X * face.Rect.Width / FaceAlign.Size),
                        face.Rect.Y + (point.Y * face.Rect.Height / FaceAlign.Size)))]))];
        }

        public void Dispose()
        {
        }
    }

    private sealed class Embedder(FakeFaceFamily owner) : IFaceEmbedder
    {
        public string Model => EmbedModel;

        public string ModelVersion => "1";

        public string Device => "fake";

        public float[] Embed(ReadOnlySpan<byte> aligned, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            lock (owner.Aligned)
            {
                owner.Aligned.Add(aligned.ToArray());
            }

            long red = 0;
            for (int i = 2; i < aligned.Length; i += 3)
            {
                red += aligned[i];
            }

            return VectorOf((int)Math.Round(red / (aligned.Length / 3.0)));
        }

        public void Dispose()
        {
        }
    }
}
