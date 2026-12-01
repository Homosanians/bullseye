using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Faces;
using Bullseye.Ai.Domain.SmartSearch;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Testing;

/// <summary>
/// A synthetic face the fake detector finds: its box in the frame's pixels and its score. <see cref="Landmarks"/>, when given, are its five
/// landmarks in the frame's pixels; else the template's fitted to the box.
/// </summary>
public sealed record FakeFace(PixelRect Rect, double Score)
{
    /// <summary>Its own five landmarks (left eye first), in the frame's pixels; null for the template's fitted to the box.</summary>
    public IReadOnlyList<FacePoint>? Landmarks { get; init; }
}

/// <summary>
/// The faces family with no model (1h Task 4), for tests: the real <see cref="FaceTier2Family"/> (least size, alignment, quality, best
/// three, unit vectors) over a fake detector that finds <see cref="Faces"/> wherever they lie in the region it is handed, their landmarks the
/// template's fitted to the box, and a fake embedder whose vector is fixed by a synthetic face id: the aligned crop's mean red, as
/// <see cref="Paint"/> paints it. With <see cref="WithBody"/>, a fake body re-ID model too (1h Task 6), whose vector is fixed by a synthetic
/// body id: the red of the person crop's bottom rows, as <see cref="PaintBody"/> paints it. It carries OSNet x0.25's catalogue name, so its
/// vectors are linked at that model's T. No real face or person anywhere.
/// </summary>
public sealed class FakeFaceFamily : ITier2Family
{
    /// <summary>The fake embedder's name, which its vectors carry.</summary>
    public const string EmbedModel = "fake-face-embed";

    /// <summary>The fake vectors' length (the picks' 512).</summary>
    public const int Dimensions = 512;

    /// <summary>How many bottom rows of a person's box <see cref="PaintBody"/> paints.</summary>
    private const int BodyRows = 10;

    /// <summary>Where body ids start among the seeds of <see cref="VectorOf"/>, past every face id (a byte).</summary>
    private const int BodyIds = 10_000;

    private readonly FaceTier2Family _family;
    private int _detections;
    private int _bodyLoads;
    private int _bodyRuns;

    public FakeFaceFamily()
    {
        _family = new FaceTier2Family(_ => new FaceStages(new Detector(this), new Embedder(this))
        {
            Body = _ =>
            {
                if (!WithBody)
                {
                    return null;
                }

                Interlocked.Increment(ref _bodyLoads);
                return new Body(this);
            },
        });
    }

    /// <summary>Whether the fake body re-ID model is present; without it the middle tier has no body check.</summary>
    public bool WithBody { get; init; }

    /// <summary>How many times the body re-ID model was loaded.</summary>
    public int BodyLoads => Volatile.Read(ref _bodyLoads);

    /// <summary>How many person crops the body re-ID model was run on.</summary>
    public int BodyRuns => Volatile.Read(ref _bodyRuns);

    /// <summary>Paints a synthetic body id on the bottom rows of a person's box: its red, which the fake body model reads.</summary>
    public static void PaintBody(byte[] bgr, int width, PixelRect person, byte id)
    {
        ArgumentNullException.ThrowIfNull(bgr);
        for (int y = Math.Max(person.Y, person.Bottom - BodyRows); y < person.Bottom; y++)
        {
            for (int x = person.X; x < person.Right; x++)
            {
                int at = ((y * width) + x) * 3;
                bgr[at] = 60;
                bgr[at + 1] = 60;
                bgr[at + 2] = id;
            }
        }
    }

    /// <summary>The unit body vector of a synthetic body id, apart from every face vector.</summary>
    public static float[] BodyVectorOf(int id) => VectorOf(BodyIds + id);

    /// <summary>The faces in every frame.</summary>
    public IReadOnlyList<FakeFace> Faces { get; init; } = [];

    /// <summary>Faces too small for the detector's own canvas, found only on a larger one (an uploaded photo's count, 1h Q6).</summary>
    public IReadOnlyList<FakeFace> OnLargerCanvas { get; init; } = [];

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

        public IReadOnlyList<FaceBox> Detect(DecodedFrame frame, PixelRect region, CancellationToken cancellation) =>
            Detect(frame, region, FaceModule.DetectorInput, cancellation);

        public IReadOnlyList<FaceBox> Detect(DecodedFrame frame, PixelRect region, int maxSide, CancellationToken cancellation)
        {
            Interlocked.Increment(ref owner._detections);
            return [.. owner.Faces.Concat(maxSide > FaceModule.DetectorInput ? owner.OnLargerCanvas : [])
                .Where(face => face.Rect.X >= region.X && face.Rect.Y >= region.Y && face.Rect.Right <= region.Right && face.Rect.Bottom <= region.Bottom)
                .OrderByDescending(face => face.Score)
                .Select(face => new FaceBox(
                    face.Rect,
                    face.Score,
                    face.Landmarks ?? [.. FaceAlign.Template.Select(point => new FacePoint(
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

    private sealed class Body(FakeFaceFamily owner) : IBodyEmbedder
    {
        public string Model => BodyReid.OsnetX025;

        public string ModelVersion => "fake";

        public string Device => "fake";

        public float[] Embed(ReadOnlySpan<byte> bgr, int width, int height, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            Interlocked.Increment(ref owner._bodyRuns);
            int at = ((((height - 2) * width) + (width / 2)) * 3) + 2;
            return BodyVectorOf(bgr[at]);
        }

        public void Dispose()
        {
        }
    }
}
