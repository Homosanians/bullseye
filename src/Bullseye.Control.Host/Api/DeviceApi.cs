using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// The adopted cameras: what is stored about them, joined with what the media core last said. No
/// route waits for the media core: they read <see cref="MediaLink.Snapshot"/>, and a change calls
/// <see cref="MediaLink.Changed"/>, which pushes on the link's own task. No answer holds a login or
/// a stream address.
/// </summary>
public static class DeviceApi
{
    /// <summary>The largest body of a rename or a new login.</summary>
    public const int MaxBodyBytes = 4 * 1024;

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("devices", (CameraStore cameras, SettingsStore settings, MediaLink link) =>
        {
            MediaLinkSnapshot known = link.Snapshot;
            Wire.StatusReply? status = known.Reachable ? known.Status : null;
            StoredSettings stored = settings.Snapshot();

            // Phase 5: filter by AccessControl.Decide(principal, ViewLive, camera.Id). The one user of Phase 1 sees all.
            return new ListModel<DeviceModel>([.. cameras.List().Select(camera => Model(camera, status, stored.Resolve(camera.Id).Settings))]);
        })
        .WithName("ListDevices").WithTags("Devices")

        // AddCamera for the same reason sign-out uses it (Task 18): the action list has no "list what I may see".
        .RequireAccess(AccessAction.AddCamera)
        .Produces<ListModel<DeviceModel>>();

        api.MapDelete("devices/{id}", (string id, HttpContext context, CameraStore cameras, MediaLink link, ILoggerFactory loggers) =>
        {
            if (cameras.Delete(id) is null)
            {
                return Problems.Missing("The device");
            }

            ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
            string user = UserOf(context);
            ControlLog.CameraDeleted(logger, id, user);
            link.Changed();
            return Results.NoContent();
        })
        .WithName("DeleteDevice").WithTags("Devices")
        .RequireAccess(AccessAction.DeleteCamera)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPatch("devices/{id}", RenameAsync)
        .WithName("RenameDevice").WithTags("Devices")
        .RequireAccess(AccessAction.EditCamera)
        .TakesJson<RenameDeviceModel>()
        .Produces<DeviceModel>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapPut("devices/{id}/login", ReplaceLoginAsync)
        .WithName("ReplaceDeviceLogin").WithTags("Devices")
        .RequireAccess(AccessAction.EditCamera)
        .TakesJson<DeviceLoginModel>()
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    /// <summary>One device as the API shows it. Also what confirming an adoption answers with (Task 26).</summary>
    /// <param name="camera">The stored camera.</param>
    /// <param name="status">What the media core said; null while it does not answer.</param>
    /// <param name="settings">The camera's resolved settings.</param>
    /// <remarks>
    /// A camera whose login cannot be opened shows what the media core runs for it, since it is kept
    /// as it runs; the alert <c>camera-needs-login</c> of <c>GET health</c> says what needs doing.
    /// </remarks>
    public static DeviceModel Model(CameraRecord camera, Wire.StatusReply? status, EffectiveSettings settings)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(settings);

        // An entry without a role is skipped, as the contract says; main first.
        Wire.StreamStatus[] streams =
        [
            .. (status?.Streams ?? [])
                .Where(stream => stream.CameraId == camera.Id && stream.Role is Wire.StreamRole.Main or Wire.StreamRole.Sub)
                .OrderBy(stream => stream.Role == Wire.StreamRole.Main ? 0 : 1),
        ];
        string state = status is null || streams.Length == 0 ? "offline"
            : streams.Any(stream => stream.State == Wire.StreamStatusState.Receiving) ? "online"
            : streams.All(stream => stream.State == Wire.StreamStatusState.Stopped) ? "offline"
            : "connecting";
        return new DeviceModel(
            camera.Id,
            "camera",
            camera.Name,
            state,
            $"{camera.Manufacturer} {camera.Model}".Trim(),
            camera.Host,
            null,
            null,
            settings.Mode switch { RecordingMode.Never => "never", RecordingMode.EventsOnly => "events", _ => "always" },
            [.. streams.Select(Stream)]);
    }

    private static DeviceStreamModel Stream(Wire.StreamStatus stream) => new(
        stream.Role == Wire.StreamRole.Sub ? "sub" : "main",
        stream.State switch
        {
            Wire.StreamStatusState.Receiving => "receiving",
            Wire.StreamStatusState.Reconnecting => "reconnecting",
            Wire.StreamStatusState.Stopped => "stopped",

            // Connecting, and a state this release does not know: never shown as receiving.
            _ => "connecting",
        },
        stream.Codec.Length == 0 ? null : stream.Codec,
        stream.Width > 0 ? stream.Width : null,
        stream.Height > 0 ? stream.Height : null,
        stream.HasFramesPerSecond ? Math.Round(stream.FramesPerSecond, 2) : null,
        stream.HasGopSeconds ? Math.Round(stream.GopSeconds, 2) : null,
        stream.HasBitsPerSecond ? Math.Round(stream.BitsPerSecond / 1000, 0) : null);

    private static async Task<IResult> RenameAsync(string id, HttpContext context, CameraStore cameras, SettingsStore settings, MediaLink link, ILoggerFactory loggers)
    {
        JsonBody.Read<RenameDeviceModel> body = await JsonBody.ReadAsync<RenameDeviceModel>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (cameras.Find(id) is null)
        {
            return Problems.Missing("The device");
        }

        if (body.Value!.Name is not { } name)
        {
            return Problems.Invalid(new FieldError("name", "A camera needs a name."));
        }

        bool renamed;
        try
        {
            renamed = cameras.Rename(id, name);
        }
        catch (ArgumentException)
        {
            return Problems.Invalid(new FieldError("name", $"A camera's name is not empty and at most {CameraStore.MaxNameLength} characters long."));
        }

        if (!renamed || cameras.Find(id) is not { } camera)
        {
            return Problems.Missing("The device");
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        string user = UserOf(context);
        ControlLog.CameraRenamed(logger, id, user);

        // The media core does not know names; the push is harmless and keeps one rule: every change is followed by one.
        link.Changed();
        MediaLinkSnapshot known = link.Snapshot;
        return Results.Ok(Model(camera, known.Reachable ? known.Status : null, settings.Snapshot().Resolve(id).Settings));
    }

    private static async Task<IResult> ReplaceLoginAsync(string id, HttpContext context, CameraStore cameras, MediaLink link, ILoggerFactory loggers)
    {
        JsonBody.Read<DeviceLoginModel> body = await JsonBody.ReadAsync<DeviceLoginModel>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (cameras.Find(id) is null)
        {
            return Problems.Missing("The device");
        }

        // No message repeats what was sent: an address may hold what works like a password.
        DeviceLoginModel login = body.Value!;
        var errors = new List<FieldError>();
        Uri? main = Address(login.MainAddress, "mainAddress", required: true, errors);
        Uri? sub = Address(login.SubAddress, "subAddress", required: false, errors);
        if (string.IsNullOrEmpty(login.Username) && !string.IsNullOrEmpty(login.Password))
        {
            // An empty user name means the camera asks for no login: the password would never be used.
            errors.Add(new FieldError("username", "A password needs a user name; leave both empty for a camera that asks for no login."));
        }
        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        CameraSecret secret;
        try
        {
            secret = new CameraSecret(login.Username ?? string.Empty, login.Password ?? string.Empty, main!, sub);
        }
        catch (ArgumentException error)
        {
            string path = error.ParamName == "subAddress" ? "subAddress" : "mainAddress";
            return Problems.Invalid(new FieldError(path, AddressRule));
        }

        if (cameras.ReplaceSecret(id, secret) is null)
        {
            return Problems.Missing("The device");
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        string user = UserOf(context);
        ControlLog.CameraLoginReplaced(logger, id, user);
        link.Changed();
        return Results.NoContent();
    }

    private static string UserOf(HttpContext context) => context.SignedInUser()?.Name ?? "-";

    private const string AddressRule = "A stream address is an rtsp or rtsps address with a host and without a login; the login goes in the user name and the password.";

    private static Uri? Address(string? text, string path, bool required, List<FieldError> errors)
    {
        if (string.IsNullOrEmpty(text))
        {
            if (required)
            {
                errors.Add(new FieldError(path, "The main stream's address is needed."));
            }

            return null;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? address) || address.Scheme is not ("rtsp" or "rtsps") || address.Host.Length == 0 || address.UserInfo.Length > 0)
        {
            errors.Add(new FieldError(path, AddressRule));
            return null;
        }

        return address;
    }
}
