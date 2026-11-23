using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Faces;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Inference.Plates;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Bullseye.Ai.Inference.Faces;

/// <summary>
/// The <c>scrfd</c> family (1h Task 4): SCRFD with five landmarks as the insightface packs ship it (the spike's pick, SCRFD-500M of
/// <c>buffalo_sc</c>). Input: one float RGB picture of <c>(value * scale - mean) / std</c> (insightface's <c>(x - 127.5) / 128</c>), the
/// region placed at the canvas's top left at its own scale or smaller, the rest black (<see cref="FaceCanvas"/>; the spike's
/// <c>pad_to</c>). Outputs: per stride 8, 16 and 32 a score, four distances and ten point offsets per anchor, told apart by their last
/// dimension and ordered by size (<see cref="ScrfdDecoder"/>). It runs where the detector would (<see cref="PlateSessions"/>).
/// </summary>
public static class FaceDetectorFamily
{
    public const string Name = "scrfd";

    /// <summary>Loads the entry's file. Throws <see cref="DetectorLoadException"/> when no device takes it or it does not fit the entry.</summary>
    public static IFaceDetector Create(ModelEntry entry, string path, DetectorOptions options, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(options);
        if (entry.InputWidth != entry.InputHeight || entry.InputWidth < FaceCanvas.Multiple || entry.ChannelOrder != ModelEntry.Rgb
            || entry.Mean is not { Length: 3 } || entry.Std is not { Length: 3 })
        {
            throw new DetectorLoadException($"The face detector {entry.Name} needs a square RGB input of at least {FaceCanvas.Multiple} px, its mean and std.");
        }

        return PlateSessions.Open<OnnxFaceDetector>(
            entry,
            path,
            options,
            (session, device) => new OnnxFaceDetector(session, entry, device),
            detector => detector.Detect(new DecodedFrame(DateTimeOffset.UnixEpoch, 32, 32, new byte[32 * 32 * 3], new GreyPlane(32, 32, new byte[32 * 32])), new PixelRect(0, 0, 32, 32), default),
            cancellation);
    }

    /// <summary>
    /// Fills a canvas (three planes of <paramref name="side"/> squared, RGB) with the region of a packed BGR24 frame at its top left,
    /// drawn at <paramref name="scale"/> (never above 1: down by area averaging, as OpenCV's INTER_AREA), the rest black, each value
    /// normalised as <c>(value * scale - mean) / std</c> of the entry. Returns the size the region was drawn at.
    /// </summary>
    public static (int Width, int Height) Fill(ReadOnlySpan<byte> bgr, int frameWidth, PixelRect region, float scale, int side, Span<float> canvas, float valueScale, ReadOnlySpan<float> mean, ReadOnlySpan<float> std)
    {
        int width = Math.Clamp((int)MathF.Round(region.Width * scale), 1, side);
        int height = Math.Clamp((int)MathF.Round(region.Height * scale), 1, side);
        int plane = side * side;
        int stride = frameWidth * 3;
        for (int p = 0; p < 3; p++)
        {
            // Plane p is red, green, blue: the frame's byte 2, 1, 0.
            Span<float> target = canvas.Slice(p * plane, plane);
            target.Fill(-mean[p] / std[p]);
            int channel = 2 - p;
            for (int y = 0; y < height; y++)
            {
                int y0 = region.Y + (int)((long)y * region.Height / height);
                int y1 = Math.Max(y0 + 1, region.Y + (int)((long)(y + 1) * region.Height / height));
                for (int x = 0; x < width; x++)
                {
                    int x0 = region.X + (int)((long)x * region.Width / width);
                    int x1 = Math.Max(x0 + 1, region.X + (int)((long)(x + 1) * region.Width / width));
                    int sum = 0;
                    for (int sy = y0; sy < y1; sy++)
                    {
                        for (int sx = x0; sx < x1; sx++)
                        {
                            sum += bgr[(sy * stride) + (sx * 3) + channel];
                        }
                    }

                    float value = (float)sum / ((y1 - y0) * (x1 - x0));
                    target[(y * side) + x] = ((value * valueScale) - mean[p]) / std[p];
                }
            }
        }

        return (width, height);
    }

    /// <summary>One face detector on one device. One call at a time.</summary>
    private sealed class OnnxFaceDetector : IFaceDetector
    {
        private readonly InferenceSession _session;
        private readonly ModelEntry _entry;
        private readonly string _input;
        private readonly int _fixedSide;
        private readonly RunOptions _run = new();
        private float[] _canvas = [];

        public OnnxFaceDetector(InferenceSession session, ModelEntry entry, string device)
        {
            _session = session;
            _entry = entry;
            Device = device;
            (string name, NodeMetadata metadata) = session.InputMetadata.Count == 1 ? session.InputMetadata.First() : default;
            if (name is null || metadata.ElementDataType != TensorElementType.Float || metadata.Dimensions.Length != 4 || session.OutputMetadata.Count != 9)
            {
                _run.Dispose();
                throw new DetectorLoadException($"The face detector {entry.Name} must have one float image input of rank 4 and SCRFD's nine outputs.");
            }

            _input = name;

            // A file exported at one size takes that size only; the insightface packs' take any.
            _fixedSide = metadata.Dimensions[2] > 0 ? metadata.Dimensions[2] : 0;
        }

        public string Model => _entry.Name;

        public string ModelVersion => _entry.Version;

        public string Device { get; }

        public IReadOnlyList<FaceBox> Detect(DecodedFrame frame, PixelRect region, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(frame);
            cancellation.ThrowIfCancellationRequested();
            if (region.Width <= 0 || region.Height <= 0 || region.X < 0 || region.Y < 0 || region.Right > frame.Width || region.Bottom > frame.Height)
            {
                throw new ArgumentException("The region is not inside the frame.", nameof(region));
            }

            (int side, float scale) = _fixedSide > 0
                ? (_fixedSide, MathF.Min(1f, (float)_fixedSide / Math.Max(region.Width, region.Height)))
                : FaceCanvas.For(region.Width, region.Height, _entry.InputWidth);
            if (_canvas.Length != 3 * side * side)
            {
                _canvas = new float[3 * side * side];
            }

            Fill(frame.Bgr.Span, frame.Width, region, scale, side, _canvas, _entry.Scale, _entry.Mean, _entry.Std);
            using OrtValue input = OrtValue.CreateTensorValueFromMemory(_canvas, [1, 3, side, side]);
            using IDisposableReadOnlyCollection<OrtValue> outputs = _session.Run(_run, [_input], [input], [.. _session.OutputNames]);
            var byWidth = new Dictionary<long, List<float[]>> { [1] = [], [4] = [], [10] = [] };
            foreach (OrtValue output in outputs)
            {
                OrtTensorTypeAndShapeInfo info = output.GetTensorTypeAndShape();
                if (info.ElementDataType != TensorElementType.Float || info.Shape.Length == 0 || !byWidth.TryGetValue(info.Shape[^1], out List<float[]>? group))
                {
                    throw new InvalidOperationException($"The face detector {_entry.Name}'s outputs are not SCRFD's.");
                }

                group.Add(output.GetTensorDataAsSpan<float>().ToArray());
            }

            // Within each kind the largest output is stride 8's, then 16's, then 32's.
            float[][] scores = [.. byWidth[1].OrderByDescending(values => values.Length)];
            float[][] boxes = [.. byWidth[4].OrderByDescending(values => values.Length)];
            float[][] points = [.. byWidth[10].OrderByDescending(values => values.Length)];
            if (scores.Length != 3 || boxes.Length != 3 || points.Length != 3)
            {
                throw new InvalidOperationException($"The face detector {_entry.Name}'s outputs are not SCRFD's three strides.");
            }

            return ScrfdDecoder.Decode(
                [new ScrfdLevel(8, scores[0], boxes[0], points[0]), new ScrfdLevel(16, scores[1], boxes[1], points[1]), new ScrfdLevel(32, scores[2], boxes[2], points[2])],
                side,
                scale,
                region);
        }

        public void Dispose()
        {
            _run.Dispose();
            _session.Dispose();
        }
    }
}
