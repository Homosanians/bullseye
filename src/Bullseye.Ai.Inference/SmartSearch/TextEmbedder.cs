using System.Text.Json;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.SmartSearch;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Inference.Plates;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Bullseye.Ai.Inference.SmartSearch;

/// <summary>
/// The smart search module's text tower of one model (1g D11, Task 4), the <c>embed-text</c> family: a sentence through its tokenizer
/// (<see cref="TextTokenizer"/>, from the file's metadata) into <c>input_ids</c>, and an <c>attention_mask</c> of all ones where the graph takes one (as the spike ran
/// it), out as <c>vector</c>. Found in the AI host's cache of sent models at every load, never at start (<see cref="SmartSearchModelFiles.Text"/>),
/// so making one reads nothing. The tier-2 pool loads it on the first sentence and unloads it after idle.
/// </summary>
public sealed class TextEmbedder : ITextEmbedFamily
{
    private readonly string _directory;
    private readonly DetectorOptions _options;
    private readonly SmartSearchCounters? _counters;

    /// <param name="model">The model's name (the catalogue's <c>embedModel</c>), as the control host asks for it.</param>
    /// <param name="directory">The AI host's cache of sent models.</param>
    /// <param name="counters">The module's figures (<c>text_encodes</c>); none when left out.</param>
    public TextEmbedder(string model, string directory, DetectorOptions options, SmartSearchCounters? counters = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(model);
        ArgumentException.ThrowIfNullOrEmpty(directory);
        Model = model;
        _directory = directory;
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _counters = counters;
    }

    public string ModuleId => SmartSearchModule.Id;

    public string Model { get; }

    public ITextEmbedModel Load(CancellationToken cancellation)
    {
        (ModelEntry entry, string path) = SmartSearchModelFiles.Text(_directory, Model);
        return Create(entry, path, _options, _counters, cancellation);
    }

    /// <summary>Loads the entry's file. Throws <see cref="DetectorLoadException"/> when it has no tokenizer, or no device takes it.</summary>
    public static ITextEmbedModel Create(ModelEntry entry, string path, DetectorOptions options, SmartSearchCounters? counters, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.EmbedModel is not { Length: > 0 })
        {
            throw new DetectorLoadException($"The text model {entry.Name} names no embedModel.");
        }

        return PlateSessions.Open<OnnxTextTower>(
            entry,
            path,
            options,
            (session, device) => new OnnxTextTower(session, entry, device, counters),
            tower => tower.Run("a"),
            cancellation);
    }

    private sealed class OnnxTextTower : ITextEmbedModel
    {
        private const string Ids = "input_ids";
        private const string Mask = "attention_mask";
        private const string Output = "vector";

        private readonly InferenceSession _session;
        private readonly ModelEntry _entry;
        private readonly TextTokenizer _tokenizer;
        private readonly SmartSearchCounters? _counters;
        private readonly long[] _mask;
        private readonly bool _masked;
        private readonly RunOptions _run = new();

        public OnnxTextTower(InferenceSession session, ModelEntry entry, string device, SmartSearchCounters? counters)
        {
            _session = session;
            _entry = entry;
            _counters = counters;
            Device = device;
            if (!session.InputMetadata.ContainsKey(Ids) || session.InputMetadata.Keys.Any(name => name is not (Ids or Mask)) || !session.OutputMetadata.ContainsKey(Output))
            {
                _run.Dispose();
                throw new DetectorLoadException($"The text model {entry.Name} needs the input '{Ids}' ('{Mask}' at most besides) and the output '{Output}'.");
            }

            // SigLIP 2's export reads no mask and has none; MobileCLIP2's takes one.
            _masked = session.InputMetadata.ContainsKey(Mask);

            try
            {
                _tokenizer = session.ModelMetadata.CustomMetadataMap.TryGetValue(TextTokenizer.MetadataKey, out string? json)
                    ? TextTokenizer.Parse(json)
                    : throw new DetectorLoadException($"The text model {entry.Name} carries no tokenizer ({TextTokenizer.MetadataKey}).");
            }
            catch (Exception error) when (error is JsonException or ArgumentException or KeyNotFoundException or InvalidOperationException)
            {
                _run.Dispose();
                throw new DetectorLoadException($"The text model {entry.Name}'s tokenizer cannot be read: {error.Message}", error);
            }

            _mask = new long[_tokenizer.Length];
            Array.Fill(_mask, 1L);
        }

        public string Model => _entry.EmbedModel!;

        public string ModelVersion => _entry.Version;

        public string Device { get; }

        public float[] Embed(string text, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(text);
            cancellation.ThrowIfCancellationRequested();
            float[] vector = Run(text);
            _counters?.TextEncode();
            return vector;
        }

        public float[] Run(string text)
        {
            long[] ids = _tokenizer.Encode(text);
            using OrtValue idsValue = OrtValue.CreateTensorValueFromMemory(ids, [1, ids.Length]);
            using OrtValue maskValue = OrtValue.CreateTensorValueFromMemory(_mask, [1, _mask.Length]);
            using IDisposableReadOnlyCollection<OrtValue> outputs = _masked
                ? _session.Run(_run, [Ids, Mask], [idsValue, maskValue], [Output])
                : _session.Run(_run, [Ids], [idsValue], [Output]);
            OrtValue output = outputs[0];
            if (output.GetTensorTypeAndShape().ElementDataType != TensorElementType.Float)
            {
                throw new InvalidOperationException($"The text model {_entry.Name}'s output is not float.");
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
