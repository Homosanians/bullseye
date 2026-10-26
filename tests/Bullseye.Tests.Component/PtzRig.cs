using System.Diagnostics.Metrics;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Security;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Component;

/// <summary>
/// The control host's PTZ service against one simulated PTZ camera over HTTP or HTTPS, with its own database and settings, as the PTZ component tests of Task 89 use it.
/// Dispose it to close the sessions and delete the database.
/// </summary>
internal sealed class PtzRig : IDisposable
{
    public const string CameraId = "ptz";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bullseye-ptz-rig-" + Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _owned = [];

    private PtzRig(Uri deviceService, PtzOptions options)
    {
        Directory.CreateDirectory(_directory);
        Database = ControlDatabase.Open(Path.Combine(_directory, "control.sqlite"));
        _owned.Add(Database);
        var cameras = new CameraStore(Database, new SecretBox(new byte[32], SecretPurposes.CameraCredential));
        cameras.Add(
            new CameraRecord(CameraId, "Ptz", "CameraSim", "PTZ", "192.0.2.10", deviceService, "main", "sub", DateTimeOffset.UtcNow),
            new CameraSecret(CameraSim.User, CameraSim.Password, new Uri("rtsp://192.0.2.10/main"), null));
        var meter = new Meter("Bullseye.Tests.PtzRig");
        _owned.Add(meter);
        Settings = new SettingsStore(Database, TimeProvider.System, meter);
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
        RoundTrips = new PtzRoundTrips();
        Service = new PtzService(
            cameras,
            new PtzStore(Database),
            sessions,
            new PtzLeases(TimeProvider.System),
            new PtzReadGate(TimeProvider.System, new PtzOptions { ReadInterval = TimeSpan.Zero }),
            [new HomePresetUsers(Settings)],
            new NoPtzQuirkProfiles(),
            options,
            TimeProvider.System,
            NullLoggerFactory.Instance,
            settings: Settings,
            roundTrips: RoundTrips);
        _owned.Add(Service);
    }

    public ControlDatabase Database { get; }

    public SettingsStore Settings { get; }

    public PtzService Service { get; }

    public PtzRoundTrips RoundTrips { get; }

    /// <summary>The camera put back as it was at the simulator's start, then a rig for it.</summary>
    public static async Task<PtzRig> OpenAsync(Uri deviceService, PtzOptions? options = null)
    {
        await OnvifSim.ResetPtzAsync(deviceService);
        // No shortest move by default: these tests time the box's own part of a stop, and a stop right after a move would otherwise wait out the tap minimum (PTZ round 2).
        return new PtzRig(deviceService, options ?? new PtzOptions { IdleHomeTimer = false, MinMove = TimeSpan.Zero });
    }

    public void Dispose()
    {
        for (int i = _owned.Count - 1; i >= 0; i--)
        {
            _owned[i].Dispose();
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
}
