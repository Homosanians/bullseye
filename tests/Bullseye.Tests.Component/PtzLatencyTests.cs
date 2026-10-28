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

    /// <summary>
    /// One phase: its wall time, the camera's own answer to the send it ended with (the round trip the box measured), and the box's share, the rest. The camera's
    /// share is the camera's (on a loaded machine the simulator answers late too); the box's share is what this box adds.
    /// </summary>
    private sealed record Phase(TimeSpan Wall, TimeSpan Camera)
    {
        public TimeSpan Box => Wall - Camera < TimeSpan.Zero ? TimeSpan.Zero : Wall - Camera;

        /// <summary>Where the box says its time went (prepare: the lease and the session; queue: the camera's loop; send: the round trip).</summary>
        public PtzTiming? Timing { get; init; }

        public override string ToString() =>
            $"{Wall.TotalMilliseconds:F0} ms (camera {Camera.TotalMilliseconds:F0}, box {Box.TotalMilliseconds:F0}{(Timing is { } timing ? "; " + PtzApi.ServerTiming(timing) : string.Empty)})";
    }

    private sealed record Numbers(Phase Cold, Phase Move, Phase DirectionChange, Phase StopAfterMove, Phase Stop);

    /// <summary>The five phases of one camera: a cold first move (opens the session), a warm move, a move that changes direction at once, a stop right after a move, a stop alone.</summary>
    private async Task<Numbers> MeasureAsync(string label, Uri deviceService)
    {
        using PtzRig rig = await PtzRig.OpenAsync(deviceService);
        PtzService service = rig.Service;
        async Task<Phase> PhaseAsync(Func<Task<PtzActionResult>> work)
        {
            PtzActionResult? result = null;
            TimeSpan wall = await TimeAsync(async () => result = await work());
            return new Phase(wall, rig.RoundTrips.Last(PtzRig.CameraId)?.Took ?? TimeSpan.Zero) { Timing = result?.Timing };
        }

        Phase cold = await PhaseAsync(() => service.MoveAsync(PtzRig.CameraId, Person, 1, 0, 0, TimeSpan.FromMilliseconds(1000), CancellationToken.None));
        await service.StopAsync(PtzRig.CameraId, Person, CancellationToken.None);
        await Task.Delay(400);

        Phase move = await PhaseAsync(() => service.MoveAsync(PtzRig.CameraId, Person, 1, 0, 0, TimeSpan.FromMilliseconds(1000), CancellationToken.None));
        Phase change = await PhaseAsync(() => service.MoveAsync(PtzRig.CameraId, Person, 0, 1, 0, TimeSpan.FromMilliseconds(1000), CancellationToken.None));
        Phase stopAfter = await PhaseAsync(() => service.StopAsync(PtzRig.CameraId, Person, CancellationToken.None));
        await Task.Delay(400);

        await service.MoveAsync(PtzRig.CameraId, Person, -1, 0, 0, TimeSpan.FromMilliseconds(1000), CancellationToken.None);
        await Task.Delay(400);
        Phase stop = await PhaseAsync(() => service.StopAsync(PtzRig.CameraId, Person, CancellationToken.None));

        var numbers = new Numbers(cold, move, change, stopAfter, stop);
        output.WriteLine(
            $"PTZ latency {label}: cold move {numbers.Cold}, warm move {numbers.Move}, direction change {numbers.DirectionChange}, "
            + $"stop right after a move {numbers.StopAfterMove}, stop alone {numbers.Stop}");
        return numbers;
    }

    /// <summary>What the box may add to each warm phase, over the camera's own answer.</summary>
    private static void AssertBoxShare(Numbers numbers, TimeSpan share)
    {
        foreach ((string name, Phase phase) in new[] { ("warm move", numbers.Move), ("direction change", numbers.DirectionChange), ("stop after a move", numbers.StopAfterMove), ("stop alone", numbers.Stop) })
        {
            Assert.True(phase.Box < share, $"{name}: {phase}");
        }
    }

    [OnvifSimulatorFact]
    public async Task The_fast_camera_takes_a_move_and_a_stop_in_well_under_three_hundred_milliseconds()
    {
        Numbers fast = await MeasureAsync("fast", OnvifSim.PtzDeviceService(0));

        // The box's share of each phase, not the wall time: the simulator behind Docker's port forwarding on a loaded machine answers in hundreds of
        // milliseconds at times (PTZ round 2 review), which is not this box's to answer for.
        AssertBoxShare(fast, TimeSpan.FromMilliseconds(300));
    }

    [OnvifSimulatorFact]
    public async Task The_slow_camera_takes_its_own_time_for_a_move_and_a_stop_and_the_box_adds_under_five_hundred_milliseconds()
    {
        Numbers slow = await MeasureAsync("slow (the camera takes 1500 ms over each request)", OnvifSim.PtzSlowHttpsDeviceService);

        // The camera's own time is its own (and longer on a loaded machine); the box's share is bounded, with room for a loaded machine.
        AssertBoxShare(slow, TimeSpan.FromMilliseconds(500));
        Assert.True(slow.Move.Camera >= SlowAnswer - TimeSpan.FromMilliseconds(50), $"the slow camera answered in {slow.Move.Camera.TotalMilliseconds:F0} ms: not the slow camera?");

        // The first move opens the camera: the clock, then two rounds of requests asked together, then the move (PTZ round 2 review: five requests in a
        // row came before the move), so four of the camera's round trips, and one more for the second connection the requests asked together need (a TLS
        // handshake on this HTTPS camera).
        Assert.True(slow.Cold.Wall < (slow.Move.Camera * 5) + TimeSpan.FromMilliseconds(500), $"cold move: {slow.Cold}, more than five of the camera's round trips");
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
