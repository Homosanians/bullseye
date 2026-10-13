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
}
