using System.Globalization;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Bullseye.Tools.CameraSim.Onvif;

/// <summary>What the simulated camera answers: an HTTP status and a SOAP envelope.</summary>
public readonly record struct OnvifReply(int Status, string Body);

/// <summary>
/// Answers the ONVIF calls the adoption wizard makes, for one simulated camera. Pure: a request
/// in, a reply out. Like a real camera it reads requests by element name, lets anyone read its
/// clock, and refuses everything else unless the WS-Security digest is right and was made
/// within half a minute of its own clock. Whatever it is sent, it answers with a reply or a
/// SOAP fault and never throws. The only thing it remembers is what each profile's video encoder
/// is set to (SetVideoEncoderConfiguration changes it; the simulated RTSP stream itself does not
/// change with it, since the clips are fixed).
/// </summary>
public sealed partial class OnvifResponder(SimulatedCamera camera, TimeProvider time)
{
    private TimeProvider Clock => time;

    private const string Soap = "http://www.w3.org/2003/05/soap-envelope";
    private const string Namespaces =
        $"xmlns:s=\"{Soap}\" xmlns:tt=\"http://www.onvif.org/ver10/schema\""
        + " xmlns:tds=\"http://www.onvif.org/ver10/device/wsdl\" xmlns:trt=\"http://www.onvif.org/ver10/media/wsdl\""
        + " xmlns:tr2=\"http://www.onvif.org/ver20/media/wsdl\" xmlns:ter=\"http://www.onvif.org/ver10/error\""
        + " xmlns:tptz=\"http://www.onvif.org/ver20/ptz/wsdl\"";

    private const string MediaWsdl = "http://www.onvif.org/ver10/media/wsdl";
    private const string Media2Wsdl = "http://www.onvif.org/ver20/media/wsdl";

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Encoder> _encoders = new(StringComparer.Ordinal);

    /// <summary>The camera this responder answers for.</summary>
    public SimulatedCamera Camera => camera;

    /// <summary>How far this camera's clock is from the real one. A camera that never synced is hours off.</summary>
    public TimeSpan ClockOffset { get; init; }

    /// <summary>How far a login's time may be from this camera's clock before the camera refuses it. A test that moves another clock by minutes widens it.</summary>
    public TimeSpan LoginWindow { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The RTSP port named in the stream addresses the camera hands out.</summary>
    public int RtspPort { get; init; } = 8554;

    /// <summary>Told of every keyframe request a profile takes and honours: the simulator's switched stream sends a keyframe.</summary>
    public Action<SimulatedProfile>? KeyframeAsked { get; init; }
    /// <summary>True for a camera served over HTTPS: the service addresses it hands out say https.</summary>
    public bool Secure { get; init; }

    private DateTimeOffset CameraNow => CameraClock.Now(time);

    private OnvifReply SynchronizationPoint(SimulatedProfile profile, bool media2)
    {
        if (profile.Keyframes == KeyframeAnswer.Refused)
        {
            return Fault("ter:ActionNotSupported", "This profile does not take keyframe requests");
        }

        if (profile.Keyframes == KeyframeAnswer.Honoured)
        {
            KeyframeAsked?.Invoke(profile);
        }

        return Ok(media2 ? "<tr2:SetSynchronizationPointResponse/>" : "<trt:SetSynchronizationPointResponse/>");
    }

    /// <summary>
    /// Answers one call at once. A PullMessages call returns what is waiting and does not wait for more;
    /// <see cref="HandleAsync"/> waits.
    /// </summary>
    /// <param name="request">The SOAP envelope the client posted.</param>
    /// <param name="authority">The host and port the client addressed; the camera uses them in the addresses it hands out.</param>
    public OnvifReply Handle(string request, string authority) => Handle(request, authority, DevicePath);

    /// <inheritdoc cref="Handle(string, string)"/>
    /// <param name="path">The path the request was posted to; the calls on a subscription are told apart by it.</param>
    public OnvifReply Handle(string request, string authority, string path) =>
        HandleCoreAsync(request, authority, path, wait: false, CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>Answers one call; a PullMessages call waits up to its Timeout for a message, as a long poll does.</summary>
    /// <param name="request">The SOAP envelope the client posted.</param>
    /// <param name="authority">The host and port the client addressed.</param>
    /// <param name="path">The path the request was posted to.</param>
    /// <param name="cancellation">Ends the wait when the client goes away.</param>
    public Task<OnvifReply> HandleAsync(string request, string authority, string path, CancellationToken cancellation) =>
        HandleCoreAsync(request, authority, path, wait: true, cancellation);

    private async Task<OnvifReply> HandleCoreAsync(string request, string authority, string path, bool wait, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(authority);
        ArgumentNullException.ThrowIfNull(path);
        XElement? envelope = Parse(request);
        XElement? call = envelope?.Elements().FirstOrDefault(element => element.Name.LocalName == "Body")?.Elements().FirstOrDefault();
        if (envelope is null || call is null)
        {
            return Fault("ter:WellFormed", "The request is not a SOAP envelope with a call in it");
        }

        if (wait)
        {
            await BehindHeldMoveAsync(cancellation).ConfigureAwait(false);
        }

        string name = call.Name.LocalName;
        if (name != "GetSystemDateAndTime" && camera.RequiresLogin && !IsAuthorized(envelope))
        {
            return Fault("ter:NotAuthorized", "Sender not authorized");
        }

        // What the camera calls itself in the addresses it hands out. The client chose the Host
        // header, so it is escaped wherever it goes into a reply.
        string host = camera.AdvertisedHost ?? HostOf(authority);
        string services = camera.AdvertisedHost ?? authority;
        bool media2 = call.Name.NamespaceName == Media2Wsdl;
        string? token = call.Descendants().FirstOrDefault(element => element.Name.LocalName is "ProfileToken" or "ConfigurationToken")?.Value.Trim();
        return name switch
        {
            "GetSystemDateAndTime" => SystemDateAndTime(),
            "SetSystemDateAndTime" => SetSystemDateAndTime(call),
            "GetNTP" => GetNtp(),
            "SetNTP" => SetNtp(call),
            "GetDeviceInformation" => Ok(
                $"<tds:GetDeviceInformationResponse><tds:Manufacturer>{Escape(camera.Manufacturer)}</tds:Manufacturer>"
                + $"<tds:Model>{Escape(camera.Model)}</tds:Model><tds:FirmwareVersion>1.0</tds:FirmwareVersion>"
                + "<tds:SerialNumber>SIM0001</tds:SerialNumber><tds:HardwareId>sim</tds:HardwareId></tds:GetDeviceInformationResponse>"),
            "GetCapabilities" => Ok(
                "<tds:GetCapabilitiesResponse><tds:Capabilities>"
                + $"<tt:Device><tt:XAddr>{Service(services, "device_service")}</tt:XAddr></tt:Device>"
                + (camera.HasEventsService ? EventsCapabilities(services) : string.Empty)
                + $"<tt:Media><tt:XAddr>{Service(services, "media")}</tt:XAddr><tt:StreamingCapabilities>"
                + "<tt:RTPMulticast>false</tt:RTPMulticast><tt:RTP_TCP>true</tt:RTP_TCP><tt:RTP_RTSP_TCP>true</tt:RTP_RTSP_TCP>"
                + "</tt:StreamingCapabilities></tt:Media>"
                + (camera.Ptz is null ? string.Empty : $"<tt:PTZ><tt:XAddr>{Service(services, "ptz")}</tt:XAddr></tt:PTZ>")
                + "</tds:Capabilities></tds:GetCapabilitiesResponse>"),
            "GetServices" when camera.HasSecondMediaService => Ok(
                "<tds:GetServicesResponse>"
                + ServiceEntry("http://www.onvif.org/ver10/device/wsdl", Service(services, "device_service"), 2)
                + ServiceEntry(MediaWsdl, Service(services, "media"), 2)
                + ServiceEntry(Media2Wsdl, Service(services, "media2"), 1)
                + (camera.HasEventsService ? ServiceEntry(EventsWsdl, Service(services, "events"), 2) : string.Empty)
                + (camera.Ptz is null ? string.Empty : ServiceEntry(PtzWsdl, Service(services, "ptz"), 2))
                + "</tds:GetServicesResponse>"),
            "GetProfiles" when media2 && (!camera.HasSecondMediaService || camera.RefusesMedia2Profiles) => NotSupported(name),
            "GetProfiles" when media2 => Ok("<tr2:GetProfilesResponse>" + string.Concat(camera.Profiles.Select(Media2Profile)) + "</tr2:GetProfilesResponse>"),
            "GetProfiles" when camera.RefusesFirstMediaService => NotSupported(name),
            "GetProfiles" => Ok("<trt:GetProfilesResponse>" + string.Concat(camera.Profiles.Select(Profile)) + "</trt:GetProfilesResponse>"),
            "GetStreamUri" => camera.Profiles.FirstOrDefault(profile => profile.Token == token) is { } profile
                ? Ok($"<trt:GetStreamUriResponse><trt:MediaUri><tt:Uri>{camera.StreamScheme}://{(camera.StreamUserInfo is { } login ? Escape(login) + "@" : string.Empty)}{Escape(host)}:{RtspPort.ToString(CultureInfo.InvariantCulture)}/{Escape(StreamPath(profile))}</tt:Uri>"
                    + "<tt:InvalidAfterConnect>false</tt:InvalidAfterConnect><tt:InvalidAfterReboot>false</tt:InvalidAfterReboot><tt:Timeout>PT0S</tt:Timeout></trt:MediaUri></trt:GetStreamUriResponse>")
                : NoProfile(),
            "GetVideoEncoderConfigurationOptions" when media2 && !camera.HasSecondMediaService => NotSupported(name),
            "GetVideoEncoderConfigurationOptions" => Find(token) is { } profile
                ? Ok(media2 ? Media2Options(profile) : MediaOptions(profile))
                : NoProfile(),
            "GetVideoEncoderConfigurations" when !media2 || !camera.HasSecondMediaService => NotSupported(name),
            "GetVideoEncoderConfigurations" => Find(token) is { } profile
                ? Ok("<tr2:GetVideoEncoderConfigurationsResponse>" + (camera.ListsEveryEncoderConfiguration ? string.Concat(camera.Profiles.Select(Media2Configuration)) : camera.ListsOnlyFirstEncoderConfiguration ? Media2Configuration(camera.Profiles[0]) : Media2Configuration(profile)) + "</tr2:GetVideoEncoderConfigurationsResponse>")
                : NoProfile(),
            "SetVideoEncoderConfiguration" when media2 && !camera.HasSecondMediaService => NotSupported(name),
            "SetVideoEncoderConfiguration" => SetEncoder(call),
            _ when camera.HasEventsService && IsEventsCall(name) && (name != "SetSynchronizationPoint" || call.Name.NamespaceName == EventsWsdl)
                => await HandleEventsAsync(name, call, services, path, wait, cancellation).ConfigureAwait(false),
            "SetSynchronizationPoint" when media2 && !camera.HasSecondMediaService => NotSupported(name),
            "SetSynchronizationPoint" => camera.Profiles.FirstOrDefault(profile => profile.Token == token) is { } profile
                ? SynchronizationPoint(profile, media2)
                : NoProfile(),
            _ when camera.Ptz is not null && IsPtzCall(name) => await HandlePtzAsync(name, call, wait, cancellation).ConfigureAwait(false),
            _ when IsAudioCall(name) => HandleAudio(name, call, media2, token),
            _ => NotSupported(name),
        };
    }

    /// <summary>The WS-Discovery answer to a probe: one match that names this camera's device services.</summary>
    public string ProbeMatch(string probe, IEnumerable<Uri> deviceServices)
    {
        ArgumentNullException.ThrowIfNull(deviceServices);
        string? messageId = Parse(probe)?.Descendants().FirstOrDefault(element => element.Name.LocalName == "MessageID")?.Value;
        string scopes = $"onvif://www.onvif.org/type/video_encoder onvif://www.onvif.org/name/{Uri.EscapeDataString(camera.Name)} onvif://www.onvif.org/hardware/{Uri.EscapeDataString(camera.Model)}";
        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>"
            + $"<s:Envelope xmlns:s=\"{Soap}\" xmlns:a=\"http://schemas.xmlsoap.org/ws/2004/08/addressing\""
            + " xmlns:d=\"http://schemas.xmlsoap.org/ws/2005/04/discovery\" xmlns:dn=\"http://www.onvif.org/ver10/network/wsdl\">"
            + $"<s:Header><a:RelatesTo>{Escape(messageId ?? string.Empty)}</a:RelatesTo>"
            + "<a:Action>http://schemas.xmlsoap.org/ws/2005/04/discovery/ProbeMatches</a:Action></s:Header>"
            + "<s:Body><d:ProbeMatches><d:ProbeMatch><d:Types>dn:NetworkVideoTransmitter</d:Types>"
            + $"<d:Scopes>{Escape(scopes)}</d:Scopes><d:XAddrs>{Escape(string.Join(' ', deviceServices))}</d:XAddrs>"
            + "<d:MetadataVersion>1</d:MetadataVersion></d:ProbeMatch></d:ProbeMatches></s:Body></s:Envelope>";
    }

    /// <summary>Never resolves anything outside the text it is given, and refuses document type definitions.</summary>
    private static XElement? Parse(string xml)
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
            return XDocument.Load(reader).Root;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>The host of "host:port", with or without the port; an IPv6 host keeps its brackets.</summary>
    private static string HostOf(string authority)
    {
        int colon = authority.LastIndexOf(':');
        return colon > authority.LastIndexOf(']') ? authority[..colon] : authority;
    }

    private bool IsAuthorized(XElement envelope)
    {
        XElement? header = envelope.Elements().FirstOrDefault(element => element.Name.LocalName == "Header");
        string? Value(string name) => header?.Descendants().FirstOrDefault(element => element.Name.LocalName == name)?.Value;
        string? user = Value("Username");
        string? digest = Value("Password");
        string? nonce = Value("Nonce");
        string? created = Value("Created");
        if (user != camera.UserName || digest is null || nonce is null || created is null)
        {
            return false;
        }

        if (!DateTimeOffset.TryParse(created, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset when)
            || (when - CameraNow).Duration() > LoginWindow)
        {
            return false;
        }

        byte[] nonceBytes;
        try
        {
            nonceBytes = Convert.FromBase64String(nonce);
        }
        catch (FormatException)
        {
            return false;
        }

        byte[] input = [.. nonceBytes, .. Encoding.UTF8.GetBytes(created), .. Encoding.UTF8.GetBytes(camera.Password)];
#pragma warning disable CA5350 // The WS-Security UsernameToken digest is defined with SHA-1.
        string expected = Convert.ToBase64String(SHA1.HashData(input));
#pragma warning restore CA5350
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(digest.Trim()));
    }


    private SimulatedProfile? Find(string? token) =>
        string.IsNullOrEmpty(token) ? camera.Profiles[0] : camera.Profiles.FirstOrDefault(profile => profile.Token == token);

    private static string ServiceEntry(string serviceNamespace, string address, int major) =>
        $"<tds:Service><tds:Namespace>{serviceNamespace}</tds:Namespace><tds:XAddr>{address}</tds:XAddr>"
        + string.Create(CultureInfo.InvariantCulture, $"<tds:Version><tt:Major>{major}</tt:Major><tt:Minor>60</tt:Minor></tds:Version></tds:Service>");

    private string Profile(SimulatedProfile profile)
    {
        Encoder encoder = EncoderOf(profile);
        lock (encoder)
        {
            return $"<trt:Profiles token=\"{Escape(profile.Token)}\" fixed=\"true\"><tt:Name>{Escape(profile.Name)}</tt:Name>"
                + $"<tt:VideoSourceConfiguration token=\"source\"><tt:Name>source</tt:Name><tt:UseCount>{Number(1)}</tt:UseCount><tt:SourceToken>source</tt:SourceToken>"
                + $"<tt:Bounds x=\"0\" y=\"0\" width=\"{Number(profile.Width)}\" height=\"{Number(profile.Height)}\"/></tt:VideoSourceConfiguration>"
                + $"<tt:VideoEncoderConfiguration token=\"enc_{Escape(profile.Token)}\"><tt:Name>{Escape(profile.Name)}</tt:Name><tt:UseCount>{Number(camera.SharedEncoderConfiguration ? 2 : 1)}</tt:UseCount>"
                + $"<tt:Encoding>{Escape(encoder.Encoding)}</tt:Encoding>"
                + $"<tt:Resolution><tt:Width>{Number(encoder.Width)}</tt:Width><tt:Height>{Number(encoder.Height)}</tt:Height></tt:Resolution>"
                + $"<tt:Quality>{Fraction(encoder.Quality)}</tt:Quality>"
                + $"<tt:RateControl><tt:FrameRateLimit>{Number(encoder.FrameRate)}</tt:FrameRateLimit><tt:EncodingInterval>1</tt:EncodingInterval><tt:BitrateLimit>{Number(encoder.BitrateKbps)}</tt:BitrateLimit></tt:RateControl>"
                + (encoder.Encoding == "JPEG" ? string.Empty : $"<tt:H264><tt:GovLength>{Number(encoder.GovLength)}</tt:GovLength><tt:H264Profile>{Escape(encoder.Profile)}</tt:H264Profile></tt:H264>")
                + "</tt:VideoEncoderConfiguration>"
                + ProfileAudioXml(profile)
                + (camera.Ptz is null ? string.Empty : "<tt:PTZConfiguration token=\"ptz_cfg\"><tt:Name>PTZ</tt:Name><tt:UseCount>1</tt:UseCount><tt:NodeToken>ptz_node</tt:NodeToken></tt:PTZConfiguration>")
                + "</trt:Profiles>";
        }
    }

    /// <summary>The second media service's view of an encoder: GOP length and profile in attributes, constant bitrate on the rate control.</summary>
    private string Media2Configuration(SimulatedProfile profile)
    {
        Encoder encoder = EncoderOf(profile);
        lock (encoder)
        {
            return $"<tr2:Configurations token=\"enc_{Escape(profile.Token)}\" GovLength=\"{Number(encoder.GovLength)}\" Profile=\"{Escape(encoder.Profile)}\">"
                + $"<tt:Name>{Escape(profile.Name)}</tt:Name><tt:UseCount>{Number(camera.SharedEncoderConfiguration ? 2 : 1)}</tt:UseCount><tt:Encoding>{Escape(encoder.Encoding)}</tt:Encoding>"
                + $"<tt:Resolution><tt:Width>{Number(encoder.Width)}</tt:Width><tt:Height>{Number(encoder.Height)}</tt:Height></tt:Resolution>"
                + $"<tt:RateControl ConstantBitRate=\"{(encoder.ConstantBitRate ? "true" : "false")}\"><tt:FrameRateLimit>{Number(encoder.FrameRate)}</tt:FrameRateLimit><tt:BitrateLimit>{Number(encoder.BitrateKbps)}</tt:BitrateLimit></tt:RateControl>"
                + $"<tt:Quality>{Fraction(encoder.Quality)}</tt:Quality></tr2:Configurations>";
        }
    }

    /// <summary>The second media service's profile with the encoder configuration it names, as Type=VideoEncoder asks for it.</summary>
    private string Media2Profile(SimulatedProfile profile) =>
        $"<tr2:Profiles token=\"{Escape(profile.Token)}\" fixed=\"true\"><tr2:Name>{Escape(profile.Name)}</tr2:Name>"
        + (camera.Media2ProfilesNameNoEncoder ? "<tr2:Configurations/>" : $"<tr2:Configurations><tr2:VideoEncoder token=\"enc_{Escape(profile.Token)}\"/>{Media2ProfileAudioXml(profile)}</tr2:Configurations>")
        + "</tr2:Profiles>";

    private Encoder EncoderOf(SimulatedProfile profile) =>
        _encoders.GetOrAdd(profile.Token, _ => new Encoder(profile));

    /// <summary>Sets an encoder as a camera does: the whole configuration is read, and a camera may clamp or refuse a value.</summary>
    private OnvifReply SetEncoder(XElement call)
    {
        XElement? configuration = call.Elements().FirstOrDefault(element => element.Name.LocalName == "Configuration");
        string? token = configuration?.Attribute("token")?.Value;
        if (configuration is null || camera.Profiles.FirstOrDefault(profile => $"enc_{profile.Token}" == token) is not { } profile)
        {
            return Fault("ter:NoConfig", "The configuration does not exist");
        }

        static string? Text(XElement? parent, string name) => parent?.Elements().FirstOrDefault(element => element.Name.LocalName == name)?.Value.Trim();
        static int? Whole(string? text) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : null;
        static double? Fractional(string? text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : null;
        XElement? resolution = configuration.Elements().FirstOrDefault(element => element.Name.LocalName == "Resolution");
        XElement? rate = configuration.Elements().FirstOrDefault(element => element.Name.LocalName == "RateControl");
        XElement? h264 = configuration.Elements().FirstOrDefault(element => element.Name.LocalName == "H264");
        int? width = Whole(Text(resolution, "Width"));
        int? height = Whole(Text(resolution, "Height"));
        if (camera.RefusedResolution is { } refused && width == refused.Width && height == refused.Height)
        {
            return Fault("ter:InvalidArgVal", "The resolution is not supported");
        }

        Encoder encoder = EncoderOf(profile);
        lock (encoder)
        {
            encoder.Encoding = Text(configuration, "Encoding") ?? encoder.Encoding;
            encoder.Width = width ?? encoder.Width;
            encoder.Height = height ?? encoder.Height;
            encoder.Quality = Fractional(Text(configuration, "Quality")) ?? encoder.Quality;
            int frameRate = (int)Math.Round(Fractional(Text(rate, "FrameRateLimit")) ?? encoder.FrameRate);
            encoder.FrameRate = camera.MaxFrameRate is { } cap ? Math.Min(frameRate, cap) : frameRate;
            encoder.BitrateKbps = Whole(Text(rate, "BitrateLimit")) ?? encoder.BitrateKbps;
            encoder.GovLength = Whole(configuration.Attribute("GovLength")?.Value) ?? Whole(Text(h264, "GovLength")) ?? encoder.GovLength;
            encoder.Profile = configuration.Attribute("Profile")?.Value ?? Text(h264, "H264Profile") ?? encoder.Profile;
            if (rate?.Attribute("ConstantBitRate")?.Value is { } constant && bool.TryParse(constant, out bool isConstant))
            {
                encoder.ConstantBitRate = isConstant;
            }
        }

        return Ok(call.Name.NamespaceName == Media2Wsdl ? "<tr2:SetVideoEncoderConfigurationResponse/>" : "<trt:SetVideoEncoderConfigurationResponse/>");
    }

    private static string Fraction(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>What an encoder is set to now. Mutable: a set changes it, and the profiles and the options report it.</summary>
    private sealed class Encoder(SimulatedProfile profile)
    {
        public string Encoding { get; set; } = profile.Encoding;

        public int Width { get; set; } = profile.Width;

        public int Height { get; set; } = profile.Height;

        public int FrameRate { get; set; } = profile.FrameRate;

        public int GovLength { get; set; } = 30;

        public int BitrateKbps { get; set; } = 2048;

        public double Quality { get; set; } = 3;

        public bool ConstantBitRate { get; set; }

        public string Profile { get; set; } = "Main";
    }

    /// <summary>
    /// The second media service lists one Options element per codec the encoder can be set to,
    /// with frame rates and GOP length in attributes. Real cameras offer H.264 and H.265 on every
    /// video stream, whichever one the stream is set to; the codec in use comes first here.
    /// </summary>
    private string Media2Options(SimulatedProfile profile)
    {
        string current = EncoderOf(profile).Encoding;
        string[] codecs = current switch
        {
            "H265" => ["H265", "H264"],
            "H264" => ["H264", "H265"],
            _ => [current],
        };
        string frameRates = string.Join(' ', Enumerable.Range(1, profile.FrameRate).Reverse().Select(Number));
        var reply = new StringBuilder("<tr2:GetVideoEncoderConfigurationOptionsResponse>");
        foreach (string codec in codecs)
        {
            reply.Append(codec == "JPEG"
                ? $"<tr2:Options FrameRatesSupported=\"{frameRates}\">"
                : $"<tr2:Options GovLengthRange=\"1 300\" FrameRatesSupported=\"{frameRates}\" ProfilesSupported=\"Main\" ConstantBitRateSupported=\"true\">");
            reply.Append("<tt:Encoding>").Append(Escape(codec)).Append("</tt:Encoding>")
                .Append("<tt:QualityRange><tt:Min>0</tt:Min><tt:Max>5</tt:Max></tt:QualityRange>")
                .Append(Resolutions(profile))
                .Append("<tt:BitrateRange><tt:Min>32</tt:Min><tt:Max>8192</tt:Max></tt:BitrateRange></tr2:Options>");
        }

        return reply.Append("</tr2:GetVideoEncoderConfigurationOptionsResponse>").ToString();
    }

    /// <summary>
    /// The first media service has one element per codec name with ranges as child elements, and
    /// the bitrate range in an extension. It has no word for H.265, so for an H.265 stream it
    /// lists what the encoder could do in H.264.
    /// </summary>
    private string MediaOptions(SimulatedProfile profile)
    {
        string frameRate = $"<tt:FrameRateRange><tt:Min>1</tt:Min><tt:Max>{Number(profile.FrameRate)}</tt:Max></tt:FrameRateRange>";
        const string Head = "<trt:GetVideoEncoderConfigurationOptionsResponse><trt:Options><tt:QualityRange><tt:Min>0</tt:Min><tt:Max>5</tt:Max></tt:QualityRange>";
        const string Tail = "</trt:Options></trt:GetVideoEncoderConfigurationOptionsResponse>";
        if (profile.Encoding == "JPEG")
        {
            return Head + $"<tt:JPEG>{Resolutions(profile)}{frameRate}<tt:EncodingIntervalRange><tt:Min>1</tt:Min><tt:Max>1</tt:Max></tt:EncodingIntervalRange></tt:JPEG>" + Tail;
        }

        return Head
            + $"<tt:H264>{Resolutions(profile)}<tt:GovLengthRange><tt:Min>1</tt:Min><tt:Max>300</tt:Max></tt:GovLengthRange>{frameRate}"
            + "<tt:EncodingIntervalRange><tt:Min>1</tt:Min><tt:Max>1</tt:Max></tt:EncodingIntervalRange>"
            + "<tt:H264ProfilesSupported>Main</tt:H264ProfilesSupported></tt:H264>"
            + "<tt:Extension><tt:H264><tt:BitrateRange><tt:Min>32</tt:Min><tt:Max>8192</tt:Max></tt:BitrateRange></tt:H264></tt:Extension>"
            + Tail;
    }

    /// <summary>The size the stream has, and a smaller one. Real lists are not sorted either.</summary>
    private string Resolutions(SimulatedProfile profile) => camera.OffersNoResolutions ? string.Empty :
        Resolution(profile.Width, profile.Height) + Resolution(profile.Width / 2, profile.Height / 2) + string.Concat(camera.ExtraResolutions.Select(size => Resolution(size.Width, size.Height)));

    private static string Resolution(int width, int height) =>
        $"<tt:ResolutionsAvailable><tt:Width>{Number(width)}</tt:Width><tt:Height>{Number(height)}</tt:Height></tt:ResolutionsAvailable>";

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>The address of a service of this camera, on the host and port given.</summary>
    private string Service(string authority, string name) =>
        camera.PtzAdvertisedOnPlainHttp && name == "ptz"
            ? $"http://{Escape(HostOf(authority))}:80/onvif/{name}"
            : $"{(Secure ? "https" : "http")}://{Escape(authority)}/onvif/{name}";

    private static OnvifReply Ok(string body) =>
        new(200, $"<?xml version=\"1.0\" encoding=\"utf-8\"?><s:Envelope {Namespaces}><s:Body>{body}</s:Body></s:Envelope>");

    private static OnvifReply NoProfile() => Fault("ter:NoProfile", "The profile does not exist");

    private static OnvifReply NotSupported(string call) => Fault("ter:ActionNotSupported", $"{call} is not simulated");

    private static OnvifReply Fault(string subcode, string reason) =>
        new(400, $"<?xml version=\"1.0\" encoding=\"utf-8\"?><s:Envelope {Namespaces}><s:Body><s:Fault>"
            + $"<s:Code><s:Value>s:Sender</s:Value><s:Subcode><s:Value>{subcode}</s:Value></s:Subcode></s:Code>"
            + $"<s:Reason><s:Text xml:lang=\"en\">{Escape(reason)}</s:Text></s:Reason></s:Fault></s:Body></s:Envelope>");

    private static string Escape(string text) => SecurityElement.Escape(text) ?? string.Empty;
}
