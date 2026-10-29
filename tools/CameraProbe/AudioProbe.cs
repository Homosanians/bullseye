using System.Globalization;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Bullseye.Tools.CameraProbe;

/// <summary>One audio m= line of a stream's SDP: the rtpmap's encoding, clock rate and channels, and the fmtp's mode.</summary>
public sealed record AudioStreamLine(string Profile, int? PayloadType, string? Encoding, int? ClockRate, int? Channels, string? FmtpMode);

/// <summary>
/// What <c>cameraprobe --audio</c> learns of one camera (V8): counts of its ONVIF audio sources and outputs, its audio
/// encoder configurations and options as encodings and rates, and each stream's audio lines. Encodings and numbers only.
/// </summary>
public sealed record AudioReading(
    int? Sources,
    IReadOnlyList<string> EncoderConfigurations,
    IReadOnlyList<string> EncoderOptions,
    int? Outputs,
    IReadOnlyList<AudioStreamLine> Streams,
    IReadOnlyList<string> Notes);

/// <summary>What <c>cameraprobe --talk-read</c> learns of one camera (V10): the HTTP status and the reply's numeric fields.</summary>
public sealed record TalkReading(int? Status, IReadOnlyList<string> Fields, string? Note);

/// <summary>The parsing and the printing of the audio summary. Every value that leaves here is an encoding name or a number.</summary>
public static partial class AudioProbe
{
    public const string Header = "| Camera | ONVIF audio sources | Audio encoder configurations | Audio encoder options | ONVIF audio outputs | Stream | SDP audio (pt encoding/clock/channels, fmtp mode) |";
    public const string Rule = "| --- | --- | --- | --- | --- | --- | --- |";
    public const string TalkHeader = "| Camera | GET devAudioOutput.cgi?action=getCollect | Numeric fields of the reply |";
    public const string TalkRule = "| --- | --- | --- |";
    public const string TalkPath = "/cgi-bin/devAudioOutput.cgi?action=getCollect";

    private const string MediaWsdl = "http://www.onvif.org/ver10/media/wsdl";

    public static string GetAudioSources => $"<GetAudioSources xmlns=\"{MediaWsdl}\"/>";

    public static string GetAudioEncoderConfigurations => $"<GetAudioEncoderConfigurations xmlns=\"{MediaWsdl}\"/>";

    public static string GetAudioEncoderConfigurationOptions => $"<GetAudioEncoderConfigurationOptions xmlns=\"{MediaWsdl}\"/>";

    public static string GetAudioOutputs => $"<GetAudioOutputs xmlns=\"{MediaWsdl}\"/>";

    /// <summary>The audio m= sections of an SDP. A field that is not a plain token or number is dropped, not printed.</summary>
    public static IReadOnlyList<AudioStreamLine> ParseSdp(string profile, string sdp)
    {
        ArgumentNullException.ThrowIfNull(sdp);
        var lines = new List<AudioStreamLine>();
        var payloads = new List<int>();
        bool inAudio = false;
        var maps = new Dictionary<int, (string, int?, int?)>();
        var modes = new Dictionary<int, string>();
        foreach (string raw in sdp.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.StartsWith("m=", StringComparison.Ordinal))
            {
                inAudio = line.StartsWith("m=audio ", StringComparison.Ordinal);
                if (inAudio)
                {
                    payloads.AddRange(line.Split(' ').Skip(3).Select(Number).OfType<int>());
                }

                continue;
            }

            if (!inAudio)
            {
                continue;
            }

            Match map = RtpMap().Match(line);
            if (map.Success)
            {
                maps[int.Parse(map.Groups["pt"].Value, CultureInfo.InvariantCulture)] =
                    (map.Groups["enc"].Value, Number(map.Groups["clock"].Value), map.Groups["ch"].Success ? Number(map.Groups["ch"].Value) : null);
                continue;
            }

            Match fmtp = FmtpMode().Match(line);
            if (fmtp.Success)
            {
                modes[int.Parse(fmtp.Groups["pt"].Value, CultureInfo.InvariantCulture)] = fmtp.Groups["mode"].Value;
            }
        }

        foreach (int pt in payloads.Distinct())
        {
            (string encoding, int? clock, int? channels) = maps.TryGetValue(pt, out var m) ? m : StaticPayload(pt);
            lines.Add(new AudioStreamLine(profile, pt, encoding, clock, channels, modes.GetValueOrDefault(pt)));
        }

        return lines;
    }

    public static int? CountElements(string xml, string localName) =>
        Parse(xml)?.Descendants().Count(e => e.Name.LocalName == localName);

    /// <summary>Each configuration as "encoding bitrate/sample rate" (kbit/s and kHz as the camera gives them).</summary>
    public static IReadOnlyList<string> ParseEncoderConfigurations(string xml) =>
        Parse(xml)?.Descendants().Where(e => e.Name.LocalName == "Configurations")
            .Select(c => $"{Token(Child(c, "Encoding"))} {Number(Child(c, "Bitrate"))?.ToString(CultureInfo.InvariantCulture) ?? "?"} kbit/s {Number(Child(c, "SampleRate"))?.ToString(CultureInfo.InvariantCulture) ?? "?"} kHz")
            .ToList() ?? [];

    /// <summary>Each option as "encoding: rates kHz; bitrates kbit/s".</summary>
    public static IReadOnlyList<string> ParseEncoderOptions(string xml) =>
        Parse(xml)?.Descendants().Where(e => e.Name.LocalName == "Options" && e.Elements().Any(x => x.Name.LocalName == "Encoding"))
            .Select(o => $"{Token(Child(o, "Encoding"))}: {Items(o, "SampleRateList")} kHz, {Items(o, "BitrateList")} kbit/s")
            .Distinct(StringComparer.Ordinal)
            .ToList() ?? [];

    /// <summary>The reply of a Dahua getCollect: each "key=number" line, the key a plain token; anything else is not printed.</summary>
    public static IReadOnlyList<string> ParseTalk(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return body.Split('\n').Select(l => l.Trim()).Where(l => TalkField().IsMatch(l)).Take(20).ToList();
    }

    public static IEnumerable<string> Rows(string camera, AudioReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        string sources = reading.Sources?.ToString(CultureInfo.InvariantCulture) ?? "not read";
        string outputs = reading.Outputs?.ToString(CultureInfo.InvariantCulture) ?? "not read";
        string configs = reading.EncoderConfigurations.Count == 0 ? "none" : string.Join("; ", reading.EncoderConfigurations);
        string options = reading.EncoderOptions.Count == 0 ? "none" : string.Join("; ", reading.EncoderOptions);
        if (reading.Streams.Count == 0)
        {
            yield return $"| {camera} | {sources} | {configs} | {options} | {outputs} | - | no audio in the SDP |";
            yield break;
        }

        foreach (IGrouping<string, AudioStreamLine> stream in reading.Streams.GroupBy(s => s.Profile))
        {
            string audio = string.Join("; ", stream.Select(s =>
                string.Create(CultureInfo.InvariantCulture, $"{s.PayloadType} {s.Encoding ?? "?"}/{s.ClockRate?.ToString(CultureInfo.InvariantCulture) ?? "?"}/{s.Channels?.ToString(CultureInfo.InvariantCulture) ?? "1"}{(s.FmtpMode is null ? "" : ", mode=" + s.FmtpMode)}")));
            yield return $"| {camera} | {sources} | {configs} | {options} | {outputs} | {stream.Key} | {audio} |";
        }
    }

    public static string TalkRow(string camera, TalkReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        string status = reading.Status is { } code ? string.Create(CultureInfo.InvariantCulture, $"HTTP {code}") : reading.Note ?? "no answer";
        return $"| {camera} | {status} | {(reading.Fields.Count == 0 ? "-" : string.Join("; ", reading.Fields))} |";
    }

    /// <summary>
    /// One RTSP DESCRIBE, with a Digest login if the camera asks for one (never Basic: that sends the password in the clear).
    /// Returns the SDP, or null with a fixed-word reason.
    /// </summary>
    public static async Task<(string? Sdp, string? Problem)> DescribeAsync(Uri address, string user, string password, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(address);
        var bare = new UriBuilder(address) { UserName = "", Password = "" }.Uri;
        using var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await client.ConnectAsync(bare.Host, bare.Port > 0 ? bare.Port : 554, timeout.Token).ConfigureAwait(false);
        using NetworkStream stream = client.GetStream();
        (int status, Dictionary<string, string> headers, string body) = await RequestAsync(stream, bare, 1, null, timeout.Token).ConfigureAwait(false);
        if (status == 401)
        {
            string? challenge = headers.GetValueOrDefault("www-authenticate");
            if (challenge is null || !challenge.StartsWith("Digest", StringComparison.OrdinalIgnoreCase))
            {
                return (null, "the camera asks for Basic only; the login was not sent");
            }

            string authorization = Digest(challenge, user, password, "DESCRIBE", bare.ToString());
            (status, _, body) = await RequestAsync(stream, bare, 2, authorization, timeout.Token).ConfigureAwait(false);
        }

        return status == 200 ? (body, null) : (null, string.Create(CultureInfo.InvariantCulture, $"DESCRIBE answered RTSP {status}"));
    }

    private static async Task<(int, Dictionary<string, string>, string)> RequestAsync(NetworkStream stream, Uri address, int cseq, string? authorization, CancellationToken cancellation)
    {
        string request = $"DESCRIBE {address} RTSP/1.0\r\nCSeq: {cseq}\r\nAccept: application/sdp\r\nUser-Agent: cameraprobe\r\n"
            + (authorization is null ? "" : $"Authorization: {authorization}\r\n") + "\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request), cancellation).ConfigureAwait(false);
        var buffer = new List<byte>();
        var chunk = new byte[4096];
        int headerEnd = -1;
        while (headerEnd < 0)
        {
            int read = await stream.ReadAsync(chunk, cancellation).ConfigureAwait(false);
            if (read == 0 || buffer.Count > 65536)
            {
                throw new IOException("RTSP reply ended early");
            }

            buffer.AddRange(chunk.AsSpan(0, read));
            headerEnd = IndexOf(buffer, "\r\n\r\n"u8);
        }

        string head = Encoding.ASCII.GetString(buffer.GetRange(0, headerEnd).ToArray());
        string[] lines = head.Split("\r\n");
        int status = lines[0].Split(' ') is [_, var code, ..] && int.TryParse(code, CultureInfo.InvariantCulture, out int s) ? s : 0;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines.Skip(1))
        {
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                headers.TryAdd(line[..colon].Trim().ToLowerInvariant(), line[(colon + 1)..].Trim());
            }
        }

        int length = headers.TryGetValue("content-length", out string? l) && int.TryParse(l, CultureInfo.InvariantCulture, out int n) ? Math.Min(n, 65536) : 0;
        while (buffer.Count < headerEnd + 4 + length)
        {
            int read = await stream.ReadAsync(chunk, cancellation).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            buffer.AddRange(chunk.AsSpan(0, read));
        }

        int available = Math.Min(length, buffer.Count - headerEnd - 4);
        return (status, headers, Encoding.UTF8.GetString(buffer.GetRange(headerEnd + 4, available).ToArray()));
    }

#pragma warning disable CA5351 // RTSP Digest (RFC 2069/2617) is MD5 by definition.
    private static string Digest(string challenge, string user, string password, string method, string uri)
    {
        string Param(string name) => Regex.Match(challenge, name + "=\"?([^\",]*)\"?", RegexOptions.IgnoreCase).Groups[1].Value;
        static string Md5(string text) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(text)));
        string realm = Param("realm"), nonce = Param("nonce");
        string response = Md5($"{Md5($"{user}:{realm}:{password}")}:{nonce}:{Md5($"{method}:{uri}")}");
        return $"Digest username=\"{user}\", realm=\"{realm}\", nonce=\"{nonce}\", uri=\"{uri}\", response=\"{response}\"";
    }
#pragma warning restore CA5351

    private static int IndexOf(List<byte> buffer, ReadOnlySpan<byte> pattern)
    {
        for (int i = 0; i + pattern.Length <= buffer.Count; i++)
        {
            bool match = true;
            for (int j = 0; j < pattern.Length && match; j++)
            {
                match = buffer[i + j] == pattern[j];
            }

            if (match)
            {
                return i;
            }
        }

        return -1;
    }

    private static (string, int?, int?) StaticPayload(int pt) => pt switch
    {
        0 => ("PCMU", 8000, 1),
        8 => ("PCMA", 8000, 1),
        _ => ("?", null, null),
    };

    private static XElement? Parse(string xml)
    {
        try
        {
            return XDocument.Parse(xml).Root;
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    private static string? Child(XElement element, string localName) =>
        element.Elements().FirstOrDefault(e => e.Name.LocalName == localName)?.Value;

    private static string Items(XElement element, string list)
    {
        XElement? found = element.Elements().FirstOrDefault(e => e.Name.LocalName == list);
        return found is null ? "?" : string.Join(",", found.Elements().Select(e => Number(e.Value)).OfType<int>());
    }

    private static int? Number(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : null;

    private static string Token(string? text) => text is not null && PlainToken().IsMatch(text.Trim()) ? text.Trim() : "?";

    [GeneratedRegex(@"^a=rtpmap:(?<pt>\d{1,3}) (?<enc>[A-Za-z0-9._-]{1,32})/(?<clock>\d{1,6})(/(?<ch>\d{1,2}))?\s*$")]
    private static partial Regex RtpMap();

    [GeneratedRegex(@"^a=fmtp:(?<pt>\d{1,3}) .*?\bmode=(?<mode>[A-Za-z0-9-]{1,16})", RegexOptions.IgnoreCase)]
    private static partial Regex FmtpMode();

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,32}$")]
    private static partial Regex PlainToken();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9.\[\]_]{0,48}=\d{1,9}$")]
    private static partial Regex TalkField();
}
