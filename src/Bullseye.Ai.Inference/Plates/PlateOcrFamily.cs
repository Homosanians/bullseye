using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Plates;
using Bullseye.Ai.Domain.Tier2;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Bullseye.Ai.Inference.Plates;

/// <summary>
/// The <c>plate-ocr-slots</c> family (1f Task 11, D19): a fixed-slot plate reader as fast-plate-ocr exports it (Task 1's pick,
/// fpo-cct-xs-v1). Input: the plate, a little wider than the detector's box, stretched to the entry's size as uint8 RGB, rows of pixels
/// (<c>[1, height, width, 3]</c>). Output: one probability per slot and character of the entry's <c>alphabet</c> (<c>slots</c> × its
/// length); each slot reads as its likeliest character with that probability, the entry's <c>pad</c> marking an empty slot.
/// </summary>
public static class PlateOcrFamily
{
    public const string Name = "plate-ocr-slots";

    /// <summary>How much of the box's size is added on each side before reading: Task 1's end-to-end figure was measured with 4 %.</summary>
    public const double CropMargin = 0.04;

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

    /// <summary>The slots of one output: each the likeliest character of the alphabet and its probability. Pure.</summary>
    /// <exception cref="ArgumentException">The output is not <paramref name="slots"/> × the alphabet's length.</exception>
    public static PlateRead Decode(ReadOnlySpan<float> probabilities, string alphabet, int slots, char pad)
    {
        ArgumentNullException.ThrowIfNull(alphabet);
        if (probabilities.Length != slots * alphabet.Length)
        {
            throw new ArgumentException($"The output has {probabilities.Length} values, not {slots} slots of {alphabet.Length}.", nameof(probabilities));
        }

        var read = new PlateSlot[slots];
        for (int s = 0; s < slots; s++)
        {
            ReadOnlySpan<float> slot = probabilities.Slice(s * alphabet.Length, alphabet.Length);
            int best = 0;
            for (int c = 1; c < slot.Length; c++)
            {
                if (slot[c] > slot[best])
                {
                    best = c;
                }
            }

            read[s] = new PlateSlot(alphabet[best], Math.Clamp(slot[best], 0f, 1f));
        }

        return new PlateRead(read, pad);
    }

    /// <summary>The plate's box with <see cref="CropMargin"/> on each side, inside the frame.</summary>
    public static PixelRect Widen(PixelRect plate, int frameWidth, int frameHeight)
    {
        double marginX = plate.Width * CropMargin, marginY = plate.Height * CropMargin;
        int x1 = Math.Max(0, (int)Math.Floor(plate.X - marginX));
        int y1 = Math.Max(0, (int)Math.Floor(plate.Y - marginY));
        int x2 = Math.Min(frameWidth, (int)Math.Ceiling(plate.Right + marginX));
        int y2 = Math.Min(frameHeight, (int)Math.Ceiling(plate.Bottom + marginY));
        return new PixelRect(x1, y1, Math.Max(0, x2 - x1), Math.Max(0, y2 - y1));
    }

    /// <summary>
    /// Stretches a part of a packed BGR frame to <paramref name="width"/> × <paramref name="height"/> packed RGB bytes, bilinear with the
    /// pixel centres where OpenCV's <c>INTER_LINEAR</c> puts them (the spike's resize).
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
            _image = new byte[entry.InputWidth * entry.InputHeight * 3];
        }

        public string Model => _entry.Name;

        public string ModelVersion => _entry.Version;

        public string Device { get; }

        public PlateRead Read(DecodedFrame frame, PixelRect plate, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(frame);
            PixelRect part = Widen(plate, frame.Width, frame.Height);
            if (part.Width <= 0 || part.Height <= 0)
            {
                return new PlateRead([], _entry.Pad![0]);
            }

            Stretch(frame.Bgr.Span, frame.Width, part, _image, _entry.InputWidth, _entry.InputHeight);
            return Infer(_image, cancellation);
        }

        public PlateRead Infer(byte[] rgb, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            using OrtValue input = OrtValue.CreateTensorValueFromMemory(rgb, [1, _entry.InputHeight, _entry.InputWidth, 3]);
            using IDisposableReadOnlyCollection<OrtValue> outputs = _session.Run(_run, [_input], [input], [_session.OutputNames[0]]);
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
