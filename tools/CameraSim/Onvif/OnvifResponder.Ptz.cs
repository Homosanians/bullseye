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

    /// <summary>One PTZ call. A camera with a <see cref="SimulatedPtz.MoveReplyDelay"/> takes a move at once and answers it late (only where the caller waits).</summary>
    private async Task<OnvifReply> HandlePtzAsync(string name, XElement call, bool wait, CancellationToken cancellation)
    {
        TimeSpan delay = PtzState!.Behaviour.MoveReplyDelay;
        if (wait && PtzState.Behaviour.MovesLandLate && name is "ContinuousMove" or "RelativeMove" or "AbsoluteMove" && delay > TimeSpan.Zero)
        {
            // Taken late: the move lands after the delay whether or not the caller still waits for it, and only then is it answered.
            Task<OnvifReply> landing = LandLateAsync(name, call, delay);
            OnvifReply landed = await landing.WaitAsync(cancellation).ConfigureAwait(false);
            Interlocked.Increment(ref _lateMovesAnswered);
            return landed;
        }

        OnvifReply reply = HandlePtz(name, call);
        if (wait && name == "RelativeMove" && PtzState.Behaviour.NeverAnswersRelativeMove)
        {
            Interlocked.Increment(ref _heldMoves);
            var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (PtzState.Behaviour.BlocksWhileMoveHeld)
            {
                Volatile.Write(ref _heldMove, held);
            }

            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellation).ConfigureAwait(false);
            }
            finally
            {
                if (PtzState.Behaviour.HeldMoveCloses > TimeSpan.Zero)
                {
                    await Task.Delay(PtzState.Behaviour.HeldMoveCloses, Clock, CancellationToken.None).ConfigureAwait(false);
                }

                // The caller closed the connection: the camera's service is free again.
                Interlocked.CompareExchange(ref _heldMove, null, held);
                held.TrySetResult();
            }
        }

        if (wait && name is "ContinuousMove" or "RelativeMove" or "AbsoluteMove" && delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, Clock, cancellation).ConfigureAwait(false);
            Interlocked.Increment(ref _lateMovesAnswered);
        }

        return reply;
    }

    private async Task<OnvifReply> LandLateAsync(string name, XElement call, TimeSpan delay)
    {
        await Task.Delay(delay, Clock).ConfigureAwait(false);
        OnvifReply reply = HandlePtz(name, call);
        Interlocked.Increment(ref _lateMovesLanded);
        return reply;
    }

    private int _lateMovesAnswered;

    private int _lateMovesLanded;

    private int _heldMoves;

    private TaskCompletionSource? _heldMove;

    /// <summary>Waits behind a held RelativeMove of a camera with <see cref="SimulatedPtz.BlocksWhileMoveHeld"/>, until its connection closes.</summary>
    private async Task BehindHeldMoveAsync(CancellationToken cancellation)
    {
        while (Volatile.Read(ref _heldMove) is { } held)
        {
            Interlocked.Increment(ref _callsBlocked);
            await held.Task.WaitAsync(cancellation).ConfigureAwait(false);
        }
    }

    private int _callsBlocked;

    /// <summary>How many calls had to wait behind a held RelativeMove. For a test.</summary>
    public int CallsBlocked => Volatile.Read(ref _callsBlocked);

    /// <summary>How many RelativeMoves a camera with <see cref="SimulatedPtz.NeverAnswersRelativeMove"/> has held without an answer. For a test.</summary>
    public int HeldMoves => Volatile.Read(ref _heldMoves);

    /// <summary>How many moves of a camera with <see cref="SimulatedPtz.MovesLandLate"/> have landed, whether or not their caller still waited. For a test.</summary>
    public int LateMovesLanded => Volatile.Read(ref _lateMovesLanded);

    /// <summary>How many moves of a camera with a <see cref="SimulatedPtz.MoveReplyDelay"/> it has answered (a caller that gave up is never answered). For a test.</summary>
    public int LateMovesAnswered => Volatile.Read(ref _lateMovesAnswered);

    /// <summary>True while the simulated head moves. For a test.</summary>
    public bool PtzMoving => PtzState?.Moving == true;

    /// <summary>Where the simulated head really points, whatever GetStatus says (<see cref="SimulatedPtz.FrozenPosition"/>); null without PTZ. For a test's picture.</summary>
    public SimulatedPosition? PtzHead => PtzState?.Position;

    /// <summary>
    /// The pan and tilt of a PanTilt element. One that names no space is read in the camera's default space, which on a camera with
    /// <see cref="SimulatedPtz.DefaultSpaceSwapsAxes"/> has them the other way round.
    /// </summary>
    private static (double Pan, double Tilt) PanTiltOf(XElement? parent, SimulatedPtz behaviour)
    {
        XElement? element = parent?.Elements().FirstOrDefault(item => item.Name.LocalName == "PanTilt");
        double x = Axis(parent, "PanTilt", "x");
        double y = Axis(parent, "PanTilt", "y");
        return behaviour.DefaultSpaceSwapsAxes && element is not null && element.Attribute("space") is null ? (y, x) : (x, y);
    }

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
                    if (behaviour.WholeSecondTimeoutsOnly && timeout.Ticks % TimeSpan.TicksPerSecond != 0)
                    {
                        return Fault("ter:InvalidArgVal", "The timeout must be whole seconds");
                    }

                    (double vx, double vy) = PanTiltOf(velocity, behaviour);
                    if ((behaviour.NoDiagonalMoves && vx != 0 && vy != 0) || behaviour.IgnoresContinuousMove)
                    {
                        return Ok("<tptz:ContinuousMoveResponse/>");
                    }

                    state.MoveContinuous(new SimulatedPosition(vx, vy, Axis(velocity, "Zoom", "x")), behaviour.IgnoresMoveTimeout ? TimeSpan.FromHours(1) : timeout);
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
                    (double pan, double tilt) = PanTiltOf(translation, behaviour);
                    double zoom = Axis(translation, "Zoom", "x");
                    if (fov)
                    {
                        if (!behaviour.FovTranslation)
                        {
                            return Fault("ter:InvalidArgVal", "The translation space is not supported");
                        }

                        // A share of the picture, the range being the whole of it (±100 on most cameras). At full zoom the picture spans an eighth of what it does wide.
                        double scale = 1 / (1 + (7 * state.Position.Zoom));
                        pan = pan / behaviour.FovRange * 0.5 * scale;
                        tilt = tilt / behaviour.FovRange * 0.3 * scale;
                        zoom = zoom / behaviour.FovRange;
                    }

                    if (!behaviour.IgnoresRelativeMove && !(fov && behaviour.IgnoresFovRelativeMove))
                    {
                        state.MoveBy(new SimulatedPosition(pan, tilt, zoom));
                    }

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
                    (double toPan, double toTilt) = PanTiltOf(position, behaviour);
                    state.MoveTo(new SimulatedPosition(
                        Has(position, "PanTilt") ? toPan : here.Pan,
                        Has(position, "PanTilt") ? toTilt : here.Tilt,
                        Has(position, "Zoom") ? Axis(position, "Zoom", "x") : here.Zoom));
                    return Ok("<tptz:AbsoluteMoveResponse/>");
                }

            case "GetStatus":
                {
                    SimulatedPosition reported = behaviour.FrozenPosition ? new SimulatedPosition(0.3, 0.1, 0) : state.Position;
                    string at = behaviour.ReportsPosition ? $"<tt:Position>{PositionXml(reported, behaviour.ReportsZoom)}</tt:Position>" : string.Empty;
                    string moving = state.Moving && !behaviour.FrozenPosition ? "MOVING" : "IDLE";
                    return Ok($"<tptz:GetStatusResponse><tptz:PTZStatus>{at}<tt:MoveStatus><tt:PanTilt>{moving}</tt:PanTilt><tt:Zoom>{moving}</tt:Zoom></tt:MoveStatus></tptz:PTZStatus></tptz:GetStatusResponse>");
                }

            case "GetPresets":
                return Ok("<tptz:GetPresetsResponse>"
                    + string.Concat(state.Presets().Select(preset =>
                        $"<tptz:Preset token=\"{Escape(preset.Token)}\"><tt:Name>{Escape(preset.Name)}</tt:Name>"
                        + (behaviour.ReportsPosition ? $"<tt:PTZPosition>{PositionXml(preset.Position, behaviour.ReportsZoom)}</tt:PTZPosition>" : string.Empty)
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

    private static string PositionXml(SimulatedPosition position, bool zoom = true) =>
        string.Create(CultureInfo.InvariantCulture, $"<tt:PanTilt x=\"{position.Pan:0.####}\" y=\"{position.Tilt:0.####}\"/>")
        + (zoom ? string.Create(CultureInfo.InvariantCulture, $"<tt:Zoom x=\"{position.Zoom:0.####}\"/>") : string.Empty);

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
                string fovMax = behaviour.FovRange.ToString(CultureInfo.InvariantCulture);
                spaces += Space("RelativePanTiltTranslationSpace", GenericPanTilt + "TranslationSpaceFov", "-" + fovMax, fovMax, twoAxes: true)
                    + Space("RelativeZoomTranslationSpace", GenericZoom + "TranslationSpaceFov", "-" + fovMax, fovMax, twoAxes: false);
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
