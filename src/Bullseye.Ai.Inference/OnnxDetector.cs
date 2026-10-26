using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Bullseye.Ai.Inference;

/// <summary>The devices a load tried and could not use, each with its reason.</summary>
public interface IDeviceReport
{
    IReadOnlyList<string> RefusedDevices { get; }
}

/// <summary>
/// One ONNX model on one device, behind <see cref="IDetector"/>. The inputs and outputs are managed buffers wrapped once in
/// <see cref="OrtValue"/>s, so a frame costs no allocation in ONNX Runtime. Pre-processing follows the entry (resize mode,
/// channel order, scale, mean and std); the family's decoder turns the outputs into boxes; the entry's label map and the
/// letterbox bring them to our labels in fractions of the frame. Generic for every family: the one input the entry names as
/// <see cref="ModelEntry.SizeInput"/> (int64 <c>[1, 2]</c>, the DETR deploy exports' <c>orig_target_sizes</c>) is fed the model's
/// own input size as (width, height), so their boxes come back in input pixels like every other family's; any other extra
/// input refuses the model. Not thread-safe: one call at a time.
/// </summary>
public sealed class OnnxDetector : IDetector, IDeviceReport
{
    private readonly InferenceSession _session;
    private readonly ModelEntry _entry;
    private readonly IOutputDecoder _decoder;
    private readonly LabelMap _labels;
    private readonly RunOptions _run = new();
    private readonly float[] _image;
    private readonly List<OrtValue> _inputValues = [];
    private readonly List<string> _inputNames = [];
    private readonly List<OrtValue> _outputValues = [];
    private readonly (long[] Source, float[] Target)[] _integerOutputs;
    private readonly OutputTensor[] _outputs;
    private readonly List<RawDetection> _raw = [];
    private Letterbox? _letterbox;
    private bool _disposed;

    /// <exception cref="DetectorLoadException">The model's inputs or outputs do not fit the entry.</exception>
    internal OnnxDetector(InferenceSession session, ModelEntry entry, IOutputDecoder decoder, string device, IReadOnlyList<string> refusedDevices)
    {
        _session = session;
        _entry = entry;
        _decoder = decoder;
        _labels = new LabelMap(entry.Classes);
        Device = device;
        RefusedDevices = refusedDevices;
        try
        {
            _image = new float[3 * entry.InputWidth * entry.InputHeight];
            BindInputs();
            (_outputs, _integerOutputs) = BindOutputs();
        }
        catch
        {
            DisposeValues();
            _run.Dispose();
            throw;
        }
    }

    public string Model => _entry.Name;

    public string ModelVersion => _entry.Version;

    public string Family => _entry.Family;

    public string Device { get; }

    public int InputWidth => _entry.InputWidth;

    public int InputHeight => _entry.InputHeight;

    public IReadOnlyList<string> RefusedDevices { get; }

    public IReadOnlyList<Detection> Detect(DecodedFrame frame, float floor)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_letterbox is null || _letterbox.SourceWidth != frame.Width || _letterbox.SourceHeight != frame.Height)
        {
            _letterbox = Letterbox.For(frame.Width, frame.Height, _entry.InputWidth, _entry.InputHeight, _entry.Resize);
        }

        _letterbox.Fill(frame.Bgr.Span, _image, _entry.ChannelOrder, _entry.Scale, _entry.Mean, _entry.Std);
        _session.Run(_run, _inputNames, _inputValues, _entry.OutputNames, _outputValues);
        foreach ((long[] source, float[] target) in _integerOutputs)
        {
            for (int i = 0; i < source.Length; i++)
            {
                target[i] = source[i];
            }
        }

        _raw.Clear();
        _decoder.Decode(_outputs, _entry, floor, _raw);
        var detections = new List<Detection>(_raw.Count);
        _labels.MapInto(_raw, _letterbox, detections);
        return detections;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DisposeValues();
        _run.Dispose();
        _session.Dispose();
    }

    private void DisposeValues()
    {
        foreach (OrtValue value in _inputValues)
        {
            value.Dispose();
        }

        foreach (OrtValue value in _outputValues)
        {
            value.Dispose();
        }

        _inputValues.Clear();
        _outputValues.Clear();
    }

    private void BindInputs()
    {
        bool image = false;
        foreach ((string name, NodeMetadata metadata) in _session.InputMetadata)
        {
            int[] dims = metadata.Dimensions;
            if (metadata.ElementDataType == TensorElementType.Float && dims.Length == 4)
            {
                if (image)
                {
                    throw new DetectorLoadException($"The model {_entry.Name} has two image inputs.");
                }

                if ((dims[1] > 0 && dims[1] != 3) || (dims[2] > 0 && dims[2] != _entry.InputHeight) || (dims[3] > 0 && dims[3] != _entry.InputWidth))
                {
                    throw new DetectorLoadException($"The model {_entry.Name} takes [{string.Join(", ", dims)}], not the entry's 3 x {_entry.InputHeight} x {_entry.InputWidth}.");
                }

                _inputNames.Add(name);
                _inputValues.Add(OrtValue.CreateTensorValueFromMemory(_image, [1, 3, _entry.InputHeight, _entry.InputWidth]));
                image = true;
            }
            else if (name == _entry.SizeInput && metadata.ElementDataType == TensorElementType.Int64 && dims.Length == 2 && dims[1] == 2)
            {
                _inputNames.Add(name);
                _inputValues.Add(OrtValue.CreateTensorValueFromMemory(SizeInputValues(_entry), [1, 2]));
            }
            else
            {
                throw new DetectorLoadException($"The model {_entry.Name} has an input '{name}' ({metadata.ElementDataType}, [{string.Join(", ", dims)}]) the detector cannot fill.");
            }
        }

        if (!image)
        {
            throw new DetectorLoadException($"The model {_entry.Name} has no float image input of rank 4.");
        }

        if (_entry.SizeInput is { } size && !_inputNames.Contains(size))
        {
            throw new DetectorLoadException($"The model {_entry.Name} has no int64 [1, 2] input '{size}', which its entry names as the size input.");
        }
    }

    /// <summary>What the size input is fed: the model's input size as (width, height), the order RT-DETR's and D-FINE's exports take.</summary>
    internal static long[] SizeInputValues(ModelEntry entry) => [entry.InputWidth, entry.InputHeight];

    private (OutputTensor[] Outputs, (long[] Source, float[] Target)[] Integers) BindOutputs()
    {
        var outputs = new OutputTensor[_entry.OutputNames.Count];
        var integers = new List<(long[], float[])>();
        for (int i = 0; i < outputs.Length; i++)
        {
            string name = _entry.OutputNames[i];
            if (!_session.OutputMetadata.TryGetValue(name, out NodeMetadata? metadata))
            {
                throw new DetectorLoadException($"The model {_entry.Name} has no output '{name}'; it has {string.Join(", ", _session.OutputMetadata.Keys)}.");
            }

            int[] dims = [.. metadata.Dimensions];
            if (dims.Length == 0 || dims[0] is not (1 or -1) || dims.Skip(1).Any(d => d <= 0))
            {
                throw new DetectorLoadException($"The model {_entry.Name}'s output '{name}' has the shape [{string.Join(", ", metadata.Dimensions)}]; only a dynamic batch is supported.");
            }

            dims[0] = 1;
            long[] shape = [.. dims.Select(d => (long)d)];
            int count = dims.Aggregate(1, (product, d) => product * d);
            var values = new float[count];
            if (metadata.ElementDataType == TensorElementType.Float)
            {
                _outputValues.Add(OrtValue.CreateTensorValueFromMemory(values, shape));
            }
            else if (metadata.ElementDataType == TensorElementType.Int64)
            {
                var source = new long[count];
                _outputValues.Add(OrtValue.CreateTensorValueFromMemory(source, shape));
                integers.Add((source, values));
            }
            else
            {
                throw new DetectorLoadException($"The model {_entry.Name}'s output '{name}' is {metadata.ElementDataType}; only float and int64 are supported.");
            }

            outputs[i] = new OutputTensor(name, dims, values);
        }

        return (outputs, [.. integers]);
    }
}
