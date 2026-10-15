using System.Net;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;

namespace Bullseye.Control.Host.Api;

/// <summary>What the wizard knows of the box's own networks, for the network scan it offers. A test sets its own.</summary>
/// <param name="OwnAddresses">The box's own IPv4 addresses (<see cref="ScanRange.OwnAddresses"/>).</param>
/// <param name="InContainer">True when the box runs in a container, where its own network is a bridge, not the cameras' LAN.</param>
public sealed record ScanNetworkFacts(Func<IEnumerable<IPAddress>> OwnAddresses, bool InContainer);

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

        api.MapGet("discovery/cameras", async (CameraDiscovery discover, DiscoveryCache cache, CameraStore cameras, ILoggerFactory loggers, CancellationToken cancellation) =>
        {
            IReadOnlyList<DiscoveredDevice> devices = await discover(Wait, cancellation).ConfigureAwait(false);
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

        api.MapGet("discovery/networks", (ControlOptions options, ScanNetworkFacts facts) =>
        {
            IReadOnlyList<ScanRange> own = ScanRange.Suggestions([], facts.OwnAddresses());
            IReadOnlyList<ScanRange> fromCertificate = ScanRange.Suggestions(options.CertificateAddresses, []);

            // In a container the box's own network is a bridge to other containers, not the cameras' LAN.
            ScanRange? suggested = fromCertificate.Count > 0 ? fromCertificate[0] : facts.InContainer || own.Count == 0 ? null : own[0];
            return new ScanNetworksModel(suggested?.ToString(), [.. own.Select(range => range.ToString())], facts.InContainer);
        })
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

    public static DiscoveredCameraModel Model(FoundCamera camera, IReadOnlyList<PortAnswer>? tried = null)
    {
        ArgumentNullException.ThrowIfNull(camera);
        return new(
            camera.Id,
            camera.Name,
            camera.Model,
            camera.DeviceService.Host,
            camera.DeviceService.Port,
            camera.DeviceService.Scheme == Uri.UriSchemeHttps,
            tried is null ? null : Tried(tried));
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
    public static IResult NotLocal(string path) => Problems.Invalid(new FieldError(path, "The box only reaches cameras on your local network: a private address (such as 192.168.x.x or 10.x.x.x) or a name that resolves to one."));

    private static async Task<IResult> ProbeAsync(HttpContext context, OnvifCameraReader reader, OnvifPortCheck check, DiscoveryCache cache, AdoptionService adoptions, ILoggerFactory loggers)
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

        if (search.Found is not { } found)
        {
            ControlLog.ProbeFoundNothing(logger, search.Tried.Count);
            return Problems.Of(
                StatusCodes.Status422UnprocessableEntity,
                Problems.CameraUnreachable,
                "No camera answered at that address",
                OnvifPorts.Explain(search.Tried),
                hints: port is null
                    ? ["Check the address, that ONVIF is switched on in the camera, and that this box can reach it.", "If the camera's ONVIF service is on another port, give that port, or scan this camera's ports."]
                    : ["Check the address and the port, that ONVIF is switched on in the camera, and that this box can reach it."],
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

        return Results.Ok(Model(cache.Remember(found.DeviceService, identity, identity), search.Tried));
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
                if (ScanRange.Parse(request.Range) is not { } range)
                {
                    return Problems.Invalid(new FieldError("range", ScanRange.Rule));
                }

                started = scanner.StartNetwork(range);
                break;
            default:
                return Problems.Invalid(new FieldError("kind", "Give the kind of scan: ports or network."));
        }

        return started is null
            ? Problems.Of(StatusCodes.Status409Conflict, Problems.ScanRunning, "A scan is running already", "The box runs one scan at a time. Wait for it, or cancel it first.")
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
