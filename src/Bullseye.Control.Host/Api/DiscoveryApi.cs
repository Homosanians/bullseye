using System.Net;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;

namespace Bullseye.Control.Host.Api;

/// <summary>What the wizard knows of the box's own networks, for the network scan it offers. A test sets its own.</summary>
/// <param name="OwnAddresses">The box's own IPv4 addresses (<see cref="ScanRange.OwnAddresses"/>).</param>
/// <param name="InContainer">True when the box runs in a container, where its own network is a bridge, not the cameras' LAN.</param>
/// <param name="OwnInterfaces">The box's own IPv4 interfaces with their real prefix lengths; absent, each address counts as a /24.</param>
public sealed record ScanNetworkFacts(Func<IEnumerable<IPAddress>> OwnAddresses, bool InContainer, Func<IEnumerable<OwnInterface>>? OwnInterfaces = null)
{
    /// <summary>The box's own IPv4 interfaces.</summary>
    public IEnumerable<OwnInterface> Interfaces() =>
        OwnInterfaces?.Invoke() ?? OwnAddresses().Select(address => new OwnInterface(address, ScanRange.DefaultPrefix));
}

/// <summary>
/// Step 1 of the wizard: cameras on the LAN by WS-Discovery; one camera by its address for
/// another subnet, on the port given or on the known ONVIF ports; and, when those find nothing,
/// a scan of one camera's ports or of a private network. Only addresses on a local network are
/// reached (<see cref="CameraNetwork"/>): a typed address literal or range that is not one is
/// refused before anything is sent, and a name is judged by what it resolves to when the
/// connection is made.
/// </summary>
public static class DiscoveryApi
{
    /// <summary>How long discovery listens for answers.</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(3);

    /// <summary>The most cameras one discovery lists.</summary>
    public const int MaxListed = 128;

    /// <summary>The largest body of a probe or a scan.</summary>
    public const int MaxBodyBytes = 1024;

    private const string AddressRule = "Give the camera's IP address or host name on your local network, optionally with a port (such as 192.168.1.20:8899).";

    private const string PortRule = "Give a port from 1 to 65535, or leave it empty to try the usual ONVIF ports.";

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("discovery/cameras", async (CameraDiscovery discover, DiscoveryCache cache, CameraStore cameras, SettingsStore settings, ILoggerFactory loggers, CancellationToken cancellation) =>
        {
            // Multicast discovery switched off in Settings › Finding cameras: no probe
            // is sent at all, and only what scans found is listed.
            IReadOnlyList<DiscoveredDevice> devices = settings.ResolveGlobal().Settings.Multicast
                ? await discover(Wait, cancellation).ConfigureAwait(false)
                : [];
            IReadOnlyList<CameraRecord> adopted = cameras.List();
            var listed = new List<DiscoveredCameraModel>();
            var listedCameras = new List<FoundCamera>();
            int refused = 0;
            int already = 0;
            foreach (DiscoveredDevice device in devices)
            {
                // The address came in a multicast reply, which anyone on the network can send.
                if (!DeviceServices.IsUsable(device.DeviceService) || !CameraNetwork.MayTry(device.DeviceService.Host))
                {
                    refused++;
                    continue;
                }

                if (AdoptionService.IsDeviceAlready(adopted, device.DeviceService))
                {
                    already++;
                    continue;
                }

                if (listed.Count < MaxListed && !listedCameras.Any(known => DeviceServices.SameCamera(known.DeviceService, device.DeviceService)))
                {
                    FoundCamera found = cache.Remember(device.DeviceService, device.Name, device.Hardware);
                    listedCameras.Add(found);
                    listed.Add(Model(found));
                }
            }

            // What a scan found in the last half hour is on the same list, once per host and port:
            // a camera multicast found too is listed as multicast named it.
            foreach (FoundCamera found in cache.FoundByScans())
            {
                if (listed.Count < MaxListed
                    && !AdoptionService.IsDeviceAlready(adopted, found.DeviceService)
                    && !listedCameras.Any(known => DeviceServices.SameCamera(known.DeviceService, found.DeviceService)))
                {
                    listedCameras.Add(found);
                    listed.Add(Model(found));
                }
            }

            ILogger logger = loggers.CreateLogger(ControlLog.AdoptionCategory);
            int count = devices.Count;
            ControlLog.DiscoveryListed(logger, count, listed.Count, refused, already);
            return new ListModel<DiscoveredCameraModel>(listed);
        })
        .WithName("DiscoverCameras").WithTags("Adoption")
        .RequireAccess(AccessAction.AddCamera)
        .Produces<ListModel<DiscoveredCameraModel>>();

        api.MapPost("discovery/probe", ProbeAsync)
        .WithName("ProbeCamera").WithTags("Adoption")
        .RequireAccess(AccessAction.AddCamera)
        .TakesJson<ProbeRequest>()
        .Produces<DiscoveredCameraModel>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Not {id}: RequireAccess reads a route value of that name as an adopted camera's id.
        api.MapPost("discovery/cameras/{cameraId}/certificate", TrustCertificateAsync)
        .WithName("TrustFoundCameraCertificate").WithTags("Adoption")
        .RequireAccess(AccessAction.AddCamera)
        .TakesJson<TrustCertificateRequest>()
        .Produces<DiscoveredCameraModel>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapGet("discovery/networks", (ControlOptions options, ScanNetworkFacts facts, SettingsStore settings, CameraStore cameras, DiscoveryCache cache) =>
            Networks(options, facts, settings.ResolveGlobal().Settings, [.. cameras.List().Select(camera => camera.Host), .. cache.Cameras().Select(found => found.DeviceService.Host)]))
        .WithName("ScanNetworks").WithTags("Adoption")
        .RequireAccess(AccessAction.AddCamera)
        .Produces<ScanNetworksModel>();

        api.MapPost("discovery/scan", StartScanAsync)
        .WithName("StartScan").WithTags("Adoption")
        .RequireAccess(AccessAction.AddCamera)
        .TakesJson<ScanRequest>()
        .Produces<ScanModel>(StatusCodes.Status202Accepted)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapGet("discovery/scan", (CameraScanner scanner) =>
            scanner.Current() is { } scan ? Results.Ok(Model(scan)) : Problems.Missing("A scan"))
        .WithName("GetScan").WithTags("Adoption")
        .RequireAccess(AccessAction.AddCamera)
        .Produces<ScanModel>()
        .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapDelete("discovery/scan", (CameraScanner scanner) =>
        {
            // Idempotent: a scan that has ended, or none at all, is as cancelled as it gets.
            scanner.Cancel();
            return Results.NoContent();
        })
        .WithName("CancelScan").WithTags("Adoption")
        .RequireAccess(AccessAction.AddCamera)
        .Produces(StatusCodes.Status204NoContent);
    }

    /// <summary>
    /// What the window offers to scan. The range set in Settings comes first; then the network the box
    /// really is on, with the prefix length of its interface (a /24 when that is wider than a /16 or
    /// narrower than a /30); only when no LAN interface is visible, the address from
    /// <c>BULLSEYE_CERT_ADDRESSES</c> as a /24. A box in a container on Docker's default bridge sees
    /// only 172.16.0.0/12 networks, which are not the cameras' LAN.
    /// </summary>
    internal static ScanNetworksModel Networks(ControlOptions options, ScanNetworkFacts facts, EffectiveSettings strategy, IEnumerable<string> cameraHosts)
    {
        // Virtual interfaces (Docker, VM, VPN) are no LAN; the one with the default gateway comes first, then the system's own order.
        IReadOnlyList<OwnInterface> interfaces = [.. facts.Interfaces()
            .Where(own => own.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !ScanRange.IsVirtualInterface(own.Name))
            .OrderByDescending(own => own.HasGateway)
            .ThenBy(own => own.Order)];
        // Inside a container, Docker's 172.16.0.0/12 networks are the bridge; outside one a 172.16 network can be the LAN.
        IReadOnlyList<OwnInterface> lanInterfaces = [.. facts.InContainer ? interfaces.Where(own => !IsContainerBridge(own.Address)) : interfaces];
        IReadOnlyList<ScanRange> own24 = ScanRange.Suggestions([], interfaces.Select(own => own.Address));
        IReadOnlyList<ScanRange> lan24 = ScanRange.Suggestions([], lanInterfaces.Select(own => own.Address));
        IReadOnlyList<ScanRange> fromCertificate = ScanRange.Suggestions(options.CertificateAddresses, []);
        bool seesLan = !facts.InContainer || lanInterfaces.Count > 0;

        OwnInterface? primary = !seesLan ? null : lanInterfaces.Count > 0 ? lanInterfaces[0] : interfaces.Count > 0 ? interfaces[0] : null;
        ScanRange? real = null;
        if (primary is not null)
        {
            int prefix = primary.PrefixLength is >= ScanRange.LargestPrefix and <= 30 ? primary.PrefixLength : ScanRange.DefaultPrefix;
            real = ScanRange.Parse(ScanRange.Of(primary.Address, prefix).ToString()) ?? ScanRange.Parse(ScanRange.Of(primary.Address, ScanRange.DefaultPrefix).ToString());
        }

        IReadOnlyList<ScanRange>? configured = ScanRanges.Parse(strategy.NetworkScanRange);
        string? suggested = configured is not null
            ? string.Join(',', configured)
            : (real ?? (fromCertificate.Count > 0 ? fromCertificate[0] : null))?.ToString();

        // The /24s that hold cameras already found or adopted: where the cameras are, when the box's network is wide.
        IReadOnlyList<ScanRange> cameraNetworks = [.. ScanRange.Suggestions([], cameraHosts
            .Select(host => IPAddress.TryParse(host.Trim('[', ']'), out IPAddress? address) ? address : null)
            .OfType<IPAddress>())
            .Take(ScanRanges.MaxRanges)];
        return new ScanNetworksModel(
            suggested,
            [.. lan24.Concat(own24.Except(lan24)).Select(range => range.ToString())],
            // The box cannot see a LAN interface (it is no matter that it is in a container).
            !seesLan,
            strategy.Multicast,
            strategy.NetworkScan && suggested is not null,
            strategy.NetworkScan,
            [.. cameraNetworks.Select(range => range.ToString())]);
    }

    /// <summary>True for a network in Docker's default bridge pool (172.16.0.0/12).</summary>
    private static bool IsContainerBridge(IPAddress address)
    {
        byte[] bytes = address.GetAddressBytes();
        return bytes[0] == 172 && bytes[1] is >= 16 and <= 31;
    }

    public static DiscoveredCameraModel Model(FoundCamera camera, IReadOnlyList<PortAnswer>? tried = null, CameraCertificate? certificate = null)
    {
        ArgumentNullException.ThrowIfNull(camera);
        return new(
            camera.Id,
            camera.Name,
            camera.Model,
            camera.DeviceService.Host,
            camera.DeviceService.Port,
            camera.DeviceService.Scheme == Uri.UriSchemeHttps,
            tried is null ? null : Tried(tried),
            CertificateModel.Of(certificate));
    }

    /// <summary>
    /// 422 <see cref="Problems.CameraCertificateUntrusted"/> for a camera that presented a certificate the
    /// box does not trust, with what the box saw. Under trust on first use the user may
    /// trust it by the camera's id; under "require a trusted certificate" it says what can be changed.
    /// </summary>
    public static IResult CertificateProblem(FoundCamera camera, SeenCertificate seen, CameraTlsTrust trust, IReadOnlyList<PortAnswer>? tried = null)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(seen);
        bool canTrust = trust == CameraTlsTrust.TrustOnFirstUse;
        var extensions = new Dictionary<string, object?>
        {
            ["cameraId"] = camera.Id,
            ["certificate"] = CertificateModel.Of(seen.Certificate),
            ["canTrust"] = canTrust,
            ["changed"] = seen.Verdict == CertificateVerdict.Changed,
        };
        if (tried is not null)
        {
            extensions["tried"] = Tried(tried);
        }

        return canTrust
            ? Problems.Of(
                StatusCodes.Status422UnprocessableEntity,
                Problems.CameraCertificateUntrusted,
                seen.Verdict == CertificateVerdict.Changed ? "The camera presents another certificate than the one you trusted" : "Check the camera's certificate",
                "The camera answers over HTTPS with a certificate this server does not know yet. Compare its fingerprint with the one the camera's own web page or label shows; once you trust it, Bullseye accepts only this certificate from the camera.",
                extensions: extensions)
            : Problems.Of(
                StatusCodes.Status422UnprocessableEntity,
                Problems.CameraCertificateUntrusted,
                "The camera's certificate is not trusted",
                "The camera answers over HTTPS with a certificate from no authority this server trusts, and Settings require a trusted certificate, so it cannot be added this way.",
                hints:
                [
                    "Give the camera a certificate from an authority this server trusts.",
                    "Or set Certificate trust to \"Trust on first use\" in Settings › Cameras, then check the camera's fingerprint here.",
                    "Or give the camera's plain HTTP ONVIF port, if it has one.",
                ],
                extensions: extensions);
    }

    public static ScanModel Model(ScanSnapshot scan)
    {
        ArgumentNullException.ThrowIfNull(scan);
        return new(
            scan.Kind == ScanKind.Ports ? "ports" : "network",
            scan.State switch
            {
                ScanState.Running => "running",
                ScanState.Done => "done",
                ScanState.Cancelled => "cancelled",
                _ => "failed",
            },
            scan.Done,
            scan.Total,
            [.. scan.Found.Select(camera => Model(camera))],
            scan.Message,
            scan.Kind == ScanKind.Ports && scan.State != ScanState.Running ? scan.OpenPorts : null);
    }

    private static PortTriedModel[] Tried(IReadOnlyList<PortAnswer> tried) =>
        [.. tried.Select(answer => new PortTriedModel(answer.Port, answer.DeviceService.Scheme == Uri.UriSchemeHttps, OnvifPorts.WireName(answer.Kind), OnvifPorts.Words(answer)))];

    /// <summary>The problem for an address the wizard does not reach. It does not repeat the address.</summary>
    public static IResult NotLocal(string path) => Problems.Invalid(new FieldError(path, "The server only reaches cameras on your local network: a private address (such as 192.168.x.x or 10.x.x.x) or a name that resolves to one."));

    private static async Task<IResult> ProbeAsync(HttpContext context, OnvifCameraReader reader, OnvifPortCheck check, DiscoveryCache cache, AdoptionService adoptions, CameraCertificates certificates, SettingsStore settings, ILoggerFactory loggers)
    {
        JsonBody.Read<ProbeRequest> body = await JsonBody.ReadAsync<ProbeRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        ProbeRequest request = body.Value!;
        if (DeviceServices.FromTyped(request.Address) is not { } typed)
        {
            return Problems.Invalid(new FieldError("address", AddressRule));
        }

        int? port = DeviceServices.NamesPort(request.Address) ? typed.Port : null;
        if (request.Port is { } given)
        {
            if (given is < 1 or > 65535 || (port is { } inAddress && inAddress != given))
            {
                return Problems.Invalid(new FieldError("port", given is < 1 or > 65535 ? PortRule : "The address names another port than the port field. Give the port once."));
            }

            port = given;
        }

        ILogger logger = loggers.CreateLogger(ControlLog.AdoptionCategory);
        if (!CameraNetwork.MayTry(typed.Host))
        {
            LogRefused(logger, context);
            return NotLocal("address");
        }

        IReadOnlyList<Uri> candidates = OnvifPorts.Candidates(typed, port);
        if (port is not null && adoptions.IsDeviceAlready(candidates[0], null))
        {
            return AdoptionApi.Exists();
        }

        PortSearch search;
        try
        {
            search = await OnvifPorts.FindAsync(candidates, check, context.RequestAborted).ConfigureAwait(false);
        }
        catch (CameraAddressRefusedException)
        {
            LogRefused(logger, context);
            return NotLocal("address");
        }

        if (search.Found is null && search.Tried.FirstOrDefault(answer => answer.OffersCertificate) is { } secure)
        {
            // HTTPS with a certificate the box does not trust: maybe the camera's ONVIF, which the
            // box asks nothing more of until the user trusts the certificate.
            if (adoptions.IsDeviceAlready(secure.DeviceService, null))
            {
                return AdoptionApi.Exists();
            }

            FoundCamera untrusted = cache.Remember(secure.DeviceService, null, null);
            return CertificateProblem(untrusted, secure.Certificate!, settings.ResolveGlobal().Settings.TlsTrust, search.Tried);
        }

        if (search.Found is not { } found)
        {
            ControlLog.ProbeFoundNothing(logger, search.Tried.Count);
            return Problems.Of(
                StatusCodes.Status422UnprocessableEntity,
                Problems.CameraUnreachable,
                "No camera answered at that address",
                OnvifPorts.Explain(search.Tried),
                hints: port is null
                    ? ["Check the address, that ONVIF is switched on in the camera, and that this server can reach it.", "If the camera's ONVIF service is on another port, give that port, or scan this camera's ports."]
                    : ["Check the address and the port, that ONVIF is switched on in the camera, and that this server can reach it."],
                extensions: new Dictionary<string, object?> { ["tried"] = Tried(search.Tried) });
        }

        if (adoptions.IsDeviceAlready(found.DeviceService, null))
        {
            return AdoptionApi.Exists();
        }

        string? identity = null;
        if (found.Kind == PortAnswerKind.Onvif)
        {
            try
            {
                DeviceInformation? information = await reader.IdentifyAsync(found.DeviceService, context.RequestAborted).ConfigureAwait(false);
                identity = information is null ? null : $"{information.Manufacturer} {information.Model}".Trim();
            }
            catch (OnvifException error) when (CameraNetwork.IsRefusal(error))
            {
                LogRefused(logger, context);
                return NotLocal("address");
            }
            catch (OnvifException error)
            {
                // It answered ONVIF a moment ago: known by its address until the login.
                ControlLog.CameraNotRead(logger, error.Failure);
            }
        }

        return Results.Ok(Model(cache.Remember(found.DeviceService, identity, identity), search.Tried, certificates.TrustedForNew(found.DeviceService)));
    }

    /// <summary>
    /// Trusts the certificate a found camera presented: the one the box saw, when it is
    /// the one the user was shown; the body's fingerprint only names which. Then the camera is asked
    /// who it is, over the pinned connection.
    /// </summary>
    private static async Task<IResult> TrustCertificateAsync(string cameraId, HttpContext context, DiscoveryCache cache, CameraCertificates certificates, OnvifCameraReader reader, AdoptionService adoptions, SettingsStore settings, TimeProvider time, ILoggerFactory loggers)
    {
        JsonBody.Read<TrustCertificateRequest> body = await JsonBody.ReadAsync<TrustCertificateRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (cache.Find(cameraId) is not { } found || found.DeviceService.Scheme != Uri.UriSchemeHttps)
        {
            return Problems.Missing("The camera");
        }

        if (adoptions.IsDeviceAlready(found.DeviceService, null))
        {
            return AdoptionApi.Exists();
        }

        CertificateTrustOutcome outcome = certificates.TrustForNew(found.DeviceService, body.Value!.Sha256);
        switch (outcome.Result)
        {
            case CertificateTrustResult.TrustRequired:
                return Problems.Of(
                    StatusCodes.Status422UnprocessableEntity,
                    Problems.CameraCertificateUntrusted,
                    "The camera's certificate is not trusted",
                    "Settings require a certificate from an authority this server trusts, so a fingerprint cannot be trusted instead.",
                    hints: ["Give the camera a certificate the server trusts.", "Or set Certificate trust to \"Trust on first use\" in Settings › Cameras."],
                    extensions: new Dictionary<string, object?> { ["cameraId"] = found.Id, ["canTrust"] = false });
            case CertificateTrustResult.NothingOffered:
            case CertificateTrustResult.NotTheOneShown:
            case CertificateTrustResult.NoSuchCamera:
                return Problems.Of(
                    StatusCodes.Status409Conflict,
                    Problems.CertificateNotShown,
                    "That is not the certificate the camera presents",
                    "Nothing was trusted. Look for the camera again and check the fingerprint it shows then.",
                    extensions: new Dictionary<string, object?> { ["certificate"] = CertificateModel.Of(outcome.Certificate) });
            case CertificateTrustResult.Trusted:
            default:
                break;
        }

        ILogger logger = loggers.CreateLogger(ControlLog.AdoptionCategory);
        ControlLog.CertificateTrusted(logger, context.SignedInUser()?.Name ?? "-", outcome.Certificate!.Sha256, "a camera being added");

        // A camera known by its address only is named by its id: an address is never recorded.
        context.Record(AuditActions.DeviceChanged, $"{context.SignedInUser()?.Name ?? "-"} trusted a new certificate for {(found.NamedByAddress ? found.Id : found.Name)}.");
        DateTimeOffset trustedAt = time.GetUtcNow();
        string? identity = null;
        try
        {
            DeviceInformation? information = await reader.IdentifyAsync(found.DeviceService, context.RequestAborted).ConfigureAwait(false);
            identity = information is null ? null : $"{information.Manufacturer} {information.Model}".Trim();
        }
        catch (OnvifException error) when (OnvifCameraReader.IsCertificateRefusal(error)
            && reader.RefusedCertificate(found.DeviceService, trustedAt) is { } again)
        {
            // It presented yet another certificate meanwhile.
            return CertificateProblem(found, again, settings.ResolveGlobal().Settings.TlsTrust);
        }
        catch (OnvifException error)
        {
            // Not ONVIF after all, or not now: known by its address until the login says more.
            ControlLog.CameraNotRead(logger, error.Failure);
        }

        return Results.Ok(Model(cache.Remember(found.DeviceService, identity, identity), certificate: outcome.Certificate));
    }

    private static async Task<IResult> StartScanAsync(HttpContext context, CameraScanner scanner, HostResolver resolve, TimeProvider time, ILoggerFactory loggers)
    {
        JsonBody.Read<ScanRequest> body = await JsonBody.ReadAsync<ScanRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        ScanRequest request = body.Value!;
        ILogger logger = loggers.CreateLogger(ControlLog.AdoptionCategory);
        ScanSnapshot? started;
        switch (request.Kind)
        {
            case "ports":
                if (DeviceServices.FromTyped(request.Address) is not { } typed || DeviceServices.NamesPort(request.Address))
                {
                    return Problems.Invalid(new FieldError("address", "Give the camera's IP address or host name on your local network, without a port."));
                }

                if (await LocalAddressAsync(typed.Host, resolve, time, context.RequestAborted).ConfigureAwait(false) is not { } address)
                {
                    LogRefused(logger, context);
                    return NotLocal("address");
                }

                started = scanner.StartPorts(address);
                break;
            case "network":
                if (ScanRanges.Parse(request.Range) is not { } ranges)
                {
                    return Problems.Invalid(new FieldError("range", ScanRanges.Rule));
                }

                started = scanner.StartNetwork(ranges);
                break;
            default:
                return Problems.Invalid(new FieldError("kind", "Give the kind of scan: ports or network."));
        }

        return started is null
            ? Problems.Of(StatusCodes.Status409Conflict, Problems.ScanRunning, "A scan is running already", "The server runs one scan at a time. Wait for it, or cancel it first.")
            : Results.Json(Model(started), statusCode: StatusCodes.Status202Accepted);
    }

    /// <summary>The address to scan for a host: a literal the wizard may reach, or the first address of a name every address of which it may. Null otherwise.</summary>
    private static async Task<IPAddress?> LocalAddressAsync(string host, HostResolver resolve, TimeProvider time, CancellationToken cancellation)
    {
        string bare = host.Trim('[', ']');
        if (await CameraNetwork.CheckAsync(host, resolve, time, cancellation).ConfigureAwait(false) != HostCheck.Local)
        {
            return null;
        }

        if (IPAddress.TryParse(bare, out IPAddress? literal))
        {
            return literal.IsIPv4MappedToIPv6 ? literal.MapToIPv4() : literal;
        }

        try
        {
            IPAddress[] addresses = await resolve(bare.TrimEnd('.'), cancellation).ConfigureAwait(false);
            return addresses.FirstOrDefault(CameraNetwork.MayReach);
        }
        catch (Exception error) when (error is System.Net.Sockets.SocketException or ArgumentException)
        {
            return null;
        }
    }

    private static void LogRefused(ILogger logger, HttpContext context)
    {
        IPAddress? source = ClientAddress.Of(context);
        ControlLog.CameraAddressRefused(logger, source);
    }
}
