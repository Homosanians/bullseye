using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Autotrack;

/// <summary>
/// The follow of a parked car that tilted the camera to the bottom of its range: a camera that turns less than planned, and the AI host's
/// tracker shifted by the planned motion, read the car as moving the other way; a step led by that velocity sent the camera after it and it ran away.
/// </summary>
public class AutotrackDriftTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 16, 10, 0, 0, TimeSpan.Zero);

    /// <summary>A parked car a quarter of the picture below the middle: the first move tilts down to it.</summary>
    private static Walker ParkedCar => new(1, DetectorLabels.Vehicle, 0.44, 0.7, 0.12, 0.1, []);

    /// <summary>A camera that turns <paramref name="share"/> of what it is sent, seen through the AI host's tracker.</summary>
    private static RigCamera ShortTurning(double share = 0.6) => new() { TurnShare = share, PlannedTracker = true };

    [Theory]
    [InlineData(AutotrackMoveKind.Steps, 0.6, 1, AutotrackAim.HeadBody)]
    [InlineData(AutotrackMoveKind.Steps, 0.6, 2, AutotrackAim.HeadBody)]
    [InlineData(AutotrackMoveKind.Steps, 0.6, 1, AutotrackAim.Edges)]
    [InlineData(AutotrackMoveKind.Steps, 0.6, 1, AutotrackAim.Centre)]
    [InlineData(AutotrackMoveKind.Continuous, 0.6, 1, AutotrackAim.HeadBody)]
    [InlineData(AutotrackMoveKind.Continuous, 0.25, 1, AutotrackAim.HeadBody)]
    [InlineData(AutotrackMoveKind.Continuous, 0.6, 1, AutotrackAim.Edges)]
    public void A_parked_car_is_held_by_a_camera_that_turns_less_than_planned(AutotrackMoveKind mode, double share, int seed, AutotrackAim aim)
    {
        // On main the steps cases ran away (the car in the picture 11% of frames, the follow lost); continuous held it there too, and is unchanged.
        RigRun run = new VirtualPtzRig(ShortTurning(share), seed).Run(ParkedCar, 30, new AutotrackTuning { Mode = mode, Aim = aim });

        // The car is 0.25 of a picture height below the middle: the camera needs about that much tilt.
        Assert.True(run.MostTiltAway <= 0.6, $"tilted {run.MostTiltAway:F2} picture heights away");
        Assert.True(run.InPictureShare >= 0.95, $"in the picture {run.InPictureShare:P1}");
        Assert.True(run.MostPanAway <= 0.1, $"panned {run.MostPanAway:F2} picture widths away");
        Assert.Equal(FollowState.Following, run.Session.State);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_parked_car_in_steps_never_sends_the_camera_past_the_cap(int seed)
    {
        // Steps aim at the box with no lead and act only on settled frames: a minute on a parked car, with a camera that turns half of what it is sent, keeps
        // the camera within the cap of where it began.
        RigRun run = new VirtualPtzRig(ShortTurning(0.5), seed).Run(ParkedCar with { Top = 0.8 }, 60, new AutotrackTuning { Mode = AutotrackMoveKind.Steps });

        Assert.True(run.MostTiltAway <= AutotrackFigures.MostViewsAway, $"tilted {run.MostTiltAway:F2} picture heights away");
        Assert.True(run.InPictureShare >= 0.95, $"in the picture {run.InPictureShare:P1}");
    }

    [Theory]
    [InlineData(AutotrackMoveKind.Steps)]
    [InlineData(AutotrackMoveKind.Continuous)]
    public void A_walker_is_still_followed_by_a_camera_that_turns_less_than_planned(AutotrackMoveKind mode)
    {
        // Walks right for 12 s (about 1.4 pictures), down a little, then stands: the camera keeps it in the picture all the way.
        var walker = new Walker(1, DetectorLabels.Person, 0.46, 0.35, 0.08, 0.3,
            [new WalkLeg(12, Walker.WalkingSpeed, 0), new WalkLeg(4, 0, Walker.WalkingSpeed * 0.5), new WalkLeg(10, 0, 0)]);

        RigRun run = new VirtualPtzRig(ShortTurning()).Run(walker, 26, new AutotrackTuning { Mode = mode });

        // Half the frames in the middle third: the camera turns 60% of what it plans, so it is behind; what matters is that it never loses the walker.
        Assert.True(run.InPictureShare >= 0.95, $"in the picture {run.InPictureShare:P1}");
        Assert.True(run.MiddleThirdShare >= 0.5, $"middle third {run.MiddleThirdShare:P1}");
        Assert.True(run.MostPanAway >= 1.2, $"panned {run.MostPanAway:F2} picture widths");
        Assert.Equal(FollowState.Following, run.Session.State);
    }

    [Theory]
    [InlineData(AutotrackAim.HeadBody)]
    [InlineData(AutotrackAim.Centre)]
    public void A_walker_crossing_three_wide_pictures_zoomed_in_is_followed_without_stopping(AutotrackAim aim)
    {
        // Zoomed to 0.3 (about 3 times narrower) on a camera whose curve was measured: the walker crosses three pictures at the widest zoom, about nine
        // zoomed ones. The cap counts the turn as an angle (widest pictures), and the walker is seen out that way at every step, so it never holds it back.
        // A pan range ten wide pictures across (the default rig's is five, and the walk would reach its end).
        var camera = new RigCamera { StartZoom = 0.3, PanShare = 0.1 };
        var tuning = new AutotrackTuning { Mode = AutotrackMoveKind.Steps, Aim = aim, ZoomReadTrusted = true, Narrowing = AutotrackZoomTests.RigCurve };
        var walker = new Walker(1, DetectorLabels.Person, 0.48, 0.45, 0.03, 0.1, [new WalkLeg(60, 0.05, 0)]);

        RigRun run = new VirtualPtzRig(camera).Run(walker, 62, tuning);

        Assert.True(run.InPictureShare >= 0.95, $"in the picture {run.InPictureShare:P1}");
        Assert.True(run.MostPanAway >= 2.8, $"panned {run.MostPanAway:F2} wide pictures");
        Assert.Equal(FollowState.Following, run.Session.State);
        DateTimeOffset[] steps = [.. run.Commands.Where(sent => sent.Command is AutotrackStep).Select(sent => sent.At)];
        TimeSpan longest = steps.Zip(steps.Skip(1)).Max(pair => pair.Second - pair.First);
        Assert.True(longest <= TimeSpan.FromSeconds(3), $"no step for {longest.TotalSeconds:F1} s while it walked");
    }

    [Fact]
    public void The_cap_stops_edges_framing_from_chasing_a_cut_off_end_that_never_shows()
    {
        // A tall thing cut off at the bottom of the picture whose sightings never change (a pole, or a camera that does not turn): framing by the edges steps
        // toward the cut again and again. Its head and body point stays inside the dead zone, so the cap holds the camera about one picture down.
        var controller = new AutotrackController(new AutotrackTuning { Mode = AutotrackMoveKind.Steps, Aim = AutotrackAim.Edges });
        double halfWay = 0;
        for (int i = 0; i < 120; i++)
        {
            DateTimeOffset at = T0 + TimeSpan.FromSeconds(i);
            controller.Next(new TargetSighting(1, DetectorLabels.Person, new PictureBox(0.46, 0.3, 0.08, 0.7), 0, 0, at), at);
            halfWay = i == 60 ? controller.Turned.Tilt : halfWay;
        }

        double tilt = controller.Turned.Tilt;
        Assert.True(tilt < -0.5, $"sent only {-tilt:F2} picture heights down: the cut never moved it");
        Assert.True(-tilt <= AutotrackFigures.MostViewsAway + 1e-9, $"sent {-tilt:F2} picture heights down");
        Assert.Equal(halfWay, tilt);
    }

    [Fact]
    public void Past_the_cap_a_target_seen_out_that_way_is_still_followed()
    {
        // A box out below the dead zone on every sighting: the target is seen there, so the camera goes on down past the cap.
        var controller = new AutotrackController(new AutotrackTuning { Mode = AutotrackMoveKind.Steps });
        for (int i = 0; i < 40; i++)
        {
            DateTimeOffset at = T0 + TimeSpan.FromSeconds(i);
            controller.Next(Car(0.5, 0.8, at), at);
        }

        Assert.True(-controller.Turned.Tilt > AutotrackFigures.MostViewsAway + 1, $"sent {-controller.Turned.Tilt:F2} picture heights down");
    }

    [Fact]
    public void The_cap_counts_the_turn_in_wide_pictures()
    {
        // Zoomed in three times by a measured curve: a step of 0.3 of the zoomed picture is a tenth of a wide one.
        NarrowingCurve curve = NarrowingCurve.Of([new(0, 1), new(1, 3)])!;
        var controller = new AutotrackController(new AutotrackTuning { Mode = AutotrackMoveKind.Steps, ZoomReadTrusted = true, Narrowing = curve }) { ZoomLevel = 1 };

        Assert.IsType<AutotrackStep>(controller.Next(Car(0.8, 0.5, T0), T0));

        Assert.Equal(0.1, controller.Turned.Pan, 6);
    }

    [Fact]
    public void With_no_measured_zoom_curve_the_speeds_are_not_scaled()
    {
        // Zoomed half way in, on a camera whose zoom read is trusted: the guess (1 + 7 x level) would make the speeds 4.5 times faster in the picture, so a
        // slower velocity would be sent for the same offset. Without a measured curve the velocity is the widest zoom's.
        AutotrackCommand? wide = ContinuousAt(zoom: 0, NarrowingCurve.Guess);
        AutotrackCommand? zoomed = ContinuousAt(zoom: 0.5, NarrowingCurve.Guess);
        AutotrackCommand? measured = ContinuousAt(zoom: 0.5, NarrowingCurve.Of([new NarrowingPoint(0, 1), new NarrowingPoint(1, 9)])!);

        Assert.Equal(wide, zoomed);
        Assert.NotEqual(wide, measured);
    }

    [Theory]
    [InlineData(AutotrackMoveKind.Steps)]
    [InlineData(AutotrackMoveKind.Pulses)]
    public void A_person_is_aimed_at_the_head_body_point_with_no_lead(AutotrackMoveKind mode)
    {
        // The tracker says the person moves down fast; the aim is the box's head and body point all the same.
        var box = new PictureBox(0.76, 0.6, 0.08, 0.3);
        var controller = new AutotrackController(new AutotrackTuning { Mode = mode });

        controller.Next(new TargetSighting(1, DetectorLabels.Person, box, 0.3, 0.5, T0), T0);

        AutotrackPlan plan = Assert.IsType<AutotrackPlan>(controller.LastPlan);
        Assert.Equal(box.CenterX, plan.AimX, 6);
        Assert.Equal(box.Top + (box.Height * AutotrackFigures.PersonAim), plan.AimY, 6);
        Assert.Equal(0, plan.PaceRight);
        Assert.Equal(0, plan.PaceUp);
    }

    [Theory]
    [InlineData(AutotrackMoveKind.Steps)]
    [InlineData(AutotrackMoveKind.Pulses)]
    public void A_car_is_aimed_at_its_centre_with_no_lead(AutotrackMoveKind mode)
    {
        var box = new PictureBox(0.7, 0.7, 0.16, 0.1);
        var controller = new AutotrackController(new AutotrackTuning { Mode = mode });

        AutotrackCommand? command = controller.Next(new TargetSighting(1, DetectorLabels.Vehicle, box, 0.3, 0.5, T0), T0);

        AutotrackPlan plan = Assert.IsType<AutotrackPlan>(controller.LastPlan);
        Assert.Equal(box.CenterX, plan.AimX, 6);
        Assert.Equal(box.CenterY, plan.AimY, 6);
        if (command is AutotrackStep step)
        {
            Assert.Equal(box.CenterX, step.X, 6);
            Assert.Equal(box.CenterY, step.Y, 6);
        }
    }

    [Fact]
    public void The_settle_after_a_step_grows_with_the_step()
    {
        // A small step (0.2 of the picture) settles in the least wait; a large one (0.45) in a quarter of the step time per quarter picture, about 315 ms.
        DateTimeOffset settled = T0 + AutotrackFigures.StepTime;
        DateTimeOffset early = settled + AutotrackFigures.Settle + TimeSpan.FromMilliseconds(50);
        DateTimeOffset late = settled + TimeSpan.FromMilliseconds(350);

        var small = new AutotrackController(new AutotrackTuning { Mode = AutotrackMoveKind.Steps });
        Assert.NotNull(small.Next(Car(0.7, 0.5, T0), T0));
        Assert.Null(small.Next(Car(0.7, 0.5, settled), settled + TimeSpan.FromMilliseconds(100)));
        Assert.NotNull(small.Next(Car(0.7, 0.5, early), early + TimeSpan.FromMilliseconds(100)));

        var large = new AutotrackController(new AutotrackTuning { Mode = AutotrackMoveKind.Steps });
        Assert.NotNull(large.Next(Car(0.95, 0.5, T0), T0));
        Assert.Null(large.Next(Car(0.95, 0.5, early), early + TimeSpan.FromMilliseconds(100)));
        Assert.NotNull(large.Next(Car(0.95, 0.5, late), late + TimeSpan.FromMilliseconds(100)));
    }

    private static TargetSighting Car(double x, double y, DateTimeOffset at) =>
        new(1, DetectorLabels.Vehicle, new PictureBox(x - 0.06, y - 0.05, 0.12, 0.1), 0, 0, at);

    private static AutotrackCommand? ContinuousAt(double zoom, NarrowingCurve curve)
    {
        var controller = new AutotrackController(new AutotrackTuning { Mode = AutotrackMoveKind.Continuous, ZoomReadTrusted = true, Narrowing = curve })
        {
            ZoomLevel = zoom,
        };
        return controller.Next(Car(0.9, 0.5, T0), T0);
    }
}
