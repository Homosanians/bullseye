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
        bool g711 = Output.Codec is AudioCodecs.Pcma or AudioCodecs.Pcmu;

        // AAC-LC's and Opus's silent frames are mono or stereo; G.711's frame (20 ms, as cameras packetize it) has any number of channels.
        if ((!g711 && channels > 2) || SilentFrames.For(Output.Codec, rate, channels) is not { Samples: > 0 } silent)
        {
            return [];
        }

        int frame = silent.Samples;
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

            ReadOnlyMemory<byte> payload = g711 ? SilentFrames.G711(Output.Codec, length * channels) : silent.Data;
            units.Add(new AudioUnit(new MediaTime(start.Ticks + (at * MediaTime.ClockRate / rate)), length, payload));
            at += length;
        }

        return units;
    }
}
