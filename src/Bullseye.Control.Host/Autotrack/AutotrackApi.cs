using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;

namespace Bullseye.Control.Host.Autotrack;

/// <summary>A click to follow: a point of the picture, 0 to 1 from the left and from the top. The live tracker track whose box holds it, or the nearest, is followed.</summary>
public sealed record AutotrackFollowRequest(double X, double Y);

/// <summary>The follow that started: the tracker's track and its label (<c>person</c>, <c>vehicle</c> or one of their sub-labels).</summary>
public sealed record AutotrackFollowModel(string TrackId, string Label);

/// <summary>A box in the picture, in shares of it from the left and the top.</summary>
public sealed record AutotrackBoxModel(double X, double Y, double Width, double Height);

/// <summary>
/// The camera's follow now. <c>state</c> is <c>idle</c> (nothing is followed), <c>following</c> or <c>lost</c> (the target has not been seen for a moment and
/// the camera holds). <c>startedBy</c> is <c>person</c> (a click on Live) or <c>filter</c> (an automatic start); <c>userName</c> names the person,
/// <c>filterId</c> and <c>filterName</c> the filter (its name as at the start).
/// </summary>
public sealed record AutotrackStateModel(
    string State,
    string? TrackId,
    string? Label,
    string? StartedBy,
    string? UserName,
    DateTimeOffset? StartedAt,
    AutotrackBoxModel? Box,
    string? FilterId = null,
    string? FilterName = null);

/// <summary>
/// Following a target with a PTZ camera: a click on Live picks it, Stop ends it, and the follow's state and its boxes can be read. Every route is under
/// <c>devices/{id}/ptz/follow</c> and needs the Ptz permission on the camera (<see cref="AccessAction.MovePtz"/>), as moving it does. The follow itself is
/// <see cref="AutotrackService"/>'s.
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

        /// <summary>
        /// Nothing turns the camera (2026-11-15): it lists no pan or tilt move, or neither its steps nor short timed turns were seen to turn it. The camera's
        /// capabilities say so with <c>offer.follow</c> false.
        /// </summary>
        public const string CannotTurn = "cannot_turn";

        /// <summary>
        /// Bullseye has no way to bring the camera home (<see cref="PtzCapabilities.NoWayHome"/>; 2026-12-06): it can't say where it points and its own home
        /// did not pass the test, so it never follows. The camera's capabilities say so with <c>noWayHome</c> true and <c>offer.follow</c> false.
        /// </summary>
        public const string NoWayHome = "no_way_home";
    }

    private const string FollowContract =
        "Starts following the target at a point of the picture: the live tracker track whose box holds it, else the nearest within a tenth of the picture. "
        + "The person's own hold of the camera (the tab named in X-Bullseye-Ptz-Client) is let go first; autotrack then holds it below a person and a rule, so any control a person presses takes the camera and ends the follow. "
        + "200 with the track followed. 409 autotrack-off when the camera may not follow, with reason autotrack_off (autotrack.enabled is off), detection_off (detection.enabled is off) no_ptz (the camera has no PTZ that moves) cannot_turn (nothing turns it: no pan or tilt move, or neither its steps nor short timed turns were seen to) or no_way_home (it can't say where it points and its own home did not pass the test, so Bullseye could not bring it back). "
        + "409 ptz-busy when a person or a rule holds the camera. 422 autotrack-nothing-there when no person or vehicle is at the point. 503 autotrack-unavailable when the camera's analysis is not running.";

    private const string StreamContract =
        "A WebSocket of text messages for one camera's follow: {\"type\":\"box\",\"trackId\",\"label\",\"box\":{\"x\",\"y\",\"width\",\"height\"},\"matched\",\"at\"} at every detector step of the followed target "
        + "(matched false while it is not seen; the box is then where it is predicted), and {\"type\":\"end\",\"reason\"} when the follow ends, reason one of lost, timeout, stopped, taken_over, detection_off, ai_gone, camera_gone or cannot_turn (nothing turns the camera). "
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
            .WithDescription("Ends the camera's follow; the camera stays where it is. 204 also when nothing was followed, or the follow is already ending.")
            .RequireAccess(AccessAction.MovePtz)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapGet("devices/{id}/ptz/follow", StateAsync)
            .WithName("GetDevicePtzFollow").WithTags("PTZ")
            .RequireAccess(AccessAction.MovePtz)
            .Produces<AutotrackStateModel>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapGet("devices/{id}/ptz/follow/stream", StreamAsync)
            .WithName("WatchDevicePtzFollow").WithTags("PTZ")
            .WithDescription(StreamContract)
            .RequireAccess(AccessAction.MovePtz)
            .Produces(StatusCodes.Status101SwitchingProtocols)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // The same socket over HTTP/2, where a WebSocket is an extended CONNECT. Not in the document: OpenAPI has no CONNECT.
        api.MapMethods("devices/{id}/ptz/follow/stream", ["CONNECT"], StreamAsync)
            .RequireAccess(AccessAction.MovePtz)
            .ExcludeFromDescription();
    }

    /// <summary>How many messages a follow socket keeps for a browser that reads slowly; past it the socket is closed as too slow.</summary>
    private const int StreamQueueLength = 64;

    /// <summary>The close code of a follow socket whose browser did not keep up (as the events socket's).</summary>
    private const int TooSlowCode = 4008;

    private static async Task<IResult> FollowAsync(string id, HttpContext context, CameraStore cameras, SettingsStore settings, PtzStore ptz, PtzService service, AutotrackService autotrack)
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

        if (Off(camera, Effective(settings.Resolve(id), ptz.Capabilities(id)), ptz.Capabilities(id), camera.DeviceService is null ? null : service.Route(id)) is { } off)
        {
            return off;
        }

        try
        {
            AutotrackFollowModel followed = await autotrack.StartAsync(id, request.X, request.Y, Person(context), PtzApi.Holder(context), context.RequestAborted).ConfigureAwait(false);
            return Results.Ok(followed);
        }
        catch (PtzProblemException problem)
        {
            return Problems.Of(problem.Status, problem.Type, problem.Title, problem.Detail, errors: problem.Errors, extensions: problem.Extensions);
        }
    }

    private static async Task<IResult> StopAsync(string id, HttpContext context, CameraStore cameras, AutotrackService autotrack)
    {
        if (cameras.Find(id) is null)
        {
            return Problems.Missing("The device");
        }

        await autotrack.StopAsync(id, Person(context), context.RequestAborted).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static IResult StateAsync(string id, CameraStore cameras, AutotrackService autotrack) =>
        cameras.Find(id) is null ? Problems.Missing("The device") : Results.Ok(autotrack.State(id));

    /// <summary>
    /// The follow socket: the followed target's boxes and the follow's end, for as long as the browser keeps it open and its session lives. Nothing is sent while
    /// nothing is followed; the socket stays open for the next follow.
    /// </summary>
    private static async Task<IResult> StreamAsync(
        string id, HttpContext context, CameraStore cameras, AutotrackService autotrack, AccountStore accounts, TimeProvider time, IHostApplicationLifetime lifetime, IOptions<JsonOptions> json)
    {
        if (cameras.Find(id) is null)
        {
            return Problems.Missing("The device");
        }

        if (!context.WebSockets.IsWebSocketRequest)
        {
            return Problems.Of(StatusCodes.Status400BadRequest, Problems.Validation, "This address is a WebSocket");
        }

        using var session = new SessionWatch(accounts, SessionMiddleware.SessionToken(context), time);
        using var done = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping, session.Ended);
        var outbox = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(StreamQueueLength) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });
        int tooSlow = 0;
        JsonSerializerOptions options = json.Value.SerializerOptions;

        // Listening begins before the upgrade is answered, so that a box sent once the browser has its socket is never missed.
        using IDisposable watching = autotrack.Watch(id, message =>
        {
            byte[] text = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message, message.GetType(), options));
            if (!outbox.Writer.TryWrite(text) && Interlocked.Exchange(ref tooSlow, 1) == 0)
            {
                done.Cancel();
            }
        });
        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        Task listening = ListenAsync(socket, done);
        try
        {
            while (await outbox.Reader.WaitToReadAsync(done.Token).ConfigureAwait(false))
            {
                while (outbox.Reader.TryRead(out byte[]? message))
                {
                    await socket.SendAsync(message, WebSocketMessageType.Text, true, done.Token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Ended: the session, the host, the browser, or a queue that filled.
        }
        catch (WebSocketException)
        {
            // The browser went away.
        }

        (int code, string reason) = Volatile.Read(ref tooSlow) != 0
            ? (TooSlowCode, "too slow")
            : session.Ended.IsCancellationRequested
                ? (VideoRelay.SessionEndedCode, "session ended")
                : lifetime.ApplicationStopping.IsCancellationRequested ? (VideoRelay.GoingAway, "going away") : ((int)WebSocketCloseStatus.NormalClosure, string.Empty);
        if (!context.RequestAborted.IsCancellationRequested && socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            try
            {
                await socket.CloseOutputAsync((WebSocketCloseStatus)code, reason, CancellationToken.None).ConfigureAwait(false);
            }
            catch (WebSocketException)
            {
                // Gone already.
            }
        }

        await Task.WhenAny(listening, Task.Delay(TimeSpan.FromSeconds(2), time)).ConfigureAwait(false);
        return Results.Empty;
    }

    /// <summary>Reads the browser's side until it closes; nothing it sends means anything.</summary>
    private static async Task ListenAsync(WebSocket socket, CancellationTokenSource done)
    {
        byte[] buffer = new byte[256];
        try
        {
            while (socket.State is WebSocketState.Open)
            {
                WebSocketReceiveResult received = await socket.ReceiveAsync(buffer, done.Token).ConfigureAwait(false);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }
            }
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException)
        {
            // Ended from either side.
        }

        try
        {
            await done.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // The stream is over already.
        }
    }

    /// <summary>The signed-in person, as the starter or the stopper of a follow.</summary>
    private static AutotrackStarter Person(HttpContext context)
    {
        UserRecord user = context.SignedInUser()!;
        return AutotrackStarter.Person(user.Id, user.Name);
    }

    /// <summary>
    /// The camera's settings with <c>autotrack.enabled</c> as it applies to this camera (<see cref="AutotrackDefault"/>): off on a camera with no way home,
    /// whatever is stored.
    /// </summary>
    internal static EffectiveSettings Effective(ResolvedSettings resolved, PtzCapabilities? capabilities)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        bool enabled = AutotrackDefault.Enabled(resolved, capabilities);
        return enabled == resolved.Settings.AutotrackEnabled ? resolved.Settings : resolved.Settings with { AutotrackEnabled = enabled };
    }

    /// <summary>
    /// Why the camera may not follow, as 409 <c>autotrack-off</c> with a machine <c>reason</c> and plain words; null when it may. The setting is said first: it is
    /// the one to change on purpose.
    /// </summary>
    internal static IResult? Off(CameraRecord camera, EffectiveSettings settings, PtzCapabilities? capabilities, PtzStepRoute? route = null)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(settings);
        (string reason, string title, string detail)? off =
            !settings.PtzEnabled
                ? (OffReasons.NoPtz, "PTZ is off for this camera", "Switch PTZ controls on in the camera's settings to follow with it.")
            : capabilities is { NoWayHome: true }
                ? (OffReasons.NoWayHome, "This camera can't follow", "It can't say where it points and its own home did not pass the test, so Bullseye could not bring it back.")
            : !settings.AutotrackEnabled
                ? (OffReasons.Disabled, "Autotrack is off for this camera", "Switch on Autotrack in the camera's PTZ settings to follow with it.")
            : !settings.DetectionEnabled
                ? (OffReasons.DetectionOff, "Detection is off for this camera", "Autotrack follows what the detector finds. Switch on detection for the camera first.")
            : camera.DeviceService is null || capabilities is { Tested: true, CanMove: false }
                ? (OffReasons.NoPtz, "This camera has no PTZ that moves", "Autotrack needs a camera that turns by steps or continuously.")
            : route == PtzStepRoute.None
                ? (OffReasons.CannotTurn, "This camera can't turn, so it can't follow", "It has no pan or tilt move that turns it.")
            : null;
        return off is { } why
            ? Problems.Of(StatusCodes.Status409Conflict, Problems.AutotrackOff, why.title, why.detail, extensions: new Dictionary<string, object?> { ["reason"] = why.reason })
            : null;
    }

    /// <summary>
    /// The one gate of a camera's follow choice (Everything and a filter's rule are never both on): the follow-rule route, the filter rules
    /// routes and a camera's settings that switch Everything on each check and write under it, so two requests at once cannot leave both on. Held for a
    /// check and a write or two, never across a wait on a camera.
    /// </summary>
    internal static readonly SemaphoreSlim FollowChoice = new(1, 1);

    /// <summary>
    /// <c>autotrack.follow_everything</c> on, through the settings, on a camera a filter's rule follows by, as the field's error; null otherwise. The camera's
    /// Follow automatically is one select: Everything takes the filter's place there, never stands beside it.
    /// </summary>
    internal static FieldError? EverythingBesideFilter(Dictionary<string, JsonElement> values, string cameraId, CameraStore cameras, FilterRuleStore? rules, FilterStore? filters)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(cameras);
        if (rules is null || !values.TryGetValue(SettingPaths.AutotrackFollowEverything, out JsonElement value) || value.ValueKind != JsonValueKind.True
            || rules.All().FirstOrDefault(rule => rule.Params is PtzAutotrackParams target && string.Equals(target.CameraId, cameraId, StringComparison.Ordinal)) is not { } rule)
        {
            return null;
        }

        string camera = cameras.Find(cameraId)?.Name ?? cameraId;
        string filter = filters?.Find(rule.FilterId)?.Name ?? "a filter";
        return new FieldError(SettingPaths.AutotrackFollowEverything, $"{camera} follows by {filter}. Choose Everything in the camera's Follow automatically, which takes the filter's place.");
    }

    /// <summary>
    /// <c>autotrack.move_mode</c> <c>continuous</c> on a camera whose response measurement found no continuous moves, as the field's error; null otherwise.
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
}
