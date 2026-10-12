using System.Globalization;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Bullseye.Control.Onvif;

/// <summary>What a camera says about itself.</summary>
public sealed record DeviceInformation(string Manufacturer, string Model, string FirmwareVersion);

/// <summary>One media profile: a stream the camera offers.</summary>
public sealed record MediaProfile(string Token, string Name, string? Encoding, int? Width, int? Height);

/// <summary>A device found on the network, before any login.</summary>
public sealed record DiscoveredDevice(Uri DeviceService, string? Name, string? Hardware);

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
}

/// <summary>
/// Builds ONVIF requests and reads the replies. Everything here is pure text handling,
/// so it is tested against recorded camera replies without a network. Replies are read
/// by element name only, ignoring namespaces and prefixes, because cameras differ.
/// </summary>
public static class OnvifMessages
{
    private const string Soap = "http://www.w3.org/2003/05/soap-envelope";
    private const string DeviceWsdl = "http://www.onvif.org/ver10/device/wsdl";
    private const string MediaWsdl = "http://www.onvif.org/ver10/media/wsdl";
    private const string Schema = "http://www.onvif.org/ver10/schema";

    public static string GetSystemDateAndTime => $"<GetSystemDateAndTime xmlns=\"{DeviceWsdl}\"/>";

    public static string GetDeviceInformation => $"<GetDeviceInformation xmlns=\"{DeviceWsdl}\"/>";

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
            profiles.Add(new MediaProfile(
                token,
                Child(profile, "Name") ?? token,
                video is null ? null : Child(video, "Encoding"),
                ParseInt(resolution is null ? null : Child(resolution, "Width")),
                ParseInt(resolution is null ? null : Child(resolution, "Height"))));
        }

        return profiles;
    }

    public static Uri ParseStreamUri(string xml)
    {
        string? text = Descendant(ParseOrThrow(xml), "Uri");
        return Uri.TryCreate(text?.Trim(), UriKind.Absolute, out Uri? uri)
            ? uri
            : throw new OnvifException("The camera's reply to GetStreamUri holds no stream address.");
    }

    /// <summary>The fault text of a SOAP fault, or null when the reply is not a fault.</summary>
    public static string? ParseFault(string xml)
    {
        XElement? fault = TryParse(xml)?.Descendants().FirstOrDefault(element => element.Name.LocalName == "Fault");
        if (fault is null)
        {
            return null;
        }

        string? reason = fault.Descendants().FirstOrDefault(element => element.Name.LocalName == "Text")?.Value;
        string? subcode = fault.Descendants().LastOrDefault(element => element.Name.LocalName == "Value")?.Value;
        return string.Join(" ", new[] { reason, subcode is null ? null : $"({subcode})" }.Where(part => !string.IsNullOrWhiteSpace(part)));
    }

    private static XDocument? TryParse(string xml)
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
        TryParse(xml) ?? throw new OnvifException("The camera's reply is not readable XML.");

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
