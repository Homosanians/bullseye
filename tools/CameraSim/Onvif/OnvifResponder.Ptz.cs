using System.Globalization;
using System.Xml.Linq;

namespace Bullseye.Tools.CameraSim.Onvif;

public sealed partial class OnvifResponder
{
    private const string PtzWsdl = "http://www.onvif.org/ver20/ptz/wsdl";
    private const string GenericPanTilt = "http://www.onvif.org/ver10/tptz/PanTiltSpaces/";
    private const string GenericZoom = "http://www.onvif.org/ver10/tptz/ZoomSpaces/";

    private static readonly HashSet<string> PtzCalls = new(StringComparer.Ordinal)
    {
        "GetNodes", "GetNode", "GetConfigurations", "ContinuousMove", "Stop", "RelativeMove", "AbsoluteMove", "GetStatus",
        "GetPresets", "GotoPreset", "SetPreset", "RemovePreset", "GotoHomePosition", "SetHomePosition",
    };

    private SimulatedPtzState? _ptz;

    /// <summary>Puts the simulated camera's head, presets and home back as they were at start. A test calls it so that it does not depend on another.</summary>
    public void ResetPtz() => PtzState?.Reset();

    private SimulatedPtzState? PtzState => camera.Ptz is null ? null : _ptz ??= new SimulatedPtzState(camera.Ptz, Clock).Seed();

    private static bool IsPtzCall(string name) => PtzCalls.Contains(name);

    private OnvifReply HandlePtz(string name, XElement call)
    {
        SimulatedPtzState state = PtzState!;
        SimulatedPtz behaviour = state.Behaviour;
        string? profile = Direct(call, "ProfileToken");
        if (name is not ("GetNodes" or "GetNode" or "GetConfigurations") && camera.Profiles.All(item => item.Token != profile))
        {
            return NoProfile();
        }

        switch (name)
        {
            case "GetNodes":
            case "GetNode":
                return Ok($"<tptz:{name}Response>{Node(behaviour)}</tptz:{name}Response>");

            case "GetConfigurations":
                return Ok("<tptz:GetConfigurationsResponse><tptz:PTZConfiguration token=\"ptz_cfg\"><tt:Name>PTZ</tt:Name><tt:NodeToken>ptz_node</tt:NodeToken></tptz:PTZConfiguration></tptz:GetConfigurationsResponse>");

            case "ContinuousMove":
                {
                    if (behaviour.RelativeOnly)
                    {
                        return Fault("ter:ActionNotSupported", "ContinuousMove is not supported");
                    }

                    XElement? velocity = call.Elements().FirstOrDefault(element => element.Name.LocalName == "Velocity");
                    TimeSpan timeout = Seconds(Direct(call, "Timeout")) ?? TimeSpan.FromSeconds(10);
                    state.MoveContinuous(new SimulatedPosition(Axis(velocity, "PanTilt", "x"), Axis(velocity, "PanTilt", "y"), Axis(velocity, "Zoom", "x")), timeout);
                    return Ok("<tptz:ContinuousMoveResponse/>");
                }

            case "Stop":
                state.Stop();
                return Ok("<tptz:StopResponse/>");

            case "RelativeMove":
                {
                    if (behaviour.NoRelativeMove)
                    {
                        return Fault("ter:ActionNotSupported", "RelativeMove is not supported");
                    }

                    XElement? translation = call.Elements().FirstOrDefault(element => element.Name.LocalName == "Translation");
                    bool fov = translation?.Elements().FirstOrDefault(element => element.Name.LocalName == "PanTilt")?.Attribute("space")?.Value.Contains("Fov", StringComparison.Ordinal) == true;
                    double pan = Axis(translation, "PanTilt", "x");
                    double tilt = Axis(translation, "PanTilt", "y");
                    double zoom = Axis(translation, "Zoom", "x");
                    if (fov)
                    {
                        if (!behaviour.FovTranslation)
                        {
                            return Fault("ter:InvalidArgVal", "The translation space is not supported");
                        }

                        // Percent of the picture. At full zoom the picture spans an eighth of what it does wide.
                        double scale = 1 / (1 + (7 * state.Position.Zoom));
                        pan = pan / 100 * 0.5 * scale;
                        tilt = tilt / 100 * 0.3 * scale;
                        zoom = zoom / 100;
                    }

                    state.MoveBy(new SimulatedPosition(pan, tilt, zoom));
                    return Ok("<tptz:RelativeMoveResponse/>");
                }

            case "AbsoluteMove":
                {
                    if (!behaviour.SupportsAbsolute)
                    {
                        return Fault("ter:ActionNotSupported", "AbsoluteMove is not supported");
                    }

                    XElement? position = call.Elements().FirstOrDefault(element => element.Name.LocalName == "Position");
                    SimulatedPosition here = state.Position;
                    state.MoveTo(new SimulatedPosition(
                        Has(position, "PanTilt") ? Axis(position, "PanTilt", "x") : here.Pan,
                        Has(position, "PanTilt") ? Axis(position, "PanTilt", "y") : here.Tilt,
                        Has(position, "Zoom") ? Axis(position, "Zoom", "x") : here.Zoom));
                    return Ok("<tptz:AbsoluteMoveResponse/>");
                }

            case "GetStatus":
                {
                    string at = behaviour.ReportsPosition ? $"<tt:Position>{PositionXml(state.Position)}</tt:Position>" : string.Empty;
                    string moving = state.Moving ? "MOVING" : "IDLE";
                    return Ok($"<tptz:GetStatusResponse><tptz:PTZStatus>{at}<tt:MoveStatus><tt:PanTilt>{moving}</tt:PanTilt><tt:Zoom>{moving}</tt:Zoom></tt:MoveStatus></tptz:PTZStatus></tptz:GetStatusResponse>");
                }

            case "GetPresets":
                return Ok("<tptz:GetPresetsResponse>"
                    + string.Concat(state.Presets().Select(preset =>
                        $"<tptz:Preset token=\"{Escape(preset.Token)}\"><tt:Name>{Escape(preset.Name)}</tt:Name>"
                        + (behaviour.ReportsPosition ? $"<tt:PTZPosition>{PositionXml(preset.Position)}</tt:PTZPosition>" : string.Empty)
                        + "</tptz:Preset>"))
                    + "</tptz:GetPresetsResponse>");

            case "GotoPreset":
                {
                    string? token = Direct(call, "PresetToken");
                    if (token is null || !state.TryGetPreset(token, out SimulatedPosition position))
                    {
                        return Fault("ter:NoToken", "The preset does not exist");
                    }

                    state.MoveTo(position);
                    return Ok("<tptz:GotoPresetResponse/>");
                }

            case "SetPreset":
                {
                    if (behaviour.RefusesPresetWrites)
                    {
                        return Fault("ter:OperationProhibited", "Presets cannot be saved");
                    }

                    string? saved = state.SetPreset(Direct(call, "PresetName"), Direct(call, "PresetToken"));
                    return saved is null
                        ? Fault("ter:TooManyPresets", "There is no free preset slot")
                        : Ok($"<tptz:SetPresetResponse><tptz:PresetToken>{Escape(saved)}</tptz:PresetToken></tptz:SetPresetResponse>");
                }

            case "RemovePreset":
                if (behaviour.RefusesPresetWrites)
                {
                    return Fault("ter:OperationProhibited", "Presets cannot be removed");
                }

                return Direct(call, "PresetToken") is { } remove && state.RemovePreset(remove)
                    ? Ok("<tptz:RemovePresetResponse/>")
                    : Fault("ter:NoToken", "The preset does not exist");

            case "GotoHomePosition":
                if (!behaviour.HomeClaimed)
                {
                    return Fault("ter:ActionNotSupported", "There is no home position");
                }

                state.GoHome();
                return Ok("<tptz:GotoHomePositionResponse/>");

            case "SetHomePosition":
                if (!behaviour.HomeClaimed)
                {
                    return Fault("ter:ActionNotSupported", "There is no home position");
                }

                if (behaviour.FixedHome)
                {
                    return Fault("ter:CannotModifyHomePosition", "The home position is fixed");
                }

                state.SetHome();
                return Ok("<tptz:SetHomePositionResponse/>");

            default:
                return NotSupported(name);
        }
    }

    private static string? Direct(XElement call, string name) =>
        call.Elements().FirstOrDefault(element => element.Name.LocalName == name)?.Value.Trim();

    private static bool Has(XElement? parent, string name) => parent?.Elements().Any(element => element.Name.LocalName == name) == true;

    private static double Axis(XElement? parent, string element, string attribute) =>
        double.TryParse(parent?.Elements().FirstOrDefault(item => item.Name.LocalName == element)?.Attribute(attribute)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value)
            ? value
            : 0;

    private static TimeSpan? Seconds(string? duration)
    {
        // PT<seconds>S is the one form the client writes.
        if (duration is { Length: > 3 } && duration.StartsWith("PT", StringComparison.Ordinal) && duration.EndsWith('S')
            && double.TryParse(duration[2..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
        {
            return TimeSpan.FromSeconds(Math.Clamp(seconds, 0, 60));
        }

        return null;
    }

    private static string PositionXml(SimulatedPosition position) =>
        string.Create(CultureInfo.InvariantCulture, $"<tt:PanTilt x=\"{position.Pan:0.####}\" y=\"{position.Tilt:0.####}\"/><tt:Zoom x=\"{position.Zoom:0.####}\"/>");

    private static string Range(string element, string min, string max, string? name = null) =>
        $"<tt:{name ?? element}><tt:Min>{min}</tt:Min><tt:Max>{max}</tt:Max></tt:{name ?? element}>";

    private static string Space(string element, string uri, string min, string max, bool twoAxes) =>
        $"<tt:{element}><tt:URI>{uri}</tt:URI>{Range("XRange", min, max)}{(twoAxes ? Range("YRange", min, max) : string.Empty)}</tt:{element}>";

    private static string Node(SimulatedPtz behaviour)
    {
        string spaces = string.Empty;
        if (behaviour.SupportsAbsolute)
        {
            spaces += Space("AbsolutePanTiltPositionSpace", GenericPanTilt + "PositionGenericSpace", "-1", "1", twoAxes: true)
                + Space("AbsoluteZoomPositionSpace", GenericZoom + "PositionGenericSpace", "0", "1", twoAxes: false);
        }

        if (!behaviour.NoRelativeMove)
        {
            spaces += Space("RelativePanTiltTranslationSpace", GenericPanTilt + "TranslationGenericSpace", "-1", "1", twoAxes: true)
                + Space("RelativeZoomTranslationSpace", GenericZoom + "TranslationGenericSpace", "-1", "1", twoAxes: false);
            if (behaviour.FovTranslation)
            {
                spaces += Space("RelativePanTiltTranslationSpace", GenericPanTilt + "TranslationSpaceFov", "-100", "100", twoAxes: true)
                    + Space("RelativeZoomTranslationSpace", GenericZoom + "TranslationSpaceFov", "-100", "100", twoAxes: false);
            }
        }

        if (!behaviour.RelativeOnly)
        {
            spaces += Space("ContinuousPanTiltVelocitySpace", GenericPanTilt + "VelocityGenericSpace", "-1", "1", twoAxes: true)
                + Space("ContinuousZoomVelocitySpace", GenericZoom + "VelocityGenericSpace", "-1", "1", twoAxes: false);
        }
        return $"<tptz:PTZNode token=\"ptz_node\" FixedHomePosition=\"{(behaviour.FixedHome ? "true" : "false")}\"><tt:Name>PTZ</tt:Name><tt:SupportedPTZSpaces>{spaces}</tt:SupportedPTZSpaces>"
            + $"<tt:MaximumNumberOfPresets>{(behaviour.HidesPresetLimit ? 0 : behaviour.PresetSlots).ToString(CultureInfo.InvariantCulture)}</tt:MaximumNumberOfPresets>"
            + $"<tt:HomeSupported>{(behaviour.HomeClaimed ? "true" : "false")}</tt:HomeSupported></tptz:PTZNode>";
    }
}
