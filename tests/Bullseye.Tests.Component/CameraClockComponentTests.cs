using System.Diagnostics.Metrics;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Time;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Time;
using Bullseye.Control.Onvif;
using Bullseye.Security;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Component;

/// <summary>
/// The watch over the cameras' clocks against the real simulator over HTTP (Task 34): the simulated cameras keep real time, the box's
/// clock is the system's, and the camera's digest login is checked against its own clock. The simulator is started with the cameras' ports in the range
/// the tests are told (<c>BULLSEYE_CAMERASIM_EVENTS_PORT</c>).
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public sealed class CameraClockComponentTests : IDisposable
{
    private const string Login = "viewer";
    private const string Password = "sim-password";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bullseye-clock-" + Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _owned = [];
    private readonly List<Uri> _touched = [];

    public void Dispose()
    {
        // The simulator goes on after the tests: its cameras are put back as they started (12 s ahead on the last, the others right, none refusing).
        foreach (Uri camera in _touched)
        {
            try
            {
                OnvifSim.SetClockAsync(camera, camera == OnvifSim.EventsDeviceService(3) ? 12 : 0, refuseSet: false).GetAwaiter().GetResult();
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            {
                // The simulator went away first; there is nothing left to put back.
            }
        }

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

    private sealed record Rig(CameraClockWatch Watch, CameraStore Cameras);

    private Rig NewRig()
    {
        Directory.CreateDirectory(_directory);
        ControlDatabase database = ControlDatabase.Open(Path.Combine(_directory, "control.sqlite"));
        _owned.Add(database);
        var cameras = new CameraStore(database, new SecretBox(new byte[32], SecretPurposes.CameraCredential));
        var meter = new Meter("Bullseye.Tests.Clock");
        _owned.Add(meter);
        var settings = new SettingsStore(database, TimeProvider.System, meter);
        Assert.True(settings.SaveGlobal(new SettingsLayer { TimeZone = "Europe/Berlin" }).IsSaved);
        var bus = new EventBus(NullLoggerFactory.Instance, meter);
        _owned.Add(bus);
        var watch = new CameraClockWatch(cameras, settings, _ => new SocketsHttpHandler(), bus, TimeProvider.System, NullLoggerFactory.Instance);
        return new Rig(watch, cameras);
    }

    private static void Store(Rig rig, string id, Uri deviceService) =>
        rig.Cameras.Add(
            new CameraRecord(id, id, "CameraSim", "Events", "192.0.2.10", deviceService, "main", "sub", DateTimeOffset.UtcNow),
            new CameraSecret(Login, Password, new Uri("rtsp://192.0.2.10/main"), null));

    private static async Task<TimeSpan> OffsetAsync(Uri deviceService)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var client = new OnvifClient(http, deviceService, TimeProvider.System, NullLogger<OnvifClient>.Instance);
        ClockReading reading = await client.ReadClockAsync(CancellationToken.None);
        return ClockRules.Offset(reading.Clock.UtcTime, reading.SentAt, reading.ReceivedAt);
    }

    [OnvifEventsSimulatorFact]
    public async Task The_adoption_sync_puts_the_camera_that_is_12_seconds_out_right()
    {
        Uri camera = OnvifSim.EventsDeviceService(3);
        _touched.Add(camera);
        await OnvifSim.SetClockAsync(camera, offsetSeconds: 12, refuseSet: false);
        Rig rig = NewRig();
        TimeSpan before = await OffsetAsync(camera);

        // The adoption: the clock is set before the camera is stored.
        await rig.Watch.SyncNewAsync("sim-drift", camera, Login, Password, TimeSpan.FromSeconds(10), CancellationToken.None);
        Store(rig, "sim-drift", camera);
        TimeSpan after = await OffsetAsync(camera);

        CameraClockStatus status = rig.Watch.StatusOf("sim-drift")!;
        Assert.True(before > TimeSpan.FromSeconds(10), $"the camera started {before.TotalSeconds:F1} s ahead");
        Assert.True(after.Duration() < TimeSpan.FromSeconds(2), $"the camera is {after.TotalSeconds:F1} s from the server after the set");
        Assert.Equal(ClockState.InSync, status.State);
        Assert.True(status.Offset!.Value.Duration() < ClockRules.DriftLimit);

        // This camera takes a fixed offset only: the box tried the rule, then a fixed offset, and says so.
        Assert.Equal("fixed-offset", status.ZoneTakenAs);
    }

    [OnvifEventsSimulatorFact]
    public async Task A_camera_that_refuses_the_set_is_adopted_all_the_same_and_its_state_says_refused()
    {
        Uri camera = OnvifSim.EventsDeviceService(0);
        _touched.Add(camera);
        await OnvifSim.SetClockAsync(camera, offsetSeconds: 0, refuseSet: true);
        Rig rig = NewRig();

        await rig.Watch.SyncNewAsync("sim-refuse", camera, Login, Password, TimeSpan.FromSeconds(10), CancellationToken.None);
        Store(rig, "sim-refuse", camera);

        Assert.NotNull(rig.Cameras.Find("sim-refuse"));
        CameraClockStatus status = rig.Watch.StatusOf("sim-refuse")!;
        Assert.Equal((ClockState.Refused, ClockProblems.LoginNotAllowed), (status.State, status.Problem));
    }
}
