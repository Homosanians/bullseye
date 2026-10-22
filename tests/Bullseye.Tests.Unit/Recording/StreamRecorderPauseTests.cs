using Bullseye.Media.Domain;
using Bullseye.Media.Recording;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Storage;
using Bullseye.Tools.GapCheck;
using Microsoft.Extensions.Logging;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Recording;

/// <summary>
/// A camera with a smart codec or a variable frame rate sends nothing for a few seconds when the picture is still.
/// That is a pause, not a break: the segment goes on and the file holds the pause as one long frame. A step is a
/// break only past max(5 s, 2.5 times the measured group of pictures), and a real gap is still cut and still shows.
/// </summary>
public class StreamRecorderPauseTests
{
    /// <summary>25 fps and a keyframe every <paramref name="gop"/>: the pace and the group of pictures are known after a few groups.</summary>
    private static RecorderHarness Warmed(StreamRecorderOptions? options = null, long gop = S)
    {
        var h = new RecorderHarness(options);
        h.FeedStream(0, 4 * gop, F, gop);
        return h;
    }

    [Theory]
    [InlineData(2_041)]
    [InlineData(3_641)]
    [InlineData(4_900)]
    public void A_pause_inside_a_group_of_pictures_is_one_long_frame_in_the_same_segment(int milliseconds)
    {
        var h = Warmed();
        long last = 4 * S;
        long pause = (long)milliseconds * 90;

        // The pause falls after the first frame of the next group.
        h.Feed(Key(last + F), Delta(last + F + pause));
        h.FeedStream(last + F + pause + F, last + F + pause + (3 * S), F, S, continuing: true);
        h.Recorder.Complete();

        RecordedSegment segment = Assert.Single(h.Segments);
        Assert.Empty(h.Log.At(LogLevel.Warning));
        Assert.Equal(0, h.Counters.FramesDropped);
        Assert.Equal(1, h.Counters.SegmentsCompleted);

        // No hole: the fragments run on from one another, and one frame lasts across the pause.
        long expected = 0;
        foreach (Bullseye.Media.Mp4.Fragment fragment in segment.Fragments)
        {
            Assert.Equal(expected, fragment.BaseDecodeTime);
            expected += fragment.Duration;
        }

        Assert.Equal(expected, segment.Ticks);
        Assert.Contains(segment.Fragments, fragment => fragment.Duration > pause);
    }

    [Fact]
    public void A_pause_right_before_a_keyframe_is_the_last_frame_of_the_group_and_costs_nothing()
    {
        var h = Warmed();
        long last = 4 * S;

        h.Feed(Delta(last + F), Key(last + F + (3 * S)), Delta(last + (2 * F) + (3 * S)));
        h.Recorder.Complete();

        RecordedSegment segment = Assert.Single(h.Segments);
        Assert.Equal(last + (2 * F) + (3 * S) + F, segment.Ticks);
        Assert.Empty(h.Log.At(LogLevel.Warning));
        Assert.Equal(0, h.Counters.FramesDropped);
    }

    [Fact]
    public void A_step_of_exactly_five_seconds_is_a_pause_and_one_tick_more_is_a_break()
    {
        var kept = Warmed();
        kept.Feed(Delta((4 * S) + F), Delta((4 * S) + F + (5 * S)), Key((4 * S) + (2 * F) + (5 * S)));
        kept.Recorder.Complete();
        Assert.Single(kept.Segments);
        Assert.Empty(kept.Log.At(LogLevel.Warning));

        var cut = Warmed();
        cut.Feed(Delta((4 * S) + F), Delta((4 * S) + F + (5 * S) + 1), Key((4 * S) + (2 * F) + (5 * S) + 1));
        cut.Recorder.Complete();
        Assert.Equal(2, cut.Segments.Count);
        LoggedLine line = Assert.Single(cut.Log.At(LogLevel.Warning));
        Assert.Contains("time jumped forward", line.Message, StringComparison.Ordinal);
        Assert.Equal(1, cut.Counters.FramesDropped);
    }

    [Fact]
    public void With_a_group_of_pictures_of_four_seconds_a_step_up_to_ten_seconds_is_a_pause()
    {
        // Keyframes at 0, 4, 8, 12 and 16 s: 2.5 times 4 s is 10 s, which is also the cap.
        var kept = Warmed(gop: 4 * S);
        kept.Feed(Delta((16 * S) + F), Delta((16 * S) + F + (10 * S)), Key((16 * S) + (2 * F) + (10 * S)));
        kept.Recorder.Complete();
        Assert.Single(kept.Segments);
        Assert.Empty(kept.Log.At(LogLevel.Warning));

        var cut = Warmed(gop: 4 * S);
        cut.Feed(Delta((16 * S) + F), Delta((16 * S) + F + (10 * S) + 1), Key((16 * S) + (2 * F) + (10 * S) + 1));
        cut.Recorder.Complete();
        Assert.Equal(2, cut.Segments.Count);
        Assert.Single(cut.Log.At(LogLevel.Warning));
    }

    [Fact]
    public void A_short_group_of_pictures_does_not_lower_the_five_second_floor()
    {
        // A keyframe every 200 ms: 2.5 times that is half a second, and a three second pause is still no break.
        var h = new RecorderHarness();
        h.FeedStream(0, 4 * S, F, S / 5);
        h.Feed(Delta((4 * S) + F), Delta((4 * S) + F + (3 * S)));
        h.Recorder.Complete();

        Assert.Single(h.Segments);
        Assert.Empty(h.Log.At(LogLevel.Warning));
    }

    [Fact]
    public void A_pause_longer_than_the_writer_allows_a_frame_to_last_is_always_a_break()
    {
        var h = Warmed(new StreamRecorderOptions { JumpTolerance = TimeSpan.FromHours(1), MaxSampleDuration = TimeSpan.FromSeconds(30) });
        h.Feed(Delta((4 * S) + F), Key((4 * S) + F + (30 * S) + 1), Delta((4 * S) + (2 * F) + (30 * S) + 1));
        h.Recorder.Complete();

        Assert.Equal(2, h.Segments.Count);
    }

    [Fact]
    public void The_group_of_pictures_is_not_measured_across_a_break()
    {
        // One-second groups, then a hole of ninety seconds that the camera reports as lost frames. The two keyframes
        // either side of it are not a group of ninety seconds, so a six second pause afterwards is still a break.
        var h = Warmed();
        h.Recorder.FramesLost();

        // One keyframe after the hole and then frames: were the hole measured as a group, 6 s would be a pause.
        h.Feed(Key(100 * S), Delta((100 * S) + F), Delta((100 * S) + F + (6 * S)));
        h.Recorder.Complete();

        LoggedLine line = Assert.Single(h.Log.At(LogLevel.Warning));
        Assert.Contains("time jumped forward", line.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_new_session_keeps_the_group_of_pictures_measured_before_it_like_the_pace()
    {
        var h = Warmed(gop: 4 * S);
        h.Recorder.BeginSession(VideoCodec.H264);
        h.Feed(Key(100 * S), Delta((100 * S) + F));

        // It is the same camera: its 4 s groups make 8 s a pause, and 10 s plus a tick a break.
        h.Feed(Delta((100 * S) + F + (8 * S)));
        Assert.Empty(h.Log.At(LogLevel.Warning));
        h.Feed(Delta((100 * S) + F + (8 * S) + (10 * S) + 1));
        h.Recorder.Complete();

        Assert.Single(h.Log.At(LogLevel.Warning));
    }

    [Fact]
    public void A_pause_that_stretches_a_group_does_not_raise_the_threshold_past_the_cap()
    {
        // One-second groups, then a 4.9 s pause just before a keyframe: that group measures 5.9 s, and 2.5 times it
        // is 14.7 s. The cap holds the threshold at 10 s, so a 12 s outage afterwards is still a break.
        var h = Warmed();
        long last = 4 * S;
        h.Feed(Delta(last + F), Key(last + F + (49 * S / 10)), Delta(last + (2 * F) + (49 * S / 10)));
        Assert.Empty(h.Log.At(LogLevel.Warning));

        long at = last + (2 * F) + (49 * S / 10);
        h.Feed(Delta(at + (12 * S)), Key(at + (12 * S) + F));
        h.Recorder.Complete();

        LoggedLine line = Assert.Single(h.Log.At(LogLevel.Warning));
        Assert.Contains("time jumped forward", line.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_cap_itself_is_the_longest_pause_a_long_group_can_buy()
    {
        var kept = Warmed(gop: 8 * S);
        long at = 4 * 8 * S;
        kept.Feed(Delta(at + F), Delta(at + F + (10 * S)));
        kept.Recorder.Complete();
        Assert.Empty(kept.Log.At(LogLevel.Warning));

        var cut = Warmed(gop: 8 * S);
        cut.Feed(Delta(at + F), Delta(at + F + (10 * S) + 1));
        cut.Recorder.Complete();
        Assert.Single(cut.Log.At(LogLevel.Warning));
    }

    [Theory]
    [InlineData(0.99)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void A_group_factor_below_one_or_not_finite_is_refused(double factor)
    {
        var options = new StreamRecorderOptions { JumpGopFactor = factor };
        Assert.Throws<ArgumentOutOfRangeException>(() => new StreamRecorder("gate", StreamRole.Main, new FaultInjectingSegmentStore(), options, new RecordedLog()));
    }

    [Fact]
    public void A_covered_pause_is_no_gap_for_gapcheck_and_shows_only_as_a_stall()
    {
        using var directory = new TempDirectory();
        var log = new RecordedLog();
        var recorder = new StreamRecorder("gate", StreamRole.Main, new FileSegmentStore(directory.Path), new StreamRecorderOptions { SegmentLength = TimeSpan.FromSeconds(10) }, log);
        recorder.BeginSession(VideoCodec.H264);

        // Bursts of ten frames, a keyframe at the start of each, 2 to 3.6 s apart.
        long[] pauses = [2_040, 3_040, 3_640, 2_240, 2_440, 2_440, 3_000, 2_100, 3_500, 2_200];
        long at = 0;
        foreach (long pause in pauses)
        {
            for (int frame = 0; frame < 10; frame++)
            {
                recorder.Append(frame == 0 ? Key(at) : Delta(at));
                at += F;
            }

            at += (pause * 90) - F;
        }

        recorder.Complete();

        Assert.Empty(log.At(LogLevel.Warning));
        Assert.Equal(0, recorder.Counters.FramesDropped);

        GapReport report = GapScanner.Scan(directory.Path, TimeSpan.FromMilliseconds(5));
        Assert.True(report.IsClean, report.Summary());
        Assert.Empty(report.Gaps);
        Assert.Empty(report.Overlaps);
        Assert.NotEmpty(report.Stalls);
        Assert.All(report.Stalls, stall => Assert.True(stall.Length >= TimeSpan.FromSeconds(2)));
        Assert.True(report.Segments >= 2);
    }

    [Fact]
    public void A_real_gap_is_still_cut_and_gapcheck_finds_it_beside_the_pauses()
    {
        using var directory = new TempDirectory();
        var log = new RecordedLog();
        var recorder = new StreamRecorder("gate", StreamRole.Main, new FileSegmentStore(directory.Path), new StreamRecorderOptions(), log);
        recorder.BeginSession(VideoCodec.H264);

        long at = 0;
        for (int burst = 0; burst < 6; burst++)
        {
            for (int frame = 0; frame < 10; frame++)
            {
                recorder.Append(frame == 0 ? Key(at) : Delta(at));
                at += F;
            }

            // Three seconds of pause, except twelve seconds of nothing after the fourth burst.
            at += (burst == 3 ? 12 * S : 3 * S) - F;
        }

        recorder.Complete();

        LoggedLine line = Assert.Single(log.At(LogLevel.Warning));
        Assert.Contains("time jumped forward", line.Message, StringComparison.Ordinal);
        GapReport report = GapScanner.Scan(directory.Path, TimeSpan.FromMilliseconds(5));
        Gap gap = Assert.Single(report.Gaps);
        Assert.InRange(gap.Length.TotalSeconds, 11.5, 12.5);
        Assert.Empty(report.Overlaps);
    }
}
