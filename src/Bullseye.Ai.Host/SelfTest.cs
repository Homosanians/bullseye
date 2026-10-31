using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Inference;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;

namespace Bullseye.Ai.Host;

/// <summary>
/// <c>--self-test</c> (Task 11): the image's proof that the detector runs. It loads the built-in default model on ONNX Runtime's
/// CPU execution provider, runs one inference on a blank frame and says the model and the device. It reads only the built-in
/// models directory, never the user's, and starts nothing else.
/// </summary>
internal static class SelfTest
{
    /// <summary>The grey plane's width the decoder gives motion.</summary>
    private const int GreyWidth = 160;

    /// <returns>0 when the inference ran, 1 when the model could not be found, loaded or run.</returns>
    public static int Run(AiHostOptions options, TextWriter output, TextWriter error, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(time);
        using ILoggerFactory logging = LoggerFactory.Create(builder => builder
            .SetMinimumLevel(options.LogLevel)
            .AddConsole(console => console.LogToStandardErrorThreshold = LogLevel.Trace));
        ILogger logger = logging.CreateLogger("Bullseye.Ai.Inference");
        var family = new OnnxDetectorFamily(new DetectorOptions { DeviceOrder = [InferenceRuntimes.Cpu] }, logger);
        try
        {
            ModelRegistry registry = ModelRegistry.Load(options.BuiltInModels, userDirectory: null, [family], logger);
            if (registry.Default is not { } name)
            {
                error.WriteLine($"The self-test failed: the models.json in {options.BuiltInModels} names no default model.");
                return 1;
            }

            var factory = new DetectorFactory(registry, [family], metrics: null, time, logger);
            using IDetector detector = factory.Load(name, CancellationToken.None);
            int width = detector.InputWidth;
            int height = detector.InputHeight;
            int greyHeight = Math.Max(1, height * GreyWidth / width);
            var frame = new DecodedFrame(
                time.GetUtcNow(),
                width,
                height,
                new byte[width * height * 3],
                new GreyPlane(GreyWidth, greyHeight, new byte[GreyWidth * greyHeight]));
            long started = time.GetTimestamp();
            int found = detector.Detect(frame, 0.1f).Count;
            long elapsed = (long)time.GetElapsedTime(started).TotalMilliseconds;
            output.WriteLine($"The self-test passed: the model {detector.Model} ({detector.ModelVersion}, {detector.Family}) ran on device {detector.Device}, {found} detections on a blank frame in {elapsed} ms.");
            return 0;
        }
        // The registry already reports an unreadable models.json as InvalidDataException; JsonException is caught too, so that
        // no read of it can end in a stack trace.
        catch (Exception failure) when (failure is DetectorLoadException or OnnxRuntimeException or InvalidDataException or IOException or System.Text.Json.JsonException)
        {
            error.WriteLine($"The self-test failed: {failure.Message}");
            return 1;
        }
    }
}
