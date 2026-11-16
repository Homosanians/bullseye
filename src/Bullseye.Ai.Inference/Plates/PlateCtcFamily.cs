using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Plates;
using Bullseye.Ai.Domain.Tier2;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Bullseye.Ai.Inference.Plates;

/// <summary>
/// The <c>plate-ocr-ctc</c> family (the plate scripts spike, 2026-11-14): a CTC text-line reader of one script, read for the formats whose
/// letters the fixed-slot reader cannot give (<see cref="PlateReaders"/>). One family for every such reader: a new script is a new entry.
/// <list type="bullet">
/// <item>Input: the plate, a little wider than the detector's box (<see cref="PlateOcrFamily.Widen"/>), grey (OpenCV's weights), resized
/// to the entry's <c>inputHeight</c> keeping its shape, its width at least half the height and at most the entry's <c>inputWidth</c>
/// (<see cref="WidthFor"/>), bilinear, then padded on the right with its last column up to a multiple of <see cref="WidthStep"/>
/// (<see cref="PaddedWidth"/>, as EasyOCR pads), so a device that compiles per shape compiles a bounded set; each value times <c>scale</c>, less <c>mean</c>, over <c>std</c> (one value each); <c>[1, 1, h, w]</c>
/// float. The spike resized with cubic interpolation; bilinear read its invented Cyrillic set the same (295 of 300 through the gate, none
/// wrong, 2026-11-16).</item>
/// <item>Output: <c>[1, frames, classes]</c> probabilities (softmax), the blank first and then the entry's <c>alphabet</c>, whose length is
/// the classes less one; the entry's first <c>outputNames</c>, or the model's first output. Its frames read as the entry's
/// <c>textOrder</c> says: <c>ltr</c>, or <c>rtl</c> for a reader of a mirrored line, whose frames are reversed.</item>
/// <item>Its <c>gate</c> is its calibration: the largest gap a format may have to be its read's; <c>gateCalibrated</c> says whether it was
/// set on real plates (until then its reads never alert).</item>
/// </list>
/// The reader is opened at its first plate (<see cref="Lazy"/>), so a box with no format that needs it never holds its session. A reader
/// that cannot be opened is left out for good, logged once: it never fails a plate job, and is never tried again on the next plate.
/// </summary>
public static class PlateCtcFamily
{
    public const string Name = "plate-ocr-ctc";

    /// <summary>The channel order of a grey input.</summary>
    public const string Grey = "grey";

    public const string LeftToRight = "ltr";

    public const string RightToLeft = "rtl";

    /// <summary>The input's width is padded up to a multiple of this.</summary>
    public const int WidthStep = 32;

    /// <summary>Throws <see cref="DetectorLoadException"/> when the entry lacks what the family needs.</summary>
    public static void Check(ModelEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Alphabet is not { Length: > 0 } alphabet || alphabet.Distinct().Count() != alphabet.Length
            || entry.InputHeight <= 0 || entry.InputWidth < entry.InputHeight / 2
            || !(entry.Gate > 0) || entry.ChannelOrder != Grey || entry.TextOrder is not (LeftToRight or RightToLeft)
            || !(entry.Scale > 0) || entry.Mean is not [_] || entry.Std is not [not 0f])
        {
            throw new DetectorLoadException(
                $"The plate reader {entry.Name} needs its alphabet (no character twice), its input height and widest width, its gate, a {Grey} input, its text order ({LeftToRight} or {RightToLeft}) and one scale, mean and std.");
        }
    }

    /// <summary>The entry's reader, its file opened at its first read. Throws <see cref="DetectorLoadException"/> when the entry lacks what it needs.</summary>
    public static IPlateSequenceReader Lazy(ModelEntry entry, string path, DetectorOptions options, ILogger? logger = null)
    {
        Check(entry);
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(options);
        return new LazyReader(entry, path, options, logger);
    }

    /// <summary>Loads the entry's file now. Throws <see cref="DetectorLoadException"/> when the entry lacks what it needs, or no device takes it.</summary>
    public static IPlateSequenceReader Create(ModelEntry entry, string path, DetectorOptions options, CancellationToken cancellation)
    {
        Check(entry);
        ArgumentNullException.ThrowIfNull(options);
        return PlateSessions.Open(
            entry,
            path,
            options,
            (session, _) => new OnnxSequenceReader(session, entry),
            reader => reader.Infer(new float[entry.InputHeight * entry.InputWidth], entry.InputWidth, default),
            cancellation);
    }

    /// <summary>The input's width for a plate of <paramref name="part"/>'s shape at <paramref name="height"/>: at least half the height, at most <paramref name="widest"/>.</summary>
    public static int WidthFor(PixelRect part, int height, int widest) =>
        part.Height <= 0 ? height / 2 : Math.Clamp((int)Math.Ceiling(height * (double)part.Width / part.Height), height / 2, widest);

    /// <summary>The input's width with its padding: <paramref name="width"/> up to a multiple of <see cref="WidthStep"/>, at most <paramref name="widest"/>.</summary>
    public static int PaddedWidth(int width, int widest) => Math.Max(width, Math.Min(widest, (width + WidthStep - 1) / WidthStep * WidthStep));

    /// <summary>
    /// A part of a packed BGR frame as <paramref name="width"/> × <paramref name="height"/> normalised grey values in rows of
    /// <paramref name="padded"/>, the columns after <paramref name="width"/> its last column again: each pixel grey as OpenCV makes it
    /// (rounded), resized bilinear with OpenCV's pixel centres (rounded), then times <paramref name="scale"/>, less <paramref name="mean"/>,
    /// over <paramref name="std"/>.
    /// </summary>
    public static void Fill(ReadOnlySpan<byte> bgr, int frameWidth, PixelRect part, Span<float> image, int width, int padded, int height, float scale, float mean, float std)
    {
        int stride = frameWidth * 3;
        for (int y = 0; y < height; y++)
        {
            float sy = Math.Clamp(((y + 0.5f) * part.Height / height) - 0.5f, 0f, part.Height - 1);
            int y0 = (int)sy;
            int y1 = Math.Min(y0 + 1, part.Height - 1);
            float ty = sy - y0;
            for (int x = 0; x < width; x++)
            {
                float sx = Math.Clamp(((x + 0.5f) * part.Width / width) - 0.5f, 0f, part.Width - 1);
                int x0 = (int)sx;
                int x1 = Math.Min(x0 + 1, part.Width - 1);
                float tx = sx - x0;
                int top = ((part.Y + y0) * stride) + (part.X * 3), bottom = ((part.Y + y1) * stride) + (part.X * 3);
                float upper = GreyAt(bgr, top + (x0 * 3)) + ((GreyAt(bgr, top + (x1 * 3)) - GreyAt(bgr, top + (x0 * 3))) * tx);
                float lower = GreyAt(bgr, bottom + (x0 * 3)) + ((GreyAt(bgr, bottom + (x1 * 3)) - GreyAt(bgr, bottom + (x0 * 3))) * tx);
                int value = Math.Clamp((int)MathF.Round(upper + ((lower - upper) * ty)), 0, 255);
                image[(y * padded) + x] = ((value * scale) - mean) / std;
            }

            image.Slice((y * padded) + width, padded - width).Fill(image[(y * padded) + width - 1]);
        }
    }

    /// <summary>
    /// One output as the reader's frames of log-probabilities, in reading order (an <c>rtl</c> reader's frames reversed). A probability
    /// of 0 counts as 1e-9. Pure.
    /// </summary>
    /// <exception cref="ArgumentException">The output is not <paramref name="frames"/> × (the alphabet's length + 1).</exception>
    public static PlateSequence Decode(ReadOnlySpan<float> probabilities, int frames, string alphabet, string order)
    {
        ArgumentNullException.ThrowIfNull(alphabet);
        int classes = alphabet.Length + 1;
        if (frames < 0 || probabilities.Length != frames * classes)
        {
            throw new ArgumentException($"The output has {probabilities.Length} values, not {frames} frames of {classes} classes.", nameof(probabilities));
        }

        float[] logs = new float[probabilities.Length];
        for (int t = 0; t < frames; t++)
        {
            int from = order == RightToLeft ? frames - 1 - t : t;
            for (int c = 0; c < classes; c++)
            {
                float probability = probabilities[(from * classes) + c];
                logs[(t * classes) + c] = MathF.Log(float.IsFinite(probability) ? Math.Clamp(probability, 1e-9f, 1f) : 1e-9f);
            }
        }

        return new PlateSequence(alphabet, frames, logs);
    }

    /// <summary>OpenCV's BGR to grey on 8 bits: 0.299 R + 0.587 G + 0.114 B in its fixed point, rounded.</summary>
    private static int GreyAt(ReadOnlySpan<byte> bgr, int at) => ((bgr[at] * 1868) + (bgr[at + 1] * 9617) + (bgr[at + 2] * 4899) + 8192) >> 14;

    /// <summary>The entry's reader, its session opened at its first read and kept until it is disposed.</summary>
    private sealed class LazyReader(ModelEntry entry, string path, DetectorOptions options, ILogger? logger) : IPlateSequenceReader
    {
        private IPlateSequenceReader? _loaded;
        private bool _failed;

        public string Model => entry.Name;

        public string ModelVersion => entry.Version;

        public string Alphabet => entry.Alphabet!;

        public double Gate => entry.Gate;

        public bool Calibrated => entry.GateCalibrated;

        /// <summary>The plate's frames; none (no format fits) when the reader cannot be opened, which is tried once and logged once.</summary>
        public PlateSequence Read(DecodedFrame frame, PixelRect plate, CancellationToken cancellation)
        {
            if (_failed)
            {
                return new PlateSequence(Alphabet, 0, []);
            }

            if (_loaded is null)
            {
                try
                {
                    _loaded = Create(entry, path, options, cancellation);
                }
                catch (DetectorLoadException error)
                {
                    _failed = true;
                    if (logger is not null)
                    {
                        InferenceLog.OptionalModelLeftOut(logger, entry.Name, error.Message);
                    }

                    return new PlateSequence(Alphabet, 0, []);
                }
            }

            return _loaded.Read(frame, plate, cancellation);
        }

        public void Dispose() => _loaded?.Dispose();
    }

    /// <summary>One CTC reader on one device. One call at a time.</summary>
    private sealed class OnnxSequenceReader : IPlateSequenceReader
    {
        private readonly InferenceSession _session;
        private readonly ModelEntry _entry;
        private readonly string _input;
        private readonly string _output;
        private readonly float[] _image;
        private readonly RunOptions _run = new();

        public OnnxSequenceReader(InferenceSession session, ModelEntry entry)
        {
            _session = session;
            _entry = entry;
            (string name, NodeMetadata metadata) = session.InputMetadata.Count == 1 ? session.InputMetadata.First() : default;
            if (name is null || metadata.ElementDataType != TensorElementType.Float || metadata.Dimensions.Length != 4)
            {
                _run.Dispose();
                throw new DetectorLoadException($"The plate reader {entry.Name} must have one float image input of rank 4.");
            }

            _input = name;
            _output = entry.OutputNames is [{ Length: > 0 } named, ..] ? named : session.OutputNames[0];
            int[] dimensions = session.OutputMetadata.TryGetValue(_output, out NodeMetadata? output) ? output.Dimensions : [];
            if (dimensions.Length != 3 || (dimensions[2] > 0 && dimensions[2] != entry.Alphabet!.Length + 1))
            {
                _run.Dispose();
                throw new DetectorLoadException($"The plate reader {entry.Name} has no output {_output} of frames by its blank and alphabet.");
            }

            _image = new float[entry.InputHeight * entry.InputWidth];
        }

        public string Model => _entry.Name;

        public string ModelVersion => _entry.Version;

        public string Alphabet => _entry.Alphabet!;

        public double Gate => _entry.Gate;

        public bool Calibrated => _entry.GateCalibrated;

        public PlateSequence Read(DecodedFrame frame, PixelRect plate, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(frame);
            PixelRect part = PlateOcrFamily.Widen(plate, frame.Width, frame.Height);
            if (part.Width <= 0 || part.Height <= 0)
            {
                return new PlateSequence(Alphabet, 0, []);
            }

            int width = WidthFor(part, _entry.InputHeight, _entry.InputWidth), padded = PaddedWidth(width, _entry.InputWidth);
            Fill(frame.Bgr.Span, frame.Width, part, _image, width, padded, _entry.InputHeight, _entry.Scale, _entry.Mean![0], _entry.Std![0]);
            return Infer(_image, padded, cancellation);
        }

        public PlateSequence Infer(float[] image, int width, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            using OrtValue input = OrtValue.CreateTensorValueFromMemory(OrtMemoryInfo.DefaultInstance, image.AsMemory(0, _entry.InputHeight * width), [1, 1, _entry.InputHeight, width]);
            using IDisposableReadOnlyCollection<OrtValue> outputs = _session.Run(_run, [_input], [input], [_output]);
            OrtValue output = outputs[0];
            OrtTensorTypeAndShapeInfo shape = output.GetTensorTypeAndShape();
            if (shape.ElementDataType != TensorElementType.Float || shape.Shape is not [1, > 0 and var frames, _])
            {
                throw new InvalidOperationException($"The plate reader {_entry.Name}'s output is not [1, frames, classes] float.");
            }

            return Decode(output.GetTensorDataAsSpan<float>(), (int)frames, _entry.Alphabet!, _entry.TextOrder!);
        }

        public void Dispose()
        {
            _run.Dispose();
            _session.Dispose();
        }
    }
}
