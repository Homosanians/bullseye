using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Detection.Decoders;
using Bullseye.Ai.Domain.Frames;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;

namespace Bullseye.Ai.Inference;

/// <summary>
/// The ONNX families: <c>yolox</c>, <c>yolo</c>, <c>detr</c> and <c>detr-post</c>, each with its decoder. A load tries the devices
/// of the configured order (D1) in turn; the first that creates the session and answers a warm-up inference wins. Every
/// device passed over is logged with its reason and listed in <see cref="IDeviceReport.RefusedDevices"/>: the fallback is
/// said, never silent. Adding a family is one more decoder here, nothing else.
/// </summary>
public sealed class OnnxDetectorFamily : IDetectorFamily
{
    private readonly Dictionary<string, IOutputDecoder> _decoders;
    private readonly DetectorOptions _options;
    private readonly ILogger _logger;

    // What was already said at Warning: a model loaded again after an idle unload (D11) says it again only at Debug.
    private readonly HashSet<string> _said = new(StringComparer.Ordinal);
    private readonly Lock _saying = new();

    public OnnxDetectorFamily(DetectorOptions options, ILogger logger)
        : this(options, logger, [new YoloxDecoder(), new YoloDecoder(), new YoloE2eDecoder(), new DetrDecoder(), new DetrPostDecoder()])
    {
    }

    /// <exception cref="ArgumentException">Two decoders claim one family.</exception>
    public OnnxDetectorFamily(DetectorOptions options, ILogger logger, IEnumerable<IOutputDecoder> decoders)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(decoders);
        _options = options;
        _logger = logger;
        _decoders = new Dictionary<string, IOutputDecoder>(StringComparer.Ordinal);
        foreach (IOutputDecoder decoder in decoders)
        {
            if (!_decoders.TryAdd(decoder.Family, decoder))
            {
                throw new ArgumentException($"Two decoders claim the family '{decoder.Family}'.", nameof(decoders));
            }
        }

        Families = [.. _decoders.Keys];
    }

    public IReadOnlyList<string> Families { get; }

    public IDetector Create(ModelEntry entry, string modelsDirectory, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(modelsDirectory);
        IOutputDecoder decoder = DecoderFor(entry.Family);
        if (entry.File is null)
        {
            throw new DetectorLoadException($"The entry {entry.Name} of the {entry.Family} family names no model file.");
        }

        string path = Path.Combine(modelsDirectory, entry.File);
        var refused = new List<string>();
        foreach (string device in _options.DeviceOrder)
        {
            cancellation.ThrowIfCancellationRequested();
            IInferenceRuntime? runtime = InferenceRuntimes.For(device, _options);
            if (runtime is null)
            {
                Refuse(entry, device, "This build knows no such device.", refused);
                continue;
            }

            OnnxDetector? detector = null;
            try
            {
                using var sessionOptions = new SessionOptions();
                runtime.Configure(sessionOptions, entry);
                var session = new InferenceSession(path, sessionOptions);
                try
                {
                    detector = new OnnxDetector(session, entry, decoder, runtime.Device, [.. refused]);
                }
                catch
                {
                    session.Dispose();
                    throw;
                }

                WarmUp(detector, entry);
                if (refused.Count > 0)
                {
                    if (FirstTime($"fell-back|{entry.Name}|{runtime.Device}"))
                    {
                        InferenceLog.FellBack(_logger, entry.Name, runtime.Device, _options.DeviceOrder[0]);
                    }
                    else
                    {
                        InferenceLog.FellBackAgain(_logger, entry.Name, runtime.Device);
                    }
                }

                return detector;
            }
            catch (Exception error) when (error is InferenceRuntimeUnavailableException or OnnxRuntimeException or DetectorLoadException or DllNotFoundException or EntryPointNotFoundException or InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
            {
                detector?.Dispose();
                Refuse(entry, device, error.Message, refused);
            }
        }

        string reasons = refused.Count == 0 ? "The device order is empty." : string.Join(" ", refused);
        throw new DetectorLoadException($"No device could load {entry.Name}. {reasons}");
    }

    /// <summary>The decoder of a family this one serves.</summary>
    /// <exception cref="DetectorLoadException">The family is not one of <see cref="Families"/>.</exception>
    internal IOutputDecoder DecoderFor(string family) => _decoders.TryGetValue(family, out IOutputDecoder? decoder)
        ? decoder
        : throw new DetectorLoadException($"The ONNX families have no decoder for '{family}'.");

    /// <summary>
    /// One inference on a grey frame of the input's size: a device that loads but cannot run is refused here. An entry with a stride
    /// also runs a 16:9 frame, so a device that cannot take the dynamic input at another size is refused at load, not on the first frame.
    /// </summary>
    private static void WarmUp(OnnxDetector detector, ModelEntry entry)
    {
        Run(entry.InputWidth, entry.InputHeight);
        if (entry.Stride > 0)
        {
            Run(entry.InputWidth, Math.Max(1, entry.InputWidth * 9 / 16));
        }

        void Run(int width, int height)
        {
            var bgr = new byte[width * height * 3];
            Array.Fill(bgr, (byte)114);
            var frame = new DecodedFrame(DateTimeOffset.UnixEpoch, width, height, bgr, new GreyPlane(0, 0, ReadOnlyMemory<byte>.Empty));
            _ = detector.Detect(frame, 1f);
        }
    }

    private void Refuse(ModelEntry entry, string device, string reason, List<string> refused)
    {
        if (FirstTime($"refused|{entry.Name}|{device}|{reason}"))
        {
            InferenceLog.DeviceRefused(_logger, entry.Name, device, reason);
        }
        else
        {
            InferenceLog.DeviceRefusedAgain(_logger, entry.Name, device, reason);
        }

        refused.Add($"{device}: {reason}");
    }

    private bool FirstTime(string what)
    {
        lock (_saying)
        {
            return _said.Add(what);
        }
    }
}
