using System.Globalization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Stills;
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

        api.MapGet("devices", (HttpContext context, CameraStore cameras, SettingsStore settings, MediaLink link, CameraStates states) =>
        {
            MediaLinkSnapshot known = link.Snapshot;
            StoredSettings stored = settings.Snapshot();

            // The list holds the cameras the caller may watch (their view scope and the Live permission). Where they may not edit
            // the camera they see its name and state but not where it is: no address and no certificate.
            Principal? who = context.Principal();
            return new ListModel<DeviceModel>([.. cameras.List()
                .Where(camera => AccessControl.Decide(who, AccessAction.ViewLive, camera.Id).Allowed)
                .Select(camera => states.Model(camera, known, stored.Resolve(camera.Id).Settings))
                .Select(model => AccessControl.Decide(who, AccessAction.EditCamera, model.Id).Allowed ? model : model with { Address = string.Empty, Certificate = null, OfferedCertificate = null })
                .Select(model => WithMasks(context, model))]);
        })
        .WithName("ListDevices").WithTags("Devices")

        // UseApp: any signed-in user; the list is cut to the cameras they may watch.
        .RequireAccess(AccessAction.UseApp)
        .Produces<ListModel<DeviceModel>>();

        api.MapDelete("devices/{id}", async (string id, string? footage, HttpContext context, CameraStore cameras, CaseStore cases, IMediaCore media, MediaLink link, CameraStates states, Bullseye.Control.Host.Ptz.IPtzSessionEnds ptz, ILoggerFactory loggers, CancellationToken cancellation) =>
        {
            // What becomes of its footage: kept until space needs it (as before, and when nothing is said), or deleted with it.
            if (footage is not (null or "keep" or "delete"))
            {
                return Problems.Invalid(new FieldError("footage", "Say keep or delete."));
            }

            bool deleteFootage = footage == "delete";
            if (deleteFootage && !AccessControl.Decide(context.Principal(), AccessAction.ChangeSystemSettings).Allowed)
            {
                // Only an admin deletes footage; nothing is deleted, the camera neither.
                return Problems.Of(StatusCodes.Status403Forbidden, Problems.Forbidden, "You may not do this", "Only an administrator deletes footage. Remove the camera and keep its footage instead.");
            }

            // A camera that may be moving is stopped before its login is gone.
            string? deletedName = cameras.Find(id)?.Name;
            if (deletedName is not null)
            {
                try
                {
                    await ptz.CameraDeletingAsync(id).ConfigureAwait(false);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    ILogger stopLogger = loggers.CreateLogger(ControlLog.ApiCategory);
                    string kind = error.GetType().Name;
                    ControlLog.PtzStopFailed(stopLogger, id, kind);
                }
            }

            if (cameras.Delete(id) is null)
            {
                return Problems.Missing("The device");
            }

            states.Forget(id);

            ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
            string user = UserOf(context);
            ControlLog.CameraDeleted(logger, id, user);
            context.Record(AuditActions.DeviceDeleted, $"{user} deleted {deletedName ?? id}.", CameraIds.IsCanonical(id) ? id : null);
            link.Changed();
            if (!deleteFootage)
            {
                return Results.NoContent();
            }

            // The deletion of a deleted camera's footage, which waits for the push that leaves the camera out of the media core.
            IResult deleted = await DeletedCamerasApi.FootageAsync(id, dryRun: false, context, cameras, cases, link, media, loggers, cancellation).ConfigureAwait(false);
            return deleted is IStatusCodeHttpResult { StatusCode: StatusCodes.Status200OK }
                ? Results.NoContent()
                : Problems.Of(StatusCodes.Status503ServiceUnavailable, Problems.FootageNotDeleted, "The camera was removed and its footage was not deleted yet", "Delete it from Settings, Storage, Storage per camera, where the camera is listed as deleted.");
        })
        .WithName("DeleteDevice").WithTags("Devices")
        .WithDescription("Removes the camera. footage=keep (the default) keeps its footage until space needs it; footage=delete (admins only, else 403 and nothing is removed) deletes it too, but what open cases hold. 503 footage-not-deleted when the camera was removed and some of its footage was not deleted yet.")
        .RequireAccess(AccessAction.DeleteCamera)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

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

        api.MapPost("devices/{id}/certificate", TrustCertificateAsync)
        .WithName("TrustDeviceCertificate").WithTags("Devices")
        .RequireAccess(AccessAction.EditCamera)
        .TakesJson<TrustCertificateRequest>()
        .Produces<DeviceModel>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    /// <summary>
    /// Trusts the certificate the camera presented instead of its trusted one: the one
    /// the box saw, when it is the one the user was shown. The body's fingerprint only names which.
    /// </summary>
    private static async Task<IResult> TrustCertificateAsync(string id, HttpContext context, CameraStore cameras, CameraCertificates certificates, SettingsStore settings, MediaLink link, KeyframeRequests keyframes, CameraStates states, ILoggerFactory loggers)
    {
        JsonBody.Read<TrustCertificateRequest> body = await JsonBody.ReadAsync<TrustCertificateRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        CertificateTrustOutcome outcome = certificates.TrustForCamera(id, body.Value!.Sha256);
        switch (outcome.Result)
        {
            case CertificateTrustResult.NoSuchCamera:
                return Problems.Missing("The device");
            case CertificateTrustResult.TrustRequired:
                return Problems.Of(
                    StatusCodes.Status422UnprocessableEntity,
                    Problems.CameraCertificateUntrusted,
                    "This camera needs a certificate the server trusts",
                    "Its certificate trust setting requires a certificate from an authority this server trusts, so a fingerprint cannot be trusted instead.",
                    hints: ["Give the camera a certificate the server trusts.", "Or set its certificate trust to \"Trust on first use\" in the camera's settings."],
                    extensions: new Dictionary<string, object?> { ["canTrust"] = false });
            case CertificateTrustResult.NothingOffered:
            case CertificateTrustResult.NotTheOneShown:
                return Problems.Of(
                    StatusCodes.Status409Conflict,
                    Problems.CertificateNotShown,
                    "That is not the certificate the camera presents",
                    "Nothing was trusted. Check the fingerprint shown now and trust it if it is the camera's.",
                    extensions: new Dictionary<string, object?> { ["certificate"] = CertificateModel.Of(outcome.Certificate) });
            case CertificateTrustResult.Trusted:
            default:
                break;
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        string user = UserOf(context);
        ControlLog.CertificateTrusted(logger, user, outcome.Certificate!.Sha256, id);
        context.Record(AuditActions.DeviceChanged, $"{user} trusted a new certificate for {cameras.Find(id)?.Name ?? id}.", id);
        // A camera turned off for keyframes because its certificate was refused is asked again.
        keyframes.Forget(id);
        MediaLinkSnapshot known = link.Snapshot;
        if (cameras.Find(id) is not { } camera)
        {
            // Deleted meanwhile.
            return Problems.Missing("The device");
        }

        return Results.Ok(WithMasks(context, states.Model(camera, known, settings.Resolve(id).Settings)));
    }

    /// <summary>
    /// The device with its privacy masks, for the browser to black out its live and recorded video at display: every
    /// viewer of the camera gets them, as every viewer must have them laid over. None when it has none.
    /// </summary>
    internal static DeviceModel WithMasks(HttpContext context, DeviceModel model) =>
        context.RequestServices.GetService<PrivacyMasks>()?.Of(model.Id) is { Count: > 0 } masks
            ? model with { PrivacyMasks = [.. masks.Select(mask => (IReadOnlyList<ZonePointModel>)[.. mask.Select(point => new ZonePointModel(point.X, point.Y))])] }
            : model;

    /// <summary>One device as the API shows it. Also what confirming an adoption answers with.</summary>
    /// <param name="camera">The stored camera.</param>
    /// <param name="status">What the media core said; null while it does not answer.</param>
    /// <param name="settings">The camera's resolved settings.</param>
    /// <remarks>
    /// A camera whose login cannot be opened shows what the media core runs for it, since it is kept
    /// as it runs; the alert <c>camera-needs-login</c> of <c>GET health</c> says what needs doing.
    /// </remarks>
    public static DeviceModel Model(CameraRecord camera, Wire.StatusReply? status, EffectiveSettings settings, CameraStateInput input)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(input);

        // An entry without a role is skipped, as the contract says; main first.
        Wire.StreamStatus[] streams =
        [
            .. (status?.Streams ?? [])
                .Where(stream => stream.CameraId == camera.Id && stream.Role is Wire.StreamRole.Main or Wire.StreamRole.Sub)
                .OrderBy(stream => stream.Role == Wire.StreamRole.Main ? 0 : 1),
        ];
        bool receiving = streams.Any(stream => stream.State == Wire.StreamStatusState.Receiving);
        bool certificateChanged = camera.OfferedCertificate is not null;
        string? reason = null;
        bool dropped = false;
        string state;
        if (status is null)
        {
            state = "unknown";
        }
        else if (settings.Mode == RecordingMode.Never)
        {
            state = "disabled";
        }
        else if (!receiving && (input.NeedsLogin || certificateChanged))
        {
            // What a user has to do; the words are the alerts'. A camera that still receives needs nothing now.
            state = "needs-attention";
            reason = input.NeedsLogin
                ? CameraAttention.LoginMessage(streams.Length > 0)
                : CameraAttention.CertificateMessage(camera.Certificate is not null);
        }
        else if (receiving)
        {
            state = "online";
        }
        else
        {
            // Nothing receives: connecting until it has been so for the offline delay, then unreachable.
            state = input.NotReceivingSince is { } since && input.Now - since >= input.StreamDownAfter ? "unreachable" : "connecting";
            if (input.WasConnected)
            {
                dropped = true;
                reason = state == "unreachable"
                    ? "This camera was sending video and stopped, and has not come back."
                    : "This camera was sending video and stopped. Bullseye keeps trying to reconnect.";
            }
        }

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
            [.. streams.Select(Stream)],
            CertificateModel.Of(camera.Certificate),
            CertificateModel.Of(camera.OfferedCertificate),
            reason,
            dropped,
            // Which streams are recorded (recording.streams): a camera that records only its sub stream is never "low quality only".
            RecordedStreams: settings.Streams switch { RecordedStreams.Main => "main", RecordedStreams.Sub => "sub", _ => "both" });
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

    private static async Task<IResult> RenameAsync(string id, HttpContext context, CameraStore cameras, SettingsStore settings, MediaLink link, CameraStates states, ILoggerFactory loggers)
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
        context.Record(AuditActions.DeviceChanged, $"{user} renamed {camera.Name}.", id);

        // The media core does not know names; the push is harmless and keeps one rule: every change is followed by one.
        link.Changed();
        MediaLinkSnapshot known = link.Snapshot;
        return Results.Ok(WithMasks(context, states.Model(camera, known, settings.Snapshot().Resolve(id).Settings)));
    }

    private static async Task<IResult> ReplaceLoginAsync(string id, HttpContext context, CameraStore cameras, MediaLink link, KeyframeRequests keyframes, ILoggerFactory loggers)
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
        if (string.IsNullOrEmpty(login.MainAddress))
        {
            return Problems.Invalid(new FieldError("mainAddress", "The main stream's address is needed."));
        }

        // The same reading as the wizard's: a login in a link is taken out of it.
        StreamLinksRead links = StreamLinks.Read(login.MainAddress, login.SubAddress, login.Username, login.Password, errors);
        Uri? main = links.Main;
        Uri? sub = links.Sub;
        if (string.IsNullOrEmpty(links.UserName) && !string.IsNullOrEmpty(links.Password))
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
            // The streams' own login (from the camera's ONVIF stream addresses) stays, unless the
            // links now give a login of their own: a new ONVIF login does not change the streams'.
            // It stays only with the camera it was given for: a stream moved to another host or port
            // would be sent a password that belongs to another device.
            CameraSecret? stored = cameras.ListWithSecrets().FirstOrDefault(entry => entry.Camera.Id == id)?.Secret;
            StreamCredential? kept = links.LoginFromLinks || stored is null || !SameCamera(stored, main!, sub)
                ? null
                : stored.StreamLogin;
            secret = new CameraSecret(links.UserName, links.Password, main!, sub) { StreamLogin = kept };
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
        context.Record(AuditActions.DeviceChanged, $"{user} replaced the login of {cameras.Find(id)?.Name ?? id}.", id);
        keyframes.Forget(id);
        link.Changed();
        return Results.NoContent();
    }

    /// <summary>Whether every new stream address is on a host and port one of the stored addresses was on.</summary>
    private static bool SameCamera(CameraSecret stored, Uri main, Uri? sub)
    {
        HashSet<string> known = [Endpoint(stored.MainAddress)];
        if (stored.SubAddress is { } storedSub)
        {
            known.Add(Endpoint(storedSub));
        }

        return known.Contains(Endpoint(main)) && (sub is null || known.Contains(Endpoint(sub)));
    }

    /// <summary>The host in lower case and the port written out, so rtsp://cam/ and rtsp://CAM:554/ are one camera.</summary>
    private static string Endpoint(Uri address)
    {
        int port = address.Port > 0 ? address.Port : string.Equals(address.Scheme, "rtsps", StringComparison.OrdinalIgnoreCase) ? 322 : 554;
        return string.Create(CultureInfo.InvariantCulture, $"{address.Host.ToLowerInvariant()}:{port}");
    }

    private static string UserOf(HttpContext context) => context.SignedInUser()?.Name ?? "-";

    private const string AddressRule = StreamLinks.AddressRule;
}
