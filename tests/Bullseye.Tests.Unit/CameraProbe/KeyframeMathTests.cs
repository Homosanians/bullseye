using Bullseye.Media.Domain;
using Bullseye.Tools.CameraProbe;

namespace Bullseye.Tests.Unit.CameraProbe;

public class KeyframeMathTests
{
    /// <summary>Frames of whole GOPs of the given lengths; each begins with a keyframe.</summary>
    private static bool[] Frames(params int[] gops) =>
        [.. gops.SelectMany(gop => Enumerable.Range(0, gop).Select(i => i == 0))];

    [Fact]
    public void The_gop_is_the_number_of_frames_from_one_keyframe_to_the_next()
    {
        Assert.Equal(80, KeyframeMath.GopFrames(Frames(80, 80, 80, 10)));
    }

    [Fact]
    public void The_gop_is_the_middle_one_when_they_differ()
    {
        Assert.Equal(50, KeyframeMath.GopFrames(Frames(50, 20, 50, 50, 3)));
    }

    [Fact]
    public void Frames_before_the_first_keyframe_are_not_a_gop()
    {
        Assert.Equal(25, KeyframeMath.GopFrames([false, false, .. Frames(25, 25, 4)]));
    }

    [Fact]
    public void Fewer_than_two_keyframes_give_no_gop()
    {
        Assert.Null(KeyframeMath.GopFrames([]));
        Assert.Null(KeyframeMath.GopFrames([false, false]));
        Assert.Null(KeyframeMath.GopFrames(Frames(30)));
    }

    [Fact]
    public void A_gop_clearly_shorter_than_usual_after_the_request_means_the_keyframe_came()
    {
        // The request went out 37 frames into a GOP, and the camera began a new one.
        Assert.Equal(
            KeyframeRequestOutcome.Honored,
            KeyframeMath.RequestOutcome(Frames(100, 100, 37), Frames(100, 20)));
    }

    [Fact]
    public void Only_usual_gops_after_the_request_mean_no_extra_keyframe_was_seen()
    {
        Assert.Equal(
            KeyframeRequestOutcome.NotSeen,
            KeyframeMath.RequestOutcome(Frames(100, 100, 37), [.. Enumerable.Repeat(false, 63), .. Frames(100, 20)]));
    }

    [Fact]
    public void A_short_gop_before_the_request_does_not_count()
    {
        Assert.Equal(
            KeyframeRequestOutcome.NotSeen,
            KeyframeMath.RequestOutcome(Frames(100, 30, 100, 100, 40), [.. Enumerable.Repeat(false, 60), .. Frames(100, 5)]));
    }

    [Fact]
    public void A_short_or_unknown_usual_gop_cannot_show_it()
    {
        Assert.Equal(KeyframeRequestOutcome.CannotTell, KeyframeMath.RequestOutcome(Frames(12, 12, 5), Frames(12, 12)));
        Assert.Equal(KeyframeRequestOutcome.CannotTell, KeyframeMath.RequestOutcome(Frames(60), Frames(20, 60)));
    }

    /// <summary>Frames at 25 a second, 40 ms apart, as they arrived.</summary>
    private static WatchedFrame[] Watched(params int[] gops) =>
        [.. Frames(gops).Select((keyframe, i) => new WatchedFrame(new MediaTime(i * 3600L), keyframe))];

    [Fact]
    public void A_keyframe_asked_for_late_in_a_long_gop_cannot_be_told_from_the_one_that_was_due()
    {
        // An 8 s GOP at 25 frames a second, asked 7 s into it: the keyframe that comes ends a GOP
        // of 7 s, too close to the usual 8 s to count. This is why the request waits for its moment.
        Assert.Equal(
            KeyframeRequestOutcome.NotSeen,
            KeyframeMath.RequestOutcome(Frames(200, 175), [false, false, .. Frames(173)]));
    }

    [Fact]
    public void The_request_waits_until_two_fifths_of_a_gop_have_passed_since_a_keyframe()
    {
        // 175 frames into a GOP of 200: frame 80 of the next GOP is 105 frames away, 4.2 s.
        WatchedFrame[] before = Watched(200, 175);

        TimeSpan wait = KeyframeMath.RequestDelay(before);

        Assert.Equal(4.2, wait.TotalSeconds, precision: 3);

        // Asked then, a keyframe that comes at once ends a GOP of 80 frames, clearly short of 200.
        bool[] waited = [.. before.Select(frame => frame.IsKeyframe), .. Enumerable.Repeat(false, 25), .. Frames(80)];
        Assert.Equal(KeyframeRequestOutcome.Honored, KeyframeMath.RequestOutcome(waited, [false, false, .. Frames(120)]));
    }

    [Fact]
    public void The_request_goes_out_at_once_when_the_moment_is_now()
    {
        Assert.Equal(TimeSpan.Zero, KeyframeMath.RequestDelay(Watched(50, 50, 20)));
    }

    [Fact]
    public void Early_in_a_gop_the_wait_is_the_rest_of_the_two_fifths()
    {
        // 5 frames into a GOP of 50: frame 20 is 15 frames away, 0.6 s.
        Assert.Equal(0.6, KeyframeMath.RequestDelay(Watched(50, 50, 5)).TotalSeconds, precision: 3);
    }

    [Fact]
    public void There_is_no_wait_when_the_gop_is_unknown_or_too_short_to_tell()
    {
        Assert.Equal(TimeSpan.Zero, KeyframeMath.RequestDelay([]));
        Assert.Equal(TimeSpan.Zero, KeyframeMath.RequestDelay(Watched(300)));
        Assert.Equal(TimeSpan.Zero, KeyframeMath.RequestDelay(Watched(12, 12, 12, 3)));
    }
}
