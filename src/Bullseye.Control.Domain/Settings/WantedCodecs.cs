namespace Bullseye.Control.Domain.Settings;

/// <summary>What the wanted codecs of a stream come to.</summary>
public enum WantedCodecOutcome
{
    /// <summary>Nothing is wanted: the camera is left as it is.</summary>
    Unused,

    /// <summary>The stream offers none of the wanted codecs: it is left as it is.</summary>
    NoneOffered,

    /// <summary>The stream holds the first wanted codec it offers already.</summary>
    Holds,

    /// <summary>The stream holds another codec and is to be set to <see cref="WantedCodec.Codec"/>.</summary>
    Change,
}

/// <summary>The pick for one stream: the outcome, and the codec it names (null for <see cref="WantedCodecOutcome.Unused"/> and <see cref="WantedCodecOutcome.NoneOffered"/>).</summary>
public sealed record WantedCodec(WantedCodecOutcome Outcome, string? Codec);

/// <summary>
/// The wanted camera settings: the codec names <c>camera.prefer.video_codecs</c> and <c>camera.prefer.audio_codecs</c>
/// take, in the box's own spelling, and the pick of the first listed codec a stream offers.
/// </summary>
public static class WantedCodecs
{
    /// <summary>The video codecs that may be wanted. MJPEG is never offered by the box's ONVIF read, so a list falls through it.</summary>
    public static IReadOnlyList<string> Video { get; } = ["H265", "H264", "MJPEG"];

    /// <summary>The audio codecs that may be wanted. The box knows G.711 as one codec: it does not tell µ-law from A-law.</summary>
    public static IReadOnlyList<string> Audio { get; } = ["AAC", "G711", "G726"];

    public const string VideoWords = "H265, H264 or MJPEG";

    public const string AudioWords = "AAC, G711 or G726";

    /// <summary>
    /// The first of <paramref name="wanted"/> that <paramref name="offered"/> holds, and whether the stream holds it already
    /// (<paramref name="current"/>; names compare without regard to case).
    /// </summary>
    public static WantedCodec Pick(IReadOnlyList<string> wanted, IEnumerable<string> offered, string? current)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        ArgumentNullException.ThrowIfNull(offered);
        if (wanted.Count == 0)
        {
            return new WantedCodec(WantedCodecOutcome.Unused, null);
        }

        var on = new HashSet<string>(offered, StringComparer.OrdinalIgnoreCase);
        foreach (string codec in wanted)
        {
            if (on.Contains(codec))
            {
                return string.Equals(codec, current, StringComparison.OrdinalIgnoreCase)
                    ? new WantedCodec(WantedCodecOutcome.Holds, codec)
                    : new WantedCodec(WantedCodecOutcome.Change, codec);
            }
        }

        return new WantedCodec(WantedCodecOutcome.NoneOffered, null);
    }
}
