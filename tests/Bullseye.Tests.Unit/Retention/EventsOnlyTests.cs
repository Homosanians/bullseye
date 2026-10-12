using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>Events only: continuous recording where unprotected segments last only for the hold window.</summary>
public class EventsOnlyTests
{
    private static readonly CameraRetention EventsOnly = Footage.Camera with { Mode = RecordingMode.EventsOnly };

    [Theory]
    [InlineData(StreamRole.Main, 10, -1, false)] // one tick inside the 10-minute hold window
    [InlineData(StreamRole.Main, 10, 0, true)] // exactly the hold window
    [InlineData(StreamRole.Sub, 10, -1, false)]
    [InlineData(StreamRole.Sub, 10, 0, true)] // the sub tier does not hold it either
    [InlineData(StreamRole.Sub, 60 * 24 * 40, 0, true)]
    public void A_segment_no_event_protects_goes_when_the_hold_window_has_passed(
        StreamRole stream, int minutes, long extraTicks, bool expired)
    {
        RecordedSegment segment = Footage.Aged("gate", stream, TimeSpan.FromMinutes(minutes) + TimeSpan.FromTicks(extraTicks));

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([segment]), Footage.Policy(EventsOnly));

        Deletion[] expected = expired ? [new Deletion(segment.Id, DeletionRule.UnprotectedPastHoldWindow)] : [];
        Assert.Equal(expected, plan.Deletions);
    }

    [Theory]
    // type, stream, age in days, expected rule (null = kept)
    [InlineData("person", StreamRole.Main, 1, null)]
    [InlineData("person", StreamRole.Main, 89, null)]
    [InlineData("person", StreamRole.Main, 90, DeletionRule.ExpiredEventClass)]
    [InlineData("vehicle", StreamRole.Main, 13, null)] // no class of its own: protected for the tier
    [InlineData("vehicle", StreamRole.Main, 14, DeletionRule.ExpiredTier)]
    [InlineData("vehicle", StreamRole.Sub, 29, null)]
    [InlineData("vehicle", StreamRole.Sub, 30, DeletionRule.ExpiredTier)]
    [InlineData("motion", StreamRole.Main, 1, DeletionRule.UnprotectedPastHoldWindow)] // not counted
    public void A_segment_an_event_protects_outlives_the_hold_window(string type, StreamRole stream, int days, DeletionRule? rule)
    {
        RecordedSegment segment = Footage.Aged("gate", stream, TimeSpan.FromDays(days));

        RetentionPlan plan = Footage.Plan(
            Footage.Snapshot([segment], Footage.EventInside(segment, type)),
            Footage.Policy(EventsOnly));

        Deletion[] expected = rule is null ? [] : [new Deletion(segment.Id, rule.Value)];
        Assert.Equal(expected, plan.Deletions);
    }

    [Fact]
    public void The_padded_event_keeps_the_segments_it_touches_and_the_rest_expire()
    {
        // Five back-to-back minutes an hour ago; a person walks from 02:55 to 03:05 with 10 s padding.
        DateTimeOffset start = Footage.Now.AddHours(-1);
        RecordedSegment[] segments = [.. Enumerable.Range(0, 5).Select(i => Footage.Segment("gate", StreamRole.Main, start.AddMinutes(i)))];
        var person = new RecordedEvent("gate", "person", start.AddSeconds(175), start.AddSeconds(185));

        RetentionPlan plan = Footage.Plan(Footage.Snapshot(segments, person), Footage.Policy(EventsOnly));

        Assert.Equal(
            [segments[0].Id, segments[1].Id, segments[4].Id],
            plan.Deletions.Select(d => d.Segment));
        Assert.All(plan.Deletions, d => Assert.Equal(DeletionRule.UnprotectedPastHoldWindow, d.Rule));
    }

    [Fact]
    public void An_event_that_arrives_inside_the_hold_window_saves_the_segment()
    {
        RecordedSegment segment = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromMinutes(5));
        var before = Footage.Snapshot([segment]);
        RetentionPolicy policy = Footage.Policy(EventsOnly);

        RetentionPlan first = Footage.Plan(before, policy);
        RetentionSnapshot afterFirst = Footage.After(before, first);

        // The server's AI result lands eight minutes after the segment closed; the next run is far past the window.
        RetentionSnapshot withEvent = afterFirst with { Events = [Footage.EventInside(segment)] };
        RetentionPlan second = Footage.Plan(withEvent, policy, Footage.Now.AddHours(3));

        Assert.Empty(first.Deletions);
        Assert.Empty(second.Deletions);
        Assert.Contains(segment, withEvent.Segments);
    }

    [Fact]
    public void An_event_that_arrives_after_the_hold_window_finds_the_segment_gone()
    {
        RecordedSegment late = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromMinutes(11));
        RecordedSegment inTime = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromMinutes(9));
        var before = Footage.Snapshot([late, inTime]);
        RetentionPolicy policy = Footage.Policy(EventsOnly);

        RetentionPlan first = Footage.Plan(before, policy);
        RetentionSnapshot afterFirst = Footage.After(before, first);

        // One long event over both segments arrives now: it can only protect what is still on disk.
        var person = new RecordedEvent("gate", "person", late.Id.StartUtc, inTime.Id.StartUtc.AddSeconds(30));
        RetentionPlan second = Footage.Plan(afterFirst with { Events = [person] }, policy, Footage.Now.AddHours(3));

        Assert.Equal([new Deletion(late.Id, DeletionRule.UnprotectedPastHoldWindow)], first.Deletions);
        Assert.Equal([inTime], afterFirst.Segments);
        Assert.Empty(second.Deletions);
    }

    [Fact]
    public void The_mode_and_the_hold_window_are_set_per_camera()
    {
        CameraRetention longHold = EventsOnly with { HoldWindow = TimeSpan.FromHours(1) };
        RecordedSegment always = Footage.Aged("yard", StreamRole.Main, TimeSpan.FromMinutes(30));
        RecordedSegment shortHold = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromMinutes(30));
        RecordedSegment held = Footage.Aged("porch", StreamRole.Main, TimeSpan.FromMinutes(30));

        RetentionPlan plan = Footage.Plan(
            Footage.Snapshot([always, shortHold, held]),
            Footage.Policy(null, ("gate", EventsOnly), ("porch", longHold)));

        Assert.Equal([new Deletion(shortHold.Id, DeletionRule.UnprotectedPastHoldWindow)], plan.Deletions);
    }
}
