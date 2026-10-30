using Bullseye.Media.Audio;
using Bullseye.Media.Domain;

namespace Bullseye.Media.Delivery;

/// <summary>
/// What one listener's audio goes through on its way to the browser. <see cref="PassThroughAudioPipe"/>, or <see cref="TranscodingPipe"/> (Task 8).
/// Live (Task 5) and recorded (Task 7) audio both feed it <see cref="AudioUnit"/>s. One listener's: not safe for use from
/// more than one thread at a time.
/// </summary>
public interface IAudioPipe
{
    /// <summary>The format of what comes out, which the init segment describes.</summary>
    AudioFormat Output { get; }

    /// <summary>The units of <see cref="Output"/> one camera unit makes; none while an encoder still gathers samples.</summary>
    IReadOnlyList<AudioUnit> Push(AudioUnit unit);

    /// <summary>Silent units of <see cref="Output"/> from <paramref name="start"/> up to <paramref name="until"/> at most (D9); none for a codec without a silent frame.</summary>
    IReadOnlyList<AudioUnit> Silence(MediaTime start, MediaTime until);
}

/// <summary>
/// The camera's audio as it came (<c>codec=pass</c>): AAC, G.711 or Opus. Its silence is the codec's own silent frame (D9):
/// AAC-LC's constant frame for the channel count, G.711's zero code, Opus's 3-byte CELT silence packet.
/// </summary>
public sealed class PassThroughAudioPipe : IAudioPipe
{
    /// <summary>A G.711 silent frame lasts 20 ms, as cameras packetize it; the last one of a fill is cut to fit.</summary>
    private const int G711FrameMilliseconds = 20;

    /// <summary>An Opus CELT silence packet lasts 20 ms at 48 kHz.</summary>
    private const int OpusFrameSamples = 960;

    // RFC 6716: TOC config 31 (CELT fullband, 20 ms), code 0, then a frame that codes silence; s=1 for stereo.
    private static readonly byte[] OpusSilenceMono = [0xF8, 0xFF, 0xFE];
    private static readonly byte[] OpusSilenceStereo = [0xFC, 0xFF, 0xFE];

    public PassThroughAudioPipe(AudioFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        if (!CanPass(format))
        {
            throw new ArgumentException($"The audio codec '{format.Codec}' is not passed to a browser.", nameof(format));
        }

        Output = format;
    }

    public AudioFormat Output { get; }

    /// <summary>
    /// Whether the camera's audio can go to a browser as it is: AAC, G.711 or Opus. Whether a browser plays it is the
    /// browser's to say (Safari plays G.711 through MSE, Chrome does not). G.726 no browser plays.
    /// </summary>
    public static bool CanPass(AudioFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        return format.Codec is AudioCodecs.Aac or AudioCodecs.Pcma or AudioCodecs.Pcmu or AudioCodecs.Opus;
    }

    public IReadOnlyList<AudioUnit> Push(AudioUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        return [unit];
    }

    public IReadOnlyList<AudioUnit> Silence(MediaTime start, MediaTime until)
    {
        long span = until.Ticks - start.Ticks;
        if (span <= 0)
        {
            return [];
        }

        int rate = Output.SampleRate;
        long samples = span * rate / MediaTime.ClockRate;
        int channels = Math.Max(1, Output.Channels);
        (int frame, ReadOnlyMemory<byte> data) = Output.Codec switch
        {
            AudioCodecs.Aac when channels <= 2 => (1024, SilentFrames.AacLc(channels)),
            AudioCodecs.Opus when channels <= 2 => (OpusFrameSamples, (ReadOnlyMemory<byte>)(channels == 1 ? OpusSilenceMono : OpusSilenceStereo)),
            AudioCodecs.Pcma or AudioCodecs.Pcmu => (rate * G711FrameMilliseconds / 1000, ReadOnlyMemory<byte>.Empty),
            _ => (0, ReadOnlyMemory<byte>.Empty),
        };
        if (frame <= 0)
        {
            return [];
        }

        bool g711 = Output.Codec is AudioCodecs.Pcma or AudioCodecs.Pcmu;
        var units = new List<AudioUnit>();
        long at = 0;
        while (at < samples)
        {
            // A coded frame has its fixed length and is not cut: the fill stops short of the next frame by less than one.
            int length = (int)Math.Min(frame, samples - at);
            if (!g711 && length < frame)
            {
                break;
            }

            ReadOnlyMemory<byte> payload = g711 ? SilentFrames.G711(Output.Codec, length * channels) : data;
            units.Add(new AudioUnit(new MediaTime(start.Ticks + (at * MediaTime.ClockRate / rate)), length, payload));
            at += length;
        }

        return units;
    }
}
