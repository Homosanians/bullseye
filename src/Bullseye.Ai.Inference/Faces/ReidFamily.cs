using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Faces;
using Bullseye.Ai.Inference.Plates;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Bullseye.Ai.Inference.Faces;

/// <summary>
/// The <c>osnet</c> family (1h Task 5, task <c>reid</c>): torchreid's OSNet exported to ONNX (amendment 2026-11-24: <c>osnet_x0_25</c>,
/// FP32). Input: one person crop stretched to <see cref="BodyReid.InputHeight"/> x <see cref="BodyReid.InputWidth"/> (torchreid's
/// 256 x 128, height first), RGB planes, <c>(value * scale - mean) / std</c> of the entry (torchreid's ImageNet statistics). Output: one
/// body vector, normalised by <see cref="ReidGallery"/>. It runs where the detector would (<see cref="PlateSessions"/>). Its vectors stay
/// in the AI host: a job uses them to check its track and returns none.
/// </summary>
public static class ReidFamily
{
    public const string Name = "osnet";

    /// <summary>Loads the entry's file. Throws <see cref="DetectorLoadException"/> when no device takes it or it does not fit the entry.</summary>
    public static IBodyEmbedder Create(ModelEntry entry, string path, DetectorOptions options, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(options);
        if (entry.InputWidth != BodyReid.InputWidth || entry.InputHeight != BodyReid.InputHeight || entry.ChannelOrder != ModelEntry.Rgb)
        {
            throw new DetectorLoadException(
                $"The body re-ID model {entry.Name} needs a {BodyReid.InputHeight} x {BodyReid.InputWidth} (height x width) RGB input.");
        }

        if (!Near(entry.Scale, BodyReid.Scale) || entry.Mean is not { Length: 3 } mean || entry.Std is not { Length: 3 } std
            || !Near(mean, BodyReid.Mean) || !Near(std, BodyReid.Std))
        {
            throw new DetectorLoadException($"The body re-ID model {entry.Name} needs torchreid's normalisation: scale 1/255, ImageNet's mean and std.");
        }

        return PlateSessions.Open<OnnxBodyEmbedder>(
            entry,
            path,
            options,
            (session, device) => new OnnxBodyEmbedder(session, entry, device),
            embedder => embedder.Embed(new byte[BodyReid.InputWidth * BodyReid.InputHeight * 3], BodyReid.InputWidth, BodyReid.InputHeight, default),
            cancellation);
    }

    /// <summary>Fills the input (three planes, RGB) from a person crop (packed BGR), stretched bilinearly to the model's size.</summary>
    public static void Fill(ReadOnlySpan<byte> bgr, int width, int height, Span<float> input, ModelEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Letterbox.For(width, height, BodyReid.InputWidth, BodyReid.InputHeight, ModelEntry.StretchResize)
            .Fill(bgr, input, ModelEntry.Rgb, entry.Scale, entry.Mean, entry.Std);
    }

    private static bool Near(float a, float b) => Math.Abs(a - b) <= 1e-4f;

    private static bool Near(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        for (int i = 0; i < b.Length; i++)
        {
            if (!Near(a[i], b[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>One body re-ID model on one device. One call at a time.</summary>
    private sealed class OnnxBodyEmbedder : IBodyEmbedder
    {
        private readonly InferenceSession _session;
        private readonly ModelEntry _entry;
        private readonly string _input;
        private readonly float[] _pixels = new float[BodyReid.InputWidth * BodyReid.InputHeight * 3];
        private readonly RunOptions _run = new();

        public OnnxBodyEmbedder(InferenceSession session, ModelEntry entry, string device)
        {
            _session = session;
            _entry = entry;
            Device = device;
            (string name, NodeMetadata metadata) = session.InputMetadata.Count == 1 ? session.InputMetadata.First() : default;
            if (name is null || metadata.ElementDataType != TensorElementType.Float || metadata.Dimensions.Length != 4 || session.OutputMetadata.Count < 1)
            {
                _run.Dispose();
                throw new DetectorLoadException($"The body re-ID model {entry.Name} must have one float image input of rank 4 and a vector output.");
            }

            _input = name;
        }

        public string Model => _entry.Name;

        public string ModelVersion => _entry.Version;

        public string Device { get; }

        public float[] Embed(ReadOnlySpan<byte> bgr, int width, int height, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            Fill(bgr, width, height, _pixels, _entry);
            using OrtValue input = OrtValue.CreateTensorValueFromMemory(_pixels, [1, 3, BodyReid.InputHeight, BodyReid.InputWidth]);
            using IDisposableReadOnlyCollection<OrtValue> outputs = _session.Run(_run, [_input], [input], [_session.OutputNames[0]]);
            OrtValue output = outputs[0];
            if (output.GetTensorTypeAndShape().ElementDataType != TensorElementType.Float)
            {
                throw new InvalidOperationException($"The body re-ID model {_entry.Name}'s output is not float.");
            }

            ReadOnlySpan<float> vector = output.GetTensorDataAsSpan<float>();
            if (vector.Length != BodyReid.Dim)
            {
                // At load, the warm-up's call: the load fails with this reason.
                throw new InvalidOperationException($"The body re-ID model {_entry.Name} gives {vector.Length} values, not {BodyReid.Dim}.");
            }

            return vector.ToArray();
        }

        public void Dispose()
        {
            _run.Dispose();
            _session.Dispose();
        }
    }
}
