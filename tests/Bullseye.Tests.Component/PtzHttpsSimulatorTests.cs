using System.Diagnostics.Metrics;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Security;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Component;

/// <summary>
/// Moves and stops against the two HTTPS PTZ cameras of the simulator (a Dahua PTZ camera we tested failed to move while its presets worked): one that takes a second
/// and a half over every request, and one that names its PTZ service on plain HTTP, port 80, while it is reached on its pinned HTTPS port.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public sealed class PtzHttpsSimulatorTests : IDisposable
{
    private const string CameraId = "ptz";

    private static readonly PtzHolder Person = PtzHolder.Session("admin");

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bullseye-ptz-https-" + Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _owned = [];

    public void Dispose()
    {
        foreach (IDisposable owned in _owned)
        {
            owned.Dispose();
        }

        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // The temporary folder is flushed on this machine anyway.
        }
    }

    private async Task<PtzService> RigAsync(Uri deviceService)
    {
        await OnvifSim.ResetPtzAsync(deviceService);
        Directory.CreateDirectory(_directory);
        ControlDatabase database = ControlDatabase.Open(Path.Combine(_directory, "control.sqlite"));
        _owned.Add(database);
        var cameras = new CameraStore(database, new SecretBox(new byte[32], SecretPurposes.CameraCredential));
        cameras.Add(
            new CameraRecord(CameraId, "Ptz", "CameraSim", "PTZ", "192.0.2.10", deviceService, "main", "sub", DateTimeOffset.UtcNow),
            new CameraSecret(CameraSim.User, CameraSim.Password, new Uri("rtsp://192.0.2.10/main"), null));
        var meter = new Meter("Bullseye.Tests.PtzHttps");
        _owned.Add(meter);
        var settings = new SettingsStore(database, TimeProvider.System, meter);
        var options = new PtzOptions { MinInterval = TimeSpan.Zero, IdleHomeTimer = false };
        var sessions = new PtzSessions(
            async (target, token) =>
            {
                HttpClient http = OnvifSim.SimulatorClient(TimeSpan.FromSeconds(30));
                var client = new OnvifClient(http, target.DeviceService, TimeProvider.System, NullLogger<OnvifClient>.Instance);
                await client.SyncClockAsync(token);
                client.SetCredentials(target.UserName, target.Password);
                OnvifPtz? ptz = await client.OpenPtzAsync(target.ProfileToken, token);
                if (ptz is null)
                {
                    http.Dispose();
                    return null;
                }

                return new OpenedPtz(ptz, http);
            },
            TimeProvider.System,
            options);
        _owned.Add(sessions);
        var service = new PtzService(
            cameras,
            new PtzStore(database),
            sessions,
            new PtzLeases(TimeProvider.System),
            new PtzReadGate(TimeProvider.System, new PtzOptions { ReadInterval = TimeSpan.Zero }),
            [new HomePresetUsers(settings)],
            new NoPtzQuirkProfiles(),
            options,
            TimeProvider.System,
            NullLoggerFactory.Instance);
        _owned.Add(service);
        return service;
    }

    [OnvifSimulatorFact]
    public async Task The_wrong_address_camera_names_its_ptz_service_on_plain_http_port_80_and_moves_and_stops_go_to_the_pinned_https_address_all_the_same()
    {
        // That the camera names http://...:80 is asserted on the responder itself (OnvifResponderTests); here, that the box does not go there.
        PtzService service = await RigAsync(OnvifSim.PtzWrongAddressDeviceService);
        PtzActionResult moved = await service.MoveAsync(CameraId, Person, 1, 0, 0, TimeSpan.FromMilliseconds(600), CancellationToken.None);
        PtzActionResult stopped = await service.StopAsync(CameraId, Person, CancellationToken.None);

        Assert.True(moved.Ok);
        Assert.True(stopped.Ok);
    }

    [OnvifSimulatorFact]
    public async Task The_slow_https_camera_moves_and_stops_once_its_session_is_open()
    {
        PtzService service = await RigAsync(OnvifSim.PtzSlowHttpsDeviceService);

        // Opening the session takes five requests at a second and a half: the first move is given the time it needs.
        PtzActionResult moved = await service.MoveAsync(CameraId, Person, 1, 0, 0, TimeSpan.FromMilliseconds(600), CancellationToken.None);
        PtzActionResult stopped = await service.StopAsync(CameraId, Person, CancellationToken.None);
        PtzActionResult again = await service.MoveAsync(CameraId, Person, -1, 0, 0, TimeSpan.FromMilliseconds(600), CancellationToken.None);
        PtzActionResult stoppedAgain = await service.StopAsync(CameraId, Person, CancellationToken.None);

        Assert.True(moved.Ok && stopped.Ok && again.Ok && stoppedAgain.Ok);
    }
}
