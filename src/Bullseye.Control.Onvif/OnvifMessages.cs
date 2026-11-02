using System.Globalization;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Bullseye.Control.Onvif;

/// <summary>What a camera says about itself.</summary>
public sealed record DeviceInformation(string Manufacturer, string Model, string FirmwareVersion);

/// <summary>One media profile: a stream the camera offers. Anything the camera does not say is null.</summary>
public sealed record MediaProfile(string Token, string Name, string? Encoding, int? Width, int? Height, int? FrameRate = null);

/// <summary>A picture size an encoder offers.</summary>
public readonly record struct Resolution(int Width, int Height);

/// <summary>
/// What one codec of a stream can be set to. Ranges are text as the camera gave them:
/// frame rates as a list or a "min-max" range, GOP length in frames, bitrate in kbit/s.
/// </summary>
public sealed record EncoderOptions(
    string Encoding,
    IReadOnlyList<Resolution> Resolutions,
    string? FrameRates,
    string? GovLength,
    string? BitrateKbps);

/// <summary>A device found on the network, before any login.</summary>
public sealed record DiscoveredDevice(Uri DeviceService, string? Name, string? Hardware);

/// <summary>What went wrong with an ONVIF request.</summary>
public enum OnvifFailure
{
    /// <summary>The reply was read but did not hold what was asked for.</summary>
    Other,

    /// <summary>No answer came: the inner exception says why.</summary>
    Unreachable,

    /// <summary>The camera answered with a SOAP fault.</summary>
    Fault,

    /// <summary>The camera answered HTTP 401 without a fault.</summary>
    LoginRejected,

    /// <summary>The camera answered another HTTP error status without a fault.</summary>
    HttpStatus,

    /// <summary>The reply is not XML.</summary>
    UnreadableReply,

    /// <summary>
    /// The camera put a login into the path of its stream address, where it cannot be cut out.
    /// The message tells the user what to do; a caller must show it, not skip the profile.
    /// </summary>
    StreamAddressHoldsLogin,

    /// <summary>The camera answered, but none of its profiles can be recorded; <see cref="OnvifException.Skipped"/> says why each was left out.</summary>
    NoUsableStream,
}

/// <summary>Why one profile of a camera is not offered for recording.</summary>
public enum ProfileSkip
{
    /// <summary>The profile's video is not H.264 or H.265 (a JPEG snapshot profile, or a codec this box does not record).</summary>
    NotRecordableCodec,

    /// <summary>GetStreamUri of the profile was refused or answered with an error.</summary>
    StreamUriRefused,

    /// <summary>GetStreamUri of the profile answered with something that is not a stream address.</summary>
    StreamUriUnreadable,

    /// <summary>The stream address is not an rtsp:// or rtsps:// address.</summary>
    NotRtsp,

    /// <summary>The stream address is an rtsps:// address, which this version does not ingest.</summary>
    RtspsNotSupported,

    /// <summary>The login is in the address where it cannot be taken out.</summary>
    LoginInAddress,

    /// <summary>The stream address carries a login unlike that of the other profiles, and only one stream login is kept.</summary>
    OtherLogin,
}

/// <summary>
/// One profile that was not offered, with the check that failed. <paramref name="Detail"/> is words of
/// this box for a log or a screen: it names the check and shows an address only as
/// <see cref="Bullseye.Diagnostics.StreamAddressShape"/> does, never a value, a login or a host.
/// </summary>
public sealed record SkippedProfile(string Token, ProfileSkip Reason, string Detail);

/// <summary>An ONVIF request that the camera refused or answered unreadably.</summary>
public sealed class OnvifException : Exception
{
    public OnvifException()
    {
    }

    public OnvifException(string message)
        : base(message)
    {
    }

    public OnvifException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>
    /// What went wrong, apart from the message. The message is for a log read by the owner
    /// of the camera: it quotes the camera and names its address. A caller that prints for
    /// other eyes words the failure from these members instead.
    /// </summary>
    public OnvifFailure Failure { get; init; }

    /// <summary>
    /// The check that failed, in this box's words: fixed text, with a camera's parameter name or fault
    /// code only after being cut down to harmless characters, and an address only as
    /// <see cref="Bullseye.Diagnostics.StreamAddressShape"/> shows it. Safe for a log and a screen.
    /// </summary>
    public string? Check { get; init; }

    /// <summary>For <see cref="OnvifFailure.NoUsableStream"/>: every profile left out and why.</summary>
    public IReadOnlyList<SkippedProfile> Skipped { get; init; } = [];

    /// <summary>For <see cref="OnvifFailure.NoUsableStream"/>: the camera refused or garbled the request for its profiles (GetProfiles), so none were listed.</summary>
    public bool ProfilesRefused { get; init; }

    /// <summary>For <see cref="OnvifFailure.NoUsableStream"/>: the camera also offers ONVIF Media2, which this box does not read.</summary>
    public bool Media2Offered { get; init; }

    /// <summary>The HTTP status of the camera's answer, when there was an answer.</summary>
    public int? HttpStatus { get; init; }

    /// <summary>The fault's most specific code, such as <c>ter:NotAuthorized</c>, as the camera wrote it. Untrusted.</summary>
    public string? FaultCode { get; init; }

    /// <summary>The fault's reason in the camera's own words. Untrusted.</summary>
    public string? FaultText { get; init; }

    /// <summary>
    /// True when the camera refused the login: HTTP 401, or a fault whose code or reason speaks of
    /// authorization. A caller that tells the user to check the user name and password asks this,
    /// not <see cref="Failure"/> alone, because such a fault is a <see cref="OnvifFailure.Fault"/>.
    /// </summary>
    public bool IsLoginRefused =>
        Failure == OnvifFailure.LoginRejected
        || (Failure == OnvifFailure.Fault && OnvifMessages.IsAuthorizationFault(FaultText, FaultCode));
}

/// <summary>
/// Builds ONVIF requests and reads the replies. Everything here is pure text handling,
/// so it is tested against recorded camera replies without a network. Replies are read
/// by element name only, ignoring namespaces and prefixes, because cameras differ.
/// </summary>
public static partial class OnvifMessages
{
    private const string Soap = "http://www.w3.org/2003/05/soap-envelope";
    private const string DeviceWsdl = "http://www.onvif.org/ver10/device/wsdl";
    public const string Media2Wsdl = "http://www.onvif.org/ver20/media/wsdl";

    private const string MediaWsdl = "http://www.onvif.org/ver10/media/wsdl";
    private const string Schema = "http://www.onvif.org/ver10/schema";

    public static string GetSystemDateAndTime => $"<GetSystemDateAndTime xmlns=\"{DeviceWsdl}\"/>";

    public static string GetDeviceInformation => $"<GetDeviceInformation xmlns=\"{DeviceWsdl}\"/>";

    public static string GetScopes => $"<GetScopes xmlns=\"{DeviceWsdl}\"/>";

    /// <summary>
    /// The ONVIF profiles a <c>GetScopesResponse</c> claims, by letter, in the camera's order and each once: a scope
    /// <c>onvif://www.onvif.org/Profile/&lt;name&gt;</c> is the profile's own claim of conformance, and Profile S's name is
    /// <c>Streaming</c>. Empty when it claims none.
    /// </summary>
    public static IReadOnlyList<string> ParseProfileScopes(string xml)
    {
        const string Prefix = "onvif://www.onvif.org/profile/";
        List<string> profiles = [];
        foreach (XElement item in ParseOrThrow(xml).Descendants().Where(element => element.Name.LocalName == "ScopeItem"))
        {
            string scope = item.Value.Trim();
            if (!scope.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // "Q/Operational" names Profile Q in one of its states: the profile is its first part.
            string name = scope[Prefix.Length..].Split('/')[0];
            string letter = name.Equals("Streaming", StringComparison.OrdinalIgnoreCase) ? "S" : name.ToUpperInvariant();
            if (letter.Length == 1 && char.IsAsciiLetter(letter[0]) && !profiles.Contains(letter))
            {
                profiles.Add(letter);
            }
        }

        return profiles;
    }

    public static string GetMediaCapabilities =>
        $"<GetCapabilities xmlns=\"{DeviceWsdl}\"><Category>Media</Category></GetCapabilities>";

    public static string GetProfiles => $"<GetProfiles xmlns=\"{MediaWsdl}\"/>";

    public static string GetStreamUri(string profileToken) =>
        $"<GetStreamUri xmlns=\"{MediaWsdl}\"><StreamSetup>"
        + $"<Stream xmlns=\"{Schema}\">RTP-Unicast</Stream>"
        + $"<Transport xmlns=\"{Schema}\"><Protocol>RTSP</Protocol></Transport>"
        + $"</StreamSetup><ProfileToken>{SecurityElement.Escape(profileToken)}</ProfileToken></GetStreamUri>";

    /// <summary>A WS-Discovery probe for network video transmitters.</summary>
    public static string DiscoveryProbe(Guid messageId) =>
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>"
        + $"<e:Envelope xmlns:e=\"{Soap}\" xmlns:w=\"http://schemas.xmlsoap.org/ws/2004/08/addressing\""
        + " xmlns:d=\"http://schemas.xmlsoap.org/ws/2005/04/discovery\" xmlns:dn=\"http://www.onvif.org/ver10/network/wsdl\">"
        + $"<e:Header><w:MessageID>uuid:{messageId}</w:MessageID>"
        + "<w:To>urn:schemas-xmlsoap-org:ws:2005:04:discovery</w:To>"
        + "<w:Action>http://schemas.xmlsoap.org/ws/2005/04/discovery/Probe</w:Action></e:Header>"
        + "<e:Body><d:Probe><d:Types>dn:NetworkVideoTransmitter</d:Types></d:Probe></e:Body></e:Envelope>";

    /// <summary>
    /// The WS-Security header ONVIF cameras expect: a password digest of
    /// Base64(SHA-1(nonce + created + password)). SHA-1 is what the standard specifies.
    /// </summary>
    public static string UsernameToken(string userName, string password, ReadOnlySpan<byte> nonce, DateTimeOffset created)
    {
        ArgumentNullException.ThrowIfNull(userName);
        ArgumentNullException.ThrowIfNull(password);

        string createdText = created.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        byte[] createdBytes = Encoding.UTF8.GetBytes(createdText);
        byte[] passwordBytes = Encoding.UTF8.GetBytes(password);
        byte[] input = [.. nonce, .. createdBytes, .. passwordBytes];
#pragma warning disable CA5350 // WS-Security UsernameToken digest is defined with SHA-1.
        string digest = Convert.ToBase64String(SHA1.HashData(input));
#pragma warning restore CA5350

        const string Wsse = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
        const string Wsu = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";
        const string DigestType = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-username-token-profile-1.0#PasswordDigest";
        const string Base64Type = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-soap-message-security-1.0#Base64Binary";

        return $"<Security xmlns=\"{Wsse}\"><UsernameToken>"
            + $"<Username>{SecurityElement.Escape(userName)}</Username>"
            + $"<Password Type=\"{DigestType}\">{digest}</Password>"
            + $"<Nonce EncodingType=\"{Base64Type}\">{Convert.ToBase64String(nonce)}</Nonce>"
            + $"<Created xmlns=\"{Wsu}\">{createdText}</Created>"
            + "</UsernameToken></Security>";
    }

    public static string Envelope(string body, string? securityHeader = null) =>
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>"
        + $"<s:Envelope xmlns:s=\"{Soap}\">"
        + (securityHeader is null ? string.Empty : $"<s:Header>{securityHeader}</s:Header>")
        + $"<s:Body>{body}</s:Body></s:Envelope>";

    public static IReadOnlyList<DiscoveredDevice> ParseProbeMatches(string xml)
    {
        XDocument? document = TryParse(xml);
        if (document is null)
        {
            return [];
        }

        var devices = new List<DiscoveredDevice>();
        foreach (XElement match in document.Descendants().Where(element => element.Name.LocalName == "ProbeMatch"))
        {
            string addresses = Child(match, "XAddrs") ?? string.Empty;
            Uri? service = addresses
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(text => Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) ? uri : null)
                .FirstOrDefault(uri => uri is not null && uri.HostNameType == UriHostNameType.IPv4)
                ?? addresses
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(text => Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) ? uri : null)
                    .FirstOrDefault(uri => uri is not null);
            if (service is null)
            {
                continue;
            }

            string[] scopes = (Child(match, "Scopes") ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            devices.Add(new DiscoveredDevice(service, Scope(scopes, "name"), Scope(scopes, "hardware")));
        }

        return devices;
    }

    /// <summary>True when the text is a SOAP envelope (in either SOAP version's namespace), whatever its body holds.</summary>
    public static bool IsSoapEnvelope(string xml) =>
        TryParse(xml)?.Root is { } root
        && root.Name.LocalName == "Envelope"
        && root.Name.NamespaceName is Soap or "http://schemas.xmlsoap.org/soap/envelope/";

    /// <summary>True when the text is a SOAP envelope that answers GetSystemDateAndTime: what an ONVIF device service says to it.</summary>
    public static bool IsClockAnswer(string xml) =>
        TryParse(xml) is { Root: { } root } document
        && root.Name.LocalName == "Envelope"
        && root.Name.NamespaceName is Soap or "http://schemas.xmlsoap.org/soap/envelope/"
        && document.Descendants().Any(element => element.Name.LocalName == "GetSystemDateAndTimeResponse");

    public static DateTimeOffset? ParseSystemDateAndTime(string xml)
    {
        XElement? utc = TryParse(xml)?.Descendants().FirstOrDefault(element => element.Name.LocalName == "UTCDateTime");
        if (utc is null)
        {
            return null;
        }

        int? Part(string group, string name) =>
            int.TryParse(
                utc.Elements().FirstOrDefault(element => element.Name.LocalName == group)?
                    .Elements().FirstOrDefault(element => element.Name.LocalName == name)?.Value,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int value)
                ? value
                : null;

        if (Part("Date", "Year") is not { } year || Part("Date", "Month") is not { } month || Part("Date", "Day") is not { } day
            || Part("Time", "Hour") is not { } hour || Part("Time", "Minute") is not { } minute || Part("Time", "Second") is not { } second)
        {
            return null;
        }

        try
        {
            // Some cameras report second 60 on a leap second.
            return new DateTimeOffset(year, month, day, hour, minute, Math.Min(second, 59), TimeSpan.Zero);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    public static DeviceInformation ParseDeviceInformation(string xml)
    {
        XDocument document = ParseOrThrow(xml);
        return new DeviceInformation(
            Descendant(document, "Manufacturer") ?? string.Empty,
            Descendant(document, "Model") ?? string.Empty,
            Descendant(document, "FirmwareVersion") ?? string.Empty);
    }

    public static Uri? ParseMediaServiceAddress(string xml)
    {
        XElement? media = TryParse(xml)?.Descendants().FirstOrDefault(element => element.Name.LocalName == "Media");
        string? address = media is null ? null : Child(media, "XAddr");
        return Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) ? uri : null;
    }

    public static IReadOnlyList<MediaProfile> ParseProfiles(string xml)
    {
        XDocument document = ParseOrThrow(xml);
        var profiles = new List<MediaProfile>();
        foreach (XElement profile in document.Descendants().Where(element => element.Name.LocalName == "Profiles"))
        {
            string? token = profile.Attribute("token")?.Value;
            if (string.IsNullOrEmpty(token))
            {
                continue;
            }

            XElement? video = profile.Elements().FirstOrDefault(element => element.Name.LocalName == "VideoEncoderConfiguration");
            XElement? resolution = video?.Elements().FirstOrDefault(element => element.Name.LocalName == "Resolution");
            XElement? rateControl = video?.Elements().FirstOrDefault(element => element.Name.LocalName == "RateControl");
            profiles.Add(new MediaProfile(
                token,
                Child(profile, "Name") ?? token,
                video is null ? null : Child(video, "Encoding"),
                ParseInt(resolution is null ? null : Child(resolution, "Width")),
                ParseInt(resolution is null ? null : Child(resolution, "Height")),
                ParseInt(rateControl is null ? null : Child(rateControl, "FrameRateLimit"))));
        }

        return profiles;
    }

    public static Uri ParseStreamUri(string xml)
    {
        string? text = Descendant(ParseOrThrow(xml), "Uri");
        return Uri.TryCreate(text?.Trim(), UriKind.Absolute, out Uri? uri)
            ? uri
            : throw new OnvifException("The camera's reply to GetStreamUri holds no stream address.")
            {
                Check = text is null ? "the reply to GetStreamUri has no Uri element" : "the Uri in the reply to GetStreamUri is not an absolute address",
            };
    }

    /// <summary>The fault text of a SOAP fault, or null when the reply is not a fault.</summary>
    public static string? ParseFault(string xml) =>
        ParseFaultParts(xml) is (var reason, var code)
            ? string.Join(" ", new[] { reason, code is null ? null : $"({code})" }.Where(part => !string.IsNullOrWhiteSpace(part)))
            : null;

    private const int MaxCodeLength = 128;
    private const int MaxTextLength = 1024;

    private static readonly string[] AuthorizationCodes = ["NotAuthorized", "FailedAuthentication", "Unauthorized"];

    /// <summary>ONVIF fault names that say something else than a refused login. SOAP's own Sender and Receiver say nothing and are not here.</summary>
    private static readonly string[] OtherCodes =
    [
        "WellFormed", "TagMismatch", "Tag", "Namespace", "MissingAttr", "ProhibAttr", "InvalidArgs", "InvalidArgVal",
        "UnknownAction", "OperationProhibited", "ActionNotSupported", "Action", "OutofMemory", "CriticalError",
        "NoProfile", "NoConfig", "NoSource", "ConfigModify", "ConfigurationConflict", "ProfileExists", "MaxNVTProfiles",
        "DeletionOfFixedProfile", "IncompleteConfiguration", "InvalidStreamSetup", "StreamConflict",
    ];

    /// <summary>ONVIF PTZ fault names, for <see cref="KnownFaultName"/> only.</summary>
    private static readonly string[] PtzCodes =
    [
        "NoToken", "NoProfile", "NoPTZProfile", "NoStatus", "InvalidPosition", "InvalidSpeed", "InvalidTranslation", "InvalidVelocity",
        "TimeoutNotSupported", "PTZNotSupported", "TooManyPresets", "PresetExist", "InvalidPresetName", "MovingPTZ", "NoHomePosition", "CannotOverwriteHome",
    ];

    /// <summary>The ONVIF fault name a code ends with, when it is one this box knows; null otherwise. Safe for a log: never the camera's own text.</summary>
    public static string? KnownFaultName(string? code)
    {
        if (code is not { Length: > 0 and <= MaxCodeLength })
        {
            return null;
        }

        string trimmed = code.Trim();
        string name = trimmed[(trimmed.LastIndexOf(':') + 1)..];
        return OtherCodes.Concat(AuthorizationCodes).Concat(PtzCodes).FirstOrDefault(known => known.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    private static readonly string[] AuthorizationPhrases =
    [
        "authentication failed", "invalid user", "invalid username", "invalid password", "bad credentials",
        "unauthorized", "unauthorised", "not authorized", "not authorised",
    ];

    /// <summary>
    /// True when a fault says the login was refused. The code decides when it is one we know: the name
    /// after the last colon, whatever the prefix, case ignored. Only without a known code does the
    /// wording decide, and then only login-specific phrases as whole words count. Neither is kept, and
    /// only the first <c>1024</c> characters of the text are read.
    /// </summary>
    public static bool IsAuthorizationFault(string? text, string? code)
    {
        if (code is { Length: > 0 and <= MaxCodeLength })
        {
            ReadOnlySpan<char> name = code.AsSpan().Trim();
            int colon = name.LastIndexOf(':');
            name = colon >= 0 ? name[(colon + 1)..] : name;
            if (Matches(AuthorizationCodes, name))
            {
                return true;
            }

            if (Matches(OtherCodes, name))
            {
                return false;
            }
        }

        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        ReadOnlySpan<char> read = text.AsSpan(0, Math.Min(text.Length, MaxTextLength));
        foreach (string phrase in AuthorizationPhrases)
        {
            int from = 0;
            while (from < read.Length)
            {
                int found = read[from..].IndexOf(phrase, StringComparison.OrdinalIgnoreCase);
                if (found < 0)
                {
                    break;
                }

                int start = from + found;
                int end = start + phrase.Length;
                bool wholeStart = start == 0 || !char.IsLetter(read[start - 1]);
                bool wholeEnd = end == read.Length || !char.IsLetter(read[end]);
                if (wholeStart && wholeEnd)
                {
                    return true;
                }

                from = start + 1;
            }
        }

        return false;
    }

    private static bool Matches(string[] names, ReadOnlySpan<char> name)
    {
        foreach (string known in names)
        {
            if (name.Equals(known, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The reason and the most specific code of a SOAP fault, apart; null when the reply is no fault.</summary>
    public static (string? Reason, string? Code)? ParseFaultParts(string xml)
    {
        XElement? fault = TryParse(xml)?.Descendants().FirstOrDefault(element => element.Name.LocalName == "Fault");
        if (fault is null)
        {
            return null;
        }

        string? reason = fault.Descendants().FirstOrDefault(element => element.Name.LocalName == "Text")?.Value;
        string? code = fault.Descendants().LastOrDefault(element => element.Name.LocalName == "Value")?.Value;
        return (reason, code);
    }

    public static string GetServices =>
        $"<GetServices xmlns=\"{DeviceWsdl}\"><IncludeCapability>false</IncludeCapability></GetServices>";

    /// <summary>Asks the camera to send a keyframe now on the streams of one profile.</summary>
    public static string SetSynchronizationPoint(string profileToken) => SetSynchronizationPoint(profileToken, media2: false);

    /// <summary>The same request to the first media service or, for a camera that has only the second, to that one.</summary>
    public static string SetSynchronizationPoint(string profileToken, bool media2) =>
        $"<SetSynchronizationPoint xmlns=\"{(media2 ? Media2Wsdl : MediaWsdl)}\"><ProfileToken>{SecurityElement.Escape(profileToken)}</ProfileToken></SetSynchronizationPoint>";

    /// <summary>
    /// Asks what a profile's video encoder can be set to. The first media service only
    /// knows JPEG, MPEG-4 and H.264; H.265 options need the second (<paramref name="media2"/>).
    /// </summary>
    public static string GetVideoEncoderConfigurationOptions(string profileToken, bool media2) =>
        $"<GetVideoEncoderConfigurationOptions xmlns=\"{(media2 ? Media2Wsdl : MediaWsdl)}\">"
        + $"<ProfileToken>{SecurityElement.Escape(profileToken)}</ProfileToken></GetVideoEncoderConfigurationOptions>";

    /// <summary>The address of the service with the given namespace from a GetServices reply.</summary>
    public static Uri? ParseServiceAddress(string xml, string serviceNamespace)
    {
        XElement? service = TryParse(xml)?.Descendants()
            .Where(element => element.Name.LocalName == "Service")
            .FirstOrDefault(element => string.Equals(Child(element, "Namespace")?.Trim(), serviceNamespace, StringComparison.OrdinalIgnoreCase));
        string? address = service is null ? null : Child(service, "XAddr");
        return Uri.TryCreate(address?.Trim(), UriKind.Absolute, out Uri? uri) ? uri : null;
    }

    /// <summary>
    /// Reads encoder options from either media service. The second service gives one
    /// Options element per codec with ranges in attributes; the first gives one element
    /// per codec name (H264, JPEG, MPEG4) with ranges as child elements.
    /// </summary>
    public static IReadOnlyList<EncoderOptions> ParseEncoderOptions(string xml)
    {
        XDocument? document = TryParse(xml);
        if (document is null)
        {
            return [];
        }

        var options = new List<EncoderOptions>();
        foreach (XElement element in document.Descendants().Where(element => element.Name.LocalName == "Options"))
        {
            string? encoding = Child(element, "Encoding");
            if (encoding is not null)
            {
                options.Add(new EncoderOptions(
                    encoding.Trim(),
                    Resolutions(element),
                    element.Attribute("FrameRatesSupported")?.Value.Trim().Replace(" ", ", ", StringComparison.Ordinal),
                    Range(element.Attribute("GovLengthRange")?.Value),
                    MinMax(element.Elements().FirstOrDefault(child => child.Name.LocalName == "BitrateRange"))));
                continue;
            }

            foreach (XElement codec in element.Elements().Where(child => child.Name.LocalName is "H264" or "JPEG" or "MPEG4"))
            {
                XElement? bitrate = element.Elements().FirstOrDefault(child => child.Name.LocalName == "Extension")?
                    .Elements().FirstOrDefault(child => child.Name.LocalName == codec.Name.LocalName)?
                    .Elements().FirstOrDefault(child => child.Name.LocalName == "BitrateRange");
                options.Add(new EncoderOptions(
                    codec.Name.LocalName,
                    Resolutions(codec),
                    MinMax(codec.Elements().FirstOrDefault(child => child.Name.LocalName == "FrameRateRange")),
                    MinMax(codec.Elements().FirstOrDefault(child => child.Name.LocalName == "GovLengthRange")),
                    MinMax(bitrate)));
            }
        }

        return options;
    }

    private static List<Resolution> Resolutions(XElement parent)
    {
        var resolutions = new List<Resolution>();
        foreach (XElement item in parent.Elements().Where(child => child.Name.LocalName == "ResolutionsAvailable"))
        {
            if (ParseInt(Child(item, "Width")) is { } width && ParseInt(Child(item, "Height")) is { } height)
            {
                resolutions.Add(new Resolution(width, height));
            }
        }

        return resolutions;
    }

    private static string? MinMax(XElement? range)
    {
        if (range is null)
        {
            return null;
        }

        string? min = Child(range, "Min")?.Trim();
        string? max = Child(range, "Max")?.Trim();
        return string.IsNullOrEmpty(min) || string.IsNullOrEmpty(max) ? null : $"{min}-{max}";
    }

    private static string? Range(string? spaceSeparated)
    {
        string[] parts = (spaceSeparated ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2 ? $"{parts[0]}-{parts[1]}" : null;
    }

    internal static XDocument? TryParse(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            return null;
        }

        try
        {
            using var reader = XmlReader.Create(
                new StringReader(xml),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static XDocument ParseOrThrow(string xml) =>
        TryParse(xml) ?? throw new OnvifException("The camera's reply is not readable XML.") { Failure = OnvifFailure.UnreadableReply };

    private static string? Child(XElement parent, string localName) =>
        parent.Elements().FirstOrDefault(element => element.Name.LocalName == localName)?.Value;

    private static string? Descendant(XDocument document, string localName) =>
        document.Descendants().FirstOrDefault(element => element.Name.LocalName == localName)?.Value;

    private static int? ParseInt(string? text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : null;

    private static string? Scope(string[] scopes, string kind)
    {
        string prefix = $"onvif://www.onvif.org/{kind}/";
        string? scope = scopes.FirstOrDefault(item => item.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        return scope is null ? null : Uri.UnescapeDataString(scope[prefix.Length..]);
    }
}
