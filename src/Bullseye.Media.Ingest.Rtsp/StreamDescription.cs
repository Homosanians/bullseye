using System.Globalization;
using System.Text;
using Bullseye.Media.Domain;
using Rtsp.Sdp;
using SdpMedia = Rtsp.Sdp.Media;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>The video track a camera described. <paramref name="ParameterSets"/> are bare NAL units.</summary>
public sealed record VideoTrackDescription(
    VideoCodec Codec,
    int PayloadType,
    Uri Control,
    IReadOnlyList<ReadOnlyMemory<byte>> ParameterSets,
    bool HasDecodingOrderNumbers);

/// <summary>
/// The audio track a camera described. <paramref name="Codec"/> is <c>PCMA</c>, <c>PCMU</c>,
/// <c>AAC</c>, <c>OPUS</c> or <c>G726-16</c> to <c>G726-40</c>, or <c>unsupported:</c> and the
/// encoding's name for a track the driver cannot read, which is never set up.
/// <paramref name="AacConfiguration"/> is the hex AudioSpecificConfig for AAC and empty otherwise.
/// </summary>
public sealed record AudioTrackDescription(string Codec, int PayloadType, int ClockRate, Uri Control, string AacConfiguration)
{
    /// <summary>What <see cref="Codec"/> starts with for a track the driver cannot read.</summary>
    public const string UnsupportedPrefix = "unsupported:";

    /// <summary>How many channels the track carries; 0 for one the driver cannot read.</summary>
    public int Channels { get; init; } = 1;

    /// <summary>False for a track the driver cannot read: the status names it, and it is not set up.</summary>
    public bool IsSupported => !Codec.StartsWith(UnsupportedPrefix, StringComparison.Ordinal);
}

/// <summary>
/// What the driver takes from a camera's description (SDP): where to send session
/// requests, the first H.264 or H.265 video track, and the first audio track it can
/// read, else the first one it cannot (<see cref="AudioTrackDescription.IsSupported"/>).
/// <paramref name="Skipped"/> names the tracks it cannot use, for the log.
/// </summary>
public sealed record StreamDescription(
    Uri SessionControl,
    VideoTrackDescription? Video,
    AudioTrackDescription? Audio,
    IReadOnlyList<string> Skipped)
{
    private const int AacSamplesPerFrame = 1024;

    /// <summary>How far apart in RTP time the frames of one AAC packet are.</summary>
    public static int AacFrameTicks => AacSamplesPerFrame;

    /// <param name="sdp">The body of the DESCRIBE answer.</param>
    /// <param name="requestAddress">The address the description was asked for, without credentials.</param>
    /// <param name="contentBase">The answer's Content-Base header, or Content-Location, when it has one.</param>
    public static StreamDescription Read(ReadOnlyMemory<byte> sdp, Uri requestAddress, string? contentBase)
    {
        ArgumentNullException.ThrowIfNull(requestAddress);

        SdpFile file;
        using (var reader = new StringReader(Encoding.UTF8.GetString(sdp.Span)))
        {
            file = SdpFile.ReadLoose(reader);
        }

        // The same order of precedence as FFmpeg, which every camera is tested against:
        // the request address, replaced by Content-Base, replaced by an absolute session-level control.
        Uri sessionControl = requestAddress;
        if (TryAbsolute(contentBase, out Uri? fromHeader))
        {
            sessionControl = fromHeader;
        }

        if (TryAbsolute(ControlOf(file.Attributs), out Uri? fromSession))
        {
            sessionControl = fromSession;
        }

        VideoTrackDescription? video = null;
        AudioTrackDescription? audio = null;
        var skipped = new List<string>();
        foreach (SdpMedia media in file.Medias)
        {
            if (media.MediaType == SdpMedia.MediaTypes.video && video is null)
            {
                video = ReadVideo(media, sessionControl);
                if (video is null)
                {
                    skipped.Add("video " + NameOf(media));
                }
            }
            else if (media.MediaType == SdpMedia.MediaTypes.audio && audio is not { IsSupported: true })
            {
                // A track that cannot be read is kept only for its name, until one that can is found.
                AudioTrackDescription read = ReadAudio(media, sessionControl);
                if (!read.IsSupported)
                {
                    skipped.Add("audio " + NameOf(media));
                }

                if (audio is null || read.IsSupported)
                {
                    audio = read;
                }
            }
        }

        return new StreamDescription(sessionControl, video, audio, skipped);
    }

    /// <summary>
    /// The ONVIF audio backchannel a description offers: the first audio track the camera marks <c>a=sendonly</c> (the direction is
    /// the camera's own: it is the client that sends on it), or null when there is none. A track may offer many codecs on its one line
    /// (a Dahua offers 25, L16 first); the talk is sent in the best one the box can send (<see cref="TalkCodecRank"/>), as
    /// <c>PCMA</c>, <c>PCMU</c> or <c>L16</c> with that codec's own payload type and rate, never a codec under another's number. A track
    /// with none of them is named as <see cref="Read"/> names audio, with the <see cref="AudioTrackDescription.UnsupportedPrefix"/>.
    /// </summary>
    /// <param name="sdp">The body of the DESCRIBE answer.</param>
    /// <param name="requestAddress">The address the description was asked for, without credentials.</param>
    /// <param name="preferred">The codec and rate to send in when the track offers them, before any other.</param>
    public static AudioTrackDescription? Backchannel(ReadOnlyMemory<byte> sdp, Uri requestAddress, (string Codec, int Rate)? preferred = null)
    {
        ArgumentNullException.ThrowIfNull(requestAddress);
        if (sdp.IsEmpty)
        {
            return null;
        }

        SdpFile file;
        using (var reader = new StringReader(Encoding.UTF8.GetString(sdp.Span)))
        {
            file = SdpFile.ReadLoose(reader);
        }

        List<SdpMedia> audio = [.. file.Medias.Where(media => media.MediaType == SdpMedia.MediaTypes.audio)];
        int index = audio.FindIndex(media => media.Attributs.Any(attribute => string.Equals(attribute.Key, "sendonly", StringComparison.OrdinalIgnoreCase)));
        if (index < 0)
        {
            return null;
        }

        SdpMedia track = audio[index];

        // The library keeps one payload type of a line that lists many, so the list is read from the line itself.
        string[] formats = AudioMediaLines(sdp.Span).ElementAtOrDefault(index) ?? [];
        (string Codec, int PayloadType, int Rate, int Rank)? best = null;
        foreach (string format in formats)
        {
            if (!int.TryParse(format, NumberStyles.None, CultureInfo.InvariantCulture, out int payloadType))
            {
                continue;
            }

            AttributRtpMap? map = track.Attributs.OfType<AttributRtpMap>().FirstOrDefault(rtpmap => rtpmap.PayloadNumber == payloadType);
            string? name = map?.EncodingName ?? payloadType switch { 0 => "PCMU", 8 => "PCMA", _ => null };
            int rate = int.TryParse(map?.ClockRate, NumberStyles.Integer, CultureInfo.InvariantCulture, out int clock) && clock > 0 ? clock : 8000;
            int? rank = name is null ? null
                : preferred is { } wanted && string.Equals(wanted.Codec, name, StringComparison.OrdinalIgnoreCase) && wanted.Rate == rate ? -1
                : TalkCodecRank(name, rate);
            if (name is not null && rank is int ranked && (best is null || ranked < best.Value.Rank))
            {
                best = (name.ToUpperInvariant(), payloadType, rate, ranked);
            }
        }

        return best is { } chosen
            ? new AudioTrackDescription(chosen.Codec, chosen.PayloadType, chosen.Rate, ResolveControl(requestAddress, ControlOf(track.Attributs)), string.Empty)
            : ReadAudio(track, requestAddress);
    }

    /// <summary>
    /// How good a codec is for a talk, lower first; null for one the talk cannot send. G.711 at 8 kHz first (what every camera that
    /// offers it plays), then G.711 at another rate, then 16-bit linear PCM; nothing above 48 kHz.
    /// </summary>
    public static int? TalkCodecRank(string codec, int rate)
    {
        ArgumentNullException.ThrowIfNull(codec);
        if (rate is < 1 or > 48_000)
        {
            return null;
        }

        bool narrow = rate == 8000;
        return codec.ToUpperInvariant() switch
        {
            "PCMA" => narrow ? 0 : 2,
            "PCMU" => narrow ? 1 : 3,
            "L16" => narrow ? 4 : 5,
            _ => null,
        };
    }

    /// <summary>The formats of each <c>m=audio</c> line, in order.</summary>
    private static List<string[]> AudioMediaLines(ReadOnlySpan<byte> sdp)
    {
        var lines = new List<string[]>();
        foreach (string line in Encoding.UTF8.GetString(sdp).Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith("m=audio ", StringComparison.Ordinal))
            {
                string[] words = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                lines.Add(words.Length > 3 ? words[3..] : []);
            }
        }

        return lines;
    }

    /// <summary>
    /// The address of one track. An absolute control is used as it is. A relative one is
    /// appended to the session address as text, which keeps a query string in place:
    /// <c>rtsp://camera/cam/realmonitor?channel=1&amp;subtype=0</c> plus <c>trackID=0</c>
    /// must not lose its query, as resolving it like a web link would.
    /// </summary>
    public static Uri ResolveControl(Uri sessionControl, string? control)
    {
        ArgumentNullException.ThrowIfNull(sessionControl);
        if (string.IsNullOrWhiteSpace(control) || control == "*")
        {
            return sessionControl;
        }

        if (TryAbsolute(control, out Uri? absolute))
        {
            return absolute;
        }

        string session = sessionControl.OriginalString;
        return new Uri(session.EndsWith('/') ? session + control : session + "/" + control);
    }

    private static bool TryAbsolute(string? text, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Uri? uri)
    {
        uri = null;
        return !string.IsNullOrWhiteSpace(text)
            && text.Contains("://", StringComparison.Ordinal)
            && Uri.TryCreate(text.Trim(), UriKind.Absolute, out uri);
    }

    private static string? ControlOf(IEnumerable<Attribut> attributes) =>
        attributes.FirstOrDefault(attribute => string.Equals(attribute.Key, "control", StringComparison.OrdinalIgnoreCase))?.Value;

    private static string NameOf(SdpMedia media) =>
        media.Attributs.OfType<AttributRtpMap>().FirstOrDefault()?.EncodingName
        ?? "payload type " + media.PayloadType.ToString(CultureInfo.InvariantCulture);

    private static VideoTrackDescription? ReadVideo(SdpMedia media, Uri sessionControl)
    {
        foreach (AttributRtpMap map in media.Attributs.OfType<AttributRtpMap>())
        {
            VideoCodec codec;
            if (string.Equals(map.EncodingName, "H264", StringComparison.OrdinalIgnoreCase))
            {
                codec = VideoCodec.H264;
            }
            else if (string.Equals(map.EncodingName, "H265", StringComparison.OrdinalIgnoreCase))
            {
                codec = VideoCodec.H265;
            }
            else
            {
                continue;
            }

            string? parameters = FormatParametersFor(media, map.PayloadNumber)?.FormatParameter;
            return new VideoTrackDescription(
                codec,
                map.PayloadNumber,
                ResolveControl(sessionControl, ControlOf(media.Attributs)),
                ParameterSets(codec, parameters),
                codec == VideoCodec.H265 && HasDecodingOrderNumbers(parameters));
        }

        return null;
    }

    private static AudioTrackDescription ReadAudio(SdpMedia media, Uri sessionControl)
    {
        Uri control = ResolveControl(sessionControl, ControlOf(media.Attributs));
        AttributRtpMap? map = media.Attributs.OfType<AttributRtpMap>().FirstOrDefault();
        int clockRate = int.TryParse(map?.ClockRate, NumberStyles.Integer, CultureInfo.InvariantCulture, out int rate) && rate > 0
            ? rate
            : 8000;
        int channels = int.TryParse(map?.EncodingParameters, NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) && count > 0
            ? count
            : 1;

        // Payload types 0 and 8 are fixed by the RTP profile and need no rtpmap line.
        if (media.PayloadType == 0 || string.Equals(map?.EncodingName, "PCMU", StringComparison.OrdinalIgnoreCase))
        {
            return new AudioTrackDescription("PCMU", map?.PayloadNumber ?? 0, clockRate, control, string.Empty) { Channels = channels };
        }

        if (media.PayloadType == 8 || string.Equals(map?.EncodingName, "PCMA", StringComparison.OrdinalIgnoreCase))
        {
            return new AudioTrackDescription("PCMA", map?.PayloadNumber ?? 8, clockRate, control, string.Empty) { Channels = channels };
        }

        if (map is not null && string.Equals(map.EncodingName, "MPEG4-GENERIC", StringComparison.OrdinalIgnoreCase))
        {
            AttributFmtp? format = FormatParametersFor(media, map.PayloadNumber);
            string configuration = format?["config"] ?? string.Empty;
            bool highBitRate = string.Equals(format?["mode"], "AAC-hbr", StringComparison.OrdinalIgnoreCase);
            if (highBitRate && configuration.Length >= 4 && configuration.Length % 2 == 0 && configuration.All(Uri.IsHexDigit))
            {
                return new AudioTrackDescription("AAC", map.PayloadNumber, clockRate, control, configuration)
                {
                    Channels = AacChannels(Convert.FromHexString(configuration)) ?? channels,
                };
            }
        }

        if (map is not null && string.Equals(map.EncodingName, "opus", StringComparison.OrdinalIgnoreCase))
        {
            // RFC 7587: the rtpmap always says opus/48000/2, whatever the camera sends. Whether it sends
            // stereo is sprop-stereo, which is 0 (mono) when it is not given.
            AttributFmtp? format = FormatParametersFor(media, map.PayloadNumber);
            int opusChannels = format?["sprop-stereo"]?.Trim() == "1" ? 2 : 1;
            return new AudioTrackDescription("OPUS", map.PayloadNumber, OpusDepacketizer.SampleRate, control, string.Empty) { Channels = opusChannels };
        }

        if (map?.EncodingName is { } encodingName && G726Names.Parse(encodingName) is > 0 and int bits)
        {
            return new AudioTrackDescription(G726Names.Of(bits), map.PayloadNumber, G726Depacketizer.SampleRate, control, string.Empty);
        }

        string name = map?.EncodingName is { Length: > 0 } encoding ? encoding : StaticPayloadName(media.PayloadType);
        return new AudioTrackDescription(AudioTrackDescription.UnsupportedPrefix + name, map?.PayloadNumber ?? media.PayloadType, clockRate, control, string.Empty)
        {
            Channels = 0,
        };
    }

    /// <summary>The channel configuration of an AudioSpecificConfig (ISO 14496-3 1.6.2.1); null when it does not say (0) or cannot be read.</summary>
    private static int? AacChannels(ReadOnlySpan<byte> configuration)
    {
        // 5 bits of object type (31: 6 more), 4 bits of frequency index (15: 24 bits of frequency), 4 bits of channels.
        int bit = 5;
        if (configuration.Length >= 1 && configuration[0] >> 3 == 31)
        {
            bit += 6;
        }

        bit += ReadBits(configuration, bit, 4) == 15 ? 4 + 24 : 4;
        return ReadBits(configuration, bit, 4) switch
        {
            int channels and >= 1 and <= 6 => channels,
            7 => 8,
            _ => null,
        };
    }

    /// <summary>Reads <paramref name="count"/> bits, high bit first, from <paramref name="at"/>; -1 when they run past the end.</summary>
    private static int ReadBits(ReadOnlySpan<byte> data, int at, int count)
    {
        if (at + count > data.Length * 8)
        {
            return -1;
        }

        int value = 0;
        for (int i = at; i < at + count; i++)
        {
            value = (value << 1) | ((data[i / 8] >> (7 - (i % 8))) & 1);
        }

        return value;
    }

    /// <summary>The name RFC 3551 gives a static audio payload type, for a track with no rtpmap line.</summary>
    private static string StaticPayloadName(int payloadType) => payloadType switch
    {
        3 => "GSM",
        4 => "G723",
        5 or 6 or 16 or 17 => "DVI4",
        7 => "LPC",
        9 => "G722",
        10 or 11 => "L16",
        12 => "QCELP",
        13 => "CN",
        14 => "MPA",
        15 => "G728",
        18 => "G729",
        _ => "payload-type-" + payloadType.ToString(CultureInfo.InvariantCulture),
    };

    private static AttributFmtp? FormatParametersFor(SdpMedia media, int payloadType)
    {
        AttributFmtp[] all = [.. media.Attributs.OfType<AttributFmtp>()];
        return all.FirstOrDefault(format => format.PayloadNumber == payloadType) ?? all.FirstOrDefault();
    }

    private static List<ReadOnlyMemory<byte>> ParameterSets(VideoCodec codec, string? formatParameters)
    {
        var sets = new List<ReadOnlyMemory<byte>>();
        if (string.IsNullOrWhiteSpace(formatParameters))
        {
            return sets;
        }

        try
        {
            if (codec == VideoCodec.H264)
            {
                sets.AddRange(H264Parameters.Parse(formatParameters).SpropParameterSets.Select(set => (ReadOnlyMemory<byte>)set));
            }
            else
            {
                H265Parameters parameters = H265Parameters.Parse(formatParameters);
                sets.AddRange(parameters.VideoParameterSet.Select(set => (ReadOnlyMemory<byte>)set));
                sets.AddRange(parameters.SequenceParameterSet.Select(set => (ReadOnlyMemory<byte>)set));
                sets.AddRange(parameters.PictureParameterSet.Select(set => (ReadOnlyMemory<byte>)set));
            }
        }
        catch (FormatException)
        {
            // Not base64: the camera's description is wrong, and the stream itself may still carry the sets.
            sets.Clear();
        }

        return sets;
    }

    private static bool HasDecodingOrderNumbers(string? formatParameters)
    {
        if (string.IsNullOrWhiteSpace(formatParameters))
        {
            return false;
        }

        H265Parameters parameters = H265Parameters.Parse(formatParameters);
        return parameters.TryGetValue("sprop-max-don-diff", out string? value)
            && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int difference)
            && difference > 0;
    }
}
