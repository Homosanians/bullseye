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
/// The audio track a camera described. <paramref name="Codec"/> is <c>PCMA</c>,
/// <c>PCMU</c> or <c>AAC</c>; <paramref name="AacConfiguration"/> is the hex
/// AudioSpecificConfig for AAC and empty otherwise.
/// </summary>
public sealed record AudioTrackDescription(string Codec, int PayloadType, int ClockRate, Uri Control, string AacConfiguration);

/// <summary>
/// What the driver takes from a camera's description (SDP): where to send session
/// requests, the first H.264 or H.265 video track, and the first G.711 or AAC audio
/// track. <paramref name="Skipped"/> names the tracks it cannot use, for the log.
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
            else if (media.MediaType == SdpMedia.MediaTypes.audio && audio is null)
            {
                audio = ReadAudio(media, sessionControl);
                if (audio is null)
                {
                    skipped.Add("audio " + NameOf(media));
                }
            }
        }

        return new StreamDescription(sessionControl, video, audio, skipped);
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

    private static AudioTrackDescription? ReadAudio(SdpMedia media, Uri sessionControl)
    {
        Uri control = ResolveControl(sessionControl, ControlOf(media.Attributs));
        AttributRtpMap? map = media.Attributs.OfType<AttributRtpMap>().FirstOrDefault();
        int clockRate = int.TryParse(map?.ClockRate, NumberStyles.Integer, CultureInfo.InvariantCulture, out int rate) && rate > 0
            ? rate
            : 8000;

        // Payload types 0 and 8 are fixed by the RTP profile and need no rtpmap line.
        if (media.PayloadType == 0 || string.Equals(map?.EncodingName, "PCMU", StringComparison.OrdinalIgnoreCase))
        {
            return new AudioTrackDescription("PCMU", map?.PayloadNumber ?? 0, clockRate, control, string.Empty);
        }

        if (media.PayloadType == 8 || string.Equals(map?.EncodingName, "PCMA", StringComparison.OrdinalIgnoreCase))
        {
            return new AudioTrackDescription("PCMA", map?.PayloadNumber ?? 8, clockRate, control, string.Empty);
        }

        if (map is not null && string.Equals(map.EncodingName, "MPEG4-GENERIC", StringComparison.OrdinalIgnoreCase))
        {
            AttributFmtp? format = FormatParametersFor(media, map.PayloadNumber);
            string configuration = format?["config"] ?? string.Empty;
            bool highBitRate = string.Equals(format?["mode"], "AAC-hbr", StringComparison.OrdinalIgnoreCase);
            if (highBitRate && configuration.Length >= 4 && configuration.Length % 2 == 0 && configuration.All(Uri.IsHexDigit))
            {
                return new AudioTrackDescription("AAC", map.PayloadNumber, clockRate, control, configuration);
            }
        }

        return null;
    }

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
