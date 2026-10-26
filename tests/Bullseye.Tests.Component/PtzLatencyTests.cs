using System.Diagnostics;
using System.Text.Json;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Onvif;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace Bullseye.Tests.Component;

/// <summary>
/// How long a PTZ move and stop take through the box's service on a fast camera and on the slow one, and what the pad's nudge and the axis settings do to
/// the cameras made for them (Task 89). The latency numbers are written to the test output; the assertions are bounds on what the box adds to the camera's
/// own time (the slow camera takes 1.5 s over every request), not on the camera.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public sealed class PtzLatencyTests(ITestOutputHelper output)
{
    private static readonly PtzHolder Person = PtzHolder.Session("admin");

    /// <summary>What the slow simulated camera takes over every request.</summary>
    private static readonly TimeSpan SlowAnswer = TimeSpan.FromMilliseconds(1500);

    // Stopwatch, not the code's TimeProvider: this measures the real elapsed time of real requests to a real process.
    private static async Task<TimeSpan> TimeAsync(Func<Task> work)
    {
        long started = Stopwatch.GetTimestamp();
        await work();
        return Stopwatch.GetElapsedTime(started);
    }

    private static async Task<PtzPosition> PositionAsync(Uri deviceService)
    {
        using HttpClient http = OnvifSim.SimulatorClient(TimeSpan.FromSeconds(30));
        var client = new OnvifClient(http, deviceService, TimeProvider.System, NullLogger<OnvifClient>.Instance);
        await client.SyncClockAsync(CancellationToken.None);
        client.SetCredentials(CameraSim.User, CameraSim.Password);
        using OnvifPtz ptz = (await client.OpenPtzAsync("main", CancellationToken.None))!;
        for (int i = 0; i < 100 && (await ptz.GetStatusAsync(CancellationToken.None)).Moving; i++)
        {
            await Task.Delay(20);
        }

        return (await ptz.GetStatusAsync(CancellationToken.None)).Position!.Value;
    }

    private sealed record Numbers(TimeSpan Cold, TimeSpan Move, TimeSpan DirectionChange, TimeSpan StopAfterMove, TimeSpan Stop);

    /// <summary>The five timings of one camera: a cold first move (opens the session), a warm move, a move that changes direction at once, a stop right after a move, a stop alone.</summary>
    private async Task<Numbers> MeasureAsync(string label, Uri deviceService)
    {
        using PtzRig rig = await PtzRig.OpenAsync(deviceService);
        PtzService service = rig.Service;
        TimeSpan cold = await TimeAsync(() => service.MoveAsync(PtzRig.CameraId, Person, 1, 0, 0, TimeSpan.FromMilliseconds(1000), CancellationToken.None));
        await service.StopAsync(PtzRig.CameraId, Person, CancellationToken.None);
        await Task.Delay(400);

        TimeSpan move = await TimeAsync(() => service.MoveAsync(PtzRig.CameraId, Person, 1, 0, 0, TimeSpan.FromMilliseconds(1000), CancellationToken.None));
        TimeSpan change = await TimeAsync(() => service.MoveAsync(PtzRig.CameraId, Person, 0, 1, 0, TimeSpan.FromMilliseconds(1000), CancellationToken.None));
        TimeSpan stopAfter = await TimeAsync(() => service.StopAsync(PtzRig.CameraId, Person, CancellationToken.None));
        await Task.Delay(400);

        await service.MoveAsync(PtzRig.CameraId, Person, -1, 0, 0, TimeSpan.FromMilliseconds(1000), CancellationToken.None);
        await Task.Delay(400);
        PtzActionResult? stopped = null;
        TimeSpan stop = await TimeAsync(async () => stopped = await service.StopAsync(PtzRig.CameraId, Person, CancellationToken.None));

        var numbers = new Numbers(cold, move, change, stopAfter, stop);
        output.WriteLine(
            $"PTZ latency {label}: cold move {numbers.Cold.TotalMilliseconds:F0} ms, warm move {numbers.Move.TotalMilliseconds:F0} ms, "
            + $"direction change {numbers.DirectionChange.TotalMilliseconds:F0} ms, stop right after a move {numbers.StopAfterMove.TotalMilliseconds:F0} ms, stop alone {numbers.Stop.TotalMilliseconds:F0} ms "
            + $"(the box's {PtzApi.ServerTiming(stopped!.Timing!)}; the camera's last answer {rig.RoundTrips.Last(PtzRig.CameraId)?.Took.TotalMilliseconds:F0} ms)");
        return numbers;
    }

    [OnvifSimulatorFact]
    public async Task The_fast_camera_takes_a_move_and_a_stop_in_well_under_three_hundred_milliseconds()
    {
        Numbers fast = await MeasureAsync("fast", OnvifSim.PtzDeviceService(0));

        Assert.True(fast.Move < TimeSpan.FromMilliseconds(300), $"warm move {fast.Move.TotalMilliseconds:F0} ms");
        Assert.True(fast.DirectionChange < TimeSpan.FromMilliseconds(300), $"direction change {fast.DirectionChange.TotalMilliseconds:F0} ms");
        Assert.True(fast.StopAfterMove < TimeSpan.FromMilliseconds(300), $"stop after a move {fast.StopAfterMove.TotalMilliseconds:F0} ms");
        Assert.True(fast.Stop < TimeSpan.FromMilliseconds(300), $"stop {fast.Stop.TotalMilliseconds:F0} ms");
    }

    [OnvifSimulatorFact]
    public async Task The_slow_camera_takes_its_own_time_for_a_move_and_a_stop_and_the_box_adds_under_five_hundred_milliseconds()
    {
        Numbers slow = await MeasureAsync("slow (the camera takes 1500 ms over each request)", OnvifSim.PtzSlowHttpsDeviceService);

        // Half a second over the camera's own time: the box adds tens of milliseconds, and a loaded machine must not make this flaky.
        TimeSpan allowed = SlowAnswer + TimeSpan.FromMilliseconds(500);
        Assert.True(slow.Move < allowed, $"warm move {slow.Move.TotalMilliseconds:F0} ms");
        Assert.True(slow.DirectionChange < allowed, $"direction change {slow.DirectionChange.TotalMilliseconds:F0} ms");
        Assert.True(slow.StopAfterMove < allowed, $"stop after a move {slow.StopAfterMove.TotalMilliseconds:F0} ms");
        Assert.True(slow.Stop < allowed, $"stop {slow.Stop.TotalMilliseconds:F0} ms");
    }

    [OnvifSimulatorFact]
    public async Task A_move_reports_where_its_time_went_and_the_last_round_trip_is_kept()
    {
        using PtzRig rig = await PtzRig.OpenAsync(OnvifSim.PtzDeviceService(0));

        PtzActionResult moved = await rig.Service.MoveAsync(PtzRig.CameraId, Person, 1, 0, 0, TimeSpan.FromMilliseconds(500), CancellationToken.None);
        await rig.Service.StopAsync(PtzRig.CameraId, Person, CancellationToken.None);

        PtzTiming timing = moved.Timing!;
        Assert.True(timing.Send > TimeSpan.Zero && timing.Send < TimeSpan.FromSeconds(1));
        Assert.Matches("^prepare;dur=\\d+\\.\\d, queue;dur=\\d+\\.\\d, send;dur=\\d+\\.\\d$", PtzApi.ServerTiming(timing));
        Assert.Equal("stop", rig.RoundTrips.Last(PtzRig.CameraId)!.Kind);
    }

    [OnvifSimulatorFact]
    public async Task The_camera_with_crossed_axes_goes_where_it_is_told_once_swap_and_invert_are_set()
    {
        Uri camera = OnvifSim.PtzSwappedDeviceService;
        using PtzRig rig = await PtzRig.OpenAsync(camera);
        PtzPosition start = await PositionAsync(camera);

        // As it comes: told to pan right, the camera tilts (and the tilt it is told goes the other way).
        await rig.Service.MoveAsync(PtzRig.CameraId, Person, 1, 0, 0, TimeSpan.FromMilliseconds(600), CancellationToken.None);
        await Task.Delay(400);
        await rig.Service.StopAsync(PtzRig.CameraId, Person, CancellationToken.None);
        PtzPosition crossed = await PositionAsync(camera);
        Assert.True(Math.Abs(crossed.Pan!.Value - start.Pan!.Value) < 0.02);
        Assert.True(Math.Abs(crossed.Tilt!.Value - start.Tilt!.Value) > 0.05);

        // With the person's settings the camera pans right when told to.
        rig.Settings.UpdateCamera(PtzRig.CameraId, new Dictionary<string, JsonElement>
        {
            ["ptz.swap_axes"] = JsonDocument.Parse("true").RootElement,
            ["ptz.invert_tilt"] = JsonDocument.Parse("true").RootElement,
        });
        await OnvifSim.ResetPtzAsync(camera);
        await rig.Service.MoveAsync(PtzRig.CameraId, Person, 1, 0, 0, TimeSpan.FromMilliseconds(600), CancellationToken.None);
        await Task.Delay(400);
        await rig.Service.StopAsync(PtzRig.CameraId, Person, CancellationToken.None);
        PtzPosition fixedUp = await PositionAsync(camera);
        Assert.True(fixedUp.Pan!.Value - start.Pan!.Value > 0.05);
        Assert.True(Math.Abs(fixedUp.Tilt!.Value - start.Tilt!.Value) < 0.02);

        // And up is up.
        await rig.Service.MoveAsync(PtzRig.CameraId, Person, 0, 1, 0, TimeSpan.FromMilliseconds(600), CancellationToken.None);
        await Task.Delay(400);
        await rig.Service.StopAsync(PtzRig.CameraId, Person, CancellationToken.None);
        PtzPosition up = await PositionAsync(camera);
        Assert.True(up.Tilt!.Value - fixedUp.Tilt!.Value > 0.05);
        Assert.True(Math.Abs(up.Pan!.Value - fixedUp.Pan!.Value) < 0.02);
    }

    [OnvifSimulatorFact]
    public async Task The_camera_that_only_takes_steps_is_nudged_by_a_relative_move_and_refuses_a_continuous_one()
    {
        Uri camera = OnvifSim.PtzRelativeOnlyDeviceService;
        using PtzRig rig = await PtzRig.OpenAsync(camera);
        PtzPosition start = await PositionAsync(camera);

        PtzActionResult nudged = await rig.Service.NudgeAsync(PtzRig.CameraId, Person, 1, 0, 0, CancellationToken.None);
        await Task.Delay(300);
        PtzPosition after = await PositionAsync(camera);
        PtzProblemException refused = await Assert.ThrowsAsync<PtzProblemException>(() => rig.Service.MoveAsync(PtzRig.CameraId, Person, 1, 0, 0, TimeSpan.FromMilliseconds(500), CancellationToken.None));

        Assert.True(nudged.Ok);
        Assert.NotEqual("timed", nudged.Method);
        Assert.InRange(after.Pan!.Value - start.Pan!.Value, 0.005, 0.2);
        Assert.Equal(422, refused.Status);
    }

    [OnvifSimulatorFact]
    public async Task The_steps_only_camera_is_offered_the_buttons_and_not_the_joystick()
    {
        using PtzRig rig = await PtzRig.OpenAsync(OnvifSim.PtzRelativeOnlyDeviceService);

        PtzCapabilitiesView view = await rig.Service.CapabilitiesAsync(PtzRig.CameraId, CancellationToken.None);

        Assert.False(view.Offer.Move);
        Assert.True(view.Offer.Nudge);
    }
}
