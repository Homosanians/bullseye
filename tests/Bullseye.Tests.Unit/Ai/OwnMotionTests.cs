using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Domain.Tracking;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>The tracker's shift by the image motion of autotrack's own moves, the motion plan, and the PTZ move's end for every other move.</summary>
public class OwnMotionTests
{
    private static Box At(float centreX, float width = 0.1f) => new(centreX - (width / 2f), 0.4f, centreX + (width / 2f), 0.6f);

    private static float CentreX(Box box) => (box.X1 + box.X2) / 2f;

    private static PipelineRig Ptz() => new(PipelineRig.Settings([PipelineRig.Zone("z", "alert", 0.4f, 0f, 0.6f, 1f)], ptz: true));

    private static MotionSegment Pan(double from, double to, float dxPerS) => new(PipelineRig.At(from), PipelineRig.At(to), dxPerS, 0f);

    [Fact]
    public void Shift_moves_the_box_and_keeps_the_velocity()
    {
        // Two filters fed the same walk at 0.25 of the frame a second; one is shifted by 0.1 at the end.
        var shifted = new KalmanBox(At(0.1f), PipelineRig.Start);
        var plain = new KalmanBox(At(0.1f), PipelineRig.Start);
        for (int step = 1; step <= 10; step++)
        {
            foreach (KalmanBox filter in new[] { shifted, plain })
            {
                filter.Predict(PipelineRig.At(0.2 * step));
                filter.Update(At(0.1f + (0.05f * step)));
            }
        }

        shifted.Shift(0.1f, -0.05f, 1f);
        Assert.Equal(CentreX(plain.Box) + 0.1f, CentreX(shifted.Box), 4);
        Assert.Equal(plain.Box.Y1 - 0.05f, shifted.Box.Y1, 4);

        // One second on, both have gone the same way: the speed did not change.
        shifted.Predict(PipelineRig.At(3));
        plain.Predict(PipelineRig.At(3));
        Assert.Equal(CentreX(plain.Box) + 0.1f, CentreX(shifted.Box), 4);
        Assert.Equal(plain.Box.Width, shifted.Box.Width, 4);
    }

    [Fact]
    public void A_scale_shift_grows_the_box_about_its_centre()
    {
        // A box in the middle of the picture grows about its own centre; one off the middle also moves away from it, as a zoom does.
        var middle = new KalmanBox(At(0.5f, width: 0.1f), PipelineRig.Start);
        var aside = new KalmanBox(At(0.3f, width: 0.1f), PipelineRig.Start);

        middle.Shift(0f, 0f, 1.5f);
        aside.Shift(0f, 0f, 1.5f);

        Assert.Equal(0.5f, CentreX(middle.Box), 4);
        Assert.Equal(0.5f, (middle.Box.Y1 + middle.Box.Y2) / 2f, 4);
        Assert.Equal(0.15f, middle.Box.Width, 4);
        Assert.Equal(0.3f, middle.Box.Height, 4);
        Assert.Equal(0.5f + (1.5f * (0.3f - 0.5f)), CentreX(aside.Box), 4);
        Assert.Equal(0.15f, aside.Box.Width, 4);
        Assert.Equal(aside.Box, At(0.3f, width: 0.1f).Shifted(0f, 0f, 1.5f));
    }

    [Fact]
    public void A_zoom_multiplies_the_speed()
    {
        // A box walking at 0.25 of the frame a second walks at 0.375 once the picture is 1.5 times larger.
        var filter = new KalmanBox(At(0.3f), PipelineRig.Start);
        for (int step = 1; step <= 10; step++)
        {
            filter.Predict(PipelineRig.At(0.2 * step));
            filter.Update(At(0.3f + (0.05f * step)));
        }

        filter.Shift(0f, 0f, 1.5f);
        float before = CentreX(filter.Box);
        filter.Predict(PipelineRig.At(2.2));

        Assert.InRange(CentreX(filter.Box) - before, (0.375f * 0.2f) - 0.005f, (0.375f * 0.2f) + 0.005f);
    }

    [Fact]
    public void A_zoom_rate_beyond_a_camera_is_refused_and_a_long_stretch_is_bounded()
    {
        var plan = new MotionPlan();

        Assert.Throws<ArgumentException>(() => plan.Set([new MotionSegment(PipelineRig.At(0), PipelineRig.At(1), 0f, 0f, ScalePerS: 50f)]));

        plan.Set([new MotionSegment(PipelineRig.At(0), PipelineRig.At(1000), 0f, 0f, ScalePerS: MotionPlan.MaxScalePerS)]);
        MotionShift shift = plan.Integral(PipelineRig.At(0), PipelineRig.At(1000));
        Assert.True(float.IsFinite(shift.Scale));
        Assert.Equal(8f, shift.Scale, 3);
    }

    [Fact]
    public void The_plan_integral_over_a_partial_segment_is_proportional()
    {
        var plan = new MotionPlan();
        plan.Set([new MotionSegment(PipelineRig.At(0), PipelineRig.At(2), DxPerS: 0.1f, DyPerS: -0.2f, ScalePerS: (float)Math.Log(2))]);

        // A quarter of the segment, and a stretch that runs past its end.
        MotionShift quarter = plan.Integral(PipelineRig.At(0.5), PipelineRig.At(1));
        MotionShift tail = plan.Integral(PipelineRig.At(1), PipelineRig.At(3));

        Assert.Equal(0.05f, quarter.Dx, 5);
        Assert.Equal(-0.1f, quarter.Dy, 5);
        Assert.Equal(Math.Sqrt(2), quarter.Scale, 4);
        Assert.Equal(0.1f, tail.Dx, 5);
        Assert.Equal(2f, tail.Scale, 4);
        Assert.True(plan.Integral(PipelineRig.At(2), PipelineRig.At(1)).IsNone);

        // A new command takes over from its start: the rest of the old segment goes.
        plan.Set([Pan(1, 2, -0.3f)]);
        Assert.Equal(0.1f - 0.3f, plan.Integral(PipelineRig.At(0), PipelineRig.At(2)).Dx, 5);
    }

    [Fact]
    public void A_box_moved_by_our_pan_keeps_its_track_id()
    {
        PipelineRig rig = JumpByOwnPan(withPlan: true);

        Assert.Equal(1, rig.TracksMade);
        Assert.Equal(1, rig.Pipeline.LiveTracks);
    }

    [Fact]
    public void Without_the_shift_the_same_motion_breaks_the_track()
    {
        PipelineRig rig = JumpByOwnPan(withPlan: false);

        Assert.Equal(2, rig.TracksMade);
    }

    [Fact]
    public void A_zoom_in_keeps_an_off_centre_bystander_on_its_track()
    {
        // A person stands left of the middle; our zoom makes the picture 1.5 times larger in 0.2 s, from rest. The box goes out from
        // the middle of the picture, not about its own centre (worked out here by hand, not with the code under test).
        PipelineRig rig = Ptz();
        float logRate = (float)(Math.Log(1.5) / 0.2);
        var zoom = new MotionSegment(PipelineRig.At(2), PipelineRig.At(2.2), 0f, 0f, logRate);
        var plan = new MotionPlan();
        plan.Set([zoom]);
        Box start = PipelineRig.Walker(0.21);
        static float Out(float v, float s) => 0.5f + (s * (v - 0.5f));
        rig.Pipeline.Trigger(PipelineRig.At(60));
        rig.Run(0, 2, _ => [start]);
        rig.Pipeline.SetPtz(atHome: false, moving: true, ownMove: true);
        rig.Pipeline.SetMotion([zoom]);

        rig.Run(2, 4, s =>
        {
            float k = plan.Integral(PipelineRig.At(2), PipelineRig.At(s)).Scale;
            return [new Box(Out(start.X1, k), Out(start.Y1, k), Out(start.X2, k), Out(start.Y2, k))];
        });
        rig.Pipeline.SetPtz(atHome: false, moving: false, ownMove: true);

        Assert.Equal(1, rig.TracksMade);
        Assert.Equal(1, rig.Pipeline.LiveTracks);
        Assert.Empty(rig.Phase(TrackReportPhase.Confirmed));
    }

    [Fact]
    public void A_move_that_is_not_ours_drops_the_planned_motion()
    {
        // Our pan was planned for 0 to 2 s; a person's move ends at 1 s. A person standing still from then on is not shifted, so is
        // never taken as moved.
        PipelineRig rig = Ptz();
        rig.Pipeline.Trigger(PipelineRig.At(60));
        rig.Pipeline.SetMotion([Pan(0, 2, 0.1f)]);
        rig.Pipeline.SetPtz(atHome: false, moving: true);
        rig.Run(0, 1, _ => []);
        rig.Pipeline.SetPtz(atHome: false, moving: false);

        rig.Run(1, 3, _ => [PipelineRig.Walker(0.3)]);

        Assert.Empty(rig.Phase(TrackReportPhase.Confirmed));
        Assert.Equal(1, rig.TracksMade);
    }

    [Fact]
    public void A_followed_person_held_in_the_middle_is_reported()
    {
        // The camera pans with the person: the person stays in the middle of the picture while the scene goes by at 0.1 a second.
        PipelineRig rig = Ptz();
        rig.Pipeline.Trigger(PipelineRig.At(60));
        rig.Run(0, 1, _ => [PipelineRig.Walker(0.46)]);
        rig.Pipeline.SetPtz(atHome: false, moving: true, ownMove: true);
        rig.Pipeline.SetMotion([Pan(1, 10, -0.1f)]);

        rig.Run(1, 4, _ => [PipelineRig.Walker(0.46)]);

        TrackReport confirmed = Assert.Single(rig.Phase(TrackReportPhase.Confirmed));
        Assert.True(confirmed.PtzAway);
        Assert.Equal(1, rig.TracksMade);
    }

    [Fact]
    public void A_standing_person_panned_across_the_picture_is_not_reported_as_moved()
    {
        // The camera pans: a person standing still slides across the picture by exactly the planned motion.
        PipelineRig rig = Ptz();
        MotionSegment pan = Pan(1, 5, 0.1f);
        var plan = new MotionPlan();
        plan.Set([pan]);
        rig.Pipeline.Trigger(PipelineRig.At(60));
        rig.Run(0, 1, _ => [PipelineRig.Walker(0.1)]);
        rig.Pipeline.SetPtz(atHome: false, moving: true, ownMove: true);
        rig.Pipeline.SetMotion([pan]);

        rig.Run(1, 6, s => [PipelineRig.Walker(0.1 + plan.Integral(PipelineRig.At(1), PipelineRig.At(s)).Dx)]);

        Assert.Empty(rig.Phase(TrackReportPhase.Confirmed));
        Assert.Equal(1, rig.TracksMade);
        Assert.Equal(1, rig.Pipeline.LiveTracks);
    }

    [Fact]
    public void An_own_move_ending_keeps_the_tracks_and_clears_the_stationary_memory()
    {
        PipelineRig rig = WalkerBesideAParkedCar();

        rig.Pipeline.SetPtz(atHome: false, moving: true, ownMove: true);
        rig.Pipeline.SetPtz(atHome: false, moving: false, ownMove: true);

        Assert.Empty(rig.Phase(TrackReportPhase.Ended));
        Assert.Equal(1, rig.Pipeline.LiveTracks);
        Assert.Equal(0, rig.Pipeline.Stationary);
        Assert.True(rig.Pipeline.Ptz.OwnMove);
    }

    [Fact]
    public void A_move_that_is_not_ours_still_ends_every_track()
    {
        PipelineRig rig = WalkerBesideAParkedCar();

        // A plan does not make a move ours: only the control host's word does.
        rig.Pipeline.SetMotion([Pan(19, 30, 0.1f)]);
        rig.Pipeline.SetPtz(atHome: false, moving: true);
        rig.Pipeline.SetPtz(atHome: false, moving: false);

        TrackReport ended = Assert.Single(rig.Phase(TrackReportPhase.Ended));
        Assert.Equal(2, ended.Number);
        Assert.Equal(0, rig.Pipeline.LiveTracks);
        Assert.Equal(0, rig.Pipeline.Stationary);
    }

    [Fact]
    public void Zones_still_pause_while_away_during_autotrack()
    {
        PipelineRig rig = Ptz();
        rig.Pipeline.SetPtz(atHome: false, moving: true, ownMove: true);

        // The walker crosses the zone in the picture during the move and after it, still away from home.
        rig.Run(0, 4, s => [PipelineRig.Walker(0.05 + (s * 0.1))]);
        rig.Pipeline.SetPtz(atHome: false, moving: false, ownMove: true);
        rig.Run(4, 8, s => [PipelineRig.Walker(0.05 + (s * 0.1))]);

        Assert.NotEmpty(rig.Phase(TrackReportPhase.Confirmed));
        Assert.All(rig.Tracks, t =>
        {
            Assert.Empty(t.Report.Zones);
            Assert.Empty(t.Report.EnteredNow);
        });
        Assert.Equal(1, rig.TracksMade);
    }

    // A person standing at 0.2 is tracked; then our pan moves the picture by 0.3 in 0.2 s, far more than the box's width in one
    // detector step, from rest. The move ends as our own, so the PTZ move's end of every track decides nothing here.
    private static PipelineRig JumpByOwnPan(bool withPlan)
    {
        PipelineRig rig = Ptz();
        MotionSegment pan = Pan(2, 2.2, 1.5f);
        var plan = new MotionPlan();
        plan.Set([pan]);
        rig.Pipeline.Trigger(PipelineRig.At(60));
        rig.Run(0, 2, _ => [PipelineRig.Walker(0.2)]);
        Assert.Equal(1, rig.TracksMade);

        rig.Pipeline.SetPtz(atHome: false, moving: true, ownMove: true);
        if (withPlan)
        {
            rig.Pipeline.SetMotion([pan]);
        }

        rig.Run(2, 4, s => [PipelineRig.Walker(0.2 + plan.Integral(PipelineRig.At(2), PipelineRig.At(s)).Dx)]);
        rig.Pipeline.SetPtz(atHome: false, moving: false, ownMove: true);
        Assert.Empty(rig.Phase(TrackReportPhase.Ended));
        return rig;
    }

    // As the PTZ move's own test: a parked car remembered, then a walker reported and live.
    private static PipelineRig WalkerBesideAParkedCar()
    {
        PipelineRig rig = Ptz();
        rig.Pipeline.Trigger(PipelineRig.At(60));
        rig.Run(0, 15, s => s < 5 ? [PipelineRig.Walker(0.8)] : []);
        rig.Run(15, 19, s => [PipelineRig.Walker(0.05 + ((s - 15) * 0.1))]);
        Assert.Equal(1, rig.Pipeline.Stationary);
        Assert.Equal(1, rig.Pipeline.LiveTracks);
        return rig;
    }
}
