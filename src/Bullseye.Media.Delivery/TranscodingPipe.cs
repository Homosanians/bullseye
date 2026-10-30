using Bullseye.Media.Audio;
using Bullseye.Media.Domain;

namespace Bullseye.Media.Delivery;

/// <summary>
/// Camera audio a browser cannot play, made into one it can (Phase 1e, Task 8): G.711 (A-law, µ-law) or G.726 decoded
/// to PCM and encoded by an <see cref="IAudioEncoder"/>. The PCM goes to the encoder at the camera's own rate when the
/// encoder takes it (8 kHz for every G.711 and G.726 camera), and is resampled to 48 kHz otherwise.
/// <para>
/// Time: each encoded frame is timed from the camera frames it was made from. The first frame, and the first after a
/// camera frame that does not start where the one before it ended (more than half a frame off, or
/// <see cref="AudioUnit.TimelineBroke"/>), sets the origin; the frames after it count on from there at the encoder's
/// rate. Before a break the samples kept short of a frame are padded out and sent, at their own time.
/// </para>
/// One stream's: not safe for use from more than one thread at a time. Disposing it disposes the encoder.
/// </summary>
public sealed class TranscodingPipe : IAudioPipe, IDisposable
{
    private readonly IAudioEncoder _encoder;
    private readonly G726Decoder? _g726;
    private readonly Resampler? _resampler;
    private readonly PassThroughAudioPipe _silence;
    private short[] _pcm = new short[1024];
    private short[] _resampled = [];
    private bool _started;
    private long _origin;
    private long _emitted;
    private long _expected;

    /// <param name="input">The camera's format: see <see cref="CanDecode"/>.</param>
    /// <param name="newEncoder">Makes the encoder for PCM at the given rate and channel count.</param>
    public TranscodingPipe(AudioFormat input, Func<int, int, IAudioEncoder> newEncoder)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(newEncoder);
        if (!CanDecode(input))
        {
            throw new ArgumentException($"The audio codec '{input.Codec}' at {input.SampleRate} Hz is not transcoded.", nameof(input));
        }

        Input = input;
        int bits = AudioCodecs.G726Bits(input.Codec);
        _g726 = bits > 0 ? new G726Decoder(bits) : null;
        int rate = OpusEncoderAdapter.IsInputRate(input.SampleRate) ? input.SampleRate : OpusEncoderAdapter.OpusRate;
        _resampler = rate == input.SampleRate ? null : new Resampler(input.SampleRate, rate);
        _encoder = newEncoder(rate, input.Channels);
        Output = new AudioFormat(CodecOf(_encoder.Codec), _encoder.SampleRate, _encoder.Channels, _encoder.SampleEntryConfiguration);
        _silence = new PassThroughAudioPipe(Output);
    }

    /// <summary>The camera's format.</summary>
    public AudioFormat Input { get; }

    public AudioFormat Output { get; }

    /// <summary>
    /// Whether the camera's audio is decoded here: G.711 of one or two channels at any rate, or G.726 (16 to 40 kbit/s)
    /// at 8 kHz, mono.
    /// </summary>
    public static bool CanDecode(AudioFormat input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.SampleRate <= 0)
        {
            return false;
        }

        if (input.Codec is AudioCodecs.Pcma or AudioCodecs.Pcmu)
        {
            return input.Channels is 1 or 2;
        }

        return AudioCodecs.G726Bits(input.Codec) > 0 && input.SampleRate == 8000 && input.Channels == 1;
    }

    /// <summary>The MSE codec string an encoder names, as <see cref="AudioFormat.Codec"/> spells it.</summary>
    public static string CodecOf(string mseCodec) => mseCodec switch
    {
        "opus" => AudioCodecs.Opus,
        "mp4a.40.2" => AudioCodecs.Aac,
        "flac" => "FLAC", // The parked FLAC fallback: no listener is offered FLAC (LiveAudioCodecs) until it is taken up again.
        _ => throw new ArgumentException($"No audio format is known for the codec '{mseCodec}'.", nameof(mseCodec)),
    };

    public IReadOnlyList<AudioUnit> Push(AudioUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        if (unit.Samples <= 0)
        {
            return [];
        }

        List<AudioUnit>? units = null;
        long frameTicks = (long)unit.Samples * MediaTime.ClockRate / Input.SampleRate;
        if (!_started || unit.TimelineBroke || Math.Abs(unit.Time.Ticks - _expected) > frameTicks / 2)
        {
            if (_started)
            {
                Add(ref units, _encoder.Flush());
            }

            _started = true;
            _origin = unit.Time.Ticks;
            _emitted = 0;
        }

        _expected = unit.Time.Ticks + frameTicks;
        Span<short> pcm = Decode(unit.Data.Span);
        if (_resampler is not null)
        {
            int room = _resampler.MaxOutputFor(pcm.Length);
            if (_resampled.Length < room)
            {
                _resampled = new short[room];
            }

            pcm = _resampled.AsSpan(0, _resampler.Process(pcm, _resampled));
        }

        Add(ref units, _encoder.Encode(pcm));
        return units ?? (IReadOnlyList<AudioUnit>)[];
    }

    /// <summary>The samples the encoder keeps short of a frame, padded with silence and sent: the end of what is served.</summary>
    public IReadOnlyList<AudioUnit> Flush()
    {
        List<AudioUnit>? units = null;
        Add(ref units, _encoder.Flush());
        return units ?? (IReadOnlyList<AudioUnit>)[];
    }

    /// <summary>The output codec's own silent frame (D9), as <see cref="PassThroughAudioPipe"/> makes it.</summary>
    public IReadOnlyList<AudioUnit> Silence(MediaTime start, MediaTime until) => _silence.Silence(start, until);

    public void Dispose() => _encoder.Dispose();

    private Span<short> Decode(ReadOnlySpan<byte> data)
    {
        int samples = _g726 is null ? data.Length : _g726.SamplesFor(data.Length);
        if (_pcm.Length < samples)
        {
            _pcm = new short[samples];
        }

        Span<short> pcm = _pcm.AsSpan(0, samples);
        if (_g726 is null)
        {
            G711.Decode(Input.Codec, data, pcm);
            return pcm;
        }

        return pcm[.._g726.Decode(data, pcm)];
    }

    private void Add(ref List<AudioUnit>? units, IReadOnlyList<EncodedAudio> frames)
    {
        if (frames.Count == 0)
        {
            return;
        }

        units ??= new List<AudioUnit>(frames.Count);
        int rate = Output.SampleRate;
        foreach (EncodedAudio frame in frames)
        {
            // Rounded to the nearest tick, so the fragment writer, which rounds back to the nearest sample, lands on the count.
            long ticks = _origin + (((_emitted * MediaTime.ClockRate) + (rate / 2)) / rate);
            units.Add(new AudioUnit(new MediaTime(ticks), frame.Samples, frame.Data));
            _emitted += frame.Samples;
        }
    }
}
