using Bullseye.Media.Domain;
using Bullseye.Media.Recording;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.Logging;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Recording;

/// <summary>
/// A camera whose codec is changed without its connection being dropped (in its own web page, say) goes on sending
/// frames of another codec into a session that was started for the first one. The recorder cannot record them, and asks
/// for a new session, which reads the codec again.
/// </summary>
public class StreamRecorderCodecChangeTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 22, 8, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _time = new(Now);

    private RecorderHarness Started(out Func<int> asked)
    {
        var h = new RecorderHarness(new StreamRecorderOptions { Time = _time });
        int count = 0;
        h.Recorder.SessionRestartWanted = () => Interlocked.Increment(ref count);
        asked = () => Volatile.Read(ref count);
        return h;
    }

    /// <summary>Two seconds of H.264, then H.265 from the 4th second on, a keyframe every two seconds.</summary>
    private static void FeedChange(RecorderHarness h, int h265Groups)
    {
        h.Feed(Key(0), Delta(F), Key(2 * S), Delta((2 * S) + F));
        for (int group = 0; group <= h265Groups; group++)
        {
            long at = (4 + (2 * group)) * S;
            h.Feed(Key(at, VideoCodec.H265), Delta(at + F, VideoCodec.H265));
        }
    }

    [Fact]
    public void An_h264_session_that_starts_sending_h265_asks_for_a_new_session_after_two_refused_groups()
    {
        RecorderHarness h = Started(out Func<int> asked);

        FeedChange(h, h265Groups: 1);
        Assert.Equal(0, asked());
        FeedChange2(h, 2);

        Assert.Equal(1, asked());
        Assert.Contains(h.Log.At(LogLevel.Warning), line => line.Message.Contains("A new session is asked for", StringComparison.Ordinal));
    }

    private static void FeedChange2(RecorderHarness h, int from)
    {
        long at = (4 + (2 * from)) * S;
        h.Feed(Key(at, VideoCodec.H265), Delta(at + F, VideoCodec.H265), Key(at + (2 * S), VideoCodec.H265));
    }

    [Fact]
    public void A_camera_that_stays_wrong_is_asked_about_once_in_ten_seconds()
    {
        RecorderHarness h = Started(out Func<int> asked);
        FeedChange(h, h265Groups: 1);
        FeedChange2(h, 2);
        Assert.Equal(1, asked());

        FeedChange2(h, 4);
        FeedChange2(h, 6);
        Assert.Equal(1, asked());

        _time.Advance(TimeSpan.FromSeconds(10));
        FeedChange2(h, 8);
        FeedChange2(h, 10);
        Assert.Equal(2, asked());
    }

    [Fact]
    public void Recording_resumes_in_the_new_codec_once_the_session_is_new()
    {
        RecorderHarness h = Started(out Func<int> asked);
        FeedChange(h, h265Groups: 1);
        FeedChange2(h, 2);
        Assert.Equal(1, asked());

        // The ingest connects again and reads the new codec.
        h.Recorder.BeginSession(VideoCodec.H265);
        h.Feed(Key(30 * S, VideoCodec.H265), Delta((30 * S) + F, VideoCodec.H265), Key(32 * S, VideoCodec.H265), Delta((32 * S) + F, VideoCodec.H265), Key(34 * S, VideoCodec.H265));
        h.Recorder.Complete();

        Assert.True(h.Segments.Count >= 2);
        Assert.True(h.Segments[^1].Fragments.Count > 0);
        Assert.True(h.Counters.FramesWritten > 4);
    }

    [Fact]
    public void A_keyframe_without_parameter_sets_of_the_same_codec_is_not_a_codec_change()
    {
        RecorderHarness h = Started(out Func<int> asked);

        h.Feed(Key(0), Delta(F), BareKey(2 * S), Delta((2 * S) + F), BareKey(4 * S), Delta((4 * S) + F), BareKey(6 * S));

        Assert.Equal(0, asked());
    }

    [Fact]
    public void A_group_refused_for_another_reason_between_codec_refusals_starts_the_count_over()
    {
        RecorderHarness h = Started(out Func<int> asked);

        // No group is ever written, so a keyframe without parameter sets is refused too, and not for its codec.
        h.Feed(
            BareKey(0), Delta(F),
            Key(2 * S, VideoCodec.H265), Delta((2 * S) + F, VideoCodec.H265),
            BareKey(4 * S), Delta((4 * S) + F),
            Key(6 * S, VideoCodec.H265), Delta((6 * S) + F, VideoCodec.H265),
            BareKey(8 * S), Delta((8 * S) + F),
            Key(10 * S, VideoCodec.H265));

        Assert.Equal(0, asked());
    }

    [Fact]
    public void A_good_group_between_refused_ones_starts_the_count_over()
    {
        RecorderHarness h = Started(out Func<int> asked);
        h.Feed(Key(0), Delta(F), Key(2 * S, VideoCodec.H265), Delta((2 * S) + F, VideoCodec.H265), Key(4 * S), Delta((4 * S) + F), Key(6 * S, VideoCodec.H265), Delta((6 * S) + F, VideoCodec.H265), Key(8 * S));

        Assert.Equal(0, asked());
    }
}
