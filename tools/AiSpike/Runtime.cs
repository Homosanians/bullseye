using Intel.ML.OnnxRuntime.EP.OpenVINO;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SessionOptions = Microsoft.ML.OnnxRuntime.SessionOptions;

namespace Bullseye.Tools.AiSpike;

/// <summary>One tensor, in or out: a name, a shape and its values (float32, or int64 for the DETR size input).</summary>
internal sealed record TensorData(string Name, long[] Shape, float[]? Floats, long[]? Longs = null);

internal sealed record TensorInfo(string Name, long[] Shape, string ElementType);

/// <summary>A loaded model. Tensors in, tensors out: nothing of the engine shows (the seam).</summary>
internal interface IInferenceSession : IDisposable
{
    IReadOnlyList<TensorInfo> Inputs { get; }

    IReadOnlyList<TensorInfo> Outputs { get; }

    IReadOnlyList<TensorData> Run(IReadOnlyList<TensorData> inputs);
}

/// <summary>An inference runtime: loads a model file for one device. ORT CPU, OpenVINO CPU and OpenVINO GPU today; TensorRT or MIGraphX later are one more class.</summary>
internal interface IInferenceRuntime
{
    string Name { get; }

    IInferenceSession Load(string modelPath);
}

internal static class OrtHost
{
    private const string Registration = "openvino_ep_registration";
    private static bool _registered;

    /// <summary>Registers the OpenVINO plugin EP once (EP 1.8.0 against ONNX Runtime 1.31.0, verdict V6).</summary>
    public static void RegisterOpenVino()
    {
        if (_registered)
        {
            return;
        }

        OrtEnv.Instance().RegisterExecutionProviderLibrary(Registration, OpenVINOEp.GetLibraryPath());
        _registered = true;
    }

    public static IReadOnlyList<OrtEpDevice> EpDevices() => OrtEnv.Instance().GetEpDevices();
}

/// <summary>Both runtimes here sit on ONNX Runtime's API; they differ in the execution provider they append.</summary>
internal sealed class OrtSessionAdapter : IInferenceSession
{
    private readonly InferenceSession _session;

    public OrtSessionAdapter(InferenceSession session)
    {
        _session = session;
        Inputs = [.. session.InputMetadata.Select(kv => new TensorInfo(kv.Key, [.. kv.Value.Dimensions.Select(d => (long)d)], kv.Value.ElementDataType.ToString()))];
        Outputs = [.. session.OutputMetadata.Select(kv => new TensorInfo(kv.Key, [.. kv.Value.Dimensions.Select(d => (long)d)], kv.Value.ElementDataType.ToString()))];
    }

    public IReadOnlyList<TensorInfo> Inputs { get; }

    public IReadOnlyList<TensorInfo> Outputs { get; }

    public IReadOnlyList<TensorData> Run(IReadOnlyList<TensorData> inputs)
    {
        var values = new List<NamedOnnxValue>(inputs.Count);
        foreach (TensorData t in inputs)
        {
            int[] dims = [.. t.Shape.Select(d => (int)d)];
            values.Add(t.Longs is not null
                ? NamedOnnxValue.CreateFromTensor(t.Name, new DenseTensor<long>(t.Longs, dims))
                : NamedOnnxValue.CreateFromTensor(t.Name, new DenseTensor<float>(t.Floats!, dims)));
        }

        using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results = _session.Run(values);
        var outputs = new List<TensorData>(results.Count);
        foreach (DisposableNamedOnnxValue r in results)
        {
            if (r.ElementType == TensorElementType.Int64)
            {
                Tensor<long> t = r.AsTensor<long>();
                outputs.Add(new TensorData(r.Name, [.. t.Dimensions.ToArray().Select(d => (long)d)], null, t.ToArray()));
            }
            else
            {
                Tensor<float> t = r.AsTensor<float>();
                outputs.Add(new TensorData(r.Name, [.. t.Dimensions.ToArray().Select(d => (long)d)], t.ToArray()));
            }
        }

        return outputs;
    }

    public void Dispose() => _session.Dispose();
}

/// <summary>ONNX Runtime's own CPU execution provider.</summary>
internal sealed class OrtCpuRuntime(int intraOpThreads) : IInferenceRuntime
{
    public string Name => $"ort-cpu-{intraOpThreads}t";

    public IInferenceSession Load(string modelPath)
    {
        using var options = new SessionOptions { IntraOpNumThreads = intraOpThreads, InterOpNumThreads = 1, GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        return new OrtSessionAdapter(new InferenceSession(modelPath, options));
    }
}

/// <summary>The OpenVINO plugin execution provider, on one of the devices it lists ("CPU", "GPU").</summary>
internal sealed class OpenVinoRuntime(string device, string? cacheDir, int? threads = null) : IInferenceRuntime
{
    public string Name => $"openvino-{device.ToLowerInvariant()}";

    public IInferenceSession Load(string modelPath)
    {
        OrtHost.RegisterOpenVino();
        OrtEnv env = OrtEnv.Instance();
        OrtEpDevice? pick = null;
        foreach (OrtEpDevice d in env.GetEpDevices())
        {
            if (string.Equals(d.EpName, OpenVINOEp.GetEpName(), StringComparison.OrdinalIgnoreCase) && DeviceName(d).Equals(device, StringComparison.OrdinalIgnoreCase))
            {
                pick = d;
                break;
            }
        }

        if (pick is null)
        {
            throw new InvalidOperationException($"The OpenVINO plugin lists no {device} device.");
        }

        // The plugin takes per-device OpenVINO properties as one JSON string in "load_config" (a plain "cache_dir" option is ignored).
        var properties = new Dictionary<string, object>();
        if (cacheDir is not null)
        {
            Directory.CreateDirectory(cacheDir);
            properties["CACHE_DIR"] = cacheDir;
        }

        if (threads is { } t)
        {
            properties["INFERENCE_NUM_THREADS"] = t;
        }

        var epOptions = new Dictionary<string, string>();
        if (properties.Count > 0)
        {
            epOptions["load_config"] = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object> { [device] = properties });
        }

        using var options = new SessionOptions();
        options.AppendExecutionProvider(env, [pick], epOptions);
        return new OrtSessionAdapter(new InferenceSession(modelPath, options));
    }

    public static string DeviceName(OrtEpDevice d) => d.HardwareDevice.Type switch
    {
        OrtHardwareDeviceType.CPU => "CPU",
        OrtHardwareDeviceType.GPU => "GPU",
        OrtHardwareDeviceType.NPU => "NPU",
        _ => "?",
    };
}
