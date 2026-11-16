using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Autotrack;

/// <summary>
/// The follow of a parked car that tilted the camera to the bottom of its range: a camera that turns less than planned, and the AI host's
/// tracker shifted by the planned motion, read the car as moving the other way; that velocity fed back into the next command and the camera ran away.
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
    [InlineData(AutotrackMoveKind.Continuous, 0.6, 1, AutotrackAim.HeadBody)]
    [InlineData(AutotrackMoveKind.Continuous, 0.25, 1, AutotrackAim.HeadBody)]
    [InlineData(AutotrackMoveKind.Steps, 0.6, 1, AutotrackAim.Edges)]
    [InlineData(AutotrackMoveKind.Continuous, 0.6, 1, AutotrackAim.Edges)]
    [InlineData(AutotrackMoveKind.Steps, 0.6, 1, AutotrackAim.Centre)]
    public void A_parked_car_is_held_by_a_camera_that_turns_less_than_planned(AutotrackMoveKind mode, double share, int seed, AutotrackAim aim)
    {
        RigRun run = new VirtualPtzRig(ShortTurning(share), seed).Run(ParkedCar, 30, new AutotrackTuning { Mode = mode, Aim = aim });

        // The car is 0.25 of a picture height below the middle: the camera needs about that much tilt.
        Assert.True(run.MostTiltAway <= 0.5, $"tilted {run.MostTiltAway:F2} picture heights away");
        Assert.True(run.InPictureShare >= 0.95, $"in the picture {run.InPictureShare:P1}");
        Assert.True(run.MostPanAway <= 0.1, $"panned {run.MostPanAway:F2} picture widths away");
        Assert.Equal(FollowState.Following, run.Session.State);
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

        Assert.True(run.InPictureShare >= 0.95, $"in the picture {run.InPictureShare:P1}");
        // Half the frames in the middle third: the camera turns 60% of what it plans, so it is behind; what matters is that it never loses the walker.
        Assert.True(run.MiddleThirdShare >= 0.5, $"middle third {run.MiddleThirdShare:P1}");
        Assert.True(run.MostPanAway >= 1.2, $"panned {run.MostPanAway:F2} picture widths");
        Assert.Equal(FollowState.Following, run.Session.State);
    }

    [Fact]
    public void The_cap_stops_a_runaway_the_sightings_do_not_show()
    {
        // A box that creeps down inside the dead zone and jumps back, again and again, as a drifting follow sees a parked car: each creep reads as a pace
        // to keep, and the camera is sent down a little more each time. The cap holds it about one picture height from where the follow began.
        var controller = new AutotrackController(new AutotrackTuning { Mode = AutotrackMoveKind.Continuous });
        double halfWay = 0;
        int downAfterHalfWay = 0;
        for (int i = 0; i < 2000; i++)
        {
            DateTimeOffset at = T0 + TimeSpan.FromMilliseconds(200 * i);
            double y = 0.52 + (0.012 * (i % 10));
            AutotrackCommand? command = controller.Next(Car(0.5, y, at), at);
            halfWay = i == 1000 ? controller.Turned.Tilt : halfWay;
            downAfterHalfWay += i > 1000 && command is AutotrackVelocity { Tilt: < 0 } ? 1 : 0;
        }

        // The creep did send the camera down (most of the cap's way within the first 200 s), and then no further.
        double tilt = controller.Turned.Tilt;
        Assert.True(-halfWay >= AutotrackFigures.MostViewsAway - 0.1, $"sent only {-halfWay:F2} picture heights down: the creep never moved it");
        Assert.True(-tilt <= AutotrackFigures.MostViewsAway, $"sent {-tilt:F2} picture heights down");
        Assert.Equal(0, downAfterHalfWay);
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
    [InlineData(AutotrackMoveKind.Continuous)]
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
    [InlineData(AutotrackMoveKind.Continuous)]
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
    public void A_step_waits_for_a_sighting_taken_after_the_camera_settled()
    {
        var controller = new AutotrackController(new AutotrackTuning { Mode = AutotrackMoveKind.Steps });
        Assert.NotNull(controller.Next(Car(0.8, 0.5, T0), T0));
        DateTimeOffset settled = T0 + AutotrackFigures.StepTime;

        // Taken at the step time, the camera may still be moving: nothing; taken after the settle, a step.
        Assert.Null(controller.Next(Car(0.8, 0.5, settled), settled + TimeSpan.FromMilliseconds(100)));
        DateTimeOffset after = settled + AutotrackFigures.Settle;
        Assert.NotNull(controller.Next(Car(0.8, 0.5, after), after + TimeSpan.FromMilliseconds(100)));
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
