using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Plates;
using Bullseye.Ai.Domain.Tier2;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Bullseye.Ai.Inference.Plates;

/// <summary>
/// The <c>plate-yolo-e2e</c> family: a one-class YOLO plate detector with its NMS in the graph, as open-image-models
/// exports it (the plate model comparison's pick, oim-v9t-384). Input: one float RGB picture, 0 to 1, letterboxed with grey 114 to the entry's square size.
/// Output: <c>[n, 7]</c> rows of batch, x1, y1, x2, y2, class, score in input pixels. The cut-out is handed over as it is (at most
/// <see cref="PlateModule.MaxCutOut"/> pixels, so no tiling).
/// </summary>
public static class PlateDetectorFamily
{
    public const string Name = "plate-yolo-e2e";

    /// <summary>
    /// The least score a box is kept at. The plate model comparison measured oim-v9t-384's recall at 0.25 (0.92 on 640 x 480 cut-outs); on the owner's
    /// plate clips (2026-11-10) every box read with at most 3 characters wrong scored 0.7 or more, and a parked car's bonnet read as
    /// a plate scored 0.25 to 0.29. Higher floors cost the synthetic set (<c>PlatePipelineTests</c>, plates of 24 px and up) its
    /// stroke-font plates: 0.3 loses 4 of 373 folded reads, 0.4 loses 16 and 0.5 loses 45. So 0.3, and the read's plausibility
    /// (<see cref="PlateTier2Family.Plausible"/>) and the track's box (<see cref="PlateTier2Family.Pick"/>) do the rest.
    /// </summary>
    public const float ScoreFloor = 0.3f;

    /// <summary>The values in one output row.</summary>
    public const int RowLength = 7;

    /// <summary>Loads the entry's file. Throws <see cref="DetectorLoadException"/> when no device takes it or it does not fit the entry.</summary>
    public static IPlateFinder Create(ModelEntry entry, string path, DetectorOptions options, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(options);
        if (entry.InputWidth != entry.InputHeight || entry.Resize != ModelEntry.LetterboxResize)
        {
            throw new DetectorLoadException($"The plate detector {entry.Name} must take a square letterboxed picture.");
        }

        return PlateSessions.Open(
            entry,
            path,
            options,
            (session, device) => new OnnxPlateFinder(session, entry, device),
            finder => finder.Infer(new byte[entry.InputWidth * entry.InputHeight * 3], entry.InputWidth, entry.InputHeight, default),
            cancellation);
    }

    /// <summary>
    /// The output rows as plates in the frame's pixels, best first: rows of class 0 at or above <see cref="ScoreFloor"/>, brought back
    /// through the letterbox to the cut-out <paramref name="source"/>. Pure.
    /// </summary>
    public static IReadOnlyList<PlateBox> Decode(ReadOnlySpan<float> rows, Letterbox letterbox, PixelRect source)
    {
        ArgumentNullException.ThrowIfNull(letterbox);
        var boxes = new List<PlateBox>();
        for (int at = 0; at + RowLength <= rows.Length; at += RowLength)
        {
            float score = rows[at + 6];
            if (score < ScoreFloor || rows[at + 5] != 0f)
            {
                continue;
            }

            Box box = letterbox.ToFrame(rows[at + 1], rows[at + 2], rows[at + 3], rows[at + 4]);
            int x1 = source.X + (int)MathF.Round(box.X1 * source.Width);
            int y1 = source.Y + (int)MathF.Round(box.Y1 * source.Height);
            int x2 = source.X + (int)MathF.Round(box.X2 * source.Width);
            int y2 = source.Y + (int)MathF.Round(box.Y2 * source.Height);
            if (x2 > x1 && y2 > y1)
            {
                boxes.Add(new PlateBox(new PixelRect(x1, y1, x2 - x1, y2 - y1), score));
            }
        }

        boxes.Sort((a, b) => b.Score.CompareTo(a.Score));
        return boxes;
    }

    /// <summary>One plate detector on one device. One call at a time.</summary>
    private sealed class OnnxPlateFinder : IPlateFinder
    {
        private readonly InferenceSession _session;
        private readonly ModelEntry _entry;
        private readonly string _input;
        private readonly float[] _image;
        private readonly RunOptions _run = new();
        private byte[] _cut = [];
        private Letterbox? _letterbox;

        public OnnxPlateFinder(InferenceSession session, ModelEntry entry, string device)
        {
            _session = session;
            _entry = entry;
            Device = device;
            (string name, NodeMetadata metadata) = session.InputMetadata.Count == 1 ? session.InputMetadata.First() : default;
            if (name is null || metadata.ElementDataType != TensorElementType.Float || metadata.Dimensions.Length != 4)
            {
                _run.Dispose();
                throw new DetectorLoadException($"The plate detector {entry.Name} must have one float image input of rank 4.");
            }

            _input = name;
            _image = new float[3 * entry.InputWidth * entry.InputHeight];
        }

        public string Model => _entry.Name;

        public string ModelVersion => _entry.Version;

        public string Device { get; }

        public IReadOnlyList<PlateBox> Find(DecodedFrame frame, CutOutArea area, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(frame);
            PixelRect source = area.Source;
            int need = source.Width * source.Height * 3;
            if (_cut.Length < need)
            {
                _cut = new byte[need];
            }

            ReadOnlySpan<byte> bgr = frame.Bgr.Span;
            int stride = frame.Width * 3;
            for (int y = 0; y < source.Height; y++)
            {
                bgr.Slice(((source.Y + y) * stride) + (source.X * 3), source.Width * 3).CopyTo(_cut.AsSpan(y * source.Width * 3));
            }

            return Infer(_cut, source.Width, source.Height, source, cancellation);
        }

        public IReadOnlyList<PlateBox> Infer(byte[] bgr, int width, int height, CancellationToken cancellation) =>
            Infer(bgr, width, height, new PixelRect(0, 0, width, height), cancellation);

        public void Dispose()
        {
            _run.Dispose();
            _session.Dispose();
        }

        private IReadOnlyList<PlateBox> Infer(byte[] bgr, int width, int height, PixelRect source, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (_letterbox is null || _letterbox.SourceWidth != width || _letterbox.SourceHeight != height)
            {
                _letterbox = Letterbox.For(width, height, _entry.InputWidth, _entry.InputHeight, _entry.Resize);
            }

            _letterbox.Fill(bgr.AsSpan(0, width * height * 3), _image, _entry.ChannelOrder, _entry.Scale, _entry.Mean, _entry.Std);
            using OrtValue input = OrtValue.CreateTensorValueFromMemory(_image, [1, 3, _entry.InputHeight, _entry.InputWidth]);
            using IDisposableReadOnlyCollection<OrtValue> outputs = _session.Run(_run, [_input], [input], [.. _session.OutputNames]);
            OrtValue rows = outputs[0];
            if (rows.GetTensorTypeAndShape().ElementDataType != TensorElementType.Float)
            {
                throw new InvalidOperationException($"The plate detector {_entry.Name}'s output is not float.");
            }

            return Decode(rows.GetTensorDataAsSpan<float>(), _letterbox, source);
        }
    }
}
