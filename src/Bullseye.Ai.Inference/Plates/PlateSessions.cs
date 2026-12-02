using Bullseye.Ai.Domain.Detection;
using Microsoft.ML.OnnxRuntime;

namespace Bullseye.Ai.Inference.Plates;

/// <summary>
/// A plate model's session on the first device of the order that takes it and answers a warm-up (the detector's device order: OpenVINO on
/// the GPU, on the CPU, then ONNX Runtime's CPU), so the plates run where the detector would.
/// </summary>
internal static class PlateSessions
{
    /// <summary>Opens the session and runs <paramref name="warmUp"/> on it. Throws <see cref="DetectorLoadException"/> when no device takes it.</summary>
    public static T Open<T>(ModelEntry entry, string path, DetectorOptions options, Func<InferenceSession, string, T> wrap, Action<T> warmUp, CancellationToken cancellation)
        where T : class, IDisposable
    {
        var refused = new List<string>();
        foreach (string device in options.DeviceOrder)
        {
            cancellation.ThrowIfCancellationRequested();
            if (InferenceRuntimes.For(device, options) is not { } runtime)
            {
                refused.Add($"{device}: this build knows no such device.");
                continue;
            }

            T? model = null;
            try
            {
                using var sessionOptions = new SessionOptions();
                runtime.Configure(sessionOptions, entry);
                var session = new InferenceSession(path, sessionOptions);
                try
                {
                    model = wrap(session, runtime.Device);
                }
                catch
                {
                    session.Dispose();
                    throw;
                }

                warmUp(model);
                return model;
            }
            catch (Exception error) when (error is InferenceRuntimeUnavailableException or OnnxRuntimeException or DetectorLoadException or DllNotFoundException
                or EntryPointNotFoundException or InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
            {
                model?.Dispose();
                refused.Add($"{device}: {error.Message}");
            }
        }

        throw new DetectorLoadException($"No device could load {entry.Name}. {(refused.Count == 0 ? "The device order is empty." : string.Join(" ", refused))}");
    }
}
