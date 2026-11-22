using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Autotrack;

namespace Bullseye.Tests.Unit.Autotrack;

/// <summary>The target's lifecycle (1k Task 3, D9): following, lost, taken again, ended.</summary>
public class FollowSessionTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 12, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(200);

    private static TargetSighting Box(long track, double x, double y, DateTimeOffset at, double vx = 0, string label = DetectorLabels.Person, bool confirmed = true) =>
        new(track, label, new PictureBox(x - 0.04, y - 0.15, 0.08, 0.3), vx, 0, at) { Confirmed = confirmed };

    /// <summary>Runs frames from <paramref name="from"/> to <paramref name="to"/> with no sighting of the target and <paramref name="others"/> at each.</summary>
    private static DateTimeOffset Unseen(FollowSession session, DateTimeOffset from, TimeSpan to, Func<DateTimeOffset, IReadOnlyList<TargetSighting>>? others = null)
    {
        DateTimeOffset now = from;
        while (now - T0 < to && session.State != FollowState.Ended)
        {
            now += Frame;
            session.Observe(now, null, others?.Invoke(now) ?? []);
        }

        return now;
    }

    [Fact]
    public void A_target_unseen_for_a_second_is_lost_and_the_session_holds()
    {
        var session = new FollowSession(Box(1, 0.5, 0.5, T0), T0, FollowLimits.Default);

        session.Observe(T0 + TimeSpan.FromMilliseconds(800), null, []);
        FollowState before = session.State;
        session.Observe(T0 + AutotrackFigures.MissedForLost, null, []);

        Assert.Equal(FollowState.Following, before);
        Assert.Equal(FollowState.Lost, session.State);
        Assert.Equal(FollowEnd.None, session.End);
    }

    [Fact]
    public void Lost_for_lost_after_ends_with_reason_lost()
    {
        var limits = new FollowLimits(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(300));
        var session = new FollowSession(Box(1, 0.5, 0.5, T0), T0, limits);

        // Counted from the last match: still lost just before 10 s, ended at 10 s.
        session.Observe(T0 + TimeSpan.FromSeconds(9.9), null, []);
        FollowState before = session.State;
        session.Observe(T0 + TimeSpan.FromSeconds(10), null, []);

        Assert.Equal(FollowState.Lost, before);
        Assert.Equal(FollowState.Ended, session.State);
        Assert.Equal(FollowEnd.Lost, session.End);
        Assert.True(session.ReturnsToPoint);
        Assert.Equal(T0 + TimeSpan.FromSeconds(10), session.EndedAt);
    }

    [Fact]
    public void A_new_track_near_the_prediction_is_taken_within_the_lost_window()
    {
        // The target walks right at 0.1 a second; its track breaks at 1 s, and the tracker starts a new one for the same person at 3 s.
        var session = new FollowSession(Box(1, 0.5, 0.5, T0, vx: 0.1), T0, FollowLimits.Default);
        session.Observe(T0 + TimeSpan.FromSeconds(1), Box(1, 0.6, 0.5, T0 + TimeSpan.FromSeconds(1), vx: 0.1), []);
        DateTimeOffset now = Unseen(session, T0 + TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2.8));
        FollowState before = session.State;

        now += Frame;
        session.Observe(now, null, [Box(7, 0.81, 0.52, now, vx: 0.1)]);

        Assert.Equal(FollowState.Lost, before);
        Assert.Equal(FollowState.Following, session.State);
        Assert.Equal(7, session.Target.TrackId);
        Assert.Equal(1, session.Retakes);
    }

    [Fact]
    public void A_track_far_from_the_prediction_is_not_taken()
    {
        var session = new FollowSession(Box(1, 0.5, 0.5, T0), T0, FollowLimits.Default);

        // Another person crosses the picture the whole time the target is gone, never within 0.15 of where it was.
        Unseen(session, T0, TimeSpan.FromSeconds(12), now => [Box(2, 0.05 + (0.05 * (now - T0).TotalSeconds % 0.25), 0.5, now)]);

        Assert.Equal(FollowState.Ended, session.State);
        Assert.Equal(FollowEnd.Lost, session.End);
        Assert.Equal(1, session.Target.TrackId);
        Assert.Equal(0, session.Retakes);
    }

    [Theory]
    [InlineData(DetectorLabels.Vehicle, true)]
    [InlineData(DetectorLabels.Person, false)]
    public void Only_a_confirmed_track_of_the_same_label_is_taken(string label, bool confirmed)
    {
        var session = new FollowSession(Box(1, 0.5, 0.5, T0), T0, FollowLimits.Default);
        DateTimeOffset now = Unseen(session, T0, TimeSpan.FromSeconds(1.2));

        now += Frame;
        session.Observe(now, null, [Box(5, 0.52, 0.5, now, label: label, confirmed: confirmed)]);

        Assert.Equal(FollowState.Lost, session.State);
        Assert.Equal(1, session.Target.TrackId);
    }

    [Fact]
    public void A_new_track_is_not_taken_while_the_target_is_only_briefly_missed()
    {
        var session = new FollowSession(Box(1, 0.5, 0.5, T0), T0, FollowLimits.Default);

        session.Observe(T0 + Frame, null, [Box(5, 0.52, 0.5, T0 + Frame)]);

        Assert.Equal(FollowState.Following, session.State);
        Assert.Equal(1, session.Target.TrackId);
    }

    [Fact]
    public void Max_duration_ends_with_reason_timeout()
    {
        var limits = new FollowLimits(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(300));
        var session = new FollowSession(Box(1, 0.5, 0.5, T0), T0, limits);

        DateTimeOffset almost = T0 + TimeSpan.FromSeconds(299.8);
        session.Observe(almost, Box(1, 0.5, 0.5, almost), []);
        FollowState before = session.State;
        DateTimeOffset end = T0 + TimeSpan.FromSeconds(300);
        session.Observe(end, Box(1, 0.5, 0.5, end), []);

        Assert.Equal(FollowState.Following, before);
        Assert.Equal(FollowState.Ended, session.State);
        Assert.Equal(FollowEnd.Timeout, session.End);
        Assert.True(session.ReturnsToPoint);
    }

    [Fact]
    public void A_standing_track_already_there_near_the_lost_path_is_not_taken_and_the_follow_ends_lost()
    {
        // Fence, 2026-11-18: the target walked out of the picture; a person-labelled track standing near where it was last seen (a person seated there, or
        // a shape the detector takes for one), there before the target went and never moved, was taken and matched at every step, so lost_after never ran
        // out and the camera stared at it until autotrack.max_duration. It is no pickup: the follow ends lost at lost_after.
        var limits = new FollowLimits(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(300));
        var session = new FollowSession(Box(1, 0.5, 0.5, T0), T0, limits);

        Unseen(session, T0, TimeSpan.FromSeconds(300), now => [Box(9, 0.55, 0.5, now) with { Unmoved = true, Start = T0 - TimeSpan.FromMinutes(5) }]);

        Assert.Equal(FollowEnd.Lost, session.End);
        Assert.Equal(T0 + TimeSpan.FromSeconds(10), session.EndedAt);
        Assert.Equal(1, session.Target.TrackId);
        Assert.Equal(0, session.Retakes);
    }

    [Fact]
    public void A_standing_track_that_began_after_the_target_was_last_seen_is_taken()
    {
        // The tracker broke the track of a target that stopped: the new track stands, but it began after the target was last seen.
        var session = new FollowSession(Box(1, 0.5, 0.5, T0), T0, FollowLimits.Default);
        DateTimeOffset now = Unseen(session, T0, TimeSpan.FromSeconds(1.2));

        now += Frame;
        session.Observe(now, null, [Box(9, 0.55, 0.5, now) with { Unmoved = true, Start = T0 + TimeSpan.FromSeconds(1) }]);

        Assert.Equal(FollowState.Following, session.State);
        Assert.Equal(9, session.Target.TrackId);
    }

    [Fact]
    public void A_track_already_there_that_has_moved_is_taken()
    {
        var session = new FollowSession(Box(1, 0.5, 0.5, T0), T0, FollowLimits.Default);
        DateTimeOffset now = Unseen(session, T0, TimeSpan.FromSeconds(1.2));

        now += Frame;
        session.Observe(now, null, [Box(9, 0.55, 0.5, now) with { Start = T0 - TimeSpan.FromMinutes(5) }]);

        Assert.Equal(FollowState.Following, session.State);
        Assert.Equal(9, session.Target.TrackId);
    }

    [Fact]
    public void A_max_duration_of_zero_has_no_limit()
    {
        var session = new FollowSession(Box(1, 0.5, 0.5, T0), T0, new FollowLimits(TimeSpan.FromSeconds(10), TimeSpan.Zero));

        DateTimeOffset late = T0 + TimeSpan.FromHours(5);
        session.Observe(late, Box(1, 0.5, 0.5, late), []);

        Assert.Equal(FollowState.Following, session.State);
    }

    [Theory]
    [InlineData(FollowEnd.Stopped, false)]
    [InlineData(FollowEnd.TakenOver, false)]
    [InlineData(FollowEnd.DetectionOff, true)]
    [InlineData(FollowEnd.AiGone, true)]
    [InlineData(FollowEnd.CameraGone, false)]
    public void An_end_from_outside_has_its_reason_and_a_take_over_stays_put(FollowEnd reason, bool returns)
    {
        var session = new FollowSession(Box(1, 0.5, 0.5, T0), T0, FollowLimits.Default);

        session.Stop(reason, T0 + TimeSpan.FromSeconds(3));
        session.Observe(T0 + TimeSpan.FromSeconds(30), null, []);

        Assert.Equal(FollowState.Ended, session.State);
        Assert.Equal(reason, session.End);
        Assert.Equal(returns, session.ReturnsToPoint);
        Assert.Equal(T0 + TimeSpan.FromSeconds(3), session.EndedAt);
    }

    [Fact]
    public void A_lost_target_is_carried_ahead_only_so_far()
    {
        // Walking right at 0.12 a second and gone at 0: after 5 s its velocity would carry it 0.6 ahead, but the search stops LostLead (2 s, 0.24) ahead.
        var session = new FollowSession(Box(1, 0.3, 0.5, T0, vx: 0.12), T0, FollowLimits.Default);
        DateTimeOffset now = Unseen(session, T0, TimeSpan.FromSeconds(5));

        now += Frame;
        session.Observe(now, null, [Box(5, 0.3 + (0.12 * (now - T0).TotalSeconds), 0.5, now)]);

        Assert.Equal(FollowState.Lost, session.State);
        Assert.Equal(1, session.Target.TrackId);
    }

    [Fact]
    public void The_search_allows_for_the_cameras_own_move()
    {
        // The target stood at 0.8 when the camera stepped right by 0.3 and the target went missing: the new track at 0.5 is where it now shows.
        var session = new FollowSession(Box(1, 0.8, 0.5, T0), T0, FollowLimits.Default);
        ImageMotion[] step = [new(T0 + TimeSpan.FromMilliseconds(600), T0 + TimeSpan.FromMilliseconds(700), 3, 0)];
        DateTimeOffset now = Unseen(session, T0, TimeSpan.FromSeconds(1.2));

        now += Frame;
        session.Observe(now, null, [Box(5, 0.5, 0.5, now)], step);

        Assert.Equal(FollowState.Following, session.State);
        Assert.Equal(5, session.Target.TrackId);
    }

    [Fact]
    public void The_cooldown_counts_from_the_camera_back_at_its_return_point_never_from_the_end()
    {
        var cooldown = new AutoStartCooldown();
        TimeSpan pause = TimeSpan.FromSeconds(30);
        Assert.True(cooldown.MayStart(T0, pause));

        cooldown.Ended(T0);
        Assert.False(cooldown.IsBack);
        Assert.False(cooldown.MayStart(T0 + TimeSpan.FromMinutes(10), pause));

        cooldown.Back(T0 + TimeSpan.FromSeconds(8));
        Assert.False(cooldown.MayStart(T0 + TimeSpan.FromSeconds(37), pause));
        Assert.True(cooldown.MayStart(T0 + TimeSpan.FromSeconds(38), pause));

        // A later go-home does not move the count; a zero cooldown starts once back.
        cooldown.Back(T0 + TimeSpan.FromSeconds(30));
        Assert.True(cooldown.MayStart(T0 + TimeSpan.FromSeconds(38), pause));
        cooldown.Ended(T0 + TimeSpan.FromMinutes(1));
        cooldown.Back(T0 + TimeSpan.FromMinutes(1));
        Assert.True(cooldown.MayStart(T0 + TimeSpan.FromMinutes(1), TimeSpan.Zero));
    }
}
