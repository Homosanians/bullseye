using System.Buffers.Binary;
using Bullseye.Media.Audio;

namespace Bullseye.Media.Host.Talk;

/// <summary>
/// The browser's voice in what the camera takes (Phase 1e, talk; D15): 20 ms frames of 16 kHz mono signed 16-bit little-endian PCM in,
/// the camera's rate and codec out (G.711 A-law or µ-law, or 16-bit PCM in network order). Below 16 kHz the voice is smoothed first
/// (a [1 2 1]/4 low-pass, which leaves speech and a 1 kHz tone as they are and halves what would fold back), then resampled by linear
/// interpolation, the position carried from frame to frame so that nothing clicks at a frame's edge. Before all that each sample is
/// scaled by the talk's volume (<c>audio.talk_volume</c>), and what is still above <see cref="PeakKnee"/> is softened towards full scale:
/// the browser's gain brings speech near full scale, which a small camera speaker at its own full volume turns into loud mumbling.
/// One per talk: it keeps state.
/// </summary>
public sealed class TalkEncoder
{
    /// <summary>The browser's rate (D15).</summary>
    public const int InputRate = 16_000;

    /// <summary>Samples in one browser frame: 20 ms at 16 kHz.</summary>
    public const int FrameSamples = InputRate / 50;

    /// <summary>Bytes in one browser frame (D15): 640, with no header.</summary>
    public const int FrameBytes = FrameSamples * 2;

    /// <summary>Half of full scale: below it a sample passes as the volume made it; above it, it bends smoothly towards full scale.</summary>
    public const int PeakKnee = 16_384;

    private const double FullScale = short.MaxValue;

    private readonly string _codec;
    private readonly bool _linear;
    private readonly bool _smooth;
    private readonly double _step;
    private readonly double _gain;
    private readonly short[] _input = new short[FrameSamples + 1];
    private readonly short[] _output;
    private short _last1;
    private short _last2;
    private double _phase;

    /// <param name="codec">PCMA, PCMU or L16.</param>
    /// <param name="sampleRate">The camera's rate in hertz, up to 48 kHz.</param>
    /// <param name="volumePercent">How loud the voice is sent, 1 to 100 percent of what the browser captured.</param>
    public TalkEncoder(string codec, int sampleRate, double volumePercent = 100)
    {
        if (!(volumePercent is >= 1 and <= 100))
        {
            throw new ArgumentOutOfRangeException(nameof(volumePercent), volumePercent, "A talk's volume is 1 to 100 percent.");
        }

        _gain = volumePercent / 100;
        ArgumentNullException.ThrowIfNull(codec);
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sampleRate, 48_000);
        _linear = string.Equals(codec, "L16", StringComparison.OrdinalIgnoreCase);
        if (!_linear && !string.Equals(codec, AudioCodecs.Pcma, StringComparison.OrdinalIgnoreCase) && !string.Equals(codec, AudioCodecs.Pcmu, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"A talk is encoded as PCMA, PCMU or L16, not {codec}.", nameof(codec));
        }

        _codec = codec.ToUpperInvariant();
        SampleRate = sampleRate;
        _smooth = sampleRate < InputRate;
        _step = (double)InputRate / sampleRate;
        _output = new short[(int)Math.Ceiling((FrameSamples + 1) / _step) + 1];
    }

    /// <summary>The camera's rate.</summary>
    public int SampleRate { get; }

    /// <summary>Encodes one browser frame; the result is the camera's 20 ms (give or take a sample of the resampling).</summary>
    /// <exception cref="ArgumentException">The frame is not <see cref="FrameBytes"/> long.</exception>
    public byte[] Encode(ReadOnlySpan<byte> frame)
    {
        if (frame.Length != FrameBytes)
        {
            throw new ArgumentException($"A talk frame is {FrameBytes} bytes.", nameof(frame));
        }

        // _input[0] is the last sample of the frame before, so that the first output of this frame can lie between the two frames.
        _input[0] = _input[FrameSamples];
        for (int i = 0; i < FrameSamples; i++)
        {
            short sample = Shape(BinaryPrimitives.ReadInt16LittleEndian(frame[(2 * i)..]));
            _input[i + 1] = _smooth ? (short)((_last2 + (2 * _last1) + sample) / 4) : sample;
            _last2 = _last1;
            _last1 = sample;
        }

        int count = 0;
        while (_phase <= FrameSamples)
        {
            int at = (int)_phase;
            double fraction = _phase - at;
            double value = at >= FrameSamples ? _input[at] : _input[at] + (fraction * (_input[at + 1] - _input[at]));
            _output[count++] = (short)Math.Clamp(Math.Round(value), short.MinValue, short.MaxValue);
            _phase += _step;
        }

        _phase -= FrameSamples;
        ReadOnlySpan<short> samples = _output.AsSpan(0, count);
        if (_linear)
        {
            byte[] pcm = new byte[2 * count];
            for (int i = 0; i < count; i++)
            {
                BinaryPrimitives.WriteInt16BigEndian(pcm.AsSpan(2 * i), samples[i]);
            }

            return pcm;
        }

        byte[] codes = new byte[count];
        G711.Encode(_codec, samples, codes);
        return codes;
    }

    /// <summary>
    /// The sample scaled by the volume, and above <see cref="PeakKnee"/> bent along a tanh towards full scale: as steep as a straight
    /// line at the knee, so a voice that only touches it is not coloured, and never at full scale, so nothing is flattened.
    /// </summary>
    private short Shape(short sample)
    {
        double value = sample * _gain;
        double size = Math.Abs(value);
        if (size <= PeakKnee)
        {
            return (short)Math.Round(value);
        }

        double room = FullScale - PeakKnee;
        double softened = PeakKnee + (room * Math.Tanh((size - PeakKnee) / room));
        return (short)Math.Round(Math.CopySign(softened, value));
    }
}
