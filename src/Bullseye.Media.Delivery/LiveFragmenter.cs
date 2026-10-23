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
/// <para>
/// Task 52, smart codecs: a camera whose picture stands still sends nothing for 2 to 4 seconds, so
/// the last frame before the pause is held all that time and then sent with the pause as its
/// length. That is kept. Sending it early with a guessed length (one frame) was weighed and
/// rejected: the next frame would then start after a hole of the pause's length, and a browser's
/// source buffer treats a step of more than two frame lengths as a break in the stream and drops
/// every frame that is not a keyframe until the next keyframe (several seconds of picture lost),
/// and closing the hole by moving the timeline would put this stream's time out of line with the
/// camera's other stream, which the seamless switch between them relies on. What the browser
/// sees instead is a long frame, which it knows for a still (web/src/video/mse.ts) and skips
/// without catching up; while nothing is sent, <see cref="Alive"/> tells it the connection is fine.
/// The recorder is not affected: it writes real durations.
/// </para>
/// <para>
/// Task 73, re-anchors: where the timeline set a frame's time from the clock (<see cref="AccessUnit.TimelineBroke"/>:
/// the camera's timestamps jumped, or a clock-rate correction began) and that put it more than two frame lengths after
/// the frame before, the viewer's time is not stepped: the frame goes one ordinary frame length after the one before,
/// and the viewer is told where its time zero now is on the server's clock (<c>{"type":"shift","startMs":…}</c>), so the
/// two streams of a camera still line up. A pause of the camera that the timeline counted (no re-anchor) stays a long
/// frame, as above. The recording keeps the timeline's times.
/// </para>
/// The viewer's timeline starts at zero at its first frame. The description says where that is
/// on the server's clock (<c>startMs</c>, Unix milliseconds of the unified timeline), so that a
/// browser holding two streams of one camera, each joined at its own keyframe, can tell which
/// frames of the two are the same moment: a frame at <c>tfdt</c> t is at <c>startMs + t</c>.
/// Each stream's timeline is anchored apart, though, at the arrival of its own first packet; where
/// the camera's sender reports tell its clock, <c>cameraOffsetMs</c> says how far that clock is
/// from the timeline, and <c>startMs + cameraOffsetMs + t</c> is the moment on the camera's
/// clock, which one camera keeps for all its streams.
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
    private readonly TimeSpan? _cameraOffset;
    private readonly TimeSpan? _backlog;
    private readonly KeyframeWait _keyframe;
    private FragmentedMp4Writer? _writer;
    private AccessUnit? _held;

    // Task 73: the input time of the newest frame, the viewer's time zero (input ticks), what has been taken out of the
    // timeline at re-anchors so far, and the length of an ordinary frame (the last ordinary step).
    private long _lastInput;
    private long _startTicks;
    private long _shift;
    private long _pace = MediaTime.ClockRate / 25;
    private const long MaxPace = MediaTime.ClockRate / 2;

    /// <summary>
    /// For a stream whose first keyframe carries its parameter sets, which are then the
    /// configuration. A viewer of a hub uses the other constructor: its keyframe may carry none.
    /// </summary>
    public LiveFragmenter(VideoCodec codec)
    {
        _codec = codec;
    }

    /// <summary>For a stream whose configuration is known: <see cref="LiveSubscription.Configuration"/>.</summary>
    /// <param name="configuration">The parameter sets every frame decodes with.</param>
    /// <param name="cameraOffset">
    /// <see cref="LiveSubscription.CameraOffset"/> when the viewer joined: said in the description
    /// as <c>cameraOffsetMs</c>. Later moves are sent with <see cref="Clock"/>.
    /// </param>
    /// <param name="backlog">
    /// How far the viewer's backlog reaches from its first frame to its newest one
    /// (<see cref="LiveSubscription.Backlog"/>): said in the description as <c>backlogMs</c>. The
    /// backlog is sent at once, so the viewer's buffer reaches that far as soon as it is in, and
    /// a player can start at the live moment instead of at a keyframe up to a group of pictures
    /// old. The newest frame itself is held back like every other, so it is where the buffer ends.
    /// </param>
    /// <param name="keyframe">
    /// Whether the viewer waited for a keyframe the camera was asked for (<see cref="LiveStart"/>):
    /// said in the description as <c>"keyframe":"fresh"</c> when it came and the viewer starts at
    /// it, or <c>"keyframe":"missed"</c> when it did not come in time and the viewer starts at the
    /// cached one. Not said when the viewer did not wait.
    /// </param>
    public LiveFragmenter(CodecConfiguration configuration, TimeSpan? cameraOffset = null, TimeSpan? backlog = null, KeyframeWait keyframe = KeyframeWait.None)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (backlog < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(backlog), backlog, "A backlog reaches forward from its first frame.");
        }

        _codec = configuration.Codec;
        _configuration = configuration;
        _cameraOffset = cameraOffset;
        _backlog = backlog;
        _keyframe = keyframe;
    }

    /// <summary>
    /// The camera's clock moved against the timeline, or became known: a text message of its own,
    /// <c>{"type":"clock","cameraOffsetMs":…}</c>, between two fragments.
    /// </summary>
    public static LiveMessage Clock(TimeSpan cameraOffset) =>
        new(true, Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{{\"type\":\"clock\",\"cameraOffsetMs\":{Milliseconds(cameraOffset):0.###}}}")));

    /// <summary>
    /// <c>{"type":"alive"}</c>: sent while the camera has no frame, so that a browser can tell a
    /// camera that sends nothing (a smart codec while the picture stands still) from a connection
    /// that does not deliver. It changes no picture and no time.
    /// </summary>
    public static LiveMessage Alive { get; } = new(true, Encoding.UTF8.GetBytes("{\"type\":\"alive\"}"));

    private static decimal Milliseconds(TimeSpan span) => span.Ticks / (decimal)TimeSpan.TicksPerMillisecond;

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
            string backlog = _backlog is { } reach
                ? string.Create(CultureInfo.InvariantCulture, $",\"backlogMs\":{Milliseconds(reach):0.###}")
                : string.Empty;
            string clock = _cameraOffset is { } offset
                ? string.Create(CultureInfo.InvariantCulture, $",\"cameraOffsetMs\":{Milliseconds(offset):0.###}")
                : string.Empty;
            string keyframe = _keyframe switch
            {
                KeyframeWait.Fresh => ",\"keyframe\":\"fresh\"",
                KeyframeWait.Missed => ",\"keyframe\":\"missed\"",
                _ => string.Empty,
            };
            string description = string.Create(
                CultureInfo.InvariantCulture,
                $"{{\"type\":\"init\",\"codec\":\"{configuration.CodecString}\",\"width\":{configuration.Width},\"height\":{configuration.Height},\"startMs\":{startMs:0.###}{backlog}{clock}{keyframe}}}");
            _writer = writer;
            _held = unit;
            _lastInput = unit.Time.Ticks;
            _startTicks = unit.Time.Ticks;
            return [new LiveMessage(true, Encoding.UTF8.GetBytes(description)), new LiveMessage(false, writer.CreateInitSegment())];
        }

        // Task 73: where the timeline re-anchored to the clock (the camera's timestamps jumped, or a clock-rate correction
        // began), the step from the frame before is the timeline's, not a length the picture had. This viewer's time goes
        // on one frame length after the frame before, and the viewer is told where its time zero now is on the server's
        // clock, so that the two streams of a camera still line up. The recording is not touched.
        // A re-anchor never steps back: StreamTimeline anchors a jump, a restart or a retime at no earlier than one tick
        // after the newest time it has handed out (its `_latest`), so a frame with TimelineBroke is later than every
        // frame before it, and `step` is positive for it (LiveBurstReplayTests). A frame that is
        // not TimelineBroke keeps whatever step it had, as before Task 73.
        long inputTicks = unit.Time.Ticks;
        long step = inputTicks - _lastInput;
        long shiftBefore = _shift;
        if (unit.TimelineBroke && step > 2 * _pace)
        {
            _shift += step - _pace;
        }
        else if (!unit.TimelineBroke && step > 0 && step <= MaxPace)
        {
            _pace = step;
        }

        _lastInput = inputTicks;
        AccessUnit shown = _shift == 0 ? unit : unit with { Time = new MediaTime(inputTicks - _shift) };

        // The frame before lasts until this one. The writer refuses a time that is not after it,
        // or too long after it, and is unchanged when it does.
        ReadOnlyMemory<byte> fragment = _writer.WriteFragment([_held!], shown.Time, allowDeltaStart: true);
        _held = shown;
        var messages = new List<LiveMessage>(2) { new(false, fragment) };
        if (_shift != shiftBefore)
        {
            messages.Add(Shift(_startTicks + _shift));
        }

        return messages;
    }

    /// <summary>
    /// The viewer's time zero is now this far on the server's clock (Unix milliseconds, as <c>startMs</c> in the
    /// description): a text message, <c>{"type":"shift","startMs":…}</c>, after the fragment of the frame before the
    /// re-anchor and before the first fragment after it.
    /// </summary>
    private static LiveMessage Shift(long startTicks) =>
        new(true, Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{{\"type\":\"shift\",\"startMs\":{startTicks / TicksPerMillisecond:0.###}}}")));
}
