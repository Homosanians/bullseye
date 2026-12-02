using System.Globalization;
using Bullseye.Media.Audio;
using Bullseye.Media.Domain;

namespace Bullseye.Media.Host;

/// <summary>Which of the playback views of a segment a request asks for.</summary>
public enum RecordingViewKind
{
    /// <summary>No parameters, or <c>tracks=video</c>.</summary>
    Video,

    /// <summary><c>tracks=all&amp;audio=pass</c>: the file as it is.</summary>
    Pass,

    /// <summary><c>tracks=all&amp;audio=&lt;codec&gt;@&lt;rate&gt;/&lt;channels&gt;</c>, with <c>after</c> or without.</summary>
    Format,
}

/// <summary>
/// The view of a recorded segment a request asks for: <see cref="Wanted"/> for a format, without a configuration;
/// <see cref="After"/> only with one.
/// </summary>
public readonly record struct RecordingView(RecordingViewKind Kind, AudioFormat? Wanted, int? After)
{
    /// <summary>The highest sample rate a format may name, in hertz.</summary>
    private const int MaxSampleRate = 384_000;

    /// <summary>The rate Opus is timed at.</summary>
    private const int OpusRate = 48_000;

    /// <summary>
    /// The view the three query values say; false for any combination the views do not have. The codec of a format is a
    /// browser's query name (<c>aac</c>, <c>opus</c>, <c>flac</c>), or a camera's (<c>PCMA</c>, <c>PCMU</c>, <c>G726-32</c>
    /// …), without regard to case; one that is neither is kept as written, and answered 415 as one nothing produces.
    /// </summary>
    public static bool TryParse(string? tracks, string? audio, string? after, out RecordingView view)
    {
        view = default;
        tracks = string.IsNullOrEmpty(tracks) ? null : tracks;
        audio = string.IsNullOrEmpty(audio) ? null : audio;
        after = string.IsNullOrEmpty(after) ? null : after;
        if (tracks is null or "video")
        {
            view = new RecordingView(RecordingViewKind.Video, null, null);
            return audio is null && after is null;
        }

        if (tracks != "all" || audio is null)
        {
            return false;
        }

        if (audio == "pass")
        {
            view = new RecordingView(RecordingViewKind.Pass, null, null);
            return after is null;
        }

        int? count = null;
        if (after is not null)
        {
            if (!int.TryParse(after, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed))
            {
                return false;
            }

            count = parsed;
        }

        if (!TryFormat(audio, out AudioFormat? wanted))
        {
            return false;
        }

        view = new RecordingView(RecordingViewKind.Format, wanted, count);
        return true;
    }

    /// <summary><c>codec@rate/channels</c>: a codec of letters, digits, dots and dashes, a rate up to 384 kHz and 1 to 8 channels.</summary>
    private static bool TryFormat(string text, out AudioFormat? format)
    {
        format = null;
        int at = text.IndexOf('@', StringComparison.Ordinal);
        int slash = text.IndexOf('/', StringComparison.Ordinal);
        if (at <= 0 || slash < at + 2 || at > 16)
        {
            return false;
        }

        string codec = text[..at];
        if (!codec.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-')
            || !int.TryParse(text.AsSpan(at + 1, slash - at - 1), NumberStyles.None, CultureInfo.InvariantCulture, out int rate)
            || !int.TryParse(text.AsSpan(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int channels)
            || rate is < 1 or > MaxSampleRate
            || channels is < 1 or > 8)
        {
            return false;
        }

        string name = CodecOf(codec);

        // Opus is timed at 48 kHz whatever it was encoded from: the rate named is the camera's, which the transcode encodes from.
        format = new AudioFormat(name, name == AudioCodecs.Opus ? OpusRate : rate, channels, ReadOnlyMemory<byte>.Empty);
        return true;
    }

    /// <summary>A codec as <see cref="AudioFormat.Codec"/> names it.</summary>
    private static string CodecOf(string name) => name.ToUpperInvariant() switch
    {
        "AAC" or "MP4A.40.2" => AudioCodecs.Aac,
        "OPUS" => AudioCodecs.Opus,
        "ALAW" or "PCMA" => AudioCodecs.Pcma,
        "ULAW" or "PCMU" => AudioCodecs.Pcmu,
        string other => other,
    };
}
