using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Faces;
using Bullseye.Ai.Inference.Plates;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Bullseye.Ai.Inference.Faces;

/// <summary>
/// The <c>arcface</c> family (1h Task 4): an ArcFace embedder as the insightface packs ship it (MobileFaceNet of <c>buffalo_sc</c>, the
/// default on a server without AVX2; ResNet-50 of <c>buffalo_l</c> for the AI tier). Input: one float RGB aligned crop of
/// <see cref="FaceAlign.Size"/> px, <c>(value * scale - mean) / std</c> of the entry (insightface's <c>(x - 127.5) / 127.5</c>), as the
/// spike's bench fed it. Output: one vector (512 values for both). It runs where the detector would (<see cref="PlateSessions"/>).
/// </summary>
public static class FaceEmbedderFamily
{
    public const string Name = "arcface";

    /// <summary>Loads the entry's file. Throws <see cref="DetectorLoadException"/> when no device takes it or it does not fit the entry.</summary>
    public static IFaceEmbedder Create(ModelEntry entry, string path, DetectorOptions options, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(options);
        if (entry.InputWidth != FaceAlign.Size || entry.InputHeight != FaceAlign.Size || entry.ChannelOrder != ModelEntry.Rgb
            || entry.Mean is not { Length: 3 } || entry.Std is not { Length: 3 })
        {
            throw new DetectorLoadException($"The face embedder {entry.Name} needs a {FaceAlign.Size} px square RGB input, its mean and std.");
        }

        return PlateSessions.Open<OnnxFaceEmbedder>(
            entry,
            path,
            options,
            (session, device) => new OnnxFaceEmbedder(session, entry, device),
            embedder => embedder.Embed(new byte[FaceAlign.Size * FaceAlign.Size * 3], default),
            cancellation);
    }

    /// <summary>Fills the input (three planes, RGB) from an aligned crop (packed BGR), each value <c>(value * scale - mean) / std</c>.</summary>
    public static void Fill(ReadOnlySpan<byte> aligned, Span<float> input, float scale, ReadOnlySpan<float> mean, ReadOnlySpan<float> std)
    {
        const int plane = FaceAlign.Size * FaceAlign.Size;
        if (aligned.Length < plane * 3 || input.Length < plane * 3)
        {
            throw new ArgumentException("A buffer is shorter than the aligned crop.", nameof(aligned));
        }

        for (int p = 0; p < 3; p++)
        {
            int channel = 2 - p;
            for (int i = 0; i < plane; i++)
            {
                input[(p * plane) + i] = ((aligned[(i * 3) + channel] * scale) - mean[p]) / std[p];
            }
        }
    }

    /// <summary>One face embedder on one device. One call at a time.</summary>
    private sealed class OnnxFaceEmbedder : IFaceEmbedder
    {
        private readonly InferenceSession _session;
        private readonly ModelEntry _entry;
        private readonly string _input;
        private readonly float[] _pixels = new float[FaceAlign.Size * FaceAlign.Size * 3];
        private readonly RunOptions _run = new();

        public OnnxFaceEmbedder(InferenceSession session, ModelEntry entry, string device)
        {
            _session = session;
            _entry = entry;
            Device = device;
            (string name, NodeMetadata metadata) = session.InputMetadata.Count == 1 ? session.InputMetadata.First() : default;
            if (name is null || metadata.ElementDataType != TensorElementType.Float || metadata.Dimensions.Length != 4 || session.OutputMetadata.Count < 1)
            {
                _run.Dispose();
                throw new DetectorLoadException($"The face embedder {entry.Name} must have one float image input of rank 4 and a vector output.");
            }

            _input = name;
        }

        public string Model => _entry.Name;

        public string ModelVersion => _entry.Version;

        public string Device { get; }

        public float[] Embed(ReadOnlySpan<byte> aligned, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            Fill(aligned, _pixels, _entry.Scale, _entry.Mean, _entry.Std);
            using OrtValue input = OrtValue.CreateTensorValueFromMemory(_pixels, [1, 3, FaceAlign.Size, FaceAlign.Size]);
            using IDisposableReadOnlyCollection<OrtValue> outputs = _session.Run(_run, [_input], [input], [_session.OutputNames[0]]);
            OrtValue output = outputs[0];
            if (output.GetTensorTypeAndShape().ElementDataType != TensorElementType.Float)
            {
                throw new InvalidOperationException($"The face embedder {_entry.Name}'s output is not float.");
            }

            return output.GetTensorDataAsSpan<float>().ToArray();
        }

        public void Dispose()
        {
            _run.Dispose();
            _session.Dispose();
        }
    }
}
