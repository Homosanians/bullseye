using System.Text.Json;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.SmartSearch;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Inference.Plates;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Bullseye.Ai.Inference.SmartSearch;

/// <summary>
/// The <c>embed-image</c> family (1g Task 4): an image tower as <c>tools/ModelExport/smart_search.py</c> leaves it. Input <c>pixels</c>,
/// <c>[1, 3, size, size]</c> RGB, the part letterboxed and never scaled up (<see cref="EmbedInput"/>) with the entry's mean and std;
/// output <c>vector</c>, <c>[1, dim]</c>. Its zero-shot prompts' vectors are in its metadata (<see cref="ZeroShotAttributes.MetadataKey"/>),
/// made by its own text tower, so a job never loads the text tower. It runs where the detector would (<see cref="PlateSessions"/>).
/// </summary>
public static class ImageEmbedFamily
{
    /// <summary>The image tower of the cache, loaded. Throws <see cref="DetectorLoadException"/> when it is missing or not one.</summary>
    public static IImageTower Load(string directory, DetectorOptions options, CancellationToken cancellation)
    {
        (ModelEntry entry, string path) = SmartSearchModelFiles.Image(directory);
        return Create(entry, path, options, cancellation);
    }

    /// <summary>Loads the entry's file. Throws <see cref="DetectorLoadException"/> when it is not a square RGB tower with its prompts, or no device takes it.</summary>
    public static IImageTower Create(ModelEntry entry, string path, DetectorOptions options, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(options);
        if (entry.InputWidth != entry.InputHeight || entry.InputWidth <= 0 || entry.Mean is not { Length: 3 } || entry.Std is not { Length: 3 }
            || entry.ChannelOrder != ModelEntry.Rgb || entry.EmbedModel is not { Length: > 0 })
        {
            throw new DetectorLoadException($"The image model {entry.Name} needs a square RGB input, its mean and std and its embedModel.");
        }

        return PlateSessions.Open<OnnxImageTower>(
            entry,
            path,
            options,
            (session, device) => new OnnxImageTower(session, entry, device),
            tower => tower.Embed(new DecodedFrame(DateTimeOffset.UnixEpoch, 8, 8, new byte[8 * 8 * 3], new Bullseye.Ai.Domain.Frames.GreyPlane(8, 8, new byte[64])), new PixelRect(0, 0, 8, 8), default),
            cancellation);
    }

    private sealed class OnnxImageTower : IImageTower
    {
        private const string Input = "pixels";
        private const string Output = "vector";

        private readonly InferenceSession _session;
        private readonly ModelEntry _entry;
        private readonly ThreadLocal<float[]> _input;
        private readonly RunOptions _run = new();

        public OnnxImageTower(InferenceSession session, ModelEntry entry, string device)
        {
            _session = session;
            _entry = entry;
            Device = device;
            if (!session.InputMetadata.ContainsKey(Input) || !session.OutputMetadata.ContainsKey(Output))
            {
                _run.Dispose();
                throw new DetectorLoadException($"The image model {entry.Name} has no input '{Input}' or no output '{Output}'.");
            }

            try
            {
                Attributes = session.ModelMetadata.CustomMetadataMap.TryGetValue(ZeroShotAttributes.MetadataKey, out string? prompts)
                    ? ZeroShotAttributes.Parse(prompts)
                    : throw new DetectorLoadException($"The image model {entry.Name} carries no zero-shot prompts ({ZeroShotAttributes.MetadataKey}).");
            }
            catch (Exception error) when (error is JsonException or ArgumentException or KeyNotFoundException or InvalidOperationException)
            {
                _run.Dispose();
                throw new DetectorLoadException($"The image model {entry.Name}'s zero-shot prompts cannot be read: {error.Message}", error);
            }

            // One buffer per thread: jobs run at once on this one session, which takes concurrent runs.
            _input = new ThreadLocal<float[]>(() => new float[entry.InputWidth * entry.InputHeight * 3]);
        }

        public string Model => _entry.EmbedModel!;

        public string ModelVersion => _entry.Version;

        public string Device { get; }

        public IAttributeSource Attributes { get; }

        public int InputSize => _entry.InputWidth;

        public float[] Embed(DecodedFrame frame, PixelRect part, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(frame);
            cancellation.ThrowIfCancellationRequested();
            float[] pixels = _input.Value!;
            EmbedInput.Fill(frame.Bgr.Span, frame.Width, frame.Height, part, _entry.InputWidth, pixels, _entry.Mean, _entry.Std);
            using OrtValue input = OrtValue.CreateTensorValueFromMemory(pixels, [1, 3, _entry.InputHeight, _entry.InputWidth]);
            using IDisposableReadOnlyCollection<OrtValue> outputs = _session.Run(_run, [Input], [input], [Output]);
            OrtValue output = outputs[0];
            if (output.GetTensorTypeAndShape().ElementDataType != TensorElementType.Float)
            {
                throw new InvalidOperationException($"The image model {_entry.Name}'s output is not float.");
            }

            return output.GetTensorDataAsSpan<float>().ToArray();
        }

        public void Dispose()
        {
            _run.Dispose();
            _session.Dispose();
            _input.Dispose();
        }
    }
}
