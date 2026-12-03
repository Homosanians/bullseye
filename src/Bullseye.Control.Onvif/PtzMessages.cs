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

    /// <summary>The generic spaces of ONVIF (a share of the camera's range or speed), named in a request when the node names no other.</summary>
    public const string PanTiltVelocityGeneric = "http://www.onvif.org/ver10/tptz/PanTiltSpaces/VelocityGenericSpace";

    public const string ZoomVelocityGeneric = "http://www.onvif.org/ver10/tptz/ZoomSpaces/VelocityGenericSpace";

    public const string PanTiltTranslationGeneric = "http://www.onvif.org/ver10/tptz/PanTiltSpaces/TranslationGenericSpace";

    public const string ZoomTranslationGeneric = "http://www.onvif.org/ver10/tptz/ZoomSpaces/TranslationGenericSpace";

    public const string PanTiltPositionGeneric = "http://www.onvif.org/ver10/tptz/PanTiltSpaces/PositionGenericSpace";

    public const string ZoomPositionGeneric = "http://www.onvif.org/ver10/tptz/ZoomSpaces/PositionGenericSpace";

    public static string GetPtzCapabilities =>
        "<GetCapabilities xmlns=\"http://www.onvif.org/ver10/device/wsdl\"><Category>PTZ</Category></GetCapabilities>";

    public static string GetNodes => $"<GetNodes xmlns=\"{PtzWsdl}\"/>";

    public static string GetConfigurations => $"<GetConfigurations xmlns=\"{PtzWsdl}\"/>";

    /// <summary>
    /// A continuous move. Every element names its space (the node's, else the generic one), an axis at rest too: a camera whose default space is another one
    /// (a vendor's, or one with its axes the other way round) would otherwise read the numbers in that one. An element the node has no space for is left out
    /// (<paramref name="includePanTilt"/>, <paramref name="includeZoom"/>).
    /// </summary>
    public static string ContinuousMove(string profile, double pan, double tilt, double zoom, TimeSpan timeout, string? panTiltSpace = null, string? zoomSpace = null, bool includePanTilt = true, bool includeZoom = true) =>
        $"<ContinuousMove xmlns=\"{PtzWsdl}\">{Profile(profile)}<Velocity>"
        + (includePanTilt ? $"<PanTilt xmlns=\"{Schema}\" x=\"{N(pan)}\" y=\"{N(tilt)}\"{SpaceAttribute(panTiltSpace ?? PanTiltVelocityGeneric)}/>" : string.Empty)
        + (includeZoom ? $"<Zoom xmlns=\"{Schema}\" x=\"{N(zoom)}\"{SpaceAttribute(zoomSpace ?? ZoomVelocityGeneric)}/>" : string.Empty)
        + $"</Velocity><Timeout>{Duration(timeout)}</Timeout></ContinuousMove>";

    private static string SpaceAttribute(string? space) => string.IsNullOrWhiteSpace(space) ? string.Empty : $" space=\"{Escape(space)}\"";

    /// <summary>
    /// The velocity space of a node to use: the generic one (-1..1, a share of the camera's speed) when the node lists it, otherwise the first listed.
    /// A node that lists several (a vendor's own in degrees per second next to the generic one) is read in the generic one, never the first by chance.
    /// </summary>
    private static XElement? VelocitySpace(IEnumerable<XElement> spaces) => Generic(spaces, "VelocityGenericSpace");

    /// <summary>The space whose URI names <paramref name="generic"/> when the node lists it, otherwise the first listed.</summary>
    private static XElement? Generic(IEnumerable<XElement> spaces, string generic)
    {
        XElement[] all = [.. spaces];
        return all.FirstOrDefault(space => Child(space, "URI")?.Contains(generic, StringComparison.OrdinalIgnoreCase) == true) ?? all.FirstOrDefault();
    }

    /// <summary>
    /// The timeout a continuous move tells the camera: the length asked, rounded up to whole seconds and at least one. A Dahua PTZ camera we tested ignores a timeout with a
    /// fraction of a second, with no fault (it reads <c>PT0.864S</c> as nothing, it seems), while whole seconds move it. The box's own stop still ends a move at
    /// the length asked; the camera's timeout only ends it if the box is gone.
    /// </summary>
    public static TimeSpan CameraTimeout(TimeSpan requested) => TimeSpan.FromSeconds(Math.Max(1, Math.Ceiling(requested.TotalSeconds)));

    /// <summary>The continuous move a node takes: its velocity spaces named, and only the elements it has a space for (a zoom asked of a camera without one is still sent, for the camera to refuse).</summary>
    public static string ContinuousMoveFor(string profile, PtzNode node, double pan, double tilt, double zoom, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(node);
        return ContinuousMove(profile, pan, tilt, zoom, CameraTimeout(timeout), node.ContinuousPanTiltSpace, node.ContinuousZoomSpace, includePanTilt: node.ContinuousPan is not null || pan != 0 || tilt != 0, includeZoom: node.ContinuousZoom is not null || zoom != 0);
    }

    /// <summary>The relative move a node takes, in its translation spaces.</summary>
    public static string RelativeMoveFor(string profile, PtzNode node, PtzRelativeMove move)
    {
        ArgumentNullException.ThrowIfNull(node);
        return RelativeMove(profile, move, node.RelativePanTiltSpace, node.RelativeZoomSpace);
    }

    /// <summary>The absolute move a node takes, in its position spaces.</summary>
    public static string AbsoluteMoveFor(string profile, PtzNode node, PtzPosition position)
    {
        ArgumentNullException.ThrowIfNull(node);
        return AbsoluteMove(profile, position, node.AbsolutePanTiltSpace, node.AbsoluteZoomSpace);
    }

    public static string Stop(string profile, bool panTilt, bool zoom) =>
        $"<Stop xmlns=\"{PtzWsdl}\">{Profile(profile)}<PanTilt>{Bool(panTilt)}</PanTilt><Zoom>{Bool(zoom)}</Zoom></Stop>";

    /// <summary>
    /// A relative move: in the field-of-view space with <see cref="PtzRelativeMove.Fov"/>, otherwise in the node's translation space (<paramref name="panTiltSpace"/>,
    /// <paramref name="zoomSpace"/>, else the generic one). The space is always named, for the reason a continuous move names it.
    /// </summary>
    public static string RelativeMove(string profile, PtzRelativeMove move, string? panTiltSpace = null, string? zoomSpace = null)
    {
        ArgumentNullException.ThrowIfNull(move);
        string space = SpaceAttribute(move.Fov ? PanTiltFovSpace : panTiltSpace ?? PanTiltTranslationGeneric);
        string zoomNamed = SpaceAttribute(move.Fov ? ZoomFovSpace : zoomSpace ?? ZoomTranslationGeneric);
        string zoom = move.Zoom is { } z ? $"<Zoom xmlns=\"{Schema}\" x=\"{N(z)}\"{zoomNamed}/>" : string.Empty;
        return $"<RelativeMove xmlns=\"{PtzWsdl}\">{Profile(profile)}<Translation>"
            + $"<PanTilt xmlns=\"{Schema}\" x=\"{N(move.Pan)}\" y=\"{N(move.Tilt)}\"{space}/>{zoom}</Translation></RelativeMove>";
    }

    /// <summary>An absolute move in the node's position spaces (else the generic ones), named.</summary>
    public static string AbsoluteMove(string profile, PtzPosition position, string? panTiltSpace = null, string? zoomSpace = null)
    {
        string panTilt = position is { Pan: { } pan, Tilt: { } tilt } ? $"<PanTilt xmlns=\"{Schema}\" x=\"{N(pan)}\" y=\"{N(tilt)}\"{SpaceAttribute(panTiltSpace ?? PanTiltPositionGeneric)}/>" : string.Empty;
        string zoom = position.Zoom is { } z ? $"<Zoom xmlns=\"{Schema}\" x=\"{N(z)}\"{SpaceAttribute(zoomSpace ?? ZoomPositionGeneric)}/>" : string.Empty;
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

        XElement? absolutePanTilt = Generic(Spaces("AbsolutePanTiltPositionSpace"), "PositionGenericSpace");
        XElement? absoluteZoom = Generic(Spaces("AbsoluteZoomPositionSpace"), "PositionGenericSpace");
        XElement? continuousPanTilt = VelocitySpace(Spaces("ContinuousPanTiltVelocitySpace"));
        XElement? continuousZoom = VelocitySpace(Spaces("ContinuousZoomVelocitySpace"));
        XElement? relativePanTilt = Generic(Spaces("RelativePanTiltTranslationSpace").Where(space => !IsFov(space)), "TranslationGenericSpace");
        XElement? fovPanTilt = Spaces("RelativePanTiltTranslationSpace").FirstOrDefault(IsFov);
        XElement? relativeZoom = Generic(Spaces("RelativeZoomTranslationSpace").Where(space => !IsFov(space)), "TranslationGenericSpace");
        XElement? fovZoom = Spaces("RelativeZoomTranslationSpace").FirstOrDefault(IsFov);

        return new PtzNode(node.Attribute("token")?.Value ?? token ?? string.Empty)
        {
            MaxPresets = ParseInt(Child(node, "MaximumNumberOfPresets")) ?? 0,
            HomeSupported = string.Equals(Child(node, "HomeSupported")?.Trim(), "true", StringComparison.OrdinalIgnoreCase),
            FixedHomePosition = string.Equals(node.Attribute("FixedHomePosition")?.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase),
            AbsolutePan = Range(absolutePanTilt, "XRange"),
            AbsoluteTilt = Range(absolutePanTilt, "YRange"),
            AbsoluteZoom = Range(absoluteZoom, "XRange"),
            AbsolutePanTiltSpace = Child(absolutePanTilt, "URI")?.Trim(),
            AbsoluteZoomSpace = Child(absoluteZoom, "URI")?.Trim(),
            RelativePanTiltSpace = Child(relativePanTilt, "URI")?.Trim(),
            RelativeZoomSpace = Child(relativeZoom, "URI")?.Trim(),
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
