using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Autotrack;

/// <summary>
/// The Dune follow (2026-11-22): a Dahua PTZ in continuous mode, aim centre. A full speed tilt up of 0.6, planned to move the picture by 0.327, moved it
/// about 0.41; the next command was built from a sighting about 1.7 s old led by its age and the 0.6 s command delay, and sent tilt down 0.6, which arrived
/// with the person back at the top; later a tilt 1 went out on a box the tracker had not matched. Then the follow of track 33, unseen, kept a new person out.
/// </summary>
public class AutotrackDuneTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 22, 1, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset T(double seconds) => T0 + TimeSpan.FromSeconds(seconds);

    /// <summary>The camera's speeds as the controller has them: tilt 0.6 turns the picture 0.327 of its height a second.</summary>
    private static readonly IReadOnlyList<SpeedStep> Measured = [new(0.2, 0.06), new(0.6, 0.327), new(1.0, 0.6)];

    private static AutotrackTuning Tuning => new()
    {
        Mode = AutotrackMoveKind.Continuous, Aim = AutotrackAim.Centre, PanSpeeds = Measured, TiltSpeeds = Measured, CommandDelay = TimeSpan.FromMilliseconds(600),
    };

    /// <summary>A person whose box's middle is at <paramref name="x"/>, <paramref name="y"/>, moving <paramref name="vy"/> down a second.</summary>
    private static TargetSighting Person(double x, double y, DateTimeOffset at, double vy = 0, long track = 33) =>
        new(track, DetectorLabels.Person, new PictureBox(x - 0.04, y - 0.15, 0.08, 0.3), 0, vy, at);

    [Fact]
    public void No_move_is_built_on_a_sighting_taken_before_the_last_move_took_effect()
    {
        var controller = new AutotrackController(Tuning);

        // The person at the top, seen 1.7 s ago: tilt up 0.6, in effect at 2.3 s.
        Assert.Equal(0.6, Assert.IsType<AutotrackVelocity>(controller.Next(Person(0.5, 0.17, T(0)), T(1.7))).Tilt);

        // A sighting taken at 0.7 s, before the tilt reached the camera, its velocity already down: on main, carried by the tilt planned and led by 2.3 s of
        // that velocity, it read the person far below the middle and sent tilt down 0.6.
        Assert.Null(controller.Next(Person(0.5, 0.15, T(0.7), vy: 0.13), T(2.4)));

        // Once a sighting taken after the tilt took effect comes, the camera acts on it.
        Assert.NotNull(controller.Next(Person(0.5, 0.75, T(2.4)), T(3.1)));
    }

    [Theory]
    [InlineData(1.7, 0.67)]
    [InlineData(0.2, 0.56)]
    public void The_lead_by_the_targets_own_velocity_is_its_age_or_the_command_delay_never_both(double age, double aimY)
    {
        var controller = new AutotrackController(Tuning);

        // Out to the right and moving down 0.1 a second. 1.7 s old, as logged: led 1.7 s, not 2.3 s. 0.2 s old: led the command delay, 0.6 s, not 0.8 s.
        Assert.IsType<AutotrackVelocity>(controller.Next(Person(0.8, 0.5, T(0), vy: 0.1), T(age)));

        Assert.Equal(aimY, controller.LastPlan!.AimY, 3);
    }

    [Theory]
    [InlineData(AutotrackMoveKind.Continuous)]
    [InlineData(AutotrackMoveKind.Steps)]
    [InlineData(AutotrackMoveKind.Pulses)]
    public void A_box_the_tracker_did_not_match_moves_nothing(AutotrackMoveKind mode)
    {
        var controller = new AutotrackController(Tuning with { Mode = mode });

        // Far below the middle, but predicted, not matched: on main the controller alone sent tilt 1 on it (the follow passes it only matched boxes).
        Assert.Null(controller.Next(Person(0.5, 0.95, T(0)) with { Matched = false }, T(0.1)));
    }

    /// <summary>
    /// The Dune's tilt: the person standing at the top, tilt up 0.6 planned to move the picture 0.327; once the camera is still the box is
    /// <paramref name="moved"/> lower; then the person back at the top. Returns the turn the second tilt up plans.
    /// </summary>
    private static double SecondTilt(double moved, double firstVy = 0)
    {
        var controller = new AutotrackController(Tuning);
        Assert.Equal(0.6, Assert.IsType<AutotrackVelocity>(controller.Next(Person(0.5, 0.173, T(0), firstVy), T(0))).Tilt);
        Assert.Equal(0.327, controller.LastPlan!.PlannedUp, 3);

        controller.Next(Person(0.5, 0.173 + moved, T(1.7)), T(1.8));

        Assert.IsType<AutotrackVelocity>(controller.Next(Person(0.5, 0.17, T(3.0)), T(3.0)));
        return controller.LastPlan!.PlannedUp;
    }

    [Fact]
    public void A_camera_that_turns_more_than_its_speeds_say_is_then_planned_closer_to_what_it_turns()
    {
        // 0.41 for 0.327: the figure goes halfway there, in proportion (0.327 times the root of 0.41 / 0.327).
        Assert.Equal(0.366, SecondTilt(0.41), 3);
    }

    [Fact]
    public void One_reading_moves_the_turn_only_so_far()
    {
        // A box 0.8 lower (a person who walked off as well) reads as at most twice the turn, and the figure goes halfway: 0.327 times the root of 2.
        Assert.Equal(0.462, SecondTilt(0.8), 3);
    }

    [Fact]
    public void A_walking_target_teaches_nothing_of_the_turn()
    {
        // Walking up when the tilt was sent: the box's shift is the walk's as much as the camera's.
        Assert.Equal(0.327, SecondTilt(0.41, firstVy: -0.04), 3);
    }

    [Fact]
    public void A_lost_target_gives_its_follow_to_a_new_confirmed_person_at_once()
    {
        // Track 33 unseen from 0 s; track 34, a new confirmed person, at about 8 s, 0.27 from the lost path: on main it was skipped for track 33 until
        // lost_after (10 s) ran out, and by then it had left.
        Assert.True(AutotrackTargets.MayTakeOverLost(DetectorLabels.Person, T(0), DetectorLabels.Person, T(7.5), T(8)));
    }

    [Fact]
    public void A_target_not_yet_lost_keeps_its_follow()
    {
        Assert.False(AutotrackTargets.MayTakeOverLost(DetectorLabels.Person, T(7.5), DetectorLabels.Person, T(7.6), T(8)));
    }

    [Fact]
    public void A_vehicle_never_takes_a_lost_persons_follow_but_a_person_takes_a_lost_vehicles()
    {
        Assert.False(AutotrackTargets.MayTakeOverLost(DetectorLabels.Person, T(0), DetectorLabels.Vehicle, T(7.5), T(8)));
        Assert.True(AutotrackTargets.MayTakeOverLost(DetectorLabels.Vehicle, T(0), DetectorLabels.Person, T(7.5), T(8)));
    }

    [Fact]
    public void A_track_that_was_there_before_the_loss_does_not_take_the_follow()
    {
        // The known retake bug (a standing person near the lost path holding the follow) is not widened: a takeover needs a track new since the loss.
        Assert.False(AutotrackTargets.MayTakeOverLost(DetectorLabels.Person, T(2), DetectorLabels.Person, T(0), T(8)));
        Assert.False(AutotrackTargets.MayTakeOverLost(DetectorLabels.Person, T(2), DetectorLabels.Person, null, T(8)));
    }
}
