using Bullseye.Control.Domain.Ptz;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// The PTZ view calibration: a step of a known amount, a click where the old middle of the picture went, and the share of the range the widest
/// picture spans, which the absolute move mode then uses.
/// </summary>
public class PtzCalibrationTests
{
    private static readonly PtzSpan Range = new(-1, 1);

    /// <summary>
    /// Where a camera whose widest picture truly spans <paramref name="trueShare"/> of the range shows the old middle after a move of <paramref name="sent"/>: a
    /// share of the picture from its middle, right or up positive. A camera that turns the wrong way shows it on the side it turned to.
    /// </summary>
    private static double Seen(double sent, double trueShare, double width, double? zoomLevel, bool inverted = false)
    {
        double picture = trueShare * width / PtzGeometry.Narrowing(zoomLevel);
        return (inverted ? sent : -sent) / picture;
    }

    [Theory]
    [InlineData(0.4, 0.0)]
    [InlineData(0.15, 0.0)]
    [InlineData(0.25, 0.5)]
    [InlineData(0.6, 1.0)]
    public void A_step_and_the_click_on_the_old_middle_give_back_the_true_share_that_a_click_to_move_then_aims_by(double trueShare, double zoomLevel)
    {
        var start = new PtzPoint(0.3, 0.1, null);

        // Measured with the rough share in use: whatever it is, the share measured is the true one.
        PtzCalibrationStep step = PtzGeometry.CalibrationStepOf(start.Pan!.Value, Range, PtzGeometry.WidePanShare, 1, zoomLevel);
        double offset = Seen(step.Sent, trueShare, Range.Width, zoomLevel);
        PtzCalibrationReading reading = PtzGeometry.CalibratedShare(step.Sent, Range.Width, offset, zoomLevel);

        Assert.Equal(PtzCalibrationFault.None, reading.Fault);
        Assert.Equal(trueShare, reading.Share!.Value, 9);

        // A click on the old middle by the measured share sends the camera back to the start: the inverse agrees with the absolute move.
        PtzPoint back = PtzGeometry.Absolute(0.5 + offset, 0.5, new PtzPoint(step.Target, start.Tilt, null), Range, Range, zoomLevel, reading.Share.Value)!.Value;
        Assert.Equal(start.Pan!.Value, back.Pan!.Value, 9);
        Assert.Equal(start.Tilt!.Value, back.Tilt!.Value, 9);
    }

    [Fact]
    public void A_tilt_step_measures_the_tilt_share_and_the_absolute_move_takes_each_share_on_its_own_axis()
    {
        PtzCalibrationStep step = PtzGeometry.CalibrationStepOf(0.1, Range, PtzGeometry.WideTiltShare, 0.5, null);
        PtzCalibrationReading reading = PtzGeometry.CalibratedShare(step.Sent, Range.Width, Seen(step.Sent, 0.09, Range.Width, null), null);

        Assert.Equal(0.09, reading.Share!.Value, 9);

        PtzPoint aimed = PtzGeometry.Absolute(1, 0, new PtzPoint(0, 0, null), Range, Range, 0, panShare: 0.4, tiltShare: 0.09)!.Value;
        Assert.Equal(0.5 * 0.4 * 2, aimed.Pan!.Value, 9);
        Assert.Equal(0.5 * 0.09 * 2, aimed.Tilt!.Value, 9);
    }

    [Fact]
    public void The_step_moves_the_old_middle_a_quarter_of_the_picture_by_the_share_in_use_toward_the_side_with_more_room()
    {
        PtzCalibrationStep fromRight = PtzGeometry.CalibrationStepOf(0.3, Range, 0.25, 1, 0);
        PtzCalibrationStep fromLeft = PtzGeometry.CalibrationStepOf(-0.3, Range, 0.25, 1, 0);
        PtzCalibrationStep zoomed = PtzGeometry.CalibrationStepOf(-0.3, Range, 0.25, 0.4, 1);

        Assert.Equal(-0.125, fromRight.Sent, 9);
        Assert.Equal(0.175, fromRight.Target, 9);
        Assert.Equal(0.125, fromLeft.Sent, 9);
        Assert.Equal(0.25 * 0.4 * 0.25 * 2 / (1 + PtzGeometry.ZoomGain), zoomed.Sent, 9);
    }

    [Fact]
    public void The_fine_step_scales_up_to_one_and_a_half_still_goes_toward_the_room_and_a_larger_scale_is_held_there()
    {
        PtzCalibrationStep fine = PtzGeometry.CalibrationStepOf(0.3, Range, 0.25, 1.2, 0);
        PtzCalibrationStep widest = PtzGeometry.CalibrationStepOf(0, Range, 1, 1.5, 0);
        PtzCalibrationStep beyond = PtzGeometry.CalibrationStepOf(0, Range, 1, 3, 0);
        PtzCalibrationStep pastTheEnd = PtzGeometry.CalibrationStepOf(1.2, Range, 1, 1.5, null);

        Assert.Equal(-0.15, fine.Sent, 9);
        Assert.Equal(0.75, widest.Sent, 9);
        Assert.Equal(widest.Sent, beyond.Sent, 9);

        // Toward the room from past the end: 1.2 − 0.75 = 0.45, inside the range, and that amount is the one measured by.
        Assert.Equal(0.45, pastTheEnd.Target, 9);
        Assert.Equal(-0.75, pastTheEnd.Sent, 9);
    }

    [Fact]
    public void A_step_clamped_at_the_end_of_the_range_is_measured_by_the_amount_actually_sent()
    {
        // Toward the side with more room a step of at most 0.375 of the range (a share of 1 at the largest scale, 1.5) always fits, so the clamp bites on a camera
        // that reports a position past the end of the range its node lists: here 1.2 of [-1, 1]. The step of 0.125 toward the room lands at 1.075, which is
        // clamped to 1: 0.2 was sent.
        PtzCalibrationStep step = PtzGeometry.CalibrationStepOf(1.2, Range, 0.25, 1, null);

        Assert.Equal(1, step.Target, 9);
        Assert.Equal(-0.2, step.Sent, 9);

        PtzCalibrationReading reading = PtzGeometry.CalibratedShare(step.Sent, Range.Width, Seen(step.Sent, 0.3, Range.Width, null), null);
        Assert.Equal(0.3, reading.Share!.Value, 9);

        // Measured by the step's own amount instead, it would be wrong.
        Assert.NotEqual(0.3, PtzGeometry.CalibratedShare(-0.125, Range.Width, Seen(step.Sent, 0.3, Range.Width, null), null).Share!.Value, 3);
    }

    [Fact]
    public void An_old_middle_that_moved_the_same_way_as_the_camera_is_an_inverted_axis_and_measures_nothing()
    {
        PtzCalibrationStep step = PtzGeometry.CalibrationStepOf(0.3, Range, 0.25, 1, null);

        PtzCalibrationReading reading = PtzGeometry.CalibratedShare(step.Sent, Range.Width, Seen(step.Sent, 0.3, Range.Width, null, inverted: true), null);

        Assert.Equal(PtzCalibrationFault.Inverted, reading.Fault);
        Assert.Null(reading.Share);
    }

    [Fact]
    public void An_inverted_axis_corrected_by_its_setting_measures_like_a_correct_camera()
    {
        // The person turned on "Invert left and right": the click is corrected as a click to move is, before it is measured.
        var axes = new PtzAxes(Swap: false, InvertPan: true, InvertTilt: false);
        PtzCalibrationStep step = PtzGeometry.CalibrationStepOf(0.3, Range, 0.25, 1, null);
        double seen = Seen(step.Sent, 0.3, Range.Width, null, inverted: true);

        (double right, _) = axes.Apply(seen, 0);

        Assert.Equal(0.3, PtzGeometry.CalibratedShare(step.Sent, Range.Width, right, null).Share!.Value, 9);
    }

    [Fact]
    public void A_click_at_the_middle_or_one_that_gives_a_share_out_of_range_is_unclear()
    {
        Assert.Equal(PtzCalibrationFault.Unclear, PtzGeometry.CalibratedShare(-0.125, 2, 0.019, null).Fault);
        Assert.Equal(PtzCalibrationFault.Unclear, PtzGeometry.CalibratedShare(-0.125, 2, -0.01, null).Fault);
        Assert.Equal(PtzCalibrationFault.Unclear, PtzGeometry.CalibratedShare(0, 2, 0.25, null).Fault);

        // A share over 1 (the old middle hardly moved) and one under a hundredth (it went far off the picture).
        Assert.Equal(PtzCalibrationFault.Unclear, PtzGeometry.CalibratedShare(-0.125, 2, 0.03, null).Fault);
        Assert.Equal(PtzCalibrationFault.Unclear, PtzGeometry.CalibratedShare(-0.5, 2, 30, null).Fault);
        Assert.Equal(PtzCalibrationFault.None, PtzGeometry.CalibratedShare(-0.125, 2, 0.25, null).Fault);
    }

    [Fact]
    public void A_step_asked_one_way_turns_that_way_whatever_the_room_and_says_how_far_it_was_asked()
    {
        // From 0.3 the side with more room is down the range; asked up it goes up all the same.
        PtzCalibrationStep up = PtzGeometry.CalibrationStepOf(0.3, Range, 0.25, 1, 0, positive: true);
        PtzCalibrationStep down = PtzGeometry.CalibrationStepOf(0.3, Range, 0.25, 1, 0, positive: false);

        Assert.Equal(0.125, up.Sent, 9);
        Assert.Equal(0.125, up.Asked, 9);
        Assert.Equal(-0.125, down.Sent, 9);
        Assert.Equal(-0.125, down.Asked, 9);
        Assert.False(PtzGeometry.LacksRoom(up));
    }

    [Fact]
    public void A_step_the_end_of_the_range_clamps_to_under_a_fifth_of_the_turn_asked_lacks_room_and_one_clamped_less_keeps_what_it_reached()
    {
        // 0.125 asked: from 0.99 only 0.01 is left (8%), from 0.95 0.05 (40%).
        PtzCalibrationStep atTheEnd = PtzGeometry.CalibrationStepOf(0.99, Range, 0.25, 1, 0, positive: true);
        PtzCalibrationStep nearTheEnd = PtzGeometry.CalibrationStepOf(0.95, Range, 0.25, 1, 0, positive: true);

        Assert.True(PtzGeometry.LacksRoom(atTheEnd));
        Assert.False(PtzGeometry.LacksRoom(nearTheEnd));
        Assert.Equal(0.05, nearTheEnd.Sent, 9);
        Assert.Equal(0.125, nearTheEnd.Asked, 9);
    }

    [Theory]
    [InlineData(false, false, false, true, true, true)]
    [InlineData(false, false, false, false, false, true)]
    [InlineData(false, true, false, true, true, false)]
    [InlineData(false, true, false, false, false, true)]
    [InlineData(true, false, false, true, false, true)]
    [InlineData(true, false, true, true, false, false)]
    [InlineData(true, true, false, false, true, false)]
    [InlineData(true, true, true, false, true, false)]
    public void A_direction_as_the_person_sees_it_turns_the_camera_the_way_a_click_to_move_would_through_the_swap_and_the_inversions(
        bool swap, bool invertPan, bool invertTilt, bool pan, bool fedByLeftRight, bool cameraPositiveForRightOrUp)
    {
        var axes = new PtzAxes(swap, invertPan, invertTilt);

        Assert.Equal(fedByLeftRight, axes.FedByLeftRight(pan));
        Assert.Equal(cameraPositiveForRightOrUp, axes.CameraWay(pan, personPositive: true));
        Assert.Equal(!cameraPositiveForRightOrUp, axes.CameraWay(pan, personPositive: false));

        // The same as a click to move: a click right (or up) of the middle on the axis that feeds this camera axis turns it the same way.
        (double cameraPan, double cameraTilt) = fedByLeftRight ? axes.Apply(0.3, 0) : axes.Apply(0, 0.3);
        double fed = pan ? cameraPan : cameraTilt;
        Assert.Equal(cameraPositiveForRightOrUp, fed > 0);

        // Its own inverse: the camera's way gives back the person's.
        Assert.True(axes.CameraWay(pan, axes.CameraWay(pan, personPositive: true)));
    }
}
