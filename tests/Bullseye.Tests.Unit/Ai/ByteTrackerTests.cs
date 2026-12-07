using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Tracking;

namespace Bullseye.Tests.Unit.AiDomain;

public sealed class ByteTrackerTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 25, 12, 0, 0, TimeSpan.Zero);

    private static Detection Person(float centreX, float score = 0.9f, float centreY = 0.5f) =>
        new(new Box(centreX - 0.04f, centreY - 0.125f, centreX + 0.04f, centreY + 0.125f), score, "person", null);

    private static Detection Car(float centreX, float score = 0.9f) =>
        new(new Box(centreX - 0.04f, 0.375f, centreX + 0.04f, 0.625f), score, "vehicle", "car");

    private static ByteTracker NewTracker(float minScore = 0.5f)
    {
        long number = 0;
        return new ByteTracker(ByteTracker.Options.FromMinScore(minScore), () => ++number);
    }

    private static DateTimeOffset T(double seconds) => Start.AddTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond));

    [Fact]
    public void A_person_walking_across_ten_frames_is_one_track_confirmed_at_the_third_hit()
    {
        ByteTracker tracker = NewTracker();
        var all = new List<(int Step, TrackUpdate Update)>();

        for (int step = 0; step < 10; step++)
        {
            foreach (TrackUpdate update in tracker.Step(T(0.2 * step), [Person(0.1f + (0.03f * step))]))
            {
                all.Add((step, update));
            }
        }

        Assert.All(all, x => Assert.Equal(1, x.Update.Number));
        (int Step, TrackUpdate Update) confirmed = Assert.Single(all, x => x.Update.Phase == TrackPhase.Confirmed);
        Assert.Equal(2, confirmed.Step);
        Assert.Equal(7, all.Count(x => x.Update.Phase == TrackPhase.Updated));
        Assert.Equal(T(0), confirmed.Update.Start);
        Assert.True(all.All(x => x.Update.Matched));
    }

    [Fact]
    public void A_low_score_detection_keeps_a_track_alive_but_never_starts_one()
    {
        ByteTracker tracker = NewTracker();

        // Low scores alone (0.2 is above Low 0.1 and under High 0.5) start nothing.
        for (int step = 0; step < 10; step++)
        {
            Assert.Empty(tracker.Step(T(0.2 * step), [Person(0.3f, score: 0.2f)]));
        }

        // A real track, then two seconds of low scores only: it must not be lost.
        ByteTracker other = NewTracker();
        for (int step = 0; step < 3; step++)
        {
            other.Step(T(0.2 * step), [Person(0.3f)]);
        }

        for (int step = 3; step < 15; step++)
        {
            IReadOnlyList<TrackUpdate> updates = other.Step(T(0.2 * step), [Person(0.3f, score: 0.2f)]);
            TrackUpdate update = Assert.Single(updates);
            Assert.Equal(TrackPhase.Updated, update.Phase);
            Assert.Equal(1, update.Number);
        }
    }

    [Fact]
    public void A_detection_under_the_low_threshold_is_ignored()
    {
        ByteTracker tracker = NewTracker();
        for (int step = 0; step < 3; step++)
        {
            tracker.Step(T(0.2 * step), [Person(0.3f)]);
        }

        // The track is not fed by a 0.05 score, so after 1.5 s it is lost.
        var all = new List<TrackUpdate>();
        for (int step = 3; step <= 10; step++)
        {
            all.AddRange(tracker.Step(T(0.2 * step), [Person(0.3f, score: 0.05f)]));
        }

        Assert.DoesNotContain(all, u => u.Phase == TrackPhase.Updated);
        Assert.Single(all, u => u.Phase == TrackPhase.Lost);
    }

    [Fact]
    public void Two_people_crossing_keep_their_track_numbers()
    {
        ByteTracker tracker = NewTracker();
        var numbersByLabel = new Dictionary<string, HashSet<long>> { ["left"] = [], ["right"] = [] };
        long leftNumber = 0;
        long rightNumber = 0;

        for (int step = 0; step <= 40; step++)
        {
            double seconds = 0.2 * step;
            float leftX = 0.1f + (0.02f * step);   // moves right, 0.1 per second
            float rightX = 0.9f - (0.02f * step);  // moves left
            Detection left = Person(leftX, centreY: 0.45f);
            Detection right = Person(rightX, centreY: 0.55f);

            foreach (TrackUpdate update in tracker.Step(T(seconds), [left, right]))
            {
                // A track starts on the left or the right of the frame; the one that started left is "left".
                if (update.Phase == TrackPhase.Confirmed)
                {
                    if (update.Box.X1 < 0.5f)
                    {
                        leftNumber = update.Number;
                    }
                    else
                    {
                        rightNumber = update.Number;
                    }
                }

                // The left walker is the one whose box is the nearer to its own predicted path.
                float expectedLeft = leftX;
                float centre = (update.Box.X1 + update.Box.X2) / 2f;
                string who = Math.Abs(centre - expectedLeft) < Math.Abs(centre - rightX) ? "left" : "right";
                numbersByLabel[who].Add(update.Number);
            }
        }

        Assert.NotEqual(0, leftNumber);
        Assert.NotEqual(0, rightNumber);
        Assert.NotEqual(leftNumber, rightNumber);
        Assert.Equal([leftNumber], numbersByLabel["left"]);
        Assert.Equal([rightNumber], numbersByLabel["right"]);
    }

    [Fact]
    public void A_person_and_a_car_at_one_place_never_share_a_track()
    {
        ByteTracker tracker = NewTracker();
        var labelOfNumber = new Dictionary<long, string>();

        for (int step = 0; step < 12; step++)
        {
            Detection[] seen = step < 8 ? [Person(0.5f), Car(0.5f)] : [Car(0.5f)];
            foreach (TrackUpdate update in tracker.Step(T(0.2 * step), seen))
            {
                if (labelOfNumber.TryGetValue(update.Number, out string? known))
                {
                    Assert.Equal(known, update.Label);
                }
                else
                {
                    labelOfNumber[update.Number] = update.Label;
                }
            }
        }

        Assert.Equal(2, labelOfNumber.Count);
        Assert.Equal(["person", "vehicle"], labelOfNumber.Values.Order());
    }

    [Fact]
    public void A_track_keeps_the_sub_label_of_its_latest_detection()
    {
        ByteTracker tracker = NewTracker();
        TrackUpdate? last = null;
        for (int step = 0; step < 4; step++)
        {
            IReadOnlyList<TrackUpdate> updates = tracker.Step(T(0.2 * step), [Car(0.5f)]);
            last = updates.Count > 0 ? updates[0] : last;
        }

        Assert.Equal("car", last!.SubLabel);
        Assert.Equal("vehicle", last.Label);
    }

    [Fact]
    public void A_track_unseen_for_one_and_a_half_seconds_is_lost_and_after_three_seconds_ended()
    {
        ByteTracker tracker = NewTracker();
        for (int step = 0; step < 3; step++)
        {
            tracker.Step(T(0.2 * step), [Person(0.5f)]);
        }

        double lastSeen = 0.4;
        Assert.Empty(tracker.Step(T(lastSeen + 1.4), []));
        TrackUpdate lost = Assert.Single(tracker.Step(T(lastSeen + 1.5), []));
        Assert.Equal(TrackPhase.Lost, lost.Phase);
        Assert.False(lost.Matched);
        Assert.Equal(1, lost.Number);

        Assert.Empty(tracker.Step(T(lastSeen + 2.9), []));
        TrackUpdate ended = Assert.Single(tracker.Step(T(lastSeen + 3.0), []));
        Assert.Equal(TrackPhase.Ended, ended.Phase);
        Assert.Equal(1, ended.Number);
        Assert.Equal(T(0), ended.Start);
        Assert.Equal(T(lastSeen + 3.0), ended.At);
        Assert.Empty(tracker.Step(T(lastSeen + 4.0), []));
    }

    [Fact]
    public void A_lost_track_matched_again_within_three_seconds_keeps_its_number()
    {
        ByteTracker tracker = NewTracker();
        for (int step = 0; step < 3; step++)
        {
            tracker.Step(T(0.2 * step), [Person(0.5f)]);
        }

        TrackUpdate lost = Assert.Single(tracker.Step(T(2.0), []));
        Assert.Equal(TrackPhase.Lost, lost.Phase);

        TrackUpdate back = Assert.Single(tracker.Step(T(2.4), [Person(0.5f)]));

        Assert.Equal(TrackPhase.Updated, back.Phase);
        Assert.Equal(1, back.Number);
        Assert.True(back.Matched);
        Assert.Equal(T(0), back.Start);
    }

    [Fact]
    public void A_lost_track_is_not_revived_by_a_low_score_detection()
    {
        ByteTracker tracker = NewTracker();
        for (int step = 0; step < 3; step++)
        {
            tracker.Step(T(0.2 * step), [Person(0.5f)]);
        }

        tracker.Step(T(2.0), []);
        IReadOnlyList<TrackUpdate> updates = tracker.Step(T(2.2), [Person(0.5f, score: 0.2f)]);

        Assert.Empty(updates);
    }

    [Fact]
    public void Stepping_at_one_frame_per_second_tracks_the_same_walk_as_at_five()
    {
        static List<TrackUpdate> Walk(double stepSeconds)
        {
            ByteTracker tracker = NewTracker();
            var all = new List<TrackUpdate>();
            for (double seconds = 0; seconds <= 10.0 + 1e-9; seconds += stepSeconds)
            {
                // 0.04 of the frame per second, 0.08 wide.
                all.AddRange(tracker.Step(T(seconds), [Person(0.2f + (0.04f * (float)seconds))]));
            }

            return all;
        }

        List<TrackUpdate> slow = Walk(1.0);
        List<TrackUpdate> fast = Walk(0.2);

        Assert.All(slow, u => Assert.Equal(1, u.Number));
        Assert.All(fast, u => Assert.Equal(1, u.Number));
        Assert.Single(slow, u => u.Phase == TrackPhase.Confirmed);
        Assert.Single(fast, u => u.Phase == TrackPhase.Confirmed);
        Assert.DoesNotContain(slow, u => u.Phase is TrackPhase.Lost or TrackPhase.Ended);
        Assert.DoesNotContain(fast, u => u.Phase is TrackPhase.Lost or TrackPhase.Ended);
        Assert.Equal(T(0), slow[0].Start);
        Assert.Equal(T(0), fast[0].Start);
    }

    [Fact]
    public void End_all_ends_every_live_track()
    {
        ByteTracker tracker = NewTracker();
        for (int step = 0; step < 4; step++)
        {
            tracker.Step(T(0.2 * step), [Person(0.2f), Car(0.7f)]);
        }

        IReadOnlyList<TrackUpdate> ended = tracker.EndAll(T(1.0));

        Assert.Equal(2, ended.Count);
        Assert.All(ended, u => Assert.Equal(TrackPhase.Ended, u.Phase));
        Assert.Equal([1L, 2L], ended.Select(u => u.Number).Order());
        Assert.Empty(tracker.EndAll(T(1.2)));
        Assert.Empty(tracker.Step(T(1.4), []));
    }

    [Fact]
    public void A_track_not_yet_confirmed_when_the_feed_ends_is_dropped_without_a_report()
    {
        ByteTracker tracker = NewTracker();
        tracker.Step(T(0), [Person(0.5f)]);

        Assert.Empty(tracker.EndAll(T(0.2)));
    }

    [Fact]
    public void A_track_missed_before_it_is_confirmed_is_dropped_and_burns_no_number()
    {
        ByteTracker tracker = NewTracker();
        tracker.Step(T(0), [Person(0.2f)]);
        tracker.Step(T(0.2), [Person(0.2f)]);
        tracker.Step(T(0.4), []);

        TrackUpdate confirmed = Assert.Single(tracker.Step(T(0.6), [Person(0.6f)]).Concat(tracker.Step(T(0.8), [Person(0.6f)])).Concat(tracker.Step(T(1.0), [Person(0.6f)])));

        Assert.Equal(1, confirmed.Number);
        Assert.Equal(T(0.6), confirmed.Start);
    }

    [Fact]
    public void The_thresholds_follow_min_score_with_new_track_a_tenth_above_it()
    {
        ByteTracker.Options low = ByteTracker.Options.FromMinScore(0.3f);
        ByteTracker.Options middle = ByteTracker.Options.FromMinScore(0.5f);
        ByteTracker.Options top = ByteTracker.Options.FromMinScore(0.85f);

        Assert.Equal(0.3f, low.High);
        Assert.Equal(0.4f, low.NewTrack, 4);
        Assert.Equal(0.5f, middle.High);
        Assert.Equal(0.6f, middle.NewTrack, 4);
        Assert.Equal(0.85f, top.High);
        Assert.Equal(0.95f, top.NewTrack, 4);
        Assert.All(new[] { low, middle, top }, o => Assert.Equal(0.1f, o.Low));
        Assert.Equal(0.2f, middle.MatchIoU);
        Assert.Equal(3, middle.ConfirmHits);
    }

    [Fact]
    public void A_detection_between_min_score_and_the_new_track_threshold_does_not_start_a_track()
    {
        ByteTracker tracker = NewTracker(0.5f);

        for (int step = 0; step < 6; step++)
        {
            Assert.Empty(tracker.Step(T(0.2 * step), [Person(0.5f, score: 0.55f)]));
        }

        ByteTracker starts = NewTracker(0.5f);
        Assert.Empty(starts.Step(T(0), [Person(0.5f, score: 0.65f)]));
        Assert.Empty(starts.Step(T(0.2), [Person(0.5f, score: 0.65f)]));
        Assert.Single(starts.Step(T(0.4), [Person(0.5f, score: 0.65f)]));
    }

    [Theory]
    [InlineData(0.29f)]
    [InlineData(0.86f)]
    [InlineData(0f)]
    [InlineData(1f)]
    [InlineData(float.NaN)]
    public void A_min_score_outside_its_range_is_refused(float minScore)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ByteTracker.Options.FromMinScore(minScore));
    }

    [Fact]
    public void Lost_and_ended_report_the_last_detected_box_not_the_extrapolated_one()
    {
        ByteTracker tracker = NewTracker();
        for (int step = 0; step < 5; step++)
        {
            tracker.Step(T(0.2 * step), [Person(0.1f + (0.05f * step))]);
        }

        Box lastSeen = Person(0.1f + (0.05f * 4)).Box;
        double seen = 0.8;
        TrackUpdate lost = Assert.Single(tracker.Step(T(seen + 1.5), []));
        TrackUpdate ended = Assert.Single(tracker.Step(T(seen + 3.0), []));

        Assert.Equal(TrackPhase.Lost, lost.Phase);
        Assert.Equal(lastSeen, lost.Box);
        Assert.Equal(TrackPhase.Ended, ended.Phase);
        Assert.Equal(lastSeen, ended.Box);
    }

    [Fact]
    public void End_all_reports_the_last_detected_box()
    {
        ByteTracker tracker = NewTracker();
        for (int step = 0; step < 5; step++)
        {
            tracker.Step(T(0.2 * step), [Person(0.1f + (0.05f * step))]);
        }

        tracker.Step(T(1.4), []);
        TrackUpdate ended = Assert.Single(tracker.EndAll(T(1.6)));

        Assert.Equal(Person(0.1f + (0.05f * 4)).Box, ended.Box);
    }

    [Fact]
    public void An_unconfirmed_vehicle_track_is_not_fed_by_a_low_score_detection()
    {
        // A vehicle's label is in no group: its tentative track takes sure boxes only (a person's or an animal's takes unsure ones too).
        ByteTracker tracker = NewTracker();
        tracker.Step(T(0), [Car(0.5f)]);
        tracker.Step(T(0.2), [Car(0.5f)]);

        Assert.Empty(tracker.Step(T(0.4), [Car(0.5f, score: 0.2f)]));
    }

    [Fact]
    public void A_track_is_lost_and_ended_by_time_at_one_frame_per_second()
    {
        ByteTracker tracker = NewTracker();
        for (int second = 0; second < 3; second++)
        {
            tracker.Step(T(second), [Person(0.5f)]);
        }

        Assert.Empty(tracker.Step(T(3), []));
        Assert.Equal(TrackPhase.Lost, Assert.Single(tracker.Step(T(4), [])).Phase);
        Assert.Equal(TrackPhase.Ended, Assert.Single(tracker.Step(T(5), [])).Phase);
    }

    [Fact]
    public void Options_out_of_range_are_refused_by_the_tracker()
    {
        static void Refused(ByteTracker.Options options) =>
            Assert.Throws<ArgumentOutOfRangeException>(() => new ByteTracker(options, () => 1));

        Refused(new ByteTracker.Options(High: 0.5f, Low: 0.6f));
        Refused(new ByteTracker.Options(High: 0.5f, Low: 0f));
        Refused(new ByteTracker.Options(High: 1.5f));
        Refused(new ByteTracker.Options(High: 0.5f, NewTrack: -0.1f));
        Refused(new ByteTracker.Options(High: 0.5f, NewTrack: 1.1f));
        Refused(new ByteTracker.Options(High: 0.5f, MatchIoU: 0f));
        Refused(new ByteTracker.Options(High: 0.5f, ConfirmHits: 0));
        Refused(new ByteTracker.Options(High: 0.5f, LostAfter: TimeSpan.Zero));
        Refused(new ByteTracker.Options(High: 0.5f, LostAfter: TimeSpan.FromSeconds(4)));
        Refused(new ByteTracker.Options(High: float.NaN));
    }

    [Fact]
    public void A_steady_step_allocates_little()
    {
        ByteTracker tracker = NewTracker();
        Detection[] seen = new Detection[3];
        void Step(int n)
        {
            seen[0] = Person(0.2f + (0.001f * n));
            seen[1] = Person(0.5f + (0.001f * n), centreY: 0.2f);
            seen[2] = Car(0.8f - (0.001f * n));
            tracker.Step(T(0.2 * n), seen);
        }

        for (int n = 0; n < 50; n++)
        {
            Step(n);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int n = 50; n < 150; n++)
        {
            Step(n);
        }

        long perStep = (GC.GetAllocatedBytesForCurrentThread() - before) / 100;

        // The result list and its three records are the whole cost: about 0.5 KB, with room to spare.
        Assert.InRange(perStep, 0, 1024);
    }

    [Fact]
    public void Outcome_says_what_the_last_step_did_with_each_detection()
    {
        // High 0.5, a new track from 0.6, low 0.1: a person tracked for three steps, then the scene of the fourth.
        ByteTracker tracker = NewTracker();
        for (int step = 0; step < 3; step++)
        {
            tracker.Step(T(0.2 * step), [Person(0.1f + (0.03f * step))]);
            Assert.Equal(step == 0 ? Association.Started : Association.MatchedHigh, tracker.Outcome(0));
            Assert.Equal(step == 2 ? 1 : 0, tracker.TrackOf(0));
        }

        tracker.Step(T(0.6), [Person(0.19f, score: 0.3f), Person(0.6f, score: 0.55f), Person(0.8f, score: 0.3f), Car(0.4f, score: 0.05f), Car(0.9f, score: 0.7f)]);

        Assert.Equal(Association.MatchedLow, tracker.Outcome(0));
        Assert.Equal(1, tracker.TrackOf(0));
        Assert.Equal(Association.UnderNewTrack, tracker.Outcome(1));
        Assert.Equal(Association.UnmatchedLow, tracker.Outcome(2));
        Assert.Equal(Association.BelowFloor, tracker.Outcome(3));
        Assert.Equal(Association.Started, tracker.Outcome(4));
        Assert.Equal(0, tracker.TrackOf(4));
        for (int i = 1; i < 5; i++)
        {
            Assert.Equal(i == 4, tracker.Took(i));
        }
    }

    private static ByteTracker ShadowTracker(ShadowConfirmCounts? shadow, float minScore = 0.5f)
    {
        long number = 0;
        return new ByteTracker(ByteTracker.Options.FromMinScore(minScore), () => ++number, shadow);
    }

    [Fact]
    public void The_shadow_counts_a_track_it_would_confirm_at_hit_two_and_how_much_sooner()
    {
        // min_score 0.5: the shadow line is 0.6. The second hit scores 0.9, so the shadow confirms 200 ms before the third hit does.
        var shadow = new ShadowConfirmCounts();
        ByteTracker tracker = ShadowTracker(shadow);
        var confirmedAt = new List<int>();
        for (int step = 0; step < 5; step++)
        {
            if (tracker.Step(T(0.2 * step), [Person(0.3f)]).Any(u => u.Phase == TrackPhase.Confirmed))
            {
                confirmedAt.Add(step);
            }
        }

        Assert.Equal([2], confirmedAt);
        Assert.Equal(1, shadow.Early);
        Assert.Equal(200, shadow.EarlyMsTotal);
        Assert.Equal(0, shadow.Rescued);
    }

    [Fact]
    public void The_shadow_counts_a_track_it_would_confirm_that_died_tentative_as_rescued()
    {
        var shadow = new ShadowConfirmCounts();
        ByteTracker tracker = ShadowTracker(shadow);

        Assert.Empty(tracker.Step(T(0), [Person(0.3f)]));
        Assert.Empty(tracker.Step(T(0.2), [Person(0.3f, score: 0.8f)]));
        Assert.Empty(tracker.Step(T(0.4), []));
        Assert.Empty(tracker.Step(T(0.6), []));

        Assert.Equal(0, shadow.Early);
        Assert.Equal(1, shadow.Rescued);
    }

    [Fact]
    public void The_shadow_counts_a_tentative_track_ended_by_end_all_as_rescued()
    {
        var shadow = new ShadowConfirmCounts();
        ByteTracker tracker = ShadowTracker(shadow);
        tracker.Step(T(0), [Person(0.3f)]);
        tracker.Step(T(0.2), [Person(0.3f)]);

        Assert.Empty(tracker.EndAll(T(0.3)));
        Assert.Equal(1, shadow.Rescued);
    }

    [Fact]
    public void A_second_hit_under_min_score_plus_a_tenth_is_not_counted()
    {
        // 0.55 is over min_score 0.5 (the track goes on) but under the shadow line 0.6.
        var shadow = new ShadowConfirmCounts();
        ByteTracker confirmed = ShadowTracker(shadow);
        confirmed.Step(T(0), [Person(0.3f)]);
        confirmed.Step(T(0.2), [Person(0.3f, score: 0.55f)]);
        Assert.Contains(confirmed.Step(T(0.4), [Person(0.3f)]), u => u.Phase == TrackPhase.Confirmed);

        ByteTracker died = ShadowTracker(shadow);
        died.Step(T(0), [Person(0.3f)]);
        died.Step(T(0.2), [Person(0.3f, score: 0.55f)]);
        died.Step(T(0.4), []);

        Assert.Equal(0, shadow.Early);
        Assert.Equal(0, shadow.Rescued);
    }

    [Fact]
    public void The_shadow_counts_nothing_when_the_tracker_already_confirms_at_hit_two()
    {
        var shadow = new ShadowConfirmCounts();
        long number = 0;
        var tracker = new ByteTracker(new ByteTracker.Options(High: 0.5f, NewTrack: 0.6f, ConfirmHits: 2), () => ++number, shadow);
        tracker.Step(T(0), [Person(0.3f)]);
        tracker.Step(T(0.2), [Person(0.3f)]);
        tracker.Step(T(0.4), [Person(0.7f)]);
        tracker.Step(T(0.6), [Person(0.7f)]);
        tracker.EndAll(T(0.8));

        Assert.Equal(0, shadow.Early);
        Assert.Equal(0, shadow.Rescued);
    }

    [Fact]
    public void The_shadow_never_changes_what_the_tracker_decides()
    {
        // A busy scene: people and cars coming and going, scores on both sides of every line, frames missed and steps unevenly spaced. The
        // tracker with the shadow and the one without must give the same changes, track numbers and outcomes at every step.
        var random = new Random(355);
        var shadow = new ShadowConfirmCounts();
        ByteTracker with = ShadowTracker(shadow);
        ByteTracker without = ShadowTracker(null);
        var objects = new List<(float X, float Y, float Vx, bool Car)>();
        double at = 0;
        for (int step = 0; step < 600; step++)
        {
            at += random.Next(2) == 0 ? 0.2 : 0.5 + random.NextDouble();
            if (objects.Count < 5 && random.NextDouble() < 0.15)
            {
                objects.Add(((float)random.NextDouble() * 0.8f + 0.1f, (float)random.NextDouble() * 0.6f + 0.2f, (float)(random.NextDouble() - 0.5) * 0.04f, random.Next(3) == 0));
            }

            var detections = new List<Detection>();
            for (int i = objects.Count - 1; i >= 0; i--)
            {
                (float x, float y, float vx, bool car) = objects[i];
                x += vx;
                if (x < 0.05f || x > 0.95f || random.NextDouble() < 0.02)
                {
                    objects.RemoveAt(i);
                    continue;
                }

                objects[i] = (x, y, vx, car);
                if (random.NextDouble() < 0.25)
                {
                    continue;
                }

                float score = (float)(0.15 + random.NextDouble() * 0.8);
                detections.Add(car ? Car(x, score) : Person(x, score, y));
            }

            if (random.NextDouble() < 0.1)
            {
                detections.Add(Person((float)random.NextDouble() * 0.8f + 0.1f, (float)(0.3 + random.NextDouble() * 0.6)));
            }

            Assert.Equal(without.Step(T(at), detections), with.Step(T(at), detections));
            for (int i = 0; i < detections.Count; i++)
            {
                Assert.Equal(without.Outcome(i), with.Outcome(i));
                Assert.Equal(without.TrackOf(i), with.TrackOf(i));
                Assert.Equal(without.Took(i), with.Took(i));
            }
        }

        Assert.Equal(without.EndAll(T(at + 1)), with.EndAll(T(at + 1)));
        Assert.True(shadow.Early > 0, "the scene confirms some tracks the shadow saw first");
        Assert.True(shadow.Rescued > 0, "the scene loses some tentative tracks the shadow would have kept");
    }
}
