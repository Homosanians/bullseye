using System.Text.Json;
using Bullseye.Ai.Domain.Detection;
using Microsoft.ML.OnnxRuntime;

namespace Bullseye.Ai.Inference;

/// <summary>
/// One device a model can run on (the seam that keeps the engine out of the callers): it prepares a session's options for its execution provider, or
/// says why it cannot. ONNX Runtime's CPU execution provider, the OpenVINO plugin and CUDA are the ones today; TensorRT,
/// MIGraphX or DirectML are one more class each, named in the device order. Tensors in and out, and the decoders, do not
/// change with the device.
/// </summary>
public interface IInferenceRuntime
{
    /// <summary>The name the device order and <see cref="IDetector.Device"/> use.</summary>
    string Device { get; }

    /// <summary>Adds the execution provider to <paramref name="options"/> for <paramref name="entry"/>.</summary>
    /// <exception cref="InferenceRuntimeUnavailableException">The device is not there or cannot be used.</exception>
    void Configure(SessionOptions options, ModelEntry entry);
}

/// <summary>A device of the order that is not there (no plugin library, no GPU), with the reason.</summary>
public sealed class InferenceRuntimeUnavailableException : Exception
{
    public InferenceRuntimeUnavailableException()
    {
    }

    public InferenceRuntimeUnavailableException(string message)
        : base(message)
    {
    }

    public InferenceRuntimeUnavailableException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>The runtimes this build knows, by device name.</summary>
public static class InferenceRuntimes
{
    public const string Cpu = "cpu";
    public const string OpenVinoCpu = "openvino-cpu";
    public const string OpenVinoGpu = "openvino-gpu";
    public const string Cuda = "cuda";

    /// <summary>The runtime of a device name; null for a name this build does not know.</summary>
    public static IInferenceRuntime? For(string device, DetectorOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return device switch
        {
            Cpu => new OrtCpuRuntime(),
            OpenVinoCpu => new OpenVinoRuntime(OpenVinoCpu, OrtHardwareDeviceType.CPU, "CPU", options),
            OpenVinoGpu => new OpenVinoRuntime(OpenVinoGpu, OrtHardwareDeviceType.GPU, "GPU", options),
            Cuda => new CudaRuntime(options),
            _ => null,
        };
    }

    /// <summary>
    /// What every session gets, whatever the device: one intra-op and one inter-op thread, sequential execution and full
    /// graph optimisation. One thread per session makes the CPU path deterministic and its cost known.
    /// </summary>
    internal static void Base(SessionOptions options)
    {
        options.IntraOpNumThreads = 1;
        options.InterOpNumThreads = 1;
        options.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
        options.GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL;
    }
}

/// <summary>ONNX Runtime's own CPU execution provider: always there, on every platform.</summary>
internal sealed class OrtCpuRuntime : IInferenceRuntime
{
    public string Device => InferenceRuntimes.Cpu;

    public void Configure(SessionOptions options, ModelEntry entry) => InferenceRuntimes.Base(options);
}

/// <summary>
/// ONNX Runtime's CUDA execution provider on the first GPU the container sees (<c>NVIDIA_VISIBLE_DEVICES</c> picks which). Only the
/// cuda image carries its library, beside an ONNX Runtime built with CUDA; elsewhere it is refused before anything is loaded. A
/// container that has the library but no GPU or driver is refused when the provider or the session cannot start, with ONNX
/// Runtime's reason. cuDNN picks its convolution algorithms by heuristic, not by timing each one: the detector's input size
/// changes with the camera's shape, and a timed search would run again at each new size.
/// </summary>
internal sealed class CudaRuntime(DetectorOptions options) : IInferenceRuntime
{
    public string Device => InferenceRuntimes.Cuda;

    public void Configure(SessionOptions sessionOptions, ModelEntry entry)
    {
        ArgumentNullException.ThrowIfNull(sessionOptions);
        if (options.CudaLibrary is not { } library || !File.Exists(library))
        {
            throw new InferenceRuntimeUnavailableException("This image has no CUDA runtime; the -cuda image has it.");
        }

        InferenceRuntimes.Base(sessionOptions);
        try
        {
            using var cuda = new OrtCUDAProviderOptions();
            cuda.UpdateOptions(new Dictionary<string, string> { ["device_id"] = "0", ["cudnn_conv_algo_search"] = "HEURISTIC" });
            sessionOptions.AppendExecutionProvider_CUDA(cuda);
        }
        catch (Exception error) when (error is OnnxRuntimeException or DllNotFoundException or EntryPointNotFoundException)
        {
            throw new InferenceRuntimeUnavailableException(Reason(error.Message), error);
        }
    }

    /// <summary>ONNX Runtime's message, led by what to do when the reason is the usual one: no NVIDIA driver in the container.</summary>
    internal static string Reason(string message) => message.Contains("libcuda.so", StringComparison.Ordinal)
        ? $"No NVIDIA driver reached this container: pass the GPU in through the NVIDIA Container Toolkit. {message}"
        : message;
}

/// <summary>
/// The OpenVINO plugin execution provider on one of its devices. Its library is registered once per process from the path
/// in the configuration; it is not part of the default image and has no linux-arm64 build, so its absence
/// is an ordinary refusal. OpenVINO's model cache goes to <c>&lt;cache&gt;/&lt;model SHA-256&gt;-ort&lt;version&gt;</c>, set through the
/// plugin's <c>load_config</c> (its plain <c>cache_dir</c> option is ignored).
/// </summary>
internal sealed class OpenVinoRuntime(string device, OrtHardwareDeviceType hardware, string openVinoDevice, DetectorOptions options) : IInferenceRuntime
{
    private const string RegistrationName = "openvino";
    private const string EpName = "OpenVINOExecutionProvider";

    private static readonly Lock Registration = new();
    private static string? _registered;
    private static string? _registrationFailure;

    public string Device => device;

    public void Configure(SessionOptions sessionOptions, ModelEntry entry)
    {
        ArgumentNullException.ThrowIfNull(sessionOptions);
        ArgumentNullException.ThrowIfNull(entry);
        OrtEnv env = Register(options.OpenVinoLibrary);
        OrtEpDevice? pick = env.GetEpDevices().FirstOrDefault(d => string.Equals(d.EpName, EpName, StringComparison.Ordinal) && d.HardwareDevice.Type == hardware)
            ?? throw new InferenceRuntimeUnavailableException($"The OpenVINO plugin lists no {openVinoDevice} device.");

        var properties = new Dictionary<string, object>();
        if (options.CacheDirectory is { } cache && entry.Sha256 is { } hash)
        {
            // OpenVINO keys and checks its own blobs by device and driver inside the folder; the folder adds the model and ONNX Runtime.
            string folder = Path.Combine(cache, $"{hash}-ort{env.GetVersionString()}");
            try
            {
                Directory.CreateDirectory(folder);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new InferenceRuntimeUnavailableException($"OpenVINO's model cache {folder} cannot be made: {error.Message}", error);
            }

            properties["CACHE_DIR"] = folder;
        }

        if (hardware == OrtHardwareDeviceType.CPU)
        {
            properties["INFERENCE_NUM_THREADS"] = 1;
        }

        InferenceRuntimes.Base(sessionOptions);
        var providerOptions = new Dictionary<string, string>
        {
            ["load_config"] = JsonSerializer.Serialize(new Dictionary<string, object> { [openVinoDevice] = properties }),
        };
        sessionOptions.AppendExecutionProvider(env, [pick], providerOptions);
    }

    private static OrtEnv Register(string? library)
    {
        if (library is null)
        {
            throw new InferenceRuntimeUnavailableException("The OpenVINO plugin library is not configured (BULLSEYE_OPENVINO_EP_LIBRARY); this image has no OpenVINO.");
        }

        OrtEnv env = OrtEnv.Instance();
        lock (Registration)
        {
            if (_registered is not null)
            {
                return env;
            }

            if (_registrationFailure is not null)
            {
                throw new InferenceRuntimeUnavailableException(_registrationFailure);
            }

            if (!File.Exists(library))
            {
                // Not remembered: the library may be installed later (a mounted volume) without a restart of the process.
                throw new InferenceRuntimeUnavailableException($"The OpenVINO plugin library {library} is not there.");
            }

            try
            {
                env.RegisterExecutionProviderLibrary(RegistrationName, library);
                _registered = library;
                return env;
            }
            catch (OnnxRuntimeException error)
            {
                _registrationFailure = $"The OpenVINO plugin library {library} cannot be registered: {error.Message}";
                throw new InferenceRuntimeUnavailableException(_registrationFailure, error);
            }
        }
    }
}
