using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Cameras;
using Bullseye.Control.Host.Adoption;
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
    public const int MaxAddressLength = 2048;

    /// <summary>The longest user name or password of a camera.</summary>
    public const int MaxLoginLength = 256;

    private static readonly string[] LoginHints =
    [
        "ONVIF is switched off on the camera",
        "The camera needs a separate ONVIF user",
        "The camera expects a different authentication mode",
    ];

    /// <summary>The detail of <see cref="Problems.CameraLoginInAddress"/>: there is no way round it in this version.</summary>
    public const string LoginInAddressDetail = "The camera puts its login into its stream address over ONVIF, where this version of Bullseye does not take it out. Add the camera with \"Camera without ONVIF\" instead: a stream link with the login before the host (rtsp://user:password@host/...) or in its query is taken.";

    private const string LoginRule = "This address holds a login where it cannot be taken out (in the path or after a #). Put the user name and password in the login fields, or in the link before the host (rtsp://user:password@host/...).";

    private const string AddressRule = "Must be an rtsp:// or rtsps:// address with a host.";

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

    private static IResult Missing() => Problems.Missing("The adoption");

    private static async Task<IResult> StartAsync(HttpContext context, DiscoveryCache cache, OnvifCameraReader reader, AdoptionService adoptions, HostResolver resolve, TimeProvider time, ILoggerFactory loggers)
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
                return Unreachable("The camera is not on a local network", "The box only reaches cameras on your local network.");
            case HostCheck.DoesNotResolve:
                return Unreachable("The camera's name does not resolve", "Check the name, or find the camera by its IP address.");
            case HostCheck.Local:
            default:
                break;
        }

        string userName = request.Username ?? string.Empty;
        string password = request.Password ?? string.Empty;
        ReadCamera read;
        try
        {
            read = await reader.ReadAsync(found.DeviceService, userName, password, context.RequestAborted).ConfigureAwait(false);
        }
        catch (OnvifException error) when (error.IsLoginRefused)
        {
            ControlLog.CameraLoginRefused(logger, error.Failure);
            return Problems.Of(StatusCodes.Status422UnprocessableEntity, Problems.CameraLoginRefused, "The camera refused the login", "Check the user name and password, then the usual causes:", LoginHints);
        }
        catch (OnvifException error) when (error.Failure == OnvifFailure.StreamAddressHoldsLogin)
        {
            ControlLog.CameraNotRead(logger, error.Failure);
            return Problems.Of(StatusCodes.Status422UnprocessableEntity, Problems.CameraLoginInAddress, "The camera puts its login in the stream address", LoginInAddressDetail);
        }
        catch (OnvifException error) when (CameraNetwork.IsRefusal(error))
        {
            LogRefused(logger, context);
            return Unreachable("The camera is not on a local network", "The box only reaches cameras on your local network.");
        }
        catch (OnvifException error) when (error.Failure == OnvifFailure.Unreachable)
        {
            ControlLog.CameraNotRead(logger, error.Failure);
            return Unreachable("The camera stopped answering", "Check that it is still switched on and that this box can reach it.");
        }
        catch (OnvifException error)
        {
            // Never the exception's message: it names HTTP statuses and the camera's address.
            ControlLog.CameraNotRead(logger, error.Failure);
            return Unreachable("The camera could not be read", "It answered, but not with an H.264 or H.265 stream this box can record. Check its stream settings, or add it by its stream addresses.");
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

        Uri? main = StreamAddress(request.MainAddress, "mainAddress", errors, out StreamLogin.Taken? mainLogin);
        StreamLogin.Taken? subLogin = null;
        Uri? sub = request.SubAddress is null ? null : StreamAddress(request.SubAddress, "subAddress", errors, out subLogin);

        // A login in a link is taken as if it had been typed into the fields.
        string userName = request.Username ?? string.Empty;
        string password = request.Password ?? string.Empty;
        foreach ((StreamLogin.Taken? taken, string field) in new[] { (mainLogin, "mainAddress"), (subLogin, "subAddress") })
        {
            if (taken is not { UserName: { } linkUser })
            {
                continue;
            }

            string linkPassword = taken.Password ?? string.Empty;
            if (userName.Length == 0 && password.Length == 0)
            {
                userName = linkUser;
                password = linkPassword;
            }
            else if (userName != linkUser || password != linkPassword)
            {
                errors.Add(new FieldError(field, "This link holds another login than the login fields. Give the login once: in the link or in the fields."));
            }
        }

        foreach ((Uri? address, string field) in new[] { (main, "mainAddress"), (sub, "subAddress") })
        {
            if (address is not null && StreamLogin.HasPlaceholders(address) && userName.Length == 0)
            {
                errors.Add(new FieldError(field, "This link has a place for the login; give the user name and password in the login fields."));
            }
        }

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
                    found.Add(new FieldError(path, "This name does not resolve on this box; check it, or give the camera's IP address."));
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

    private static async Task<IResult> ConfirmAsync(string id, HttpContext context, AdoptionService adoptions, SettingsStore settings, MediaLink link)
    {
        ConfirmOutcome outcome;
        try
        {
            outcome = await adoptions.ConfirmAsync(id, context.RequestAborted).ConfigureAwait(false);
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
        MediaLinkSnapshot known = link.Snapshot;
        // Relative to adoptions/{id}/confirm, so it resolves to devices/{id} under any base path.
        return Results.Created($"../../devices/{camera.Id}", DeviceApi.Model(camera, known.Reachable ? known.Status : null, settings.Snapshot().Resolve(camera.Id).Settings));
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

    private const string NotLocal = "The box only reaches cameras on your local network: a private address (such as 192.168.x.x or 10.x.x.x) or a name that resolves to one.";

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

    /// <summary>
    /// An rtsp:// or rtsps:// address with a host. A login before the host or in the query is taken
    /// out (<see cref="StreamLogin.Take"/>) and handed back in <paramref name="login"/>; a login
    /// anywhere else is refused. The address and the login are never repeated in a problem.
    /// </summary>
    private static Uri? StreamAddress(string? typed, string field, List<FieldError> errors, out StreamLogin.Taken? login)
    {
        login = null;
        string text = (typed ?? string.Empty).Trim();
        if (text.Length is > 0 and <= MaxAddressLength && !text.Any(letter => char.IsControl(letter) || char.IsWhiteSpace(letter)))
        {
            StreamLogin.Taken taken = StreamLogin.Take(text);
            if (taken.Conflict)
            {
                errors.Add(new FieldError(field, "This link holds two different logins, before the host and in the query. Give one."));
                return null;
            }

            text = taken.Address;
            login = taken.UserName is null ? null : taken;
        }

        if (text.Length is > 0 and <= MaxAddressLength
            && !text.Any(letter => char.IsControl(letter) || char.IsWhiteSpace(letter))
            && Uri.TryCreate(text, UriKind.Absolute, out Uri? address)
            && address.Scheme is "rtsp" or "rtsps"
            && address.Host.Length > 0
            && address.UserInfo.Length == 0
            && Uri.CheckHostName(address.Host) != UriHostNameType.Unknown)
        {
            // The media core refuses an address that holds a login (CoreConfiguration), by this same rule.
            if (Bullseye.Diagnostics.SecretRedactor.HoldsLogin(address))
            {
                errors.Add(new FieldError(field, LoginRule));
                return null;
            }

            return address;
        }

        errors.Add(new FieldError(field, AddressRule));
        return null;
    }

    private static int? Positive(int? value) => value is > 0 ? value : null;

    private static void LogRefused(ILogger logger, HttpContext context)
    {
        System.Net.IPAddress? source = ClientAddress.Of(context);
        ControlLog.CameraAddressRefused(logger, source);
    }
}
