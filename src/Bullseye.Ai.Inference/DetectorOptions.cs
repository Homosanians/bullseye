namespace Bullseye.Ai.Inference;

/// <summary>
/// Where the detector runs: the device order is data, so another vendor's runtime is one more name in the list and
/// no change to <see cref="Bullseye.Ai.Domain.Detection.IDetector"/>. The first device that loads the model and answers a
/// warm-up inference wins.
/// </summary>
public sealed record DetectorOptions
{
    /// <summary>The device order: OpenVINO on the GPU, then OpenVINO on the CPU, then ONNX Runtime's own CPU execution provider.</summary>
    public static readonly IReadOnlyList<string> DefaultDeviceOrder = [InferenceRuntimes.OpenVinoGpu, InferenceRuntimes.OpenVinoCpu, InferenceRuntimes.Cpu];

    /// <summary><c>BULLSEYE_AI_DEVICES</c> (comma-separated): the devices to try, in order.</summary>
    public IReadOnlyList<string> DeviceOrder { get; init; } = DefaultDeviceOrder;

    /// <summary>
    /// <c>BULLSEYE_OPENVINO_EP_LIBRARY</c>: the OpenVINO plugin execution provider's library
    /// (<c>libonnxruntime_providers_openvino_plugin.so</c>). Null or absent, as in the default CPU-only image and on arm64:
    /// the OpenVINO devices are refused with that reason and the next device is tried.
    /// </summary>
    public string? OpenVinoLibrary { get; init; }

    /// <summary>OpenVINO's compiled-model cache, <c>&lt;data&gt;/ai/ov-cache</c>; one folder per model hash and runtime version.</summary>
    public string? CacheDirectory { get; init; }

    /// <summary>Reads the options from the environment, with the cache under <paramref name="dataDirectory"/>.</summary>
    public static DetectorOptions FromEnvironment(string dataDirectory, Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(dataDirectory);
        ArgumentNullException.ThrowIfNull(environment);
        string? devices = environment("BULLSEYE_AI_DEVICES");
        string? library = environment("BULLSEYE_OPENVINO_EP_LIBRARY");
        return new DetectorOptions
        {
            DeviceOrder = devices is { Length: > 0 }
                ? [.. devices.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]
                : DefaultDeviceOrder,
            OpenVinoLibrary = library is { Length: > 0 } ? library : null,
            CacheDirectory = Path.Combine(dataDirectory, "ai", "ov-cache"),
        };
    }
}
