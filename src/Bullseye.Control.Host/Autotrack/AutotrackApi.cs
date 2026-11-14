using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Autotrack;

/// <summary>A click to follow: a point of the picture, 0 to 1 from the left and from the top. The live tracker track whose box holds it, or the nearest, is followed.</summary>
public sealed record AutotrackFollowRequest(double X, double Y);

/// <summary>The follow that started: the tracker's track and its label (<c>person</c>, <c>vehicle</c> or one of their sub-labels).</summary>
public sealed record AutotrackFollowModel(string TrackId, string Label);

/// <summary>A box in the picture, in shares of it from the left and the top.</summary>
public sealed record AutotrackBoxModel(double X, double Y, double Width, double Height);

/// <summary>
/// The camera's follow now. <c>state</c> is <c>idle</c> (nothing is followed), <c>following</c> or <c>lost</c> (the target has not been seen for a moment and
/// the camera holds). <c>startedBy</c> is <c>person</c> (a click on Live) or <c>filter</c> (an automatic start); <c>userName</c> names the person.
/// </summary>
public sealed record AutotrackStateModel(
    string State,
    string? TrackId,
    string? Label,
    string? StartedBy,
    string? UserName,
    DateTimeOffset? StartedAt,
    AutotrackBoxModel? Box);

/// <summary>
/// Following a target with a PTZ camera (1k D12): a click on Live picks it, Stop ends it, and the follow's state and its boxes can be read. Every route is under
/// <c>devices/{id}/ptz/follow</c> and needs the Ptz permission on the camera (<see cref="AccessAction.MovePtz"/>), as moving it does. Until the follow itself is
/// built (1k Task 8) a route that passes its checks answers 503 <c>autotrack-unavailable</c>.
/// </summary>
public static class AutotrackApi
{
    public const int MaxBodyBytes = 1024;

    /// <summary>The machine reasons of 409 <c>autotrack-off</c>, in its <c>reason</c> extension.</summary>
    public static class OffReasons
    {
        /// <summary><c>autotrack.enabled</c> is off for the camera.</summary>
        public const string Disabled = "autotrack_off";

        /// <summary><c>detection.enabled</c> is off for the camera: there is no box to follow.</summary>
        public const string DetectionOff = "detection_off";

        /// <summary>The camera has no PTZ that moves (no ONVIF device service, or its PTZ test found no moves).</summary>
        public const string NoPtz = "no_ptz";
    }

    private const string FollowContract =
        "Starts following the target at a point of the picture: the live tracker track whose box holds it, else the nearest within a tenth of the picture. "
        + "The person's own hold of the camera (the tab named in X-Bullseye-Ptz-Client) is let go first; autotrack then holds it below a person and a rule, so any control a person presses takes the camera and ends the follow. "
        + "200 with the track followed. 409 autotrack-off when the camera may not follow, with reason autotrack_off (autotrack.enabled is off), detection_off (detection.enabled is off) or no_ptz (the camera has no PTZ that moves). "
        + "409 ptz-busy when a person or a rule holds the camera. 422 autotrack-nothing-there when no person or vehicle is at the point. 503 autotrack-unavailable when the camera's analysis is not running.";

    private const string StreamContract =
        "A WebSocket of text messages for one camera's follow: {\"type\":\"box\",\"trackId\",\"label\",\"box\":{\"x\",\"y\",\"width\",\"height\"},\"matched\",\"at\"} at every detector step of the followed target "
        + "(matched false while it is not seen; the box is then where it is predicted), and {\"type\":\"end\",\"reason\"} when the follow ends, reason one of lost, timeout, stopped, taken_over, detection_off, ai_gone or camera_gone. "
        + "Nothing is sent while nothing is followed; the socket stays open for the next follow. A reader ignores a message type it does not know.";

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapPost("devices/{id}/ptz/follow", FollowAsync)
            .WithName("FollowDevicePtzTarget").WithTags("PTZ")
            .WithMetadata(PtzApi.ClientHeaderDoc)
            .WithDescription(FollowContract)
            .RequireAccess(AccessAction.MovePtz)
            .TakesJson<AutotrackFollowRequest>()
            .Produces<AutotrackFollowModel>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapPost("devices/{id}/ptz/follow/stop", StopAsync)
            .WithName("StopDevicePtzFollow").WithTags("PTZ")
            .WithMetadata(PtzApi.ClientHeaderDoc)
            .WithDescription("Ends the camera's follow; the camera stays where it is. 204 also when nothing was followed. 503 autotrack-unavailable when the camera's analysis is not running.")
            .RequireAccess(AccessAction.MovePtz)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapGet("devices/{id}/ptz/follow", StateAsync)
            .WithName("GetDevicePtzFollow").WithTags("PTZ")
            .RequireAccess(AccessAction.MovePtz)
            .Produces<AutotrackStateModel>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapGet("devices/{id}/ptz/follow/stream", StreamAsync)
            .WithName("WatchDevicePtzFollow").WithTags("PTZ")
            .WithDescription(StreamContract)
            .RequireAccess(AccessAction.MovePtz)
            .Produces(StatusCodes.Status101SwitchingProtocols)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // The same socket over HTTP/2, where a WebSocket is an extended CONNECT. Not in the document: OpenAPI has no CONNECT.
        api.MapMethods("devices/{id}/ptz/follow/stream", ["CONNECT"], StreamAsync)
            .RequireAccess(AccessAction.MovePtz)
            .ExcludeFromDescription();
    }

    private static async Task<IResult> FollowAsync(string id, HttpContext context, CameraStore cameras, SettingsStore settings, PtzStore ptz)
    {
        if (cameras.Find(id) is not { } camera)
        {
            return Problems.Missing("The device");
        }

        JsonBody.Read<AutotrackFollowRequest> body = await JsonBody.ReadAsync<AutotrackFollowRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        AutotrackFollowRequest request = body.Value!;
        var errors = new List<FieldError>();
        if (!double.IsFinite(request.X) || request.X is < 0 or > 1)
        {
            errors.Add(new FieldError("x", "x is a point of the picture, 0 to 1 from the left."));
        }

        if (!double.IsFinite(request.Y) || request.Y is < 0 or > 1)
        {
            errors.Add(new FieldError("y", "y is a point of the picture, 0 to 1 from the top."));
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        if (Off(camera, settings.Resolve(id).Settings, ptz.Capabilities(id)) is { } off)
        {
            return off;
        }

        return Unavailable();
    }

    private static IResult StopAsync(string id, CameraStore cameras) =>
        cameras.Find(id) is null ? Problems.Missing("The device") : Unavailable();

    private static IResult StateAsync(string id, CameraStore cameras) =>
        cameras.Find(id) is null ? Problems.Missing("The device") : Unavailable();

    private static IResult StreamAsync(string id, CameraStore cameras) =>
        cameras.Find(id) is null ? Problems.Missing("The device") : Unavailable();

    /// <summary>
    /// Why the camera may not follow, as 409 <c>autotrack-off</c> with a machine <c>reason</c> and plain words; null when it may. The setting is said first: it is
    /// the one to change on purpose.
    /// </summary>
    internal static IResult? Off(CameraRecord camera, EffectiveSettings settings, PtzCapabilities? capabilities)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(settings);
        (string reason, string title, string detail)? off =
            !settings.AutotrackEnabled
                ? (OffReasons.Disabled, "Autotrack is off for this camera", "Switch on Autotrack in the camera's PTZ settings to follow with it.")
            : !settings.DetectionEnabled
                ? (OffReasons.DetectionOff, "Detection is off for this camera", "Autotrack follows what the detector finds. Switch on detection for the camera first.")
            : camera.DeviceService is null || capabilities is { Tested: true, CanMove: false }
                ? (OffReasons.NoPtz, "This camera has no PTZ that moves", "Autotrack needs a camera that turns by steps or continuously.")
            : null;
        return off is { } why
            ? Problems.Of(StatusCodes.Status409Conflict, Problems.AutotrackOff, why.title, why.detail, extensions: new Dictionary<string, object?> { ["reason"] = why.reason })
            : null;
    }

    /// <summary>
    /// <c>autotrack.move_mode</c> <c>continuous</c> on a camera whose response measurement found no continuous moves, as the field's error; null otherwise (1k D6).
    /// The measurement is a fact about the camera, kept with its capabilities, so the settings' own validator cannot see it.
    /// </summary>
    internal static FieldError? ContinuousUnmeasured(Dictionary<string, JsonElement> values, PtzCapabilities? capabilities)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (!values.TryGetValue(SettingPaths.AutotrackMoveMode, out JsonElement value) || value.ValueKind != JsonValueKind.String || value.GetString() != "continuous")
        {
            return null;
        }

        return capabilities?.Response switch
        {
            null => new FieldError(SettingPaths.AutotrackMoveMode, "This camera's response has not been measured. Measure it in the camera's PTZ settings first; until then autotrack moves it in steps."),
            { PanContinuous: false, TiltContinuous: false } => new FieldError(SettingPaths.AutotrackMoveMode, "The response measurement found no continuous moves on this camera, so autotrack moves it in steps."),
            _ => null,
        };
    }

    private static IResult Unavailable() => Problems.Of(
        StatusCodes.Status503ServiceUnavailable,
        Problems.AutotrackUnavailable,
        "Autotrack can't run now",
        "Following is not available on this box yet.");
}
