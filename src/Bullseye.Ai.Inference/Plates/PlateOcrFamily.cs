using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Plates;
using Bullseye.Ai.Domain.Tier2;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Bullseye.Ai.Inference.Plates;

/// <summary>
/// The <c>plate-ocr-slots</c> family: a fixed-slot plate reader as fast-plate-ocr exports it (fpo-cct-xs-v2 since the
/// reader comparison of 2026-11-10). Input: the plate, a little wider than the detector's box, stretched to the entry's size as uint8 RGB, rows
/// of pixels (<c>[1, height, width, 3]</c>). Output: one probability per slot and character of the entry's <c>alphabet</c> (<c>slots</c> ×
/// its length), the entry's <c>pad</c> marking an empty slot; the formats are decoded from all of them (<see cref="PlateDecoder"/>). A
/// model with more outputs (cct-xs-v2 adds a region head) names the plate's first in the entry's <c>outputNames</c>; with none named, the
/// model's first output. A plate whose rows slope is also read levelled (<see cref="PlateStraightening"/>).
/// </summary>
public static class PlateOcrFamily
{
    public const string Name = "plate-ocr-slots";

    /// <summary>The reader the plate decoder's gate is calibrated for, and what marks its entry: its slots and its plate output's name.</summary>
    public const string CalibratedModel = "fpo-cct-xs-v2";

    public const int CalibratedSlots = 10;

    public const string CalibratedOutput = "plate";

    /// <summary>
    /// How much of the box's size is added on each side before reading: the comparison's end-to-end figure was measured with 4 %, and on
    /// one camera's crops wider ones read fewer of 61 legible plates exactly (4 %: 22, 8 %: 20, 12 %: 12, 15 %: 3), the plate smaller in
    /// the reader's picture. The levelled read (<see cref="PlateStraightening"/>) adds the same.
    /// </summary>
    public const double CropMargin = 0.04;

    /// <summary>
    /// How much of the box's width the wide re-read adds on each side (<see cref="IPlateReader.ReadWide"/>). Never the first read: wider
    /// crops read fewer plates (<see cref="CropMargin"/>). As a second read of one that looks cut short, on one camera's crops, it gave back
    /// cut region digits (<see cref="PlateTier2Family.Widened"/>).
    /// </summary>
    public const double SideMargin = 0.10;

    /// <summary>Loads the entry's file. Throws <see cref="DetectorLoadException"/> when the entry lacks its alphabet, slots or pad, or no device takes it.</summary>
    public static IPlateReader Create(ModelEntry entry, string path, DetectorOptions options, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(options);
        if (entry.Alphabet is not { Length: > 0 } alphabet || entry.Slots <= 0 || entry.Pad is not { Length: 1 } pad || !alphabet.Contains(pad[0], StringComparison.Ordinal)
            || alphabet.Distinct().Count() != alphabet.Length)
        {
            throw new DetectorLoadException($"The plate reader {entry.Name} needs its alphabet (no character twice), its slot count and its pad, one of the alphabet.");
        }

        return PlateSessions.Open(
            entry,
            path,
            options,
            (session, device) => new OnnxPlateReader(session, entry, device),
            reader => reader.Infer(new byte[entry.InputWidth * entry.InputHeight * 3], default),
            cancellation);
    }

    /// <summary>One output as the reader's slots of probabilities. Pure.</summary>
    /// <exception cref="ArgumentException">The output is not <paramref name="slots"/> × the alphabet's length.</exception>
    public static PlateOutput Decode(ReadOnlySpan<float> probabilities, string alphabet, int slots, char pad) => new(alphabet, pad, slots, probabilities);

    /// <summary>The plate's box with <see cref="CropMargin"/> on each side, inside the frame.</summary>
    public static PixelRect Widen(PixelRect plate, int frameWidth, int frameHeight) =>
        Grow(plate, plate.Width * CropMargin, plate.Height * CropMargin, frameWidth, frameHeight);

    private static PixelRect Grow(PixelRect plate, double marginX, double marginY, int frameWidth, int frameHeight)
    {
        int x1 = Math.Max(0, (int)Math.Floor(plate.X - marginX));
        int y1 = Math.Max(0, (int)Math.Floor(plate.Y - marginY));
        int x2 = Math.Min(frameWidth, (int)Math.Ceiling(plate.Right + marginX));
        int y2 = Math.Min(frameHeight, (int)Math.Ceiling(plate.Bottom + marginY));
        return new PixelRect(x1, y1, Math.Max(0, x2 - x1), Math.Max(0, y2 - y1));
    }

    /// <summary>
    /// The plate's box with <see cref="SideMargin"/> of its width on each side and <see cref="CropMargin"/> of its height above and below,
    /// inside the frame: the wide re-read's crop, for a read the box may have cut short.
    /// </summary>
    public static PixelRect WidenToSides(PixelRect plate, int frameWidth, int frameHeight) =>
        Grow(plate, plate.Width * SideMargin, plate.Height * CropMargin, frameWidth, frameHeight);

    /// <summary>
    /// Stretches a part of a packed BGR frame to <paramref name="width"/> × <paramref name="height"/> packed RGB bytes, bilinear with the
    /// pixel centres where OpenCV's <c>INTER_LINEAR</c> puts them (the comparison's resize).
    /// </summary>
    public static void Stretch(ReadOnlySpan<byte> bgr, int frameWidth, PixelRect part, Span<byte> rgb, int width, int height)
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
                int top = ((part.Y + y0) * stride) + (part.X * 3);
                int bottom = ((part.Y + y1) * stride) + (part.X * 3);
                for (int c = 0; c < 3; c++)
                {
                    float upper = bgr[top + (x0 * 3) + c] + ((bgr[top + (x1 * 3) + c] - bgr[top + (x0 * 3) + c]) * tx);
                    float lower = bgr[bottom + (x0 * 3) + c] + ((bgr[bottom + (x1 * 3) + c] - bgr[bottom + (x0 * 3) + c]) * tx);
                    rgb[(((y * width) + x) * 3) + (2 - c)] = (byte)Math.Clamp((int)MathF.Round(upper + ((lower - upper) * ty)), 0, 255);
                }
            }
        }
    }

    /// <summary>One plate reader on one device. One call at a time.</summary>
    private sealed class OnnxPlateReader : IPlateReader
    {
        private readonly InferenceSession _session;
        private readonly ModelEntry _entry;
        private readonly string _input;
        private readonly string _output;
        private readonly byte[] _image;
        private readonly RunOptions _run = new();

        public OnnxPlateReader(InferenceSession session, ModelEntry entry, string device)
        {
            _session = session;
            _entry = entry;
            Device = device;
            (string name, NodeMetadata metadata) = session.InputMetadata.Count == 1 ? session.InputMetadata.First() : default;
            if (name is null || metadata.ElementDataType != TensorElementType.UInt8 || metadata.Dimensions.Length != 4)
            {
                _run.Dispose();
                throw new DetectorLoadException($"The plate reader {entry.Name} must have one uint8 image input of rank 4.");
            }

            _input = name;
            _output = entry.OutputNames is [{ Length: > 0 } named, ..] ? named : session.OutputNames[0];
            int[] dimensions = session.OutputMetadata.TryGetValue(_output, out NodeMetadata? output) ? output.Dimensions : [];
            if (dimensions.Length < 2 || (dimensions.Skip(1).All(size => size > 0) && dimensions.Skip(1).Aggregate(1, (all, size) => all * size) != entry.Slots * entry.Alphabet!.Length))
            {
                _run.Dispose();
                throw new DetectorLoadException($"The plate reader {entry.Name} has no output {_output} of {entry.Slots} slots by its alphabet.");
            }

            _image = new byte[entry.InputWidth * entry.InputHeight * 3];
        }

        public string Model => _entry.Name;

        public string ModelVersion => _entry.Version;

        public string Device { get; }

        public PlateOutput Read(DecodedFrame frame, PixelRect plate, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(frame);
            PixelRect part = Widen(plate, frame.Width, frame.Height);
            if (part.Width <= 0 || part.Height <= 0)
            {
                return new PlateOutput(_entry.Alphabet!, _entry.Pad![0], 0, []);
            }

            Stretch(frame.Bgr.Span, frame.Width, part, _image, _entry.InputWidth, _entry.InputHeight);
            return Infer(_image, cancellation);
        }

        public PlateOutput? ReadLevelled(DecodedFrame frame, PixelRect plate, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(frame);
            double slope = PlateStraightening.Slope(frame.Bgr.Span, frame.Width, frame.Height, plate);
            if (!PlateStraightening.Straightens(slope) || plate.Width <= 0 || plate.Height <= 0)
            {
                return null;
            }

            PlateStraightening.Stretch(frame.Bgr.Span, frame.Width, frame.Height, plate, slope, _image, _entry.InputWidth, _entry.InputHeight);
            return Infer(_image, cancellation);
        }

        public PlateOutput? ReadWide(DecodedFrame frame, PixelRect plate, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(frame);
            PixelRect part = WidenToSides(plate, frame.Width, frame.Height);
            if (part.Width <= 0 || part.Height <= 0)
            {
                return null;
            }

            Stretch(frame.Bgr.Span, frame.Width, part, _image, _entry.InputWidth, _entry.InputHeight);
            return Infer(_image, cancellation);
        }

        public PlateOutput Infer(byte[] rgb, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            using OrtValue input = OrtValue.CreateTensorValueFromMemory(rgb, [1, _entry.InputHeight, _entry.InputWidth, 3]);
            using IDisposableReadOnlyCollection<OrtValue> outputs = _session.Run(_run, [_input], [input], [_output]);
            OrtValue output = outputs[0];
            if (output.GetTensorTypeAndShape().ElementDataType != TensorElementType.Float)
            {
                throw new InvalidOperationException($"The plate reader {_entry.Name}'s output is not float.");
            }

            return Decode(output.GetTensorDataAsSpan<float>(), _entry.Alphabet!, _entry.Slots, _entry.Pad![0]);
        }

        public void Dispose()
        {
            _run.Dispose();
            _session.Dispose();
        }
    }
}
