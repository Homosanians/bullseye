using Bullseye.Ai.Inference;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// The devices the GPU images add, without a GPU: which runtime a name gives, what each image's environment makes of it, and the
/// reason a device is passed over, which the AI host logs and the detector reports. The refusals that need ONNX Runtime's native
/// library are in the component tests (OnnxDetectorTests).
/// </summary>
public class InferenceRuntimeTests
{
    [Fact]
    public void The_cuda_name_gives_the_cuda_runtime_and_an_unknown_name_none()
    {
        IInferenceRuntime? cuda = InferenceRuntimes.For("cuda", new DetectorOptions());

        Assert.NotNull(cuda);
        Assert.Equal(InferenceRuntimes.Cuda, cuda.Device);
        Assert.Null(InferenceRuntimes.For("tensorrt", new DetectorOptions()));
    }

    [Fact]
    public void A_missing_nvidia_driver_is_said_first_with_onnx_runtimes_own_words_after_it()
    {
        const string ort = "Failed to load library libonnxruntime_providers_cuda.so with error: libcuda.so.1: cannot open shared object file";

        string reason = CudaRuntime.Reason(ort);

        Assert.StartsWith("No NVIDIA driver reached this container: pass the GPU in through the NVIDIA Container Toolkit. ", reason, StringComparison.Ordinal);
        Assert.EndsWith(ort, reason, StringComparison.Ordinal);
        Assert.Equal("CUDA failure 100: no CUDA-capable device is detected", CudaRuntime.Reason("CUDA failure 100: no CUDA-capable device is detected"));
    }

    [Fact]
    public void The_cuda_image_environment_tries_cuda_then_the_cpu_and_finds_the_provider_beside_the_runtime()
    {
        using var runtime = new TempDirectory();
        string provider = Path.Combine(runtime.Path, DetectorOptions.CudaLibraryName);
        File.WriteAllText(provider, string.Empty);
        var environment = new Dictionary<string, string?> { ["BULLSEYE_AI_DEVICES"] = "cuda,cpu" };

        DetectorOptions options = DetectorOptions.FromEnvironment("/data", name => environment.GetValueOrDefault(name), runtime.Path);

        Assert.Equal([InferenceRuntimes.Cuda, InferenceRuntimes.Cpu], options.DeviceOrder);
        Assert.Equal(provider, options.CudaLibrary);
        Assert.Null(options.OpenVinoLibrary);
    }

    [Fact]
    public void The_default_and_openvino_images_have_no_cuda_provider_and_keep_the_openvino_order()
    {
        using var runtime = new TempDirectory();
        var environment = new Dictionary<string, string?> { ["BULLSEYE_OPENVINO_EP_LIBRARY"] = "/app/openvino/libonnxruntime_providers_openvino_plugin.so" };

        DetectorOptions options = DetectorOptions.FromEnvironment("/data", name => environment.GetValueOrDefault(name), runtime.Path);

        Assert.Null(options.CudaLibrary);
        Assert.Equal([InferenceRuntimes.OpenVinoGpu, InferenceRuntimes.OpenVinoCpu, InferenceRuntimes.Cpu], options.DeviceOrder);
        Assert.Equal("/app/openvino/libonnxruntime_providers_openvino_plugin.so", options.OpenVinoLibrary);
    }
}
