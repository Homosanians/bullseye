using System.Globalization;
using System.Security;
using System.Xml.Linq;

namespace Bullseye.Control.Onvif;

/// <summary>
/// The ONVIF PTZ service's requests and the reading of its replies. Pure text handling, so it is tested
/// against recorded replies. Replies are read by element name, ignoring namespaces and prefixes.
/// </summary>
public static class PtzMessages
{
    public const string PtzWsdl = "http://www.onvif.org/ver20/ptz/wsdl";
    private const string Schema = "http://www.onvif.org/ver10/schema";

    /// <summary>The space of a translation in percent of the field of view.</summary>
    public const string PanTiltFovSpace = "http://www.onvif.org/ver10/tptz/PanTiltSpaces/TranslationSpaceFov";

    public const string ZoomFovSpace = "http://www.onvif.org/ver10/tptz/ZoomSpaces/TranslationSpaceFov";

    public static string GetPtzCapabilities =>
        "<GetCapabilities xmlns=\"http://www.onvif.org/ver10/device/wsdl\"><Category>PTZ</Category></GetCapabilities>";

    public static string GetNodes => $"<GetNodes xmlns=\"{PtzWsdl}\"/>";

    public static string GetConfigurations => $"<GetConfigurations xmlns=\"{PtzWsdl}\"/>";

    /// <summary>
    /// A continuous move. The velocities are in the space the node lists (<paramref name="panTiltSpace"/>, <paramref name="zoomSpace"/>), named in the
    /// request so that a camera does not read them in whatever space its configuration happens to default to; with none named the camera's default is used.
    /// </summary>
    public static string ContinuousMove(string profile, double pan, double tilt, double zoom, TimeSpan timeout, string? panTiltSpace = null, string? zoomSpace = null) =>
        $"<ContinuousMove xmlns=\"{PtzWsdl}\">{Profile(profile)}<Velocity>"
        + $"<PanTilt xmlns=\"{Schema}\" x=\"{N(pan)}\" y=\"{N(tilt)}\"{SpaceAttribute(panTiltSpace)}/><Zoom xmlns=\"{Schema}\" x=\"{N(zoom)}\"{SpaceAttribute(zoomSpace)}/></Velocity>"
        + $"<Timeout>{Duration(timeout)}</Timeout></ContinuousMove>";

    private static string SpaceAttribute(string? space) => string.IsNullOrWhiteSpace(space) ? string.Empty : $" space=\"{Escape(space)}\"";

    /// <summary>
    /// The velocity space of a node to use: the generic one (-1..1, a share of the camera's speed) when the node lists it, otherwise the first listed.
    /// A node that lists several (a vendor's own in degrees per second next to the generic one) is read in the generic one, never the first by chance.
    /// </summary>
    private static XElement? VelocitySpace(IEnumerable<XElement> spaces)
    {
        XElement[] all = [.. spaces];
        return all.FirstOrDefault(space => Child(space, "URI")?.Contains("VelocityGenericSpace", StringComparison.OrdinalIgnoreCase) == true) ?? all.FirstOrDefault();
    }

    public static string Stop(string profile, bool panTilt, bool zoom) =>
        $"<Stop xmlns=\"{PtzWsdl}\">{Profile(profile)}<PanTilt>{Bool(panTilt)}</PanTilt><Zoom>{Bool(zoom)}</Zoom></Stop>";

    public static string RelativeMove(string profile, PtzRelativeMove move)
    {
        ArgumentNullException.ThrowIfNull(move);
        string space = move.Fov ? $" space=\"{PanTiltFovSpace}\"" : string.Empty;
        string zoomSpace = move.Fov ? $" space=\"{ZoomFovSpace}\"" : string.Empty;
        string zoom = move.Zoom is { } z ? $"<Zoom xmlns=\"{Schema}\" x=\"{N(z)}\"{zoomSpace}/>" : string.Empty;
        return $"<RelativeMove xmlns=\"{PtzWsdl}\">{Profile(profile)}<Translation>"
            + $"<PanTilt xmlns=\"{Schema}\" x=\"{N(move.Pan)}\" y=\"{N(move.Tilt)}\"{space}/>{zoom}</Translation></RelativeMove>";
    }

    public static string AbsoluteMove(string profile, PtzPosition position)
    {
        string panTilt = position is { Pan: { } pan, Tilt: { } tilt } ? $"<PanTilt xmlns=\"{Schema}\" x=\"{N(pan)}\" y=\"{N(tilt)}\"/>" : string.Empty;
        string zoom = position.Zoom is { } z ? $"<Zoom xmlns=\"{Schema}\" x=\"{N(z)}\"/>" : string.Empty;
        return $"<AbsoluteMove xmlns=\"{PtzWsdl}\">{Profile(profile)}<Position>{panTilt}{zoom}</Position></AbsoluteMove>";
    }

    public static string GetStatus(string profile) => $"<GetStatus xmlns=\"{PtzWsdl}\">{Profile(profile)}</GetStatus>";

    public static string GetPresets(string profile) => $"<GetPresets xmlns=\"{PtzWsdl}\">{Profile(profile)}</GetPresets>";

    public static string GotoPreset(string profile, string token) =>
        $"<GotoPreset xmlns=\"{PtzWsdl}\">{Profile(profile)}<PresetToken>{Escape(token)}</PresetToken></GotoPreset>";

    public static string SetPreset(string profile, string? name, string? token) =>
        $"<SetPreset xmlns=\"{PtzWsdl}\">{Profile(profile)}"
        + (name is null ? string.Empty : $"<PresetName>{Escape(name)}</PresetName>")
        + (token is null ? string.Empty : $"<PresetToken>{Escape(token)}</PresetToken>")
        + "</SetPreset>";

    public static string RemovePreset(string profile, string token) =>
        $"<RemovePreset xmlns=\"{PtzWsdl}\">{Profile(profile)}<PresetToken>{Escape(token)}</PresetToken></RemovePreset>";

    public static string GotoHomePosition(string profile) =>
        $"<GotoHomePosition xmlns=\"{PtzWsdl}\">{Profile(profile)}</GotoHomePosition>";

    public static string SetHomePosition(string profile) =>
        $"<SetHomePosition xmlns=\"{PtzWsdl}\">{Profile(profile)}</SetHomePosition>";

    /// <summary>The address of the PTZ service from a <c>GetCapabilities</c> reply (category PTZ).</summary>
    public static Uri? ParsePtzCapabilityAddress(string xml)
    {
        XElement? ptz = OnvifMessages.TryParse(xml)?.Descendants().FirstOrDefault(element => element.Name.LocalName == "PTZ");
        string? address = ptz?.Elements().FirstOrDefault(element => element.Name.LocalName == "XAddr")?.Value.Trim();
        return Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) ? uri : null;
    }

    /// <summary>Each profile that has a PTZ configuration, in the camera's order, with the node the configuration names.</summary>
    public static IReadOnlyList<PtzProfile> ParsePtzProfiles(string xml)
    {
        var profiles = new List<PtzProfile>();
        foreach (XElement profile in OnvifMessages.TryParse(xml)?.Descendants().Where(element => element.Name.LocalName == "Profiles") ?? [])
        {
            string? token = profile.Attribute("token")?.Value;
            XElement? ptz = profile.Elements().FirstOrDefault(element => element.Name.LocalName == "PTZConfiguration");
            if (!string.IsNullOrEmpty(token) && ptz is not null)
            {
                profiles.Add(new PtzProfile(token, Child(ptz, "NodeToken")?.Trim()));
            }
        }

        return profiles;
    }

    /// <summary>The node named <paramref name="token"/>, or the first one when none is named or none matches; null when the reply lists none.</summary>
    public static PtzNode? ParseNode(string xml, string? token)
    {
        XElement[] nodes = [.. OnvifMessages.TryParse(xml)?.Descendants().Where(element => element.Name.LocalName == "PTZNode") ?? []];
        XElement? node = nodes.FirstOrDefault(item => token is not null && item.Attribute("token")?.Value == token) ?? nodes.FirstOrDefault();
        if (node is null)
        {
            return null;
        }

        XElement? spaces = node.Elements().FirstOrDefault(element => element.Name.LocalName == "SupportedPTZSpaces");
        IEnumerable<XElement> Spaces(string name) => spaces?.Elements().Where(element => element.Name.LocalName == name) ?? [];
        static bool IsFov(XElement space) => Child(space, "URI")?.Contains("TranslationSpaceFov", StringComparison.OrdinalIgnoreCase) == true;

        XElement? absolutePanTilt = Spaces("AbsolutePanTiltPositionSpace").FirstOrDefault();
        XElement? continuousPanTilt = VelocitySpace(Spaces("ContinuousPanTiltVelocitySpace"));
        XElement? continuousZoom = VelocitySpace(Spaces("ContinuousZoomVelocitySpace"));
        XElement? relativePanTilt = Spaces("RelativePanTiltTranslationSpace").FirstOrDefault(space => !IsFov(space));
        XElement? fovPanTilt = Spaces("RelativePanTiltTranslationSpace").FirstOrDefault(IsFov);
        XElement? relativeZoom = Spaces("RelativeZoomTranslationSpace").FirstOrDefault(space => !IsFov(space));
        XElement? fovZoom = Spaces("RelativeZoomTranslationSpace").FirstOrDefault(IsFov);

        return new PtzNode(node.Attribute("token")?.Value ?? token ?? string.Empty)
        {
            MaxPresets = ParseInt(Child(node, "MaximumNumberOfPresets")) ?? 0,
            HomeSupported = string.Equals(Child(node, "HomeSupported")?.Trim(), "true", StringComparison.OrdinalIgnoreCase),
            FixedHomePosition = string.Equals(node.Attribute("FixedHomePosition")?.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase),
            AbsolutePan = Range(absolutePanTilt, "XRange"),
            AbsoluteTilt = Range(absolutePanTilt, "YRange"),
            AbsoluteZoom = Range(Spaces("AbsoluteZoomPositionSpace").FirstOrDefault(), "XRange"),
            ContinuousPan = Range(continuousPanTilt, "XRange"),
            ContinuousTilt = Range(continuousPanTilt, "YRange"),
            ContinuousZoom = Range(continuousZoom, "XRange"),
            ContinuousPanTiltSpace = Child(continuousPanTilt, "URI")?.Trim(),
            ContinuousZoomSpace = Child(continuousZoom, "URI")?.Trim(),
            RelativePan = Range(relativePanTilt, "XRange"),
            RelativeTilt = Range(relativePanTilt, "YRange"),
            RelativeZoom = Range(relativeZoom, "XRange"),
            FovPan = Range(fovPanTilt, "XRange"),
            FovTilt = Range(fovPanTilt, "YRange"),
            FovZoom = Range(fovZoom, "XRange"),
        };
    }

    public static PtzStatus ParseStatus(string xml)
    {
        XElement? status = OnvifMessages.TryParse(xml)?.Descendants().FirstOrDefault(element => element.Name.LocalName == "PTZStatus");
        if (status is null)
        {
            throw new OnvifException("The camera's reply to GetStatus holds no status.") { Failure = OnvifFailure.UnreadableReply };
        }

        XElement? move = status.Elements().FirstOrDefault(element => element.Name.LocalName == "MoveStatus");
        return new PtzStatus(
            Position(status.Elements().FirstOrDefault(element => element.Name.LocalName == "Position")),
            State(move is null ? null : Child(move, "PanTilt")),
            State(move is null ? null : Child(move, "Zoom")));
    }

    public static IReadOnlyList<PtzPreset> ParsePresets(string xml)
    {
        var presets = new List<PtzPreset>();
        foreach (XElement preset in OnvifMessages.TryParse(xml)?.Descendants().Where(element => element.Name.LocalName == "Preset") ?? [])
        {
            string? token = preset.Attribute("token")?.Value;
            if (string.IsNullOrEmpty(token))
            {
                continue;
            }

            presets.Add(new PtzPreset(token, Child(preset, "Name")?.Trim(), Position(preset.Elements().FirstOrDefault(element => element.Name.LocalName == "PTZPosition"))));
        }

        return presets;
    }

    /// <summary>The token a <c>SetPreset</c> reply names; null when it names none.</summary>
    public static string? ParseSetPresetToken(string xml)
    {
        string? token = OnvifMessages.TryParse(xml)?.Descendants().FirstOrDefault(element => element.Name.LocalName == "PresetToken")?.Value.Trim();
        return string.IsNullOrEmpty(token) ? null : token;
    }

    private static PtzPosition? Position(XElement? position)
    {
        if (position is null)
        {
            return null;
        }

        XElement? panTilt = position.Elements().FirstOrDefault(element => element.Name.LocalName == "PanTilt");
        XElement? zoom = position.Elements().FirstOrDefault(element => element.Name.LocalName == "Zoom");
        double? pan = ParseDouble(panTilt?.Attribute("x")?.Value);
        double? tilt = ParseDouble(panTilt?.Attribute("y")?.Value);
        double? z = ParseDouble(zoom?.Attribute("x")?.Value);
        if (pan is null || tilt is null)
        {
            pan = null;
            tilt = null;
        }

        return pan is null && z is null ? null : new PtzPosition(pan, tilt, z);
    }

    private static PtzMoveState State(string? text) => text?.Trim().ToUpperInvariant() switch
    {
        "IDLE" => PtzMoveState.Idle,
        "MOVING" => PtzMoveState.Moving,
        _ => PtzMoveState.Unknown,
    };

    private static PtzRange? Range(XElement? space, string name)
    {
        XElement? range = space?.Elements().FirstOrDefault(element => element.Name.LocalName == name);
        if (range is null || ParseDouble(Child(range, "Min")) is not { } min || ParseDouble(Child(range, "Max")) is not { } max || max < min)
        {
            return null;
        }

        return new PtzRange(min, max);
    }

    private static string? Child(XElement? parent, string name) => parent?.Elements().FirstOrDefault(element => element.Name.LocalName == name)?.Value;

    private static double? ParseDouble(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : null;

    private static int? ParseInt(string? text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : null;

    private static string Profile(string token) => $"<ProfileToken>{Escape(token)}</ProfileToken>";

    private static string Escape(string text) => SecurityElement.Escape(text) ?? string.Empty;

    private static string N(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private static string Bool(bool value) => value ? "true" : "false";

    private static string Duration(TimeSpan span) => "PT" + Math.Max(0, span.TotalSeconds).ToString("0.###", CultureInfo.InvariantCulture) + "S";
}
