using System.Collections.Frozen;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

/// <summary>Where a camera points, in the camera's own units; a member it does not report is null.</summary>
public sealed record PtzPointModel(double? Pan, double? Tilt, double? Zoom);

/// <summary>
/// A continuous move: velocities in -1..1 (pan right, tilt up and zoom in are positive) and how long the camera keeps moving without the
/// next command, at most 1000 ms. The page resends while the control is held; all zeros is a stop. At most ten a second are sent on to the camera.
/// </summary>
public sealed record PtzMoveRequest(double Pan = 0, double Tilt = 0, double Zoom = 0, int TimeoutMs = 1000);

/// <summary>A continuous zoom: -1 (out) to 1 (in), zero stops it.</summary>
public sealed record PtzZoomRequest(double Velocity = 0, int TimeoutMs = 1000);

/// <summary>
/// A tap of a pad button: a direction for each axis, -1..1 (pan right, tilt up and zoom in are positive). The box sends a small relative move where the
/// camera has one and a continuous move for a quarter of a second otherwise. All zeros is refused.
/// </summary>
public sealed record PtzNudgeRequest(double Pan = 0, double Tilt = 0, double Zoom = 0);

/// <summary>
/// Click-to-center: the point of the picture to bring to its middle, x and y in 0..1 from the top left, and optionally a zoom step
/// (-1..1, out to in) as a share of the camera's relative zoom space.
/// </summary>
public sealed record PtzCenterRequest(double X, double Y, double? ZoomStep = null);

/// <summary>The name to give a preset.</summary>
public sealed record PtzNameRequest(string Name);

/// <summary>
/// A new preset: its name in Bullseye, and optionally the camera's slot (its preset token) to save it in. Without a slot the camera picks one. A slot
/// the camera already lists is refused (409 <c>ptz-slot-taken</c>); one the camera will not take is replaced by one it picks, and the note says so.
/// A slot is refused for a camera whose presets are positions Bullseye keeps.
/// </summary>
public sealed record PtzSaveRequest(string Name, string? Slot = null);

/// <summary>The self-test moves the camera and writes a test preset to it. It runs only with <paramref name="Consent"/> true.</summary>
public sealed record PtzSelfTestRequest(bool Consent = false);

/// <summary>
/// A calibration step: the axis to turn the camera on (<c>pan</c> or <c>tilt</c>), and how far, 0.1 to 1.5 of the usual step (default 1). <paramref name="Direction"/>:
/// optionally, the way to turn as the person sees it on the axis of the picture that feeds the camera's axis, <c>positive</c> (right or up) or <c>negative</c> (left or
/// down); without it the camera turns toward the end of its range with more room. <paramref name="Refused"/>: optionally, why the page's last measurement from the
/// picture was refused, which is only logged.
/// </summary>
public sealed record PtzCalibrationStepRequest(string? Axis, double? Scale = null, PtzCalibrationRefused? Refused = null, string? Direction = null);

/// <summary>
/// A calibration click: the axis stepped, and where the old middle of the picture is now, x and y in 0..1 from the top left (as a click to move).
/// <paramref name="Measured"/>: optionally, what the page measured from the picture to place it, which is only logged. <paramref name="AverageWith"/>: optionally, the
/// share the same axis measured turned the other way; the mean of the two is kept.
/// </summary>
public sealed record PtzCalibrationPointRequest(string? Axis, double X, double Y, PtzCalibrationMeasured? Measured = null, double? AverageWith = null);

/// <summary>The end of a calibration. The body is optional; <paramref name="Refused"/>: why the page's last measurement from the picture was refused, only logged.</summary>
public sealed record PtzCalibrationEndRequest(PtzCalibrationRefused? Refused = null);

/// <summary>
/// What the page measured from the picture for a calibration click, so that the box's log tells how a measurement went: how clearly the shift stood out
/// (<paramref name="Confidence"/>, 0 to 1000), the shift as a share of the picture (<paramref name="Dx"/> right, <paramref name="Dy"/> down, -1 to 1), and the
/// stage (1 the coarse turn, 2 the fine one). <paramref name="Dx"/> and <paramref name="Dy"/> are where the old middle went (the centre patch found again);
/// <paramref name="CoarseDx"/> and <paramref name="CoarseDy"/>, the whole picture's shift it was searched around. <paramref name="Direction"/>: the way the step
/// turned (<c>positive</c> or <c>negative</c>), for the fine stage that turns both ways.
/// </summary>
public sealed record PtzCalibrationMeasured(double Confidence, double Dx, double Dy, int Stage, double? CoarseDx = null, double? CoarseDy = null, string? Direction = null);

/// <summary>
/// Why the page refused a measurement from the picture: <paramref name="Reason"/>, one of <see cref="PtzApi.RefusalReasons"/> (never free text), the axis and the
/// stage, and what it measured when it got that far (<paramref name="Confidence"/>, <paramref name="Dx"/>, <paramref name="Dy"/>, as for
/// <see cref="PtzCalibrationMeasured"/>), and the way the step turned (<paramref name="Direction"/>).
/// </summary>
public sealed record PtzCalibrationRefused(string? Reason, string? Axis, int Stage, double? Confidence = null, double? Dx = null, double? Dy = null, string? Direction = null);

/// <summary>
/// What a calibration starts from: the shares the absolute move uses now, whether the camera's own setting gives each, and whether its axes are swapped (its pan
/// then moves the picture up and down, which a page needs to name the way a step turns).
/// </summary>
public sealed record PtzCalibrationStartModel(double PanShare, double TiltShare, bool PanCalibrated, bool TiltCalibrated, bool SwapAxes);

/// <summary>
/// A calibration step was sent and the camera settled: the way it turned as the person sees it (<c>positive</c>, right or up; <c>negative</c>, left or down), and the
/// share of the turn asked the camera made (1 the whole way; less when it was stopped short).
/// </summary>
public sealed record PtzCalibrationStepModel(string Axis, string Direction, double Reached);

/// <summary>The share a calibration click measured and kept as the camera's setting, and the share the click itself measured (they differ when averaged).</summary>
public sealed record PtzCalibrationPointModel(string Axis, double Share, double Measured);

/// <summary>
/// What an action came to. <paramref name="Ok"/>: the camera took it. <paramref name="Verified"/>: Bullseye then saw it happen (the position
/// read back, the list read back). <paramref name="Note"/> says what really happened whenever that is not just "done". <paramref name="Superseded"/>:
/// a newer move took the place of this one and this one was not sent.
/// </summary>
public sealed record PtzActionModel(bool Ok, bool Verified, string Note, PtzPresetModel? Preset, PtzPointModel? Position, bool Superseded, string? Method, bool? SeenTurning);

/// <summary>
/// A preset. <paramref name="Key"/> is <c>slot:&lt;token&gt;</c> for a slot of the camera and <c>pos:&lt;id&gt;</c> for a position Bullseye keeps.
/// <paramref name="Name"/> is Bullseye's; <paramref name="CameraName"/> is what the camera calls it when that differs.
/// <paramref name="Missing"/>: the camera no longer lists the slot.
/// </summary>
public sealed record PtzPresetModel(string Key, string Name, string Kind, string? Token, bool Missing, string? CameraName, PtzPointModel? Position, DateTimeOffset? LastSeen, bool IsHome);

/// <summary>The camera's presets as read from it now, and which were new to Bullseye or have vanished since the last read.</summary>
public sealed record PtzPresetsModel(IReadOnlyList<PtzPresetModel> Presets, IReadOnlyList<string> Imported, IReadOnlyList<string> Vanished);

/// <summary>Something that uses a preset: its <c>kind</c> (<c>home</c>, <c>return-home</c>; later patrols and rules) and a sentence about it.</summary>
public sealed record PtzUseModel(string Kind, string Description);

/// <summary>The answer to a delete: what was done, and what used the preset (listed when <c>force=true</c> let the delete go on).</summary>
public sealed record PtzDeletedModel(PtzActionModel Result, IReadOnlyList<PtzUseModel> Uses);

/// <summary>The answer to a rewrite: what was done, and what used the preset (listed when <c>force=true</c> let the rewrite go on).</summary>
public sealed record PtzRewrittenModel(PtzActionModel Result, IReadOnlyList<PtzUseModel> Uses);

/// <summary>
/// What the PTZ panel may offer. Only what passed the self-test is offered, apart from the read-only basics. <paramref name="CenterApproximate"/>: click to
/// move turns the camera by short timed turns, as its steps were seen not to turn it (2026-11-15). <paramref name="Follow"/>: the camera can follow (something
/// turns it); autotrack's settings decide the rest. <paramref name="FollowZoom"/>: a follow can zoom to keep the target's size (the camera zooms
/// continuously and says how far), so the Autotrack card offers <c>autotrack.zoom</c>.
/// </summary>
public sealed record PtzOfferModel(
    bool Move,
    bool Zoom,
    bool Center,
    bool Presets,
    bool SavePreset,
    string? SaveStorage,
    bool RemovePreset,
    bool GoHome,
    bool SetHome,
    string? HomeKind,
    bool SelfTest,
    bool Nudge,
    bool CenterApproximate,
    bool Follow,
    bool FollowZoom);

/// <summary>
/// What click to move's moves were seen to do (2026-11-15). <paramref name="Route"/>: how a click and an autotrack step turn the camera now, <c>steps</c>,
/// <c>pulses</c> (short timed turns, approximate) or <c>none</c>. <paramref name="Steps"/> and <paramref name="Pulses"/>: <c>unknown</c>, <c>works</c> or
/// <c>ignored</c>. <paramref name="SeenBy"/>: <c>position</c> or <c>picture</c>. <paramref name="LearnedFrom"/>: another camera of the same model this one
/// starts from. POST <c>ptz/steps/reset</c> clears it ("Try steps again").
/// </summary>
public sealed record PtzStepsModel(string Route, string Steps, string Pulses, string? SeenBy, DateTimeOffset? At, string? LearnedFrom);

/// <summary>
/// Home, as the page shows it. <paramref name="Supported"/>: going home works (the camera's own home, or a position Bullseye keeps).
/// <paramref name="Settable"/>: the current position can be made home; false for a camera whose home is fixed.
/// </summary>
public sealed record PtzHomeModel(bool Supported, bool Settable);

/// <summary>What the camera's PTZ node lists: a claim, not a test result.</summary>
public sealed record PtzNodeModel(bool ContinuousPanTilt, bool ContinuousZoom, bool RelativePanTilt, bool RelativeFov, bool RelativeZoom, bool Absolute, int MaxPresets, bool HomeClaimed);

/// <summary>
/// A camera's PTZ. <paramref name="HasPtz"/> false is "No PTZ". <paramref name="Tested"/> false: nobody has run the self-test, and only moves
/// and the camera's own presets are offered. <paramref name="Reasons"/> says why each thing that did not pass did not (keys such as <c>canSavePreset</c>).
/// <paramref name="LeftoverTestPreset"/> is the token of a test preset the camera would not remove.
/// <paramref name="CanMoveDiagonally"/> false: the camera moves on one axis at a time, and Bullseye moves it so (true for an untested camera).
/// <paramref name="MoveModes"/> are the move modes the camera supports: <c>fov</c>, <c>absolute</c>; <c>auto</c> is always there.
/// <paramref name="Masked"/>: the camera has a privacy mask, so it does not turn and no move, zoom or click to move is offered.
/// <paramref name="SwitchedOff"/>: the camera reports PTZ, but its <c>ptz.enabled</c> is off, so it counts as fixed and <paramref name="HasPtz"/> is false.
/// <paramref name="NoWayHome"/>: the camera was tested, can't say where it points and its own home did not pass, so Bullseye has no home for it and it never
/// follows; it goes home by itself, as set up in its own app. <paramref name="PositionUnknown"/>: Bullseye moved such a camera since it was last home, or it
/// was switched off away from home and not taken home; its zones are paused until a person says it is home (POST <c>ptz/home/confirm</c>) or, for a camera
/// with no way home, until it has been left alone for <c>ptz.return_home_after</c>, when Bullseye counts it home. <paramref name="ZonesResumeInMs"/>: then, how
/// long from this answer until that happens (a duration, so that the browser's clock does not matter); null when nothing counts it home by itself.
/// </summary>
public sealed record PtzCapabilitiesModel(
    bool HasPtz,
    bool Tested,
    DateTimeOffset? TestedAt,
    bool CanMove,
    bool CanReportPosition,
    bool CanAbsolute,
    bool CanSavePreset,
    bool CanRemovePreset,
    bool HomeWorks,
    bool CanMoveDiagonally,
    IReadOnlyDictionary<string, string> Reasons,
    string? LeftoverTestPreset,
    PtzOfferModel Offer,
    PtzNodeModel? Node,
    PtzHomeModel Home,
    IReadOnlyList<string> MoveModes,
    PtzResponseModel? Response = null,
    PtzStepsModel? Steps = null,
    bool MoveUnchecked = false,
    bool PositionUnknown = false,
    bool NoWayHome = false,
    bool SwitchedOff = false,
    bool Masked = false,
    long? ZonesResumeInMs = null,
    bool NotSeenToMove = false);

/// <summary>One speed of a camera's axis: the velocity sent (0..1 of its range) and the picture's speed it makes, in shares of the widest picture a second.</summary>
public sealed record PtzSpeedStepModel(double Velocity, double ImageSpeed);

/// <summary>
/// How the camera answers its commands, as the response measurement found: measured facts, shown read-only, never a setting. A figure is null where it
/// was not measured, and <paramref name="Missing"/> says why in plain words (keys <c>calibration</c>, <c>continuous</c>, <c>steps</c>, <c>putBack</c>,
/// <c>zoomCurve</c>). The speeds are worked out when read, with the view calibration in use then: a calibration made after the measurement applies without measuring again.
/// <paramref name="StepDelayMs"/>: from a step sent to the camera's first motion. <paramref name="StepTimeMs"/>: to the camera settled, the delay included.
/// <paramref name="ContinuousDelayMs"/>: from a continuous move sent to the first motion. The speeds are the camera's own axes, slowest first.
/// <paramref name="PanContinuous"/> and <paramref name="TiltContinuous"/>: continuous moves work on the axis with at least two distinct speeds, and the axis is
/// calibrated, so its speeds are listed. <paramref name="ZoomNarrowsUpTo"/>: how many times narrower the picture is fully zoomed in than at its widest, by the
/// camera's measured zoom curve; null where it was not measured (<c>missing.zoomCurve</c> says why, unless the camera has no zoom).
/// </summary>
public sealed record PtzResponseModel(
    DateTimeOffset MeasuredAt,
    int? StepDelayMs,
    int? StepTimeMs,
    int? ContinuousDelayMs,
    IReadOnlyList<PtzSpeedStepModel> PanSpeeds,
    IReadOnlyList<PtzSpeedStepModel> TiltSpeeds,
    bool PanContinuous,
    bool TiltContinuous,
    IReadOnlyDictionary<string, string> Missing,
    double? ZoomNarrowsUpTo = null);

/// <summary>The result of the self-test: the camera's capabilities now, and notes for the person (a test preset left behind, a camera that could not be put back).</summary>
public sealed record PtzSelfTestModel(PtzCapabilitiesModel Capabilities, IReadOnlyList<string> Notes);

/// <summary>
/// Moving a camera, its presets, its home and the PTZ self-test. Every route is under <c>devices/{id}/ptz/</c>, needs a
/// session, and is a camera action: <see cref="AccessAction.MovePtz"/> (the Ptz permission, on a camera in view) to read the PTZ and the
/// presets, move, and go to a preset or home; <see cref="AccessAction.ControlPtz"/> (admins, and editors with the camera in their edit scope)
/// to save, rename, rewrite and delete presets, set home and calibrate; <see cref="AccessAction.TestPtz"/> (admins) for the self-test. Every write goes through the PTZ lock (409 <c>ptz-busy</c>).
/// </summary>
public static class PtzApi
{
    public const int MaxBodyBytes = 1024;

    /// <summary>
    /// The reasons a page may give for a measurement from the picture it refused (<see cref="PtzCalibrationRefused"/>): a fixed list, so that nothing the page
    /// writes reaches the log but one of these.
    /// </summary>
    public static readonly FrozenSet<string> RefusalReasons = new[]
    {
        "low_confidence", "too_small", "too_large", "crosswise", "not_still", "unreadable", "refused_point", "patch_weak", "off_prior",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>The largest confidence a page sends (a shift with no runner-up at all is sent as this).</summary>
    public const double MaxMeasuredConfidence = 1000;

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("devices/{id}/ptz/capabilities", CapabilitiesAsync)
            .WithName("GetDevicePtzCapabilities").WithTags("PTZ")
            .RequireAccess(AccessAction.MovePtz)
            .Produces<PtzCapabilitiesModel>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Moving and going somewhere need the Ptz permission; changing the presets and home stays with editing the camera.
        Move(api.MapPost("devices/{id}/ptz/move", MoveAsync), "MoveDevicePtz").TakesJson<PtzMoveRequest>();
        Move(api.MapPost("devices/{id}/ptz/stop", StopAsync), "StopDevicePtz");
        Move(api.MapPost("devices/{id}/ptz/center", CenterAsync), "CenterDevicePtz").TakesJson<PtzCenterRequest>();
        Move(api.MapPost("devices/{id}/ptz/zoom", ZoomAsync), "ZoomDevicePtz").TakesJson<PtzZoomRequest>();
        Move(api.MapPost("devices/{id}/ptz/nudge", NudgeAsync), "NudgeDevicePtz").TakesJson<PtzNudgeRequest>();

        api.MapGet("devices/{id}/ptz/presets", PresetsAsync)
            .WithName("ListDevicePtzPresets").WithTags("PTZ")
            .RequireAccess(AccessAction.MovePtz)
            .Produces<PtzPresetsModel>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        Write(api.MapPost("devices/{id}/ptz/presets", SaveAsync), "SaveDevicePtzPreset").TakesJson<PtzSaveRequest>();

        api.MapPatch("devices/{id}/ptz/presets/{key}", RenameAsync)
            .WithName("RenameDevicePtzPreset").WithTags("PTZ")
            .RequireAccess(AccessAction.ControlPtz)
            .TakesJson<PtzNameRequest>()
            .Produces<PtzPresetsModel>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapDelete("devices/{id}/ptz/presets/{key}", DeleteAsync)
            .WithName("DeleteDevicePtzPreset").WithTags("PTZ")
            .RequireAccess(AccessAction.ControlPtz)
            .Produces<PtzDeletedModel>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Saves this view over a preset, keeping its key and name. In use: 409 ptz-preset-in-use with its uses, as a delete.
        Write<PtzRewrittenModel>(api.MapPost("devices/{id}/ptz/presets/{key}/rewrite", RewriteAsync), "RewriteDevicePtzPreset");
        Move(api.MapPost("devices/{id}/ptz/presets/{key}/go", GoToPresetAsync), "GoToDevicePtzPreset");
        Move(api.MapPost("devices/{id}/ptz/home/go", GoHomeAsync), "GoDevicePtzHome");
        Write(api.MapPost("devices/{id}/ptz/home/set", SetHomeAsync), "SetDevicePtzHome");

        // Live's "It's home, resume zones": a camera whose position is unknown is counted home again on a person's word. Nothing goes to the camera.
        Move(api.MapPost("devices/{id}/ptz/home/confirm", ConfirmHomeAsync), "ConfirmDevicePtzHome");

        // The view calibration: the shares of the absolute ranges the widest picture spans, for the absolute move mode.
        Write<PtzCalibrationStartModel>(api.MapPost("devices/{id}/ptz/calibration/start", StartCalibrationAsync), "StartDevicePtzCalibration");
        Write<PtzCalibrationStepModel>(api.MapPost("devices/{id}/ptz/calibration/step", StepCalibrationAsync), "StepDevicePtzCalibration").TakesJson<PtzCalibrationStepRequest>();
        Write<PtzCalibrationPointModel>(api.MapPost("devices/{id}/ptz/calibration/point", PointCalibrationAsync), "PointDevicePtzCalibration").TakesJson<PtzCalibrationPointRequest>();
        Write(api.MapPost("devices/{id}/ptz/calibration/end", EndCalibrationAsync), "EndDevicePtzCalibration", StatusCodes.Status204NoContent).TakesOptionalJson<PtzCalibrationEndRequest>();

        api.MapPost("devices/{id}/ptz/self-test", SelfTestAsync)
            .WithName("TestDevicePtz").WithTags("PTZ")
            .RequireAccess(AccessAction.TestPtz)
            .TakesJson<PtzSelfTestRequest>()
            .Produces<PtzSelfTestModel>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // The response measurement: moves the camera for about twenty seconds and keeps what it measured with its capabilities. A press of any control ends it.
        Write<PtzResponseModel>(api.MapPost("devices/{id}/ptz/response/measure", MeasureResponseAsync), "MeasureDevicePtzResponse");

        // "Try steps again" (2026-11-15): forgets what click to move's moves were seen to do, so the next click tries the camera's own steps. Nothing moves.
        Write<PtzCapabilitiesModel>(api.MapPost("devices/{id}/ptz/steps/reset", ResetStepsAsync), "ResetDevicePtzSteps");
    }

    /// <summary>The PTZ client header as the API document shows it.</summary>
    internal static readonly OptionalHeaderMetadata ClientHeaderDoc = new(
        ClientHeader,
        "The browser tab the command comes from: up to 64 letters, digits and dashes, made once per tab (\"ptz-test\" is reserved). Every control of one tab is one holder of the camera's PTZ lease.");

    /// <summary>What every PTZ write says in the API document.</summary>
    private const string WriteContract =
        "A PTZ command through the camera's lease. The holder is the signed-in person and the tab named in X-Bullseye-Ptz-Client; a manual lease lasts 15 s without a command. "
        + "409 ptz-busy: someone of equal or higher priority holds the camera, or an action that must not be cut short runs; heldBy is person, rule, autotrack (a follow), test (a PTZ self-test), action (another action of the box) or system, sameUser is true for the same person, retryAfterSeconds the longest to wait. "
        + "A command that a stop or a newer command of the same person took over answers 200 with superseded true; one that ran past its own limit is 504 camera-unreachable. "
        + "503 ptz-unavailable: the camera's PTZ loop is being made again.";

    /// <summary>A PTZ write that only moves the camera (<see cref="AccessAction.MovePtz"/>).</summary>
    private static RouteHandlerBuilder Move(RouteHandlerBuilder route, string name) => Write(route, name, AccessAction.MovePtz, success => success.Produces<PtzActionModel>());

    /// <summary>A PTZ write that changes the camera's setup (<see cref="AccessAction.ControlPtz"/>).</summary>
    private static RouteHandlerBuilder Write(RouteHandlerBuilder route, string name) => Write(route, name, AccessAction.ControlPtz, success => success.Produces<PtzActionModel>());

    /// <summary>A PTZ write whose answer is a <typeparamref name="TResponse"/>, not an action's.</summary>
    private static RouteHandlerBuilder Write<TResponse>(RouteHandlerBuilder route, string name) => Write(route, name, AccessAction.ControlPtz, success => success.Produces<TResponse>());

    /// <summary>A PTZ write that answers <paramref name="status"/> with no body.</summary>
    private static RouteHandlerBuilder Write(RouteHandlerBuilder route, string name, int status) => Write(route, name, AccessAction.ControlPtz, success => success.Produces(status));

    private static RouteHandlerBuilder Write(RouteHandlerBuilder route, string name, AccessAction action, Func<RouteHandlerBuilder, RouteHandlerBuilder> success) => success(route
        .WithMetadata(ClientHeaderDoc)
        .WithDescription(WriteContract)
        .ProducesProblem(StatusCodes.Status504GatewayTimeout)
        .WithName(name).WithTags("PTZ")
        .RequireAccess(action))
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

    /// <summary>The header that names the browser tab a PTZ command comes from: up to 64 letters, digits and dashes, made up by the page once per tab.</summary>
    public const string ClientHeader = "X-Bullseye-Ptz-Client";

    /// <summary>
    /// The person and the tab: every control of one tab is one holder. A command without the header (another client, an older page) is the person's
    /// own holder without a tab. The header is no secret and grants nothing: the session decides who may move the camera.
    /// </summary>
    internal static PtzHolder Holder(HttpContext context)
    {
        string? client = context.Request.Headers[ClientHeader].ToString();
        // The self-test's own client is reserved: a tab that named it would be the person's test holder.
        bool valid = client is { Length: > 0 and <= 64 } && client.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') && !string.Equals(client, PtzHolder.TestClient, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(client, PtzService.ResponseClient, StringComparison.OrdinalIgnoreCase);
        return PtzHolder.Session(context.SignedInUser()!.Id, valid ? client : null);
    }

    private static string UserName(HttpContext context) => context.SignedInUser()?.Name ?? "-";

    /// <summary>
    /// A route whose answer is not an action's: every failure is a problem. A script of it that a stop or a newer action took over is the 409
    /// <c>ptz-stopped</c>; one that ran past its own limit is the timeout problem.
    /// </summary>
    private static async Task<IResult> Run(Func<Task<IResult>> action)
    {
        try
        {
            return await PtzService.TranslateScriptsAsync(action).ConfigureAwait(false);
        }
        catch (PtzProblemException failure)
        {
            return Problem(failure);
        }
        catch (PtzActorDeadException)
        {
            return ActorRestarting();
        }
    }

    /// <summary>
    /// A route whose answer is a <see cref="PtzActionModel"/> (a move, a step, a centring, a preset travel, home, a save). A command a stop or a newer
    /// action of the same person took over is no failure (this was a 500 with a trace id): it answers 200 with <c>superseded</c>.
    /// </summary>
    private static async Task<IResult> RunAction(Func<Task<IResult>> action)
    {
        try
        {
            return await PtzService.TranslateScriptsAsync(action).ConfigureAwait(false);
        }
        catch (PtzSupersededException superseded)
        {
            return Results.Ok(new PtzActionModel(false, false, superseded.Title, null, null, true, null, null));
        }
        catch (PtzProblemException failure)
        {
            return Problem(failure);
        }
        catch (PtzActorDeadException)
        {
            return ActorRestarting();
        }
    }

    private static IResult Problem(PtzProblemException failure) =>
        Problems.Of(failure.Status, failure.Type, failure.Title, failure.Detail, errors: failure.Errors, extensions: failure.Extensions);

    /// <summary>The camera's PTZ loop ended and could not be made again at once: 503 <c>ptz-unavailable</c>.</summary>
    private static IResult ActorRestarting() =>
        Problems.Of(StatusCodes.Status503ServiceUnavailable, Problems.PtzUnavailable, "PTZ is restarting for this camera", "Try again in a moment.");

    private static void Audit(HttpContext context, string action, string id, string outcome)
    {
        ILogger logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.ApiCategory);
        string user = UserName(context);
        ControlLog.PtzAction(logger, action, id, user, outcome);

        // The audit log has no name of its own for PTZ: it is a change to the device. Never a preset's name or a position.
        string camera = context.RequestServices.GetService<CameraStore>()?.Find(id)?.Name ?? id;
        string what = action switch
        {
            "center" => $"centred the view of {camera}",
            "save-preset" => $"saved a PTZ preset on {camera}",
            "rename-preset" => $"renamed a PTZ preset on {camera}",
            "delete-preset" => $"deleted a PTZ preset on {camera}",
            "rewrite-preset" => $"rewrote a PTZ preset on {camera}",
            "go-to-preset" => $"moved {camera} to a PTZ preset",
            "go-home" => $"moved {camera} to its home position",
            "set-home" => $"set the home position of {camera}",
            "confirm-home" => $"said {camera} is at its home position",
            "measure-response" => $"measured the PTZ response of {camera}",
            "reset-steps" => $"had {camera} try its own steps for click to move again",
            _ => $"tested PTZ on {camera}",
        };
        context.Record(context.Audit(AuditActions.DeviceChanged, $"{user} {what}.", CameraIds.IsCanonical(id) ? id : null, outcome == "not done" ? "refused" : "done"));
    }

    private static string Outcome(PtzActionResult result) => result.Ok ? result.Verified ? "done and seen" : "done, not seen" : "not done";

    private static Task<IResult> CapabilitiesAsync(string id, HttpContext context, PtzService service) => Run(async () =>
        Results.Ok(Model(await service.CapabilitiesAsync(id, context.RequestAborted).ConfigureAwait(false))));

    private static async Task<IResult> MoveAsync(string id, HttpContext context, PtzService service)
    {
        JsonBody.Read<PtzMoveRequest> body = await JsonBody.ReadAsync<PtzMoveRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        PtzMoveRequest request = body.Value!;
        var errors = new List<FieldError>();
        Velocity(errors, "pan", request.Pan);
        Velocity(errors, "tilt", request.Tilt);
        Velocity(errors, "zoom", request.Zoom);
        Timeout(errors, request.TimeoutMs);
        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        return await RunAction(async () =>
        {
            PtzActionResult result = request.Pan == 0 && request.Tilt == 0 && request.Zoom == 0
                ? await service.StopAsync(id, Holder(context), context.RequestAborted).ConfigureAwait(false)
                : await service.MoveAsync(id, Holder(context), request.Pan, request.Tilt, request.Zoom, TimeSpan.FromMilliseconds(request.TimeoutMs), context.RequestAborted).ConfigureAwait(false);
            return Respond(context, result);
        }).ConfigureAwait(false);
    }

    /// <summary>A stop; <c>letGo=true</c> is a person letting go of a control (a tap then moves at least 400 ms), anything else stops at once.</summary>
    private static Task<IResult> StopAsync(string id, bool? letGo, HttpContext context, PtzService service) => RunAction(async () =>
        Respond(context, await service.StopAsync(id, Holder(context), letGo == true, context.RequestAborted).ConfigureAwait(false)));

    private static async Task<IResult> NudgeAsync(string id, HttpContext context, PtzService service)
    {
        JsonBody.Read<PtzNudgeRequest> body = await JsonBody.ReadAsync<PtzNudgeRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        PtzNudgeRequest request = body.Value!;
        var errors = new List<FieldError>();
        Velocity(errors, "pan", request.Pan);
        Velocity(errors, "tilt", request.Tilt);
        Velocity(errors, "zoom", request.Zoom);
        if (errors.Count == 0 && request.Pan == 0 && request.Tilt == 0 && request.Zoom == 0)
        {
            errors.Add(new FieldError("pan", "A nudge goes somewhere: give a direction for pan, tilt or zoom."));
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        return await RunAction(async () => Respond(context, await service.NudgeAsync(id, Holder(context), request.Pan, request.Tilt, request.Zoom, context.RequestAborted).ConfigureAwait(false))).ConfigureAwait(false);
    }

    /// <summary>
    /// The answer to a move, a stop or a nudge, with where its time went in <c>Server-Timing</c> (milliseconds): <c>prepare</c> (the lease and the camera's session),
    /// <c>queue</c> (the wait in the camera's queue) and <c>send</c> (the round trip to the camera). The browser's tools show it; nothing else uses it.
    /// </summary>
    private static IResult Respond(HttpContext context, PtzActionResult result)
    {
        if (result.Timing is { } timing)
        {
            context.Response.Headers["Server-Timing"] = ServerTiming(timing);
        }

        return Results.Ok(Model(result));
    }

    /// <summary>The <c>Server-Timing</c> header value of a move's timing.</summary>
    public static string ServerTiming(PtzTiming timing)
    {
        ArgumentNullException.ThrowIfNull(timing);
        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"prepare;dur={timing.Prepare.TotalMilliseconds:0.0}, queue;dur={timing.Queue.TotalMilliseconds:0.0}, send;dur={timing.Send.TotalMilliseconds:0.0}");
    }

    private static async Task<IResult> ZoomAsync(string id, HttpContext context, PtzService service)
    {
        JsonBody.Read<PtzZoomRequest> body = await JsonBody.ReadAsync<PtzZoomRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        var errors = new List<FieldError>();
        Velocity(errors, "velocity", body.Value!.Velocity);
        Timeout(errors, body.Value.TimeoutMs);
        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        return await RunAction(async () => Results.Ok(Model(await service.ZoomAsync(id, Holder(context), body.Value.Velocity, TimeSpan.FromMilliseconds(body.Value.TimeoutMs), context.RequestAborted).ConfigureAwait(false)))).ConfigureAwait(false);
    }

    private static async Task<IResult> CenterAsync(string id, HttpContext context, PtzService service)
    {
        JsonBody.Read<PtzCenterRequest> body = await JsonBody.ReadAsync<PtzCenterRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        PtzCenterRequest request = body.Value!;
        var errors = new List<FieldError>();
        if (!double.IsFinite(request.X) || request.X is < 0 or > 1)
        {
            errors.Add(new FieldError("x", "x is a point of the picture, 0 to 1 from the left."));
        }

        if (!double.IsFinite(request.Y) || request.Y is < 0 or > 1)
        {
            errors.Add(new FieldError("y", "y is a point of the picture, 0 to 1 from the top."));
        }

        if (request.ZoomStep is { } step && (!double.IsFinite(step) || step is < -1 or > 1))
        {
            errors.Add(new FieldError("zoomStep", "The zoom step is -1 to 1."));
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        return await RunAction(async () =>
        {
            PtzActionResult result = await service.CenterAsync(id, Holder(context), request.X, request.Y, request.ZoomStep, context.RequestAborted).ConfigureAwait(false);
            Audit(context, "center", id, Outcome(result));
            return Results.Ok(Model(result));
        }).ConfigureAwait(false);
    }

    private static Task<IResult> PresetsAsync(string id, HttpContext context, PtzService service) => Run(async () =>
    {
        PtzPresetList list = await service.PresetsAsync(id, context.RequestAborted).ConfigureAwait(false);
        return Results.Ok(Model(list));
    });

    private static async Task<IResult> SaveAsync(string id, HttpContext context, PtzService service)
    {
        JsonBody.Read<PtzSaveRequest> body = await JsonBody.ReadAsync<PtzSaveRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        return await RunAction(async () =>
        {
            PtzActionResult result = await service.SavePresetAsync(id, Holder(context), body.Value!.Name, body.Value.Slot, context.RequestAborted).ConfigureAwait(false);
            Audit(context, "save-preset", id, Outcome(result));
            return Results.Ok(Model(result));
        }).ConfigureAwait(false);
    }

    private static async Task<IResult> RenameAsync(string id, string key, HttpContext context, PtzService service)
    {
        JsonBody.Read<PtzNameRequest> body = await JsonBody.ReadAsync<PtzNameRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        return await Run(async () =>
        {
            if (!service.RenamePreset(id, key, body.Value!.Name))
            {
                throw PtzProblemException.Missing("The preset");
            }

            Audit(context, "rename-preset", id, "done in Bullseye only");
            return Results.Ok(Model(await service.PresetsAsync(id, context.RequestAborted).ConfigureAwait(false)));
        }).ConfigureAwait(false);
    }

    private static Task<IResult> DeleteAsync(string id, string key, bool? force, HttpContext context, PtzService service) => Run(async () =>
    {
        PtzDeleteResult result = await service.DeletePresetAsync(id, Holder(context), key, force == true, context.RequestAborted).ConfigureAwait(false);
        if (result.Done is null)
        {
            return Problems.Of(
                StatusCodes.Status409Conflict,
                Problems.PtzPresetInUse,
                "Something uses this preset",
                "Delete it anyway only if you mean to; the things listed will then have nowhere to go.",
                extensions: new Dictionary<string, object?> { ["uses"] = result.Uses.Select(use => new PtzUseModel(use.Kind, use.Description)).ToList() });
        }

        Audit(context, "delete-preset", id, Outcome(result.Done));
        return Results.Ok(new PtzDeletedModel(Model(result.Done), [.. result.Uses.Select(use => new PtzUseModel(use.Kind, use.Description))]));
    });

    private static Task<IResult> RewriteAsync(string id, string key, bool? force, HttpContext context, PtzService service) => Run(async () =>
    {
        PtzDeleteResult result = await service.RewritePresetAsync(id, Holder(context), key, force == true, context.RequestAborted).ConfigureAwait(false);
        if (result.Done is null)
        {
            return Problems.Of(
                StatusCodes.Status409Conflict,
                Problems.PtzPresetInUse,
                "Something uses this preset",
                "Save over it anyway only if you mean to; the things listed will then go to this view.",
                extensions: new Dictionary<string, object?> { ["uses"] = result.Uses.Select(use => new PtzUseModel(use.Kind, use.Description)).ToList() });
        }

        Audit(context, "rewrite-preset", id, Outcome(result.Done));
        return Results.Ok(new PtzRewrittenModel(Model(result.Done), [.. result.Uses.Select(use => new PtzUseModel(use.Kind, use.Description))]));
    });

    private static Task<IResult> GoToPresetAsync(string id, string key, HttpContext context, PtzService service) => RunAction(async () =>
    {
        PtzActionResult result = await service.GoToPresetAsync(id, Holder(context), key, context.RequestAborted).ConfigureAwait(false);
        Audit(context, "go-to-preset", id, Outcome(result));
        return Results.Ok(Model(result));
    });

    private static Task<IResult> GoHomeAsync(string id, HttpContext context, PtzService service) => RunAction(async () =>
    {
        PtzActionResult result = await service.GoHomeAsync(id, Holder(context), PtzLeases.ManualPriority, context.RequestAborted).ConfigureAwait(false);
        Audit(context, "go-home", id, Outcome(result));
        return Results.Ok(Model(result));
    });

    private static Task<IResult> ConfirmHomeAsync(string id, HttpContext context, PtzService service) => RunAction(() =>
    {
        PtzActionResult result = service.ConfirmHome(id);
        Audit(context, "confirm-home", id, Outcome(result));
        return Task.FromResult(Results.Ok(Model(result)));
    });

    private static Task<IResult> SetHomeAsync(string id, bool? force, HttpContext context, PtzService service) => RunAction(async () =>
    {
        PtzActionResult result = await service.SetHomeAsync(id, Holder(context), force == true, context.RequestAborted).ConfigureAwait(false);
        Audit(context, "set-home", id, Outcome(result));
        return Results.Ok(Model(result));
    });

    private static Task<IResult> StartCalibrationAsync(string id, HttpContext context, PtzService service) => Run(async () =>
    {
        PtzCalibrationStart start = await service.StartCalibrationAsync(id, Holder(context), context.RequestAborted).ConfigureAwait(false);
        return Results.Ok(new PtzCalibrationStartModel(start.PanShare, start.TiltShare, start.PanCalibrated, start.TiltCalibrated, start.SwapAxes));
    });

    private static async Task<IResult> StepCalibrationAsync(string id, HttpContext context, PtzService service)
    {
        JsonBody.Read<PtzCalibrationStepRequest> body = await JsonBody.ReadAsync<PtzCalibrationStepRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        PtzCalibrationStepRequest request = body.Value!;
        var errors = new List<FieldError>();
        PtzCalibrationAxis? axis = CalibrationAxis(errors, request.Axis);
        double scale = request.Scale ?? 1;
        if (!double.IsFinite(scale) || scale < PtzGeometry.MinCalibrationScale || scale > PtzGeometry.MaxCalibrationScale)
        {
            errors.Add(new FieldError("scale", "The scale of a calibration step is 0.1 to 1.5."));
        }

        PtzCalibrationDirection? direction = CalibrationDirection(errors, "direction", request.Direction);
        CheckRefused(errors, request.Refused);
        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        if (request.Refused is { } refused)
        {
            LogRefused(context, id, refused);
        }

        return await Run(async () =>
        {
            PtzCalibrationStepResult step = await service.StepCalibrationAsync(id, Holder(context), axis!.Value, scale, direction, context.RequestAborted).ConfigureAwait(false);
            return Results.Ok(new PtzCalibrationStepModel(request.Axis!, DirectionName(step.Direction), step.Reached));
        }).ConfigureAwait(false);
    }

    private static async Task<IResult> PointCalibrationAsync(string id, HttpContext context, PtzService service)
    {
        JsonBody.Read<PtzCalibrationPointRequest> body = await JsonBody.ReadAsync<PtzCalibrationPointRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        PtzCalibrationPointRequest request = body.Value!;
        var errors = new List<FieldError>();
        PtzCalibrationAxis? axis = CalibrationAxis(errors, request.Axis);
        if (!double.IsFinite(request.X) || request.X is < 0 or > 1)
        {
            errors.Add(new FieldError("x", "x is a point of the picture, 0 to 1 from the left."));
        }

        if (!double.IsFinite(request.Y) || request.Y is < 0 or > 1)
        {
            errors.Add(new FieldError("y", "y is a point of the picture, 0 to 1 from the top."));
        }

        if (request.Measured is { } measured)
        {
            CheckMeasurement(errors, "measured", measured.Confidence, measured.Dx, measured.Dy, measured.Stage);
            CheckShift(errors, "measured.coarseDx", measured.CoarseDx);
            CheckShift(errors, "measured.coarseDy", measured.CoarseDy);
            CalibrationDirection(errors, "measured.direction", measured.Direction);
        }

        // Written so that NaN, which fails every comparison, is refused too.
        if (request.AverageWith is { } other && !(other >= SettingLimits.MinPtzViewShare && other <= SettingLimits.MaxPtzViewShare))
        {
            errors.Add(new FieldError("averageWith", $"The share to average with is {SettingLimits.MinPtzViewShare} to {SettingLimits.MaxPtzViewShare}."));
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        if (request.Measured is { } logged)
        {
            ILogger logger = ApiLogger(context);
            ControlLog.PtzCalibrationMeasuredFromPicture(
                logger, id, request.Axis!, logged.Stage, logged.Direction ?? "unknown", logged.Dx, logged.Dy, logged.CoarseDx, logged.CoarseDy, logged.Confidence);
        }

        return await Run(async () =>
        {
            // Kept through the settings store, which validates it; the audit is the API's, as for any change of a camera's settings, and is written as soon as the
            // share is kept, before the camera is moved back. The path, never a camera's words.
            void Audited(string path)
            {
                string camera = context.RequestServices.GetService<CameraStore>()?.Find(id)?.Name ?? id;
                context.Record(AuditActions.SettingsChanged, $"{UserName(context)} calibrated the PTZ view of {camera}: {path}.", CameraIds.IsCanonical(id) ? id : null);
            }

            PtzCalibrationPointResult point = await service
                .PointCalibrationAsync(id, Holder(context), axis!.Value, request.X, request.Y, request.AverageWith, Audited, context.RequestAborted)
                .ConfigureAwait(false);
            return Results.Ok(new PtzCalibrationPointModel(request.Axis!, point.Share, point.Measured));
        }).ConfigureAwait(false);
    }

    private static async Task<IResult> EndCalibrationAsync(string id, HttpContext context, PtzService service)
    {
        // The body is optional and only logged: whatever is wrong with it, or a page that closes while it is read, the camera still goes back.
        if (JsonBody.HasBody(context.Request))
        {
            try
            {
                JsonBody.Read<PtzCalibrationEndRequest> body = await JsonBody.ReadAsync<PtzCalibrationEndRequest>(context, MaxBodyBytes).ConfigureAwait(false);
                var errors = new List<FieldError>();
                CheckRefused(errors, body.Value?.Refused);
                if (errors.Count == 0 && body.Value?.Refused is { } refused)
                {
                    LogRefused(context, id, refused);
                }
            }
            catch (Exception failure) when (failure is OperationCanceledException or IOException)
            {
                // Read no further: the end goes on without it.
            }
        }

        return await Run(async () =>
        {
            // Not the request's token: a page that closes must not cut short the move back.
            await service.EndCalibrationAsync(id, Holder(context)).ConfigureAwait(false);
            return Results.NoContent();
        }).ConfigureAwait(false);
    }

    private static ILogger ApiLogger(HttpContext context) => context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.ApiCategory);

    private static void LogRefused(HttpContext context, string id, PtzCalibrationRefused refused)
    {
        ILogger logger = ApiLogger(context);
        ControlLog.PtzCalibrationRefusedFromPicture(logger, id, refused.Axis!, refused.Stage, refused.Direction ?? "unknown", refused.Reason!, refused.Dx, refused.Dy, refused.Confidence);
    }

    /// <summary>Checks a refusal a page sent: a reason from <see cref="RefusalReasons"/>, an axis, and numbers in their ranges. Nothing to check when there is none.</summary>
    private static void CheckRefused(List<FieldError> errors, PtzCalibrationRefused? refused)
    {
        if (refused is null)
        {
            return;
        }

        if (refused.Reason is null || !RefusalReasons.Contains(refused.Reason))
        {
            errors.Add(new FieldError("refused.reason", "The reason is one of: " + string.Join(", ", RefusalReasons.Order(StringComparer.Ordinal)) + "."));
        }

        if (refused.Axis is not ("pan" or "tilt"))
        {
            errors.Add(new FieldError("refused.axis", "The axis is pan or tilt."));
        }

        CheckMeasurement(errors, "refused", refused.Confidence, refused.Dx, refused.Dy, refused.Stage);
        CalibrationDirection(errors, "refused.direction", refused.Direction);
    }

    /// <summary>The way a calibration step turns, when one is given: <c>positive</c> or <c>negative</c>. Null when none is (or it is wrong, with the error added).</summary>
    private static PtzCalibrationDirection? CalibrationDirection(List<FieldError> errors, string path, string? direction)
    {
        switch (direction)
        {
            case null:
                return null;
            case "positive":
                return PtzCalibrationDirection.Positive;
            case "negative":
                return PtzCalibrationDirection.Negative;
            default:
                errors.Add(new FieldError(path, "The direction is positive or negative."));
                return null;
        }
    }

    private static string DirectionName(PtzCalibrationDirection direction) => direction == PtzCalibrationDirection.Positive ? "positive" : "negative";

    /// <summary>Checks what a page measured from the picture: a confidence of 0 to <see cref="MaxMeasuredConfidence"/>, shifts of -1 to 1, stage 1 or 2.</summary>
    private static void CheckMeasurement(List<FieldError> errors, string at, double? confidence, double? dx, double? dy, int stage)
    {
        // Written so that NaN, which fails every comparison, is refused too.
        if (confidence is { } value && !(value >= 0 && value <= MaxMeasuredConfidence))
        {
            errors.Add(new FieldError(at + ".confidence", "The confidence is 0 to 1000."));
        }

        CheckShift(errors, at + ".dx", dx);
        CheckShift(errors, at + ".dy", dy);
        if (stage is not (1 or 2))
        {
            errors.Add(new FieldError(at + ".stage", "The stage is 1 or 2."));
        }
    }

    private static void CheckShift(List<FieldError> errors, string path, double? shift)
    {
        if (shift is { } value && !(value >= -1 && value <= 1))
        {
            errors.Add(new FieldError(path, "A shift is -1 to 1 of the picture."));
        }
    }

    /// <summary>The axis of a calibration request: <c>pan</c> or <c>tilt</c>.</summary>
    private static PtzCalibrationAxis? CalibrationAxis(List<FieldError> errors, string? axis)
    {
        switch (axis)
        {
            case "pan":
                return PtzCalibrationAxis.Pan;
            case "tilt":
                return PtzCalibrationAxis.Tilt;
            default:
                errors.Add(new FieldError("axis", "The axis is pan or tilt."));
                return null;
        }
    }

    private static async Task<IResult> SelfTestAsync(string id, HttpContext context, PtzService service)
    {
        JsonBody.Read<PtzSelfTestRequest> body = await JsonBody.ReadAsync<PtzSelfTestRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        // Before anything is asked of the camera: the test moves it and writes a preset to it.
        if (!body.Value!.Consent)
        {
            return Problems.Invalid(new FieldError("consent", "The test moves the camera and saves a test preset on it. Say that this is all right with consent: true."));
        }

        return await Run(async () =>
        {
            PtzSelfTestReport report = await service.SelfTestAsync(id, context.SignedInUser()!.Id, context.RequestAborted).ConfigureAwait(false);
            Audit(context, "self-test", id, "done");
            return Results.Ok(new PtzSelfTestModel(Model(report.Capabilities), report.Notes));
        }).ConfigureAwait(false);
    }

    private static Task<IResult> ResetStepsAsync(string id, HttpContext context, PtzService service) => Run(async () =>
    {
        PtzCapabilitiesView view = await service.ResetStepsAsync(id, context.RequestAborted).ConfigureAwait(false);
        Audit(context, "reset-steps", id, "done");
        return Results.Ok(Model(view));
    });

    private static Task<IResult> MeasureResponseAsync(string id, HttpContext context, PtzService service) => Run(async () =>
    {
        PtzResponseReading reading = await service.MeasureResponseAsync(id, context.SignedInUser()!.Id, context.RequestAborted).ConfigureAwait(false);
        Audit(context, "measure-response", id, "done");
        return Results.Ok(Model(reading.Response, reading.Speeds));
    });

    private static void Velocity(List<FieldError> errors, string path, double value)
    {
        if (!double.IsFinite(value) || value is < -1 or > 1)
        {
            errors.Add(new FieldError(path, "A velocity is -1 to 1."));
        }
    }

    private static void Timeout(List<FieldError> errors, int milliseconds)
    {
        if (milliseconds is < 1 or > 1000)
        {
            errors.Add(new FieldError("timeoutMs", "The timeout is 1 to 1000 milliseconds; the page resends while the control is held."));
        }
    }

    private static PtzPointModel? Model(PtzPoint? point) => point is { } value ? new PtzPointModel(value.Pan, value.Tilt, value.Zoom) : null;

    private static PtzPresetModel Model(PtzPresetView preset) => new(preset.Key, preset.Name, preset.Kind, preset.Token, preset.Missing, preset.CameraName, Model(preset.Position), preset.LastSeen, preset.IsHome);

    private static PtzActionModel Model(PtzActionResult result) =>
        new(result.Ok, result.Verified, result.Note, result.Preset is { } preset ? Model(preset) : null, Model(result.Position), result.Superseded, result.Method, result.SeenTurning);

    private static PtzPresetsModel Model(PtzPresetList list) => new([.. list.Presets.Select(Model)], list.Imported, list.Vanished);

    private static PtzCapabilitiesModel Model(PtzCapabilitiesView view)
    {
        PtzCapabilities caps = view.Capabilities;
        PtzNodeFacts? node = caps.Node;
        PtzOffer offer = view.Offer;
        return new PtzCapabilitiesModel(
            view.HasPtz,
            view.Tested,
            caps.TestedAt,
            caps.CanMove,
            caps.CanReportPosition,
            caps.CanAbsolute,
            caps.CanSavePreset,
            caps.CanRemovePreset,
            caps.HomeWorks,
            caps.CanMoveDiagonally,
            caps.Reasons,
            caps.LeftoverTestPreset,
            new PtzOfferModel(offer.Move, offer.Zoom, offer.Center, offer.Presets, offer.SavePreset, offer.SaveStorage, offer.RemovePreset, offer.GoHome, offer.SetHome, offer.HomeKind, offer.SelfTest, offer.Nudge, offer.CenterApproximate, offer.Follow, offer.FollowZoom),
            node is null ? null : new PtzNodeModel(node.ContinuousPanTilt, node.ContinuousZoom, node.RelativePanTilt, node.RelativeFov, node.RelativeZoom, node.Absolute, node.MaxPresets, node.HomeClaimed),
            new PtzHomeModel(offer.GoHome, offer.SetHome),
            node is null ? [] : new PtzStepSpaces(node.RelativeFov, node.RelativePanTilt, node.Absolute && (caps.CanReportPosition || !view.Tested)).Modes,
            caps.Response is { } response && view.ResponseSpeeds is { } speeds ? Model(response, speeds) : null,
            view.Steps is { } steps ? new PtzStepsModel(steps.Route, steps.Steps, steps.Pulses, steps.SeenBy, steps.At, steps.LearnedFrom) : null,
            caps.MoveUnchecked,
            view.PositionUnknown,
            caps.NoWayHome,
            view.SwitchedOff,
            view.Masked,
            view.ZonesResumeIn is { } left ? (long)left.TotalMilliseconds : null,
            caps.NotSeenToMove);
    }

    private static PtzResponseModel Model(PtzResponse response, PtzResponseSpeeds speeds) => new(
        response.MeasuredAt,
        Milliseconds(response.StepDelay),
        Milliseconds(response.StepTime),
        Milliseconds(response.ContinuousDelay),
        [.. speeds.Pan.Select(step => new PtzSpeedStepModel(step.Velocity, step.ImageSpeed))],
        [.. speeds.Tilt.Select(step => new PtzSpeedStepModel(step.Velocity, step.ImageSpeed))],
        speeds.PanContinuous,
        speeds.TiltContinuous,
        speeds.Missing,
        NarrowingCurve.Of(response.ZoomNarrowing)?.MostMeasured);

    private static int? Milliseconds(TimeSpan? span) => span is { } value ? (int)Math.Round(value.TotalMilliseconds) : null;
}
