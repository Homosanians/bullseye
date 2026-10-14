using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// Step 1 of the wizard: cameras on the LAN by WS-Discovery, and one camera by its address for
/// another subnet. Only addresses on a local network are reached (<see cref="CameraNetwork"/>):
/// a typed address literal that is not one is refused before anything is sent, and a name is
/// judged by what it resolves to when the connection is made.
/// </summary>
public static class DiscoveryApi
{
    /// <summary>How long discovery listens for answers.</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(3);

    /// <summary>The most cameras one discovery lists.</summary>
    public const int MaxListed = 128;

    /// <summary>The largest body of a probe.</summary>
    public const int MaxBodyBytes = 1024;

    private const string AddressRule = "Give the camera's IP address or host name on your local network, with a port if its ONVIF service is not on port 80.";

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("discovery/cameras", async (CameraDiscovery discover, DiscoveryCache cache, CameraStore cameras, ILoggerFactory loggers, CancellationToken cancellation) =>
        {
            IReadOnlyList<DiscoveredDevice> devices = await discover(Wait, cancellation).ConfigureAwait(false);
            IReadOnlyList<CameraRecord> adopted = cameras.List();
            var listed = new List<DiscoveredCameraModel>();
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

                if (listed.Count < MaxListed)
                {
                    listed.Add(Model(cache.Remember(device.DeviceService, device.Name, device.Hardware)));
                }
            }

            ILogger logger = loggers.CreateLogger(ControlLog.AdoptionCategory);
            int found = devices.Count;
            ControlLog.DiscoveryListed(logger, found, listed.Count, refused, already);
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
    }

    public static DiscoveredCameraModel Model(FoundCamera camera)
    {
        ArgumentNullException.ThrowIfNull(camera);
        return new(camera.Id, camera.Name, camera.Model, camera.DeviceService.Host);
    }

    /// <summary>The problem for an address the wizard does not reach. It does not repeat the address.</summary>
    public static IResult NotLocal(string path) => Problems.Invalid(new FieldError(path, "The box only reaches cameras on your local network: a private address (such as 192.168.x.x or 10.x.x.x) or a name that resolves to one."));

    private static async Task<IResult> ProbeAsync(HttpContext context, OnvifCameraReader reader, DiscoveryCache cache, AdoptionService adoptions, ILoggerFactory loggers)
    {
        JsonBody.Read<ProbeRequest> body = await JsonBody.ReadAsync<ProbeRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (DeviceServices.FromTyped(body.Value!.Address) is not { } deviceService)
        {
            return Problems.Invalid(new FieldError("address", AddressRule));
        }

        ILogger logger = loggers.CreateLogger(ControlLog.AdoptionCategory);
        if (!CameraNetwork.MayTry(deviceService.Host))
        {
            LogRefused(logger, context);
            return NotLocal("address");
        }

        if (adoptions.IsDeviceAlready(deviceService, null))
        {
            return AdoptionApi.Exists();
        }

        try
        {
            DeviceInformation? information = await reader.IdentifyAsync(deviceService, context.RequestAborted).ConfigureAwait(false);
            string? identity = information is null ? null : $"{information.Manufacturer} {information.Model}".Trim();
            return Results.Ok(Model(cache.Remember(deviceService, identity, identity)));
        }
        catch (OnvifException error) when (CameraNetwork.IsRefusal(error))
        {
            LogRefused(logger, context);
            return NotLocal("address");
        }
        catch (OnvifException error)
        {
            ControlLog.CameraNotRead(logger, error.Failure);
            return Problems.Of(
                StatusCodes.Status422UnprocessableEntity,
                Problems.CameraUnreachable,
                "No camera answered at that address",
                "Check the address, that ONVIF is switched on in the camera, and that this box can reach it.");
        }
    }

    private static void LogRefused(ILogger logger, HttpContext context)
    {
        System.Net.IPAddress? source = ClientAddress.Of(context);
        ControlLog.CameraAddressRefused(logger, source);
    }
}
