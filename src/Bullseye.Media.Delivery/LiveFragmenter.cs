using System.Globalization;
using System.Text;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;

namespace Bullseye.Media.Delivery;

/// <summary>One WebSocket message to a viewer: text (the stream's description) or binary (MP4 bytes).</summary>
public readonly record struct LiveMessage(bool IsText, ReadOnlyMemory<byte> Payload);

/// <summary>
/// Turns one viewer's frames into what a browser's SourceBuffer takes: a description, the init
/// segment, then one fragment per frame. A frame is sent when the next one arrives, because only
/// then is its length known; that is one frame of latency and no more. A frame is never sent
/// with a length that was guessed: a browser treats a fragment that ends before the next begins
/// as a hole in the video, and stalls at it. So the newest frame is always held back, and the
/// last frame before the stream ends or breaks is never sent.
/// The viewer's timeline starts at zero at its first frame. The description says where that is
/// on the server's clock (<c>startMs</c>, Unix milliseconds of the unified timeline), so that a
/// browser holding two streams of one camera, each joined at its own keyframe, can tell which
/// frames of the two are the same moment: a frame at <c>tfdt</c> t is at <c>startMs + t</c>.
/// <para>
/// A frame this cannot write throws <see cref="ArgumentException"/>,
/// <see cref="InvalidDataException"/> or <see cref="CodecConfigurationChangedException"/>: a
/// time that is not after the frame before or more than <see cref="LiveHub.MaxFrameStep"/> after
/// it, a parameter set that is none of the configuration's, a first frame that is no keyframe,
/// a frame without a slice. The fragmenter is then of no more use: the session ends and the
/// viewer connects again, which starts a new one.
/// </para>
/// Not safe for use from more than one thread at a time.
/// </summary>
public sealed class LiveFragmenter
{
    private const decimal TicksPerMillisecond = MediaTime.ClockRate / 1000m;

    private readonly VideoCodec _codec;
    private readonly CodecConfiguration? _configuration;
    private FragmentedMp4Writer? _writer;
    private AccessUnit? _held;

    /// <summary>
    /// For a stream whose first keyframe carries its parameter sets, which are then the
    /// configuration. A viewer of a hub uses the other constructor: its keyframe may carry none.
    /// </summary>
    public LiveFragmenter(VideoCodec codec)
    {
        _codec = codec;
    }

    /// <summary>For a stream whose configuration is known: <see cref="LiveSubscription.Configuration"/>.</summary>
    public LiveFragmenter(CodecConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        _codec = configuration.Codec;
        _configuration = configuration;
    }

    /// <summary>
    /// Takes the next frame and returns what can be sent now: for the first frame the description
    /// and the init segment, for every later one the fragment of the frame before it.
    /// </summary>
    public IReadOnlyList<LiveMessage> Push(AccessUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        if (_writer is null)
        {
            if (!unit.IsKeyframe)
            {
                throw new ArgumentException("A live stream starts with a keyframe.", nameof(unit));
            }

            CodecConfiguration configuration = _configuration ?? CodecConfiguration.FromAnnexB(_codec, unit.Data);
            var writer = new FragmentedMp4Writer(configuration, LiveHub.MaxFrameStep);
            // Unix milliseconds to a thousandth (a 90 kHz tick is 1/90 ms): exact as a decimal,
            // and well inside what a JavaScript number holds exactly.
            decimal startMs = unit.Time.Ticks / TicksPerMillisecond;
            string description = string.Create(
                CultureInfo.InvariantCulture,
                $"{{\"type\":\"init\",\"codec\":\"{configuration.CodecString}\",\"width\":{configuration.Width},\"height\":{configuration.Height},\"startMs\":{startMs:0.###}}}");
            _writer = writer;
            _held = unit;
            return [new LiveMessage(true, Encoding.UTF8.GetBytes(description)), new LiveMessage(false, writer.CreateInitSegment())];
        }

        // The frame before lasts until this one. The writer refuses a time that is not after it,
        // or too long after it, and is unchanged when it does.
        ReadOnlyMemory<byte> fragment = _writer.WriteFragment([_held!], unit.Time, allowDeltaStart: true);
        _held = unit;
        return [new LiveMessage(false, fragment)];
    }
}
