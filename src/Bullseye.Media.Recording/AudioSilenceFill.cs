using Bullseye.Media.Audio;
using Bullseye.Media.Domain;

namespace Bullseye.Media.Recording;

/// <summary>
/// Silent frames for a hole in a recording's audio (D9), in the camera's codec, so a recorded segment's audio track covers it
/// with no hole that would stall a player. A hole is filled when it is longer than two of the camera's frames or longer than
/// 100 ms; a shorter one is left as it is (a step in the track's decode time). Pure: no clock, no I/O.
/// </summary>
public sealed class AudioSilenceFill
{
    /// <summary>A hole longer than this is filled whatever the frame length.</summary>
    public static readonly TimeSpan LongestUnfilledHole = TimeSpan.FromMilliseconds(100);

    private readonly AudioFormat _format;
    private readonly ReadOnlyMemory<byte> _frame;
    private int _cameraFrameSamples;

    /// <exception cref="NotSupportedException">The codec has no silent frame (an unknown codec).</exception>
    public AudioSilenceFill(AudioFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(format.SampleRate, nameof(format));
        _format = format;
        int channels = Math.Max(1, format.Channels);
        (FrameSamples, _frame) = format.Codec.ToUpperInvariant() switch
        {
            AudioCodecs.Aac => (1024, SilentFrames.AacLc(channels)),
            AudioCodecs.Opus => (SilentFrames.OpusSamples, SilentFrames.Opus(channels)),
            AudioCodecs.Pcma or AudioCodecs.Pcmu => (format.SampleRate / 50, SilentFrames.G711(format.Codec.ToUpperInvariant(), format.SampleRate / 50 * channels)),
            _ when G726Bits(format.Codec) is > 0 and int bits => (G726FrameSamples, SilentFrames.G726(bits, G726FrameSamples)),
            _ => throw new NotSupportedException($"There is no silent frame for {format.Codec}."),
        };
    }

    /// <summary>One silent frame's length, in samples at the format's rate.</summary>
    public int FrameSamples { get; }

    /// <summary>20 ms at 8 kHz: a whole number of octets at every G.726 rate.</summary>
    private const int G726FrameSamples = 160;

    /// <summary>Tells the fill how long the camera's own frames are; the hole rule counts in them.</summary>
    public void Saw(AudioUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        if (unit.Samples > 0)
        {
            _cameraFrameSamples = unit.Samples;
        }
    }

    /// <summary>The longest hole that is left unfilled, in 90 kHz ticks: two frames, or 100 ms when that is less.</summary>
    public long HoleTicks
    {
        get
        {
            int frame = _cameraFrameSamples > 0 ? _cameraFrameSamples : FrameSamples;
            long twoFrames = 2L * frame * MediaTime.ClockRate / _format.SampleRate;
            long limit = (long)(LongestUnfilledHole.TotalSeconds * MediaTime.ClockRate);
            return Math.Min(twoFrames, limit);
        }
    }

    /// <summary>
    /// Silent frames from <paramref name="from"/> on, back to back: as many as end nearest <paramref name="to"/>
    /// (<paramref name="nearest"/>, when a frame of the camera's starts there) or as many as fit before it.
    /// </summary>
    public IReadOnlyList<AudioUnit> Frames(long from, long to, bool nearest)
    {
        if (to <= from)
        {
            return [];
        }

        long samples = (to - from) * _format.SampleRate / MediaTime.ClockRate;
        long count = nearest ? (samples + (FrameSamples / 2)) / FrameSamples : samples / FrameSamples;
        var frames = new List<AudioUnit>((int)Math.Min(count, 100_000));
        for (long i = 0; i < count && i < 100_000; i++)
        {
            long ticks = from + (i * FrameSamples * MediaTime.ClockRate / _format.SampleRate);
            frames.Add(new AudioUnit(new MediaTime(ticks), FrameSamples, _frame));
        }

        return frames;
    }

    /// <summary>The ticks <paramref name="count"/> silent frames last.</summary>
    public long TicksOf(long count) => count * FrameSamples * MediaTime.ClockRate / _format.SampleRate;

    private static int G726Bits(string codec) =>
        codec.StartsWith("G726-", StringComparison.OrdinalIgnoreCase) && int.TryParse(codec.AsSpan(5), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int kilobits) && kilobits is 16 or 24 or 32 or 40
            ? kilobits / 8
            : 0;
}
