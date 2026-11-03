using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Cameras;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Audio;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Diagnostics;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// Steps 2 to 5 of the wizard, and the manual fallback. No answer here ever carries a credential
/// or a stream address, no problem repeats what was sent, and no body is logged.
/// </summary>
public static class AdoptionApi
{
    /// <summary>The largest body of the adoption routes.</summary>
    public const int MaxBodyBytes = 4 * 1024;

    /// <summary>The longest stream address taken by hand.</summary>
    public const int MaxAddressLength = StreamLinks.MaxAddressLength;

    /// <summary>The longest user name or password of a camera.</summary>
    public const int MaxLoginLength = 256;

    private static readonly string[] LoginHints =
    [
        "ONVIF is switched off on the camera",
        "The camera needs a separate ONVIF user",
        "The camera expects a different authentication mode",
    ];

    /// <summary>The detail of <see cref="Problems.CameraLoginInAddress"/>: there is no way round it in this version.</summary>
    public const string LoginInAddressDetail = CameraReadProblem.LoginInAddressDetail;


    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapPost("adoptions", StartAsync)
        .WithName("StartAdoption").WithTags("Adoption")
        .RequireAccess(AccessAction.AddCamera)
        .TakesJson<StartAdoptionRequest>()
        .Produces<AdoptionModel>(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapPost("adoptions/manual", StartManualAsync)
        .WithName("StartManualAdoption").WithTags("Adoption")
        .RequireAccess(AccessAction.AddCamera)
        .TakesJson<ManualAdoptionRequest>()
        .Produces<AdoptionModel>(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapPut("adoptions/{id}/roles", AssignRolesAsync)
        .WithName("AssignRoles").WithTags("Adoption")
        .RequireAccess(AccessAction.AddCamera)
        .TakesJson<AssignRolesModel>()
        .Produces<AdoptionModel>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapPost("adoptions/{id}/test", TestAsync)
        .WithName("TestAdoption").WithTags("Adoption")
        .RequireAccess(AccessAction.AddCamera)
        .Produces<StreamTestModel>()
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapPost("adoptions/{id}/confirm", ConfirmAsync)
        .WithName("ConfirmAdoption").WithTags("Adoption")
        .RequireAccess(AccessAction.AddCamera)
        .Produces<DeviceModel>(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapDelete("adoptions/{id}", (string id, AdoptionService adoptions) =>
            adoptions.Forget(id, "it was cancelled") ? Results.NoContent() : Missing())
        .WithName("CancelAdoption").WithTags("Adoption")
        .RequireAccess(AccessAction.AddCamera)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound);
    }

    /// <summary>409 <see cref="Problems.CameraExists"/>.</summary>
    public static IResult Exists() =>
        Problems.Of(StatusCodes.Status409Conflict, Problems.CameraExists, "This camera is already one of your devices", "It is listed on the Devices page.");

    public static IResult MediaDown(string? detail = null) =>
        Problems.Of(StatusCodes.Status503ServiceUnavailable, Problems.MediaUnavailable, "The recorder process does not answer", detail ?? "Recording may still be running. Try again in a moment.");

    /// <summary>How long a caller turned away while the recordings are indexed waits before it asks again, in seconds.</summary>
    public const int IndexingRetrySeconds = 10;

    /// <summary>
    /// 503 <see cref="Problems.RecordingsIndexing"/> when the media core answered that its index is still being rebuilt, with
    /// <c>Retry-After</c>; otherwise <see cref="MediaDown"/> with <paramref name="detail"/>.
    /// </summary>
    public static IResult MediaDown(HttpContext context, Exception error, string? detail = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (error is not MediaUnavailableException { RecordingsIndexing: true })
        {
            return MediaDown(detail);
        }

        context.Response.Headers.RetryAfter = IndexingRetrySeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Problems.Of(StatusCodes.Status503ServiceUnavailable, Problems.RecordingsIndexing, "Recordings are being indexed after a restart", "Older footage appears as it is found. Try again in a moment.");
    }

    private static IResult Missing() => Problems.Missing("The adoption");

    private static async Task<IResult> StartAsync(HttpContext context, DiscoveryCache cache, OnvifCameraReader reader, AdoptionService adoptions, CameraCertificates certificates, SettingsStore settings, HostResolver resolve, TimeProvider time, ILoggerFactory loggers)
    {
        JsonBody.Read<StartAdoptionRequest> body = await JsonBody.ReadAsync<StartAdoptionRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        StartAdoptionRequest request = body.Value!;
        if (cache.Find(request.CameraId) is not { } found)
        {
            return Problems.Missing("The camera");
        }

        var loginErrors = new List<FieldError>();
        LoginErrors(request.Username, request.Password, loginErrors);
        if (loginErrors.Count > 0)
        {
            return Problems.Invalid([.. loginErrors]);
        }

        if (adoptions.IsDeviceAlready(found.DeviceService, null))
        {
            return Exists();
        }

        ILogger logger = loggers.CreateLogger(ControlLog.AdoptionCategory);
        // The stream addresses keep the device service's host, and the media core dials whichever
        // address a name gives it: so every address of the name must be on a local network.
        switch (await CameraNetwork.CheckAsync(found.DeviceService.Host, resolve, time, context.RequestAborted).ConfigureAwait(false))
        {
            case HostCheck.NotLocal:
                LogRefused(logger, context);
                return Unreachable("The camera is not on a local network", "The server only reaches cameras on your local network.");
            case HostCheck.DoesNotResolve:
                return Unreachable("The camera's name does not resolve", "Check the name, or find the camera by its IP address.");
            case HostCheck.Local:
            default:
                break;
        }

        string userName = request.Username ?? string.Empty;
        string password = request.Password ?? string.Empty;
        ReadCamera read;
        DateTimeOffset asked = time.GetUtcNow();
        try
        {
            read = await reader.ReadAsync(found.DeviceService, userName, password, context.RequestAborted).ConfigureAwait(false);
        }
        catch (OnvifException error) when (OnvifCameraReader.IsCertificateRefusal(error) && reader.RefusedCertificate(found.DeviceService, asked) is { } seen)
        {
            // The handshake refused the certificate before anything was sent, the login included.
            ControlLog.CameraNotRead(logger, error.Failure);
            return DiscoveryApi.CertificateProblem(found, seen, settings.ResolveGlobal().Settings.TlsTrust);
        }
        catch (OnvifException error) when (OnvifCameraReader.IsCertificateRefusal(error))
        {
            ControlLog.CameraNotRead(logger, error.Failure);
            return Unreachable("The camera's HTTPS could not be opened", "The secure connection to the camera failed before it showed a certificate. Check that its ONVIF service speaks HTTPS on this port.");
        }
        catch (OnvifException error) when (error.IsLoginRefused)
        {
            ControlLog.CameraLoginRefused(logger, error.Failure);
            return Problems.Of(StatusCodes.Status422UnprocessableEntity, Problems.CameraLoginRefused, "The camera refused the login", "Check the user name and password, then the usual causes:", LoginHints);
        }
        catch (OnvifException error) when (CameraNetwork.IsRefusal(error))
        {
            LogRefused(logger, context);
            return Unreachable("The camera is not on a local network", "The server only reaches cameras on your local network.");
        }
        catch (OnvifException error) when (error.Failure == OnvifFailure.Unreachable)
        {
            ControlLog.CameraNotRead(logger, error.Failure);
            return Unreachable("The camera stopped answering", "Check that it is still switched on and that this server can reach it.");
        }
        catch (OnvifException error)
        {
            // Never the exception's message: it names HTTP statuses and the camera's address. The
            // log and the answer say which check failed, in words made for that.
            CameraReadProblem.Log(logger, error);
            CameraReadProblem problem = CameraReadProblem.Describe(error);
            return Problems.Of(
                StatusCodes.Status422UnprocessableEntity,
                problem.Type,
                problem.Title,
                problem.Detail,
                extensions: problem.Profiles.Count == 0
                    ? null
                    : new Dictionary<string, object?> { ["profiles"] = problem.Profiles.Select(skipped => new { token = skipped.Token, reason = skipped.Reason.ToString(), detail = skipped.Detail }).ToArray() });
        }

        // A camera found by its address has no name of its own yet: what it says it is becomes its name.
        string manufacturer = CameraText.Clean(read.Information.Manufacturer) ?? string.Empty;
        string model = CameraText.Clean(read.Information.Model) ?? string.Empty;
        string name = found.NamedByAddress ? CameraText.Clean($"{manufacturer} {model}") ?? found.Name : found.Name;
        PendingAdoption adoption = adoptions.Begin(
            found,
            name,
            manufacturer,
            model,
            found.DeviceService.Host,
            userName,
            password,
            [.. read.Profiles.Select(profile => new AdoptionProfile(
                profile.Token,
                CameraText.Clean(profile.Name) ?? profile.Token,
                CameraText.Clean(profile.Encoding),
                Positive(profile.Width),
                Positive(profile.Height),
                Positive(profile.FrameRate),
                read.StreamAddresses[profile.Token]))]);

        // The streams' own login, when the camera's stream addresses carried another one.
        adoption.StreamLogin = read.StreamLogin;

        // The certificate the user trusted before the login was sent, kept with the camera.
        adoption.Certificate = found.DeviceService.Scheme == Uri.UriSchemeHttps ? certificates.TrustedForNew(found.DeviceService) : null;
        return Results.Created($"adoptions/{adoption.Id}", Model(adoption));
    }

    private static async Task<IResult> StartManualAsync(HttpContext context, AdoptionService adoptions, CameraStore cameras, HostResolver resolve, TimeProvider time, ILoggerFactory loggers)
    {
        JsonBody.Read<ManualAdoptionRequest> body = await JsonBody.ReadAsync<ManualAdoptionRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        ManualAdoptionRequest request = body.Value!;
        var errors = new List<FieldError>();
        string name = (request.Name ?? string.Empty).Trim();
        // Control and format characters (a right-to-left override, say) are refused, as they are dropped from a camera's own name.
        if (name.Length is 0 or > CameraText.MaxLength || name.Any(letter => char.IsControl(letter) || char.GetUnicodeCategory(letter) == System.Globalization.UnicodeCategory.Format))
        {
            errors.Add(new FieldError("name", $"Give the camera a name of up to {CameraText.MaxLength} characters."));
        }
        else if (cameras.RetiredIds().Any(retired => retired.Id == CameraNaming.Slug(name)))
        {
            errors.Add(new FieldError("name", "A deleted camera with this name still has its recordings; use another name."));
        }

        // A login in a link is taken as if it had been typed into the fields.
        StreamLinksRead links = StreamLinks.Read(request.MainAddress, request.SubAddress, request.Username, request.Password, errors);
        Uri? main = links.Main;
        Uri? sub = links.Sub;
        string userName = links.UserName;
        string password = links.Password;
        LoginErrors(userName, password, errors);
        if (errors.Count > 0 || main is null)
        {
            return Problems.Invalid([.. errors]);
        }

        // The media core dials these addresses, outside the connect-time check of the ONVIF path, so a
        // name is resolved here and every address it has must be on a local network.
        ILogger logger = loggers.CreateLogger(ControlLog.AdoptionCategory);
        var local = new List<FieldError>();
        await Locality(main, "mainAddress", local).ConfigureAwait(false);
        if (sub is not null)
        {
            await Locality(sub, "subAddress", local).ConfigureAwait(false);
        }

        if (local.Count > 0)
        {
            LogRefused(logger, context);
            return Problems.Invalid([.. local]);
        }

        if (adoptions.IsDeviceAlready(null, main))
        {
            return Exists();
        }

        var profiles = new List<AdoptionProfile> { new("manual-main", "Main stream", null, null, null, null, main) };
        if (sub is not null)
        {
            profiles.Add(new AdoptionProfile("manual-sub", "Sub stream", null, null, null, null, sub));
        }

        async Task Locality(Uri address, string path, List<FieldError> found)
        {
            switch (await CameraNetwork.CheckAsync(address.Host, resolve, time, context.RequestAborted).ConfigureAwait(false))
            {
                case HostCheck.NotLocal:
                    found.Add(new FieldError(path, NotLocal));
                    break;
                case HostCheck.DoesNotResolve:
                    found.Add(new FieldError(path, "This name does not resolve on this server; check it, or give the camera's IP address."));
                    break;
                case HostCheck.Local:
                default:
                    break;
            }
        }

        PendingAdoption adoption = adoptions.Begin(null, name, string.Empty, "Added by address", main.Host, userName, password, profiles);

        // Relative to adoptions/manual, so it resolves to adoptions/{id} under any base path.
        return Results.Created(adoption.Id, Model(adoption));
    }

    private static async Task<IResult> AssignRolesAsync(string id, HttpContext context, AdoptionService adoptions)
    {
        JsonBody.Read<AssignRolesModel> body = await JsonBody.ReadAsync<AssignRolesModel>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (adoptions.Find(id) is not { } adoption)
        {
            return Missing();
        }

        try
        {
            return adoptions.AssignRoles(adoption, body.Value!.MainProfileToken, body.Value.SubProfileToken)
                ? Results.Ok(Model(adoption))
                : Problems.Invalid(new FieldError("mainProfileToken", "Both roles must name a stream profile of this camera."));
        }
        catch (AdoptionGoneException)
        {
            return Missing();
        }
    }

    private static async Task<IResult> TestAsync(string id, HttpContext context, AdoptionService adoptions)
    {
        StreamTestOutcome outcome;
        try
        {
            outcome = await adoptions.TestAsync(id, context.RequestAborted).ConfigureAwait(false);
        }
        catch (AdoptionGoneException)
        {
            return Missing();
        }
        catch (MediaUnavailableException)
        {
            return MediaDown("The stream test could not run. Recording of your other cameras may still be running. Try again in a moment.");
        }
        catch (MediaRefusedException error) when (error.LimitReached)
        {
            // The core's words are plain by the contract; a fixed text is kept in case a core says nothing.
            return Problems.Of(StatusCodes.Status409Conflict, Problems.PreviewsBusy, "Too many cameras are being tested at once", "Close another camera wizard, or cancel its adoption, and test again.");
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The client went away; nobody reads an answer.
            return Results.Empty;
        }

        return Results.Ok(new StreamTestModel(
            [.. outcome.Streams.Select(stream => new StreamTestResultModel(
                stream.Role,
                stream.Connected,
                stream.Codec,
                stream.Width,
                stream.Height,
                stream.FrameRate,
                stream.GopSeconds,
                stream.BitsPerSecond is { } bits ? Math.Round(bits / 1000, 0) : null,
                stream.Problem))],
            outcome.StorageBytesPerDay,
            outcome.Passed));
    }

    private static async Task<IResult> ConfirmAsync(string id, HttpContext context, AdoptionService adoptions, SettingsStore settings, MediaLink link, CameraStates states, CameraCertificateWatch watch, CameraRefresh audio, IHostApplicationLifetime lifetime)
    {
        // The body is optional: without one the camera keeps the name it gave itself.
        string? chosenName = null;
        if (context.Request.ContentLength is > 0 || context.Request.HasJsonContentType())
        {
            JsonBody.Read<ConfirmAdoptionRequest> body = await JsonBody.ReadAsync<ConfirmAdoptionRequest>(context, MaxBodyBytes).ConfigureAwait(false);
            if (body.Problem is not null)
            {
                return body.Problem;
            }

            if (body.Value!.Name is { } given)
            {
                chosenName = given.Trim();
                if (chosenName.Length is 0 or > CameraText.MaxLength || chosenName.Any(letter => char.IsControl(letter) || char.GetUnicodeCategory(letter) == System.Globalization.UnicodeCategory.Format))
                {
                    return Problems.Invalid(new FieldError("name", $"Give the camera a name of up to {CameraText.MaxLength} characters."));
                }
            }
        }

        ConfirmOutcome outcome;
        try
        {
            outcome = await adoptions.ConfirmAsync(id, context.RequestAborted, chosenName, context.SignedInUser()?.Id).ConfigureAwait(false);
        }
        catch (AdoptionGoneException)
        {
            return Missing();
        }
        catch (ArgumentException)
        {
            // The store's message may name the id; the camera's own text is what it refused.
            return Problems.Of(StatusCodes.Status422UnprocessableEntity, Problems.Validation, "The camera cannot be stored as it describes itself", "Add it by its stream addresses instead.");
        }

        switch (outcome.Refusal)
        {
            case ConfirmRefusal.NotTested:
                return Problems.Of(StatusCodes.Status409Conflict, Problems.AdoptionNotTested, "Test the streams before recording starts", "Recording starts only after every assigned stream delivered a picture in the test.");
            case ConfirmRefusal.CameraExists:
                return Exists();
            case ConfirmRefusal.IdTaken:
                return Problems.Of(StatusCodes.Status409Conflict, Problems.CameraExists, "Another camera took this camera's id a moment ago", "Press Start recording again: the camera gets the next free id.");
            case ConfirmRefusal.IdRetired:
                return Problems.Of(StatusCodes.Status409Conflict, Problems.CameraIdRetired, "A deleted camera with this name still has its recordings", "Press Start recording again: the camera gets the next free id. A camera added by its stream addresses can be given another name.");
            case ConfirmRefusal.None:
            default:
                break;
        }

        CameraRecord camera = outcome.Camera!;
        context.Record(AuditActions.DeviceAdded, $"{context.SignedInUser()?.Name ?? "-"} added {camera.Name}.", camera.Id);

        // The camera's audio is read once it is stored, with its id and its streams fixed, and the wanted camera settings are applied:
        // in the background, bounded and stopped with the server, never awaited here and never a reason for the adoption to fail.
        _ = audio.StartAdopted(camera.Id, lifetime.ApplicationStopping);
        MediaLinkSnapshot known = link.Snapshot;

        // An HTTPS camera has its certificate looked at from now on.
        watch.Wake();

        // Relative to adoptions/{id}/confirm, so it resolves to devices/{id} under any base path.
        return Results.Created($"../../devices/{camera.Id}", states.Model(camera, known, settings.Snapshot().Resolve(camera.Id).Settings));
    }

    private static AdoptionModel Model(PendingAdoption adoption)
    {
        StreamRoles roles;
        lock (adoption.Gate)
        {
            roles = adoption.Roles;
        }

        return new(
            adoption.Id,
            new DiscoveredCameraModel(adoption.Found?.Id ?? "manual", adoption.Name, CameraText.Clean($"{adoption.Manufacturer} {adoption.Model}") ?? DiscoveryCache.UnknownModel, adoption.Host, adoption.Found?.DeviceService.Port, adoption.Found?.DeviceService.Scheme == Uri.UriSchemeHttps),
            [.. adoption.Profiles.Select(profile => new StreamProfileModel(profile.Token, profile.Name, profile.Codec, profile.Width, profile.Height, profile.FrameRate))],
            new StreamRolesModel(roles.Main, roles.Sub));
    }

    private static IResult Unreachable(string title, string detail) =>
        Problems.Of(StatusCodes.Status422UnprocessableEntity, Problems.CameraUnreachable, title, detail);

    private const string NotLocal = "The server only reaches cameras on your local network: a private address (such as 192.168.x.x or 10.x.x.x) or a name that resolves to one.";

    /// <summary>Adds what is wrong with a login to <paramref name="errors"/>. No message repeats either value.</summary>
    private static void LoginErrors(string? userName, string? password, List<FieldError> errors)
    {
        if ((userName?.Length ?? 0) > MaxLoginLength || (userName?.Any(char.IsControl) ?? false))
        {
            errors.Add(new FieldError("username", $"A user name is at most {MaxLoginLength} characters, without control characters."));
        }

        if ((password?.Length ?? 0) > MaxLoginLength)
        {
            errors.Add(new FieldError("password", $"A password is at most {MaxLoginLength} characters."));
        }

        if (string.IsNullOrEmpty(userName) && !string.IsNullOrEmpty(password))
        {
            // An empty user name means the camera asks for no login: the password would never be used.
            errors.Add(new FieldError("username", "A password needs a user name; leave both empty for a camera that asks for no login."));
        }
    }

    private static int? Positive(int? value) => value is > 0 ? value : null;

    private static void LogRefused(ILogger logger, HttpContext context)
    {
        System.Net.IPAddress? source = ClientAddress.Of(context);
        ControlLog.CameraAddressRefused(logger, source);
    }
}
