namespace Bullseye.Media.Audio;

/// <summary>
/// The audio codec names, as <c>AudioFormat.Codec</c> spells them, and which one the browser is sent.
/// </summary>
public static class AudioCodecs
{
    /// <summary>G.711 A-law.</summary>
    public const string Pcma = "PCMA";

    /// <summary>G.711 µ-law.</summary>
    public const string Pcmu = "PCMU";

    /// <summary>AAC (the LC profile from cameras).</summary>
    public const string Aac = "AAC";

    /// <summary>Opus.</summary>
    public const string Opus = "OPUS";

    /// <summary>The bits of a G.726 code word the codec name says (<c>G726-16</c> to <c>G726-40</c>); 0 for any other codec.</summary>
    public static int G726Bits(string codec) => codec switch
    {
        "G726-16" => 2,
        "G726-24" => 3,
        "G726-32" => 4,
        "G726-40" => 5,
        _ => 0,
    };

    /// <summary>
    /// What the browser is sent for a camera codec when the browser plays <paramref name="playable"/>: the codec itself,
    /// or the transcode target.
    /// </summary>
    /// <param name="cameraCodec">The camera's codec, as <c>AudioFormat.Codec</c> names it.</param>
    /// <param name="playable">The codecs the browser plays, compared without regard to case.</param>
    /// <param name="transcodeTarget">The codec the camera's audio is transcoded to when the browser cannot play it.</param>
    public static string TargetFor(string cameraCodec, IReadOnlySet<string> playable, string transcodeTarget)
    {
        ArgumentNullException.ThrowIfNull(cameraCodec);
        ArgumentNullException.ThrowIfNull(playable);
        ArgumentNullException.ThrowIfNull(transcodeTarget);

        if (playable.Contains(cameraCodec))
        {
            return cameraCodec;
        }

        foreach (string codec in playable)
        {
            if (string.Equals(codec, cameraCodec, StringComparison.OrdinalIgnoreCase))
            {
                return cameraCodec;
            }
        }

        return transcodeTarget;
    }
}
