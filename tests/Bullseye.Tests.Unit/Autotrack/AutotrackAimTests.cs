using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Autotrack;

/// <summary>
/// Which point of the followed box the camera aims at (<c>autotrack.aim</c>): head and body (the default, as before), the box's middle,
/// or framing by the box's edges.
/// </summary>
public class AutotrackAimTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 15, 10, 0, 0, TimeSpan.Zero);

    private const double DeadZone = 0.15;

    private static double Margin => DeadZone * AutotrackFigures.EdgeMarginShare;

    private static double Inner => Margin + (DeadZone * AutotrackFigures.EdgeReleaseShare);

    private static AutotrackTuning Tuning(AutotrackMoveKind mode, AutotrackAim aim) => new() { Mode = mode, DeadZone = DeadZone, Aim = aim };

    private static TargetSighting Seen(string label, double left, double top, double right, double bottom, DateTimeOffset at) =>
        new(1, label, new PictureBox(left, top, right - left, bottom - top), 0, 0, at);

    [Fact]
    public void Each_aim_has_its_own_point()
    {
        TargetSighting person = Seen(DetectorLabels.Person, 0.4, 0.2, 0.6, 0.6, T0);
        TargetSighting car = Seen(DetectorLabels.Vehicle, 0.4, 0.2, 0.6, 0.6, T0);

        Assert.Equal((0.5, 0.2 + (0.4 * AutotrackFigures.PersonAim)), MotionPredictor.Aim(person, AutotrackAim.HeadBody));
        Assert.Equal(MotionPredictor.Aim(person), MotionPredictor.Aim(person, AutotrackAim.HeadBody));
        Assert.Equal((0.5, 0.4), MotionPredictor.Aim(person, AutotrackAim.Centre));
        Assert.Equal((0.5, 0.4), MotionPredictor.Aim(car, AutotrackAim.HeadBody));
        Assert.Equal((0.5, 0.4), MotionPredictor.Aim(car, AutotrackAim.Centre));
    }

    [Theory]
    [InlineData(AutotrackMoveKind.Steps)]
    [InlineData(AutotrackMoveKind.Pulses)]
    [InlineData(AutotrackMoveKind.Continuous)]
    public void Head_and_body_moves_where_the_box_centre_does_not(AutotrackMoveKind mode)
    {
        // A tall person: the head and body point (0.1 + 0.6 × 0.35 = 0.31) is 0.19 above the middle, the box's middle (0.4) only 0.1.
        TargetSighting tall = Seen(DetectorLabels.Person, 0.45, 0.1, 0.55, 0.7, T0);

        AutotrackCommand? headBody = new AutotrackController(Tuning(mode, AutotrackAim.HeadBody)).Next(tall, T0);
        AutotrackCommand? centre = new AutotrackController(Tuning(mode, AutotrackAim.Centre)).Next(tall, T0);

        Assert.NotNull(headBody);
        Assert.Null(centre);
    }

    [Fact]
    public void Centre_steps_to_the_middle_of_the_box()
    {
        AutotrackStep step = Assert.IsType<AutotrackStep>(
            new AutotrackController(Tuning(AutotrackMoveKind.Steps, AutotrackAim.Centre)).Next(Seen(DetectorLabels.Person, 0.7, 0.1, 0.9, 0.9, T0), T0));

        Assert.Equal(0.8, step.X, 6);
        Assert.Equal(0.5, step.Y);
    }

    [Theory]
    [InlineData(AutotrackMoveKind.Steps)]
    [InlineData(AutotrackMoveKind.Pulses)]
    [InlineData(AutotrackMoveKind.Continuous)]
    public void Edges_a_standing_person_inside_the_safe_area_gets_no_move(AutotrackMoveKind mode)
    {
        // Far from the middle (head and body would turn to it), but every edge is inside the safe area.
        var controller = new AutotrackController(Tuning(mode, AutotrackAim.Edges));
        TargetSighting standing = Seen(DetectorLabels.Person, 0.7, 0.15, 0.8, 0.75, T0);

        Assert.NotNull(new AutotrackController(Tuning(mode, AutotrackAim.HeadBody)).Next(standing, T0));
        for (int i = 0; i < 10; i++)
        {
            DateTimeOffset at = T0 + TimeSpan.FromSeconds(i * 0.2);
            Assert.Null(controller.Next(standing with { At = at }, at));
        }
    }

    [Fact]
    public void Edges_a_box_whose_bottom_leaves_the_safe_area_moves_down_just_enough()
    {
        var controller = new AutotrackController(Tuning(AutotrackMoveKind.Steps, AutotrackAim.Edges));

        AutotrackStep step = Assert.IsType<AutotrackStep>(controller.Next(Seen(DetectorLabels.Person, 0.45, 0.5, 0.55, 0.95, T0), T0));

        // The bottom comes back to the safe area's inner band and no further; the other axis is left alone.
        Assert.Equal(0.5, step.X);
        Assert.Equal(0.5 + (0.95 - (1 - Inner)), step.Y, 6);
    }

    [Theory]
    [InlineData(AutotrackMoveKind.Steps)]
    [InlineData(AutotrackMoveKind.Pulses)]
    public void Edges_a_big_car_clipped_at_the_right_edge_is_brought_in_and_left_there(AutotrackMoveKind mode)
    {
        // The car really spans 0.6 to 1.2 of the picture: its right end is cut off by the edge of the picture, so the box ends at 1.
        var controller = new AutotrackController(Tuning(mode, AutotrackAim.Edges));
        double camera = 0;
        var rights = new List<double>();
        DateTimeOffset now = T0;
        for (int i = 0; i < 20; i++)
        {
            double left = 0.6 - camera;
            double right = Math.Min(1.2 - camera, 1);
            AutotrackCommand? command = controller.Next(Seen(DetectorLabels.Vehicle, left, 0.4, right, 0.7, now), now);
            double moved = command switch
            {
                AutotrackStep step => step.X - 0.5,
                AutotrackPulse pulse => pulse.Plan.PanImageSpeed * pulse.Plan.Length.TotalSeconds,
                _ => 0,
            };
            if (command is not null)
            {
                rights.Add(moved);
            }

            camera += moved;
            now += TimeSpan.FromSeconds(3);
        }

        // It kept turning right until the car's end was in the picture, never back, and then it stopped.
        Assert.NotEmpty(rights);
        Assert.All(rights, moved => Assert.True(moved > 0));
        Assert.True(rights.Count <= 4, $"{rights.Count} moves");
        double finalRight = 1.2 - camera;
        Assert.True(finalRight < 1 - AutotrackFigures.EdgeTouch, $"right end at {finalRight}");
        Assert.True(0.6 - camera > Margin, $"left end at {0.6 - camera}");
        Assert.Null(controller.Next(Seen(DetectorLabels.Vehicle, 0.6 - camera, 0.4, finalRight, 0.7, now), now));
    }

    [Fact]
    public void Edges_a_box_too_wide_to_fit_with_one_end_cut_off_does_not_wander()
    {
        // Wider than the safe area: once the known end reaches the margin the box's middle is kept, and the camera rests.
        var controller = new AutotrackController(Tuning(AutotrackMoveKind.Steps, AutotrackAim.Edges));
        double camera = 0;
        var moves = new List<double>();
        DateTimeOffset now = T0;
        for (int i = 0; i < 20; i++)
        {
            double left = Math.Max(0.32 - camera, 0);
            double right = Math.Min(1.4 - camera, 1);
            if (controller.Next(Seen(DetectorLabels.Vehicle, left, 0.4, right, 0.7, now), now) is AutotrackStep step)
            {
                moves.Add(step.X - 0.5);
                camera += step.X - 0.5;
            }

            now += TimeSpan.FromSeconds(2);
        }

        Assert.All(moves, moved => Assert.True(moved > 0));
        Assert.True(moves.Count <= 3, $"{moves.Count} moves");
    }

    [Fact]
    public void Edges_a_jittering_edge_near_the_safe_area_does_not_make_the_camera_hunt()
    {
        // A person standing still with the box's bottom shaking by 0.01 about the safe area's edge: one step brings it in, then nothing.
        var controller = new AutotrackController(Tuning(AutotrackMoveKind.Steps, AutotrackAim.Edges));
        double camera = 0;
        int steps = 0;
        DateTimeOffset now = T0;
        for (int i = 0; i < 30; i++)
        {
            double jitter = i % 2 == 0 ? 0.01 : -0.01;
            double bottom = 1 - Margin + jitter - camera;
            if (controller.Next(Seen(DetectorLabels.Person, 0.45, bottom - 0.45, 0.55, bottom, now), now) is AutotrackStep step)
            {
                steps++;
                camera += step.Y - 0.5;
            }

            now += TimeSpan.FromSeconds(1);
        }

        Assert.Equal(1, steps);
    }

    [Fact]
    public void Edges_continuous_keeps_moving_until_the_edge_is_inside_the_smaller_band()
    {
        var chasing = new AutotrackController(Tuning(AutotrackMoveKind.Continuous, AutotrackAim.Edges));
        DateTimeOffset later = T0 + TimeSpan.FromMilliseconds(600);

        // The bottom is out: the camera turns down.
        AutotrackVelocity start = Assert.IsType<AutotrackVelocity>(chasing.Next(Seen(DetectorLabels.Person, 0.45, 0.5, 0.55, 0.95, T0), T0));

        // Back inside the safe area but not yet the smaller band: a camera already turning keeps on; a still one does not start.
        TargetSighting between = Seen(DetectorLabels.Person, 0.45, 0.47, 0.55, 0.92, later);
        AutotrackVelocity on = Assert.IsType<AutotrackVelocity>(chasing.Next(between, later));
        AutotrackCommand? still = new AutotrackController(Tuning(AutotrackMoveKind.Continuous, AutotrackAim.Edges)).Next(between, later);

        Assert.True(start.Tilt < 0);
        Assert.True(on.Tilt < 0);
        Assert.Null(still);
    }
}
