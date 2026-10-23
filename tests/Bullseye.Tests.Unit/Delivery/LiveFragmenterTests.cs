using System.Globalization;
using System.Text;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using Bullseye.Tests.Unit.Mp4;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Delivery;

public class LiveFragmenterTests
{
    private static FragmentScan Scan(IEnumerable<LiveMessage> messages)
    {
        var file = new MemoryStream();
        foreach (LiveMessage message in messages.Where(message => !message.IsText))
        {
            file.Write(message.Payload.Span);
        }

        file.Position = 0;
        return FragmentReader.Read(file);
    }

    /// <summary>The description of a stream whose first frame is <paramref name="ticks"/> after the harness's start.</summary>
    /// <param name="backlogTicks">How far the backlog reached, for a viewer of a hub; null for a fragmenter told none.</param>
    internal static string Description(long ticks, string codec = "avc1.64001F", int width = 640, int height = 360, long? backlogTicks = null) =>
        $"{{\"type\":\"init\",\"codec\":\"{codec}\",\"width\":{width},\"height\":{height},\"startMs\":{StartMs(ticks)}{Backlog(backlogTicks)}}}";

    /// <summary>The <c>backlogMs</c> member of a description, with its comma; empty for none.</summary>
    internal static string Backlog(long? ticks) =>
        ticks is { } reach ? $",\"backlogMs\":{(reach / 90m).ToString("0.###", CultureInfo.InvariantCulture)}" : string.Empty;

    /// <summary>The Unix time in milliseconds of a time from the harness's start, as the description writes it.</summary>
    internal static string StartMs(long ticks) => (At(ticks).Ticks / 90m).ToString("0.###", CultureInfo.InvariantCulture);

    [Fact]
    public void The_first_keyframe_gives_the_description_and_the_init_segment_and_holds_the_frame()
    {
        var fragmenter = new LiveFragmenter(VideoCodec.H264);

        IReadOnlyList<LiveMessage> messages = fragmenter.Push(Key(0));

        Assert.Equal(2, messages.Count);
        Assert.True(messages[0].IsText);
        Assert.Equal(Description(0), Encoding.UTF8.GetString(messages[0].Payload.Span));
        Assert.Equal("ftyp", Encoding.ASCII.GetString(messages[1].Payload.Span.Slice(4, 4)));
    }

    [Fact]
    public void Every_frame_but_the_newest_is_one_fragment_that_lasts_until_the_next()
    {
        var fragmenter = new LiveFragmenter(VideoCodec.H264);
        var messages = new List<LiveMessage>();
        foreach (AccessUnit unit in (AccessUnit[])[Key(0), Delta(F), Delta(3 * F), Key(4 * F)])
        {
            messages.AddRange(fragmenter.Push(unit));
        }

        FragmentScan scan = Scan(messages);

        Assert.Equal(
            [new Fragment(1, 0, F, 1), new Fragment(1, F, 2 * F, 1), new Fragment(1, 3 * F, F, 1)],
            scan.Fragments);
        Assert.False(scan.Truncated);
    }

    [Fact]
    public void A_stream_that_does_not_begin_with_a_keyframe_or_changes_its_parameter_sets_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new LiveFragmenter(VideoCodec.H264).Push(Delta(0)));

        var fragmenter = new LiveFragmenter(VideoCodec.H264);
        fragmenter.Push(Key(0));
        fragmenter.Push(Delta(F));
        Assert.Throws<CodecConfigurationChangedException>(() =>
        {
            fragmenter.Push(OtherKey(2 * F));
            fragmenter.Push(Delta(3 * F));
        });
    }

    [Fact]
    public void A_frame_whose_time_does_not_move_forward_is_refused()
    {
        var fragmenter = new LiveFragmenter(VideoCodec.H264);
        fragmenter.Push(Key(F));

        Assert.Throws<ArgumentException>(() => fragmenter.Push(Delta(F)));
        Assert.Throws<ArgumentException>(() => fragmenter.Push(Delta(0)));
    }

    [Fact]
    public void A_frame_more_than_thirty_seconds_after_the_one_before_is_refused()
    {
        var fragmenter = new LiveFragmenter(VideoCodec.H264);
        fragmenter.Push(Key(0));
        Assert.Single(fragmenter.Push(Delta(30 * S)));

        Assert.Throws<ArgumentException>(() => fragmenter.Push(Delta((60 * S) + 1)));
    }

    [Fact]
    public void A_viewers_timeline_starts_at_zero_wherever_the_stream_is()
    {
        var fragmenter = new LiveFragmenter(VideoCodec.H264);
        var messages = new List<LiveMessage>();
        foreach (AccessUnit unit in (AccessUnit[])[Key(1000 * S), Delta((1000 * S) + F), Delta((1000 * S) + (2 * F))])
        {
            messages.AddRange(fragmenter.Push(unit));
        }

        Assert.Equal([new Fragment(1, 0, F, 1), new Fragment(1, F, F, 1)], Scan(messages).Fragments);
    }

    [Fact]
    public void Each_frame_is_a_message_of_its_own_that_holds_one_moof_and_one_mdat()
    {
        var fragmenter = new LiveFragmenter(VideoCodec.H264);
        var messages = new List<LiveMessage>();
        foreach (AccessUnit unit in (AccessUnit[])[Key(0), Delta(F), Delta(2 * F), Key(3 * F)])
        {
            messages.AddRange(fragmenter.Push(unit));
        }

        Assert.Equal(5, messages.Count);
        Assert.Equal(["ftyp", "moov"], Mp4Box.Parse(messages[1].Payload.Span).Select(box => box.Type));
        Assert.All(messages.Skip(2), message =>
        {
            Assert.False(message.IsText);
            Assert.Equal(["moof", "mdat"], Mp4Box.Parse(message.Payload.Span).Select(box => box.Type));
        });
    }

    [Fact]
    public void With_the_configuration_of_the_session_a_keyframe_without_parameter_sets_is_a_place_to_start()
    {
        CodecConfiguration configuration = CodecConfiguration.FromAnnexB(VideoCodec.H264, Key(0).Data);
        var fragmenter = new LiveFragmenter(configuration);

        IReadOnlyList<LiveMessage> first = fragmenter.Push(BareKey(S));
        IReadOnlyList<LiveMessage> second = fragmenter.Push(Delta(S + F));

        Assert.Equal(Description(S), Encoding.UTF8.GetString(first[0].Payload.Span));
        Assert.Equal([new Fragment(1, 0, F, 1)], Scan([.. first, .. second]).Fragments);

        // Without it there is nothing to make an init segment of.
        Assert.Throws<ArgumentException>(() => new LiveFragmenter(VideoCodec.H264).Push(BareKey(S)));
    }

    [Fact]
    public void With_the_configuration_of_the_session_the_first_frame_is_still_a_keyframe_and_other_sets_are_still_refused()
    {
        CodecConfiguration configuration = CodecConfiguration.FromAnnexB(VideoCodec.H264, Key(0).Data);

        Assert.Throws<ArgumentException>(() => new LiveFragmenter(configuration).Push(Delta(0)));

        var fragmenter = new LiveFragmenter(configuration);
        fragmenter.Push(OtherKey(0));
        Assert.Throws<CodecConfigurationChangedException>(() => fragmenter.Push(Delta(F)));
    }

    [Fact]
    public void A_picture_parameter_set_first_seen_in_front_of_another_frame_than_a_keyframe_is_refused()
    {
        var fragmenter = new LiveFragmenter(VideoCodec.H264);
        fragmenter.Push(Key(0));
        fragmenter.Push(new AccessUnit(At(F), false, TestStreams.AnnexB(TestStreams.OtherPps264, TestStreams.Slice264(idr: false))));

        CodecConfigurationChangedException refused = Assert.Throws<CodecConfigurationChangedException>(() => fragmenter.Push(Delta(2 * F)));

        Assert.Null(refused.NewConfiguration);
    }

    [Fact]
    public void An_H265_stream_is_described_by_its_own_codec_string()
    {
        var fragmenter = new LiveFragmenter(VideoCodec.H265);

        IReadOnlyList<LiveMessage> messages = fragmenter.Push(Key(0, VideoCodec.H265));

        Assert.Equal(Description(0, "hvc1.1.6.L63.90", 650, 362), Encoding.UTF8.GetString(messages[0].Payload.Span));
    }

    [Fact]
    public void The_description_says_when_the_viewers_time_zero_is_on_the_servers_clock()
    {
        // 2026-10-12 08:00:00 UTC, then a second, a frame and one tick: a tick is 1/90 ms.
        var fragmenter = new LiveFragmenter(VideoCodec.H264);

        string description = Encoding.UTF8.GetString(fragmenter.Push(Key(S + F + 1))[0].Payload.Span);

        Assert.EndsWith(",\"startMs\":1791792001040.011}", description, StringComparison.Ordinal);
    }

    [Fact]
    public void The_description_says_how_far_the_backlog_reaches_so_that_the_viewer_can_start_at_the_live_moment()
    {
        CodecConfiguration configuration = CodecConfiguration.FromAnnexB(VideoCodec.H264, Key(0).Data);
        // A backlog of 12.5 s and a tick, with the camera's clock known: between the two.
        var fragmenter = new LiveFragmenter(configuration, TimeSpan.FromMilliseconds(250), TimeSpan.FromTicks((12_500 * TimeSpan.TicksPerMillisecond) + 111));

        string description = Encoding.UTF8.GetString(fragmenter.Push(Key(S))[0].Payload.Span);

        Assert.EndsWith($",\"startMs\":{StartMs(S)},\"backlogMs\":12500.011,\"cameraOffsetMs\":250}}", description, StringComparison.Ordinal);
        Assert.Throws<ArgumentOutOfRangeException>(() => new LiveFragmenter(configuration, backlog: TimeSpan.FromTicks(-1)));
    }

    [Fact]
    public void Two_viewers_of_two_streams_place_the_same_moment_at_the_same_time_however_late_each_joined()
    {
        // Main joined at its keyframe at 8 s, sub at its keyframe at 9.5 s: the frame both have at
        // 10 s is at tfdt 2 s for one and 0.5 s for the other, and at one moment for both once each
        // viewer's start is added.
        var main = new LiveFragmenter(VideoCodec.H264);
        var sub = new LiveFragmenter(VideoCodec.H264);
        List<LiveMessage> mainMessages = [.. main.Push(Key(8 * S)), .. main.Push(Delta(10 * S)), .. main.Push(Delta((10 * S) + F))];
        List<LiveMessage> subMessages = [.. sub.Push(Key((9 * S) + (S / 2))), .. sub.Push(Delta(10 * S)), .. sub.Push(Delta((10 * S) + F))];

        decimal mainStart = StartOf(mainMessages[0]);
        decimal subStart = StartOf(subMessages[0]);
        long mainTfdt = Scan(mainMessages).Fragments[1].BaseDecodeTime;
        long subTfdt = Scan(subMessages).Fragments[1].BaseDecodeTime;

        Assert.Equal(2 * S, mainTfdt);
        Assert.Equal(S / 2, subTfdt);
        Assert.Equal(mainStart + (mainTfdt / 90m), subStart + (subTfdt / 90m));
    }

    [Fact]
    public void Where_the_cameras_clock_is_known_the_description_says_how_far_it_is_from_the_timeline()
    {
        CodecConfiguration configuration = CodecConfiguration.FromAnnexB(VideoCodec.H264, Key(0).Data);
        var fragmenter = new LiveFragmenter(configuration, TimeSpan.FromMilliseconds(-12.5));

        string description = Encoding.UTF8.GetString(fragmenter.Push(Key(0))[0].Payload.Span);

        Assert.Equal(
            $"{{\"type\":\"init\",\"codec\":\"avc1.64001F\",\"width\":640,\"height\":360,\"startMs\":{StartMs(0)},\"cameraOffsetMs\":-12.5}}",
            description);
    }

    [Fact]
    public void A_move_of_the_cameras_clock_is_a_text_message_of_its_own()
    {
        LiveMessage message = LiveFragmenter.Clock(TimeSpan.FromMilliseconds(250.25));

        Assert.True(message.IsText);
        Assert.Equal("{\"type\":\"clock\",\"cameraOffsetMs\":250.25}", Encoding.UTF8.GetString(message.Payload.Span));
    }

    [Fact]
    public void A_re_anchor_of_the_timeline_is_not_a_step_in_the_viewers_time()
    {
        // Frames every F, then the timeline re-anchors 4 s forward (a burst, then a camera whose timestamps jumped),
        // then 3 s more at the next re-anchor. The viewer's time goes on one frame length at a time.
        var fragmenter = new LiveFragmenter(VideoCodec.H264);
        var messages = new List<LiveMessage>();
        long t = 0;
        var inputs = new List<AccessUnit> { Key(t) };
        for (int i = 0; i < 3; i++)
        {
            t += F;
            inputs.Add(Delta(t));
        }

        t += F + (4 * 90_000);
        inputs.Add(Delta(t) with { TimelineBroke = true });
        for (int i = 0; i < 2; i++)
        {
            t += F;
            inputs.Add(Delta(t));
        }

        t += F + (3 * 90_000);
        inputs.Add(Key(t) with { TimelineBroke = true });
        t += F;
        inputs.Add(Delta(t));
        t += F;
        inputs.Add(Delta(t));

        foreach (AccessUnit unit in inputs)
        {
            messages.AddRange(fragmenter.Push(unit));
        }

        FragmentScan scan = Scan(messages);
        long next = 0;
        foreach (Fragment fragment in scan.Fragments)
        {
            Assert.Equal(next, fragment.BaseDecodeTime);
            Assert.Equal(F, fragment.Duration);
            next += fragment.Duration;
        }

        Assert.Equal(inputs.Count - 1, scan.Fragments.Count);
        // Two shifts were told, each with the new zero of the viewer's time on the server's clock.
        string[] shifts = [.. messages.Where(message => message.IsText).Select(message => Encoding.UTF8.GetString(message.Payload.Span)).Where(text => text.Contains("\"shift\"", StringComparison.Ordinal))];
        Assert.Equal(2, shifts.Length);
        long firstShift = 4 * 90_000;
        Assert.Equal($"{{\"type\":\"shift\",\"startMs\":{StartMs(firstShift)}}}", shifts[0]);
        Assert.Equal($"{{\"type\":\"shift\",\"startMs\":{StartMs(firstShift + (3 * 90_000))}}}", shifts[1]);
    }

    [Fact]
    public void A_pause_of_the_camera_that_the_timeline_counted_is_still_a_long_frame()
    {
        var fragmenter = new LiveFragmenter(VideoCodec.H264);
        var messages = new List<LiveMessage>();
        foreach (AccessUnit unit in (AccessUnit[])[Key(0), Delta(F), Delta(F + (3 * 90_000)), Delta((2 * F) + (3 * 90_000))])
        {
            messages.AddRange(fragmenter.Push(unit));
        }

        Assert.Equal(3 * 90_000, Scan(messages).Fragments[1].Duration);
        Assert.DoesNotContain(messages, message => message.IsText && Encoding.UTF8.GetString(message.Payload.Span).Contains("shift", StringComparison.Ordinal));
    }

    [Fact]
    public void A_re_anchor_that_does_not_step_forward_changes_nothing()
    {
        var fragmenter = new LiveFragmenter(VideoCodec.H264);
        var messages = new List<LiveMessage>();
        foreach (AccessUnit unit in (AccessUnit[])[Key(0), Delta(F), Delta((2 * F) + 1) with { TimelineBroke = true }, Delta((3 * F) + 1)])
        {
            messages.AddRange(fragmenter.Push(unit));
        }

        Assert.DoesNotContain(messages, message => message.IsText && Encoding.UTF8.GetString(message.Payload.Span).Contains("shift", StringComparison.Ordinal));
        Assert.Equal([new Fragment(1, 0, F, 1), new Fragment(1, F, F + 1, 1), new Fragment(1, (2 * F) + 1, F, 1)], Scan(messages).Fragments);
    }

    private static decimal StartOf(LiveMessage description)
    {
        string text = Encoding.UTF8.GetString(description.Payload.Span);
        const string Name = "\"startMs\":";
        string value = text[(text.IndexOf(Name, StringComparison.Ordinal) + Name.Length)..^1];
        return decimal.Parse(value, CultureInfo.InvariantCulture);
    }
}
