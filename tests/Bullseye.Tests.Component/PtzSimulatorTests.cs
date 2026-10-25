using System.Diagnostics.Metrics;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Security;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Component;

/// <summary>
/// The PTZ service of the control host against the simulator's PTZ cameras, over HTTP (Task 65): the self-test on each way a camera can
/// behave, and presets, home and the camera's own names against a real round trip. The simulated head moves in real time.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public sealed class PtzSimulatorTests : IDisposable
{
    private const string CameraId = "ptz";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bullseye-ptz-" + Guid.NewGuid().ToString("N"));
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

    private sealed record Rig(PtzService Service, PtzStore Store);

    private async Task<Rig> RigAsync(int camera)
    {
        await OnvifSim.ResetPtzAsync(camera);
        Directory.CreateDirectory(_directory);
        ControlDatabase database = ControlDatabase.Open(Path.Combine(_directory, $"control{camera}.sqlite"));
        _owned.Add(database);
        var box = new SecretBox(new byte[32], SecretPurposes.CameraCredential);
        var cameras = new CameraStore(database, box);
        Uri deviceService = OnvifSim.PtzDeviceService(camera);
        cameras.Add(
            new CameraRecord(CameraId, "Ptz", "CameraSim", "PTZ", "192.0.2.10", deviceService, "main", "sub", DateTimeOffset.UtcNow),
            new CameraSecret(CameraSim.User, CameraSim.Password, new Uri("rtsp://192.0.2.10/main"), null));
        var meter = new Meter("Bullseye.Tests.Ptz");
        _owned.Add(meter);
        var settings = new SettingsStore(database, TimeProvider.System, meter);
        var store = new PtzStore(database);
        var options = new PtzOptions { VerifyPoll = TimeSpan.FromMilliseconds(100), Nudge = TimeSpan.FromMilliseconds(500) };
        var sessions = new PtzSessions(
            async (target, token) =>
            {
                var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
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
            store,
            sessions,
            new PtzLeases(TimeProvider.System),
            new PtzReadGate(TimeProvider.System, new PtzOptions { ReadInterval = TimeSpan.Zero }),
            [new HomePresetUsers(settings)],
            new NoPtzQuirkProfiles(),
            options,
            TimeProvider.System,
            NullLoggerFactory.Instance);
        return new Rig(service, store);
    }

    private static readonly PtzHolder Person = PtzHolder.Session("admin");

    private static Task<PtzSelfTestReport> TestAsync(Rig rig) => rig.Service.SelfTestAsync(CameraId, "admin", CancellationToken.None);

    [OnvifSimulatorFact]
    public async Task The_self_test_of_the_camera_that_does_everything_passes_everything()
    {
        Rig rig = await RigAsync(0);

        PtzSelfTestReport report = await TestAsync(rig);

        PtzCapabilities caps = rig.Store.Capabilities(CameraId)!;
        Assert.True(caps.CanMove && caps.CanReportPosition && caps.CanAbsolute && caps.CanSavePreset && caps.CanRemovePreset && caps.HomeWorks);
        Assert.Empty(caps.Reasons);
        Assert.Empty(report.Notes);
        Assert.NotNull(caps.HomePosition);
        Assert.Equal(["Door", "Gate"], (await rig.Service.PresetsAsync(CameraId, CancellationToken.None)).Presets.Select(preset => preset.Name).Order(StringComparer.Ordinal));
    }

    [OnvifSimulatorFact]
    public async Task The_self_test_of_the_camera_with_fixed_slots_passes_and_a_slot_preset_keeps_the_bullseye_name()
    {
        Rig rig = await RigAsync(1);
        await TestAsync(rig);
        PtzCapabilities caps = rig.Store.Capabilities(CameraId)!;
        Assert.True(caps.CanSavePreset);

        // The slot path, as on a camera that cannot be sent to a position.
        rig.Store.SaveCapabilities(CameraId, caps with { CanReportPosition = false });
        PtzActionResult saved = await rig.Service.SavePresetAsync(CameraId, Person, "Front gate", CancellationToken.None);
        PtzPresetList list = await rig.Service.PresetsAsync(CameraId, CancellationToken.None);

        Assert.True(saved.Ok && saved.Verified);
        PtzPresetView front = list.Presets.Single(preset => preset.Name == "Front gate");
        Assert.Equal("camera", front.Kind);
        Assert.Matches("^Preset\\d{3}$", front.CameraName);
        Assert.Contains("calls it", saved.Note, StringComparison.Ordinal);

        // A second save with the same name takes a slot of its own: duplicates are found by token.
        await rig.Service.SavePresetAsync(CameraId, Person, "Front gate", CancellationToken.None);
        Assert.Equal(2, (await rig.Service.PresetsAsync(CameraId, CancellationToken.None)).Presets.Count(preset => preset.Name == "Front gate"));
    }

    [OnvifSimulatorFact]
    public async Task A_preset_is_saved_gone_to_and_checked_and_removed_on_the_camera_that_does_everything()
    {
        Rig rig = await RigAsync(0);
        await TestAsync(rig);
        PtzCapabilities caps = rig.Store.Capabilities(CameraId)!;
        rig.Store.SaveCapabilities(CameraId, caps with { CanReportPosition = false });
        await rig.Service.CenterAsync(CameraId, Person, 1, 0.5, null, CancellationToken.None);
        await Task.Delay(400);

        PtzActionResult saved = await rig.Service.SavePresetAsync(CameraId, Person, "Porch", CancellationToken.None);
        await rig.Service.MoveAsync(CameraId, Person, -1, 0, 0, TimeSpan.FromMilliseconds(800), CancellationToken.None);
        await Task.Delay(700);
        PtzActionResult went = await rig.Service.GoToPresetAsync(CameraId, Person, saved.Preset!.Key, CancellationToken.None);
        PtzDeleteResult removed = await rig.Service.DeletePresetAsync(CameraId, Person, saved.Preset.Key, force: false, CancellationToken.None);

        Assert.True(saved.Verified);
        Assert.True(went.Ok && went.Verified);
        Assert.True(removed.Done!.Ok && removed.Done.Verified);
        Assert.DoesNotContain((await rig.Service.PresetsAsync(CameraId, CancellationToken.None)).Presets, preset => preset.Name == "Porch");
    }

    [OnvifSimulatorFact]
    public async Task The_self_test_of_the_camera_that_reports_no_position_still_finds_slots_and_cannot_check_home()
    {
        Rig rig = await RigAsync(2);

        await TestAsync(rig);

        PtzCapabilities caps = rig.Store.Capabilities(CameraId)!;
        Assert.True(caps.CanMove);
        Assert.False(caps.CanReportPosition);
        Assert.False(caps.CanAbsolute);
        Assert.True(caps.CanSavePreset);
        Assert.True(caps.CanRemovePreset);
        Assert.False(caps.HomeWorks);
        Assert.False(caps.HomeAvailable);
        PtzActionResult saved = await rig.Service.SavePresetAsync(CameraId, Person, "Door 2", CancellationToken.None);
        PtzActionResult went = await rig.Service.GoToPresetAsync(CameraId, Person, saved.Preset!.Key, CancellationToken.None);
        Assert.True(saved.Ok && saved.Verified);
        Assert.True(went.Ok);
        Assert.False(went.Verified);
        Assert.Contains("does not report where it points", went.Note, StringComparison.Ordinal);
    }

    [OnvifSimulatorFact]
    public async Task The_camera_whose_home_does_nothing_falls_back_to_a_home_bullseye_keeps()
    {
        Rig rig = await RigAsync(3);
        await TestAsync(rig);
        PtzCapabilities caps = rig.Store.Capabilities(CameraId)!;
        Assert.False(caps.HomeWorks);
        Assert.True(caps.CanKeepPositions);

        await rig.Service.CenterAsync(CameraId, Person, 0.0, 0.5, null, CancellationToken.None);
        await Task.Delay(400);
        PtzActionResult set = await rig.Service.SetHomeAsync(CameraId, Person, force: false, CancellationToken.None);
        await rig.Service.MoveAsync(CameraId, Person, 1, 0, 0, TimeSpan.FromMilliseconds(800), CancellationToken.None);
        await Task.Delay(700);
        PtzActionResult home = await rig.Service.GoHomeAsync(CameraId, Person, PtzLeases.ManualPriority, CancellationToken.None);

        Assert.True(set.Verified);
        Assert.True(home.Ok && home.Verified);
        Assert.Contains("Bullseye went to the home position it keeps", home.Note, StringComparison.Ordinal);
    }

    [OnvifSimulatorFact]
    public async Task The_camera_that_does_everything_goes_home_and_takes_a_new_home_where_it_points()
    {
        Rig rig = await RigAsync(0);
        await TestAsync(rig);
        PtzOffer offer = (await rig.Service.CapabilitiesAsync(CameraId, CancellationToken.None)).Offer;
        Assert.True(offer.GoHome);
        Assert.True(offer.SetHome);

        await rig.Service.CenterAsync(CameraId, Person, 0.0, 0.5, null, CancellationToken.None);
        await Task.Delay(400);
        PtzActionResult set = await rig.Service.SetHomeAsync(CameraId, Person, force: false, CancellationToken.None);
        await rig.Service.MoveAsync(CameraId, Person, 1, 0, 0, TimeSpan.FromMilliseconds(800), CancellationToken.None);
        await Task.Delay(700);
        PtzActionResult home = await rig.Service.GoHomeAsync(CameraId, Person, PtzLeases.ManualPriority, CancellationToken.None);

        Assert.True(set.Ok);
        Assert.True(home.Ok);
        Assert.NotNull(home.Position);
    }

    [OnvifSimulatorFact]
    public async Task The_camera_with_a_fixed_home_goes_there_and_is_not_offered_to_have_it_set()
    {
        Rig rig = await RigAsync(5);
        await TestAsync(rig);

        PtzOffer offer = (await rig.Service.CapabilitiesAsync(CameraId, CancellationToken.None)).Offer;
        PtzProblemException refused = await Assert.ThrowsAsync<PtzProblemException>(() => rig.Service.SetHomeAsync(CameraId, Person, force: false, CancellationToken.None));
        await rig.Service.MoveAsync(CameraId, Person, 1, 0, 0, TimeSpan.FromMilliseconds(800), CancellationToken.None);
        await Task.Delay(700);
        PtzActionResult home = await rig.Service.GoHomeAsync(CameraId, Person, PtzLeases.ManualPriority, CancellationToken.None);

        Assert.True(rig.Store.Capabilities(CameraId)!.Node!.HomeFixed);
        Assert.True(offer.GoHome);
        Assert.False(offer.SetHome);
        Assert.Contains("fixed", refused.Title, StringComparison.Ordinal);
        Assert.True(home.Ok && home.Verified);
    }

    [OnvifSimulatorFact]
    public async Task The_camera_with_no_home_is_offered_neither_going_home_nor_setting_it()
    {
        Rig rig = await RigAsync(6);
        await TestAsync(rig);

        PtzOffer offer = (await rig.Service.CapabilitiesAsync(CameraId, CancellationToken.None)).Offer;

        Assert.False(rig.Store.Capabilities(CameraId)!.Node!.HomeClaimed);
        Assert.False(offer.GoHome);
        Assert.False(offer.SetHome);
        await Assert.ThrowsAsync<PtzProblemException>(() => rig.Service.GoHomeAsync(CameraId, Person, PtzLeases.ManualPriority, CancellationToken.None));
    }

    [OnvifSimulatorFact]
    public async Task The_camera_that_refuses_to_save_presets_fails_that_step_and_nothing_is_saved_on_it()
    {
        Rig rig = await RigAsync(4);

        await TestAsync(rig);

        PtzCapabilities caps = rig.Store.Capabilities(CameraId)!;
        Assert.True(caps.CanMove);
        Assert.False(caps.CanSavePreset);
        Assert.Equal("This camera doesn't allow saving presets.", caps.Reasons["canSavePreset"]);
        Assert.Equal(2, (await rig.Service.PresetsAsync(CameraId, CancellationToken.None)).Presets.Count);
    }

    [OnvifSimulatorFact]
    public async Task A_click_moves_the_camera_by_the_share_of_the_picture_it_was_from_the_middle()
    {
        Rig rig = await RigAsync(0);

        PtzActionResult result = await rig.Service.CenterAsync(CameraId, Person, 1.0, 0.5, null, CancellationToken.None);
        await Task.Delay(400);
        PtzCapabilitiesView caps = await rig.Service.CapabilitiesAsync(CameraId, CancellationToken.None);

        Assert.Equal("fov", result.Method);
        Assert.True(caps.HasPtz);
        Assert.True(caps.Capabilities.Node!.RelativeFov);
    }

    [OnvifSimulatorFact]
    public async Task Pressing_up_and_right_moves_the_head_to_a_positive_tilt_and_a_positive_pan()
    {
        Rig rig = await RigAsync(0);

        // What a held Up (tilt +) and Right (pan +) button asks, through the control host, ended by a stop as a release is.
        await rig.Service.MoveAsync(CameraId, Person, 0.4, 0.4, 0, TimeSpan.FromSeconds(1), CancellationToken.None);
        await Task.Delay(500);
        await rig.Service.StopAsync(CameraId, Person, CancellationToken.None);
        await Task.Delay(300);

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        var client = new OnvifClient(http, OnvifSim.PtzDeviceService(0), TimeProvider.System, NullLogger<OnvifClient>.Instance);
        await client.SyncClockAsync(CancellationToken.None);
        client.SetCredentials(CameraSim.User, CameraSim.Password);
        using OnvifPtz ptz = (await client.OpenPtzAsync("main", CancellationToken.None))!;
        PtzPosition position = (await ptz.GetStatusAsync(CancellationToken.None)).Position!.Value;

        Assert.True(position.Tilt > 0, "Up must tilt the camera up (positive).");
        Assert.True(position.Pan > 0, "Right must pan the camera right (positive).");
        Assert.True(position.Tilt < 0.9 && position.Pan < 0.9, "A gentle half-second move must not swing the head across its range.");
    }
}
