using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Delivery;

/// <summary>The audio hub (D10): the last 10 s of a stream's audio, and the listeners it fans out to.</summary>
public class AudioHubTests
{
    /// <summary>AAC-LC, 16 kHz, mono: what the simulator's cam2/main sends.</summary>
    internal static readonly AudioFormat Aac = new("AAC", 16000, 1, new byte[] { 0x14, 0x08 });

    /// <summary>One AAC frame: 1,024 samples at 16 kHz, 64 ms.</summary>
    internal const long AacFrameTicks = 1024L * MediaTime.ClockRate / 16000;

    internal static readonly MediaTime Start = MediaTime.FromUtc(new DateTimeOffset(2026, 10, 29, 12, 0, 0, TimeSpan.Zero));

    /// <summary>The <paramref name="index"/>th AAC frame from <see cref="Start"/>, of <paramref name="bytes"/> bytes.</summary>
    internal static AudioUnit Frame(int index, int bytes = 100) => new(new MediaTime(Start.Ticks + (index * AacFrameTicks)), 1024, new byte[bytes]);

    private static AudioHub Started(LiveMemoryBudget? budget = null, long maxBytes = AudioHub.DefaultMaxBytes)
    {
        var hub = new AudioHub(budget, maxBytes);
        hub.BeginSession(Aac);
        return hub;
    }

    [Fact]
    public void A_subscriber_starts_at_the_first_frame_at_or_after_from()
    {
        AudioHub hub = Started();
        for (int i = 0; i < 20; i++)
        {
            hub.Publish(Frame(i));
        }

        // Halfway into frame 4: frame 5 is the first at or after it; exactly frame 10: frame 10 is.
        using AudioSubscription between = hub.Subscribe(new MediaTime(Start.Ticks + (4 * AacFrameTicks) + 10).ToUtc().AddTicks(1))!;
        using AudioSubscription exactly = hub.Subscribe(Frame(10).Time.ToUtc())!;
        hub.Publish(Frame(20));

        Assert.Equal(Frame(5).Time, between.Backlog[0].Time);
        Assert.Equal(15, between.Backlog.Count);
        Assert.Equal(Frame(10).Time, exactly.Backlog[0].Time);
        Assert.True(exactly.Frames.TryRead(out AudioUnit? next));
        Assert.Equal(Frame(20).Time, next.Time);
        Assert.Equal(Aac, exactly.Format);
    }

    [Fact]
    public void A_subscriber_whose_start_is_ahead_gets_no_frame_before_it()
    {
        AudioHub hub = Started();
        hub.Publish(Frame(0));
        using AudioSubscription listener = hub.Subscribe(Frame(3).Time.ToUtc())!;

        hub.Publish(Frame(1));
        hub.Publish(Frame(2));
        hub.Publish(Frame(3));

        Assert.Empty(listener.Backlog);
        Assert.True(listener.Frames.TryRead(out AudioUnit? first));
        Assert.Equal(Frame(3).Time, first.Time);
        Assert.False(listener.Frames.TryRead(out _));
    }

    [Fact]
    public void A_subscriber_two_seconds_behind_is_cut_alone()
    {
        AudioHub hub = Started();
        using AudioSubscription slow = hub.Subscribe(Start.ToUtc())!;
        using AudioSubscription keeping = hub.Subscribe(Start.ToUtc())!;

        // 2 s is 31.25 frames of 64 ms: the 32nd frame not taken is past it.
        for (int i = 0; i < 40; i++)
        {
            hub.Publish(Frame(i));
            Assert.True(keeping.Frames.TryRead(out AudioUnit? unit));
            keeping.Taken(unit);
            if (i == 30)
            {
                Assert.Equal(LiveEnd.None, slow.End);
            }
        }

        Assert.Equal(LiveEnd.TooSlow, slow.End);
        Assert.Equal(LiveEnd.None, keeping.End);
        Assert.Equal(1, hub.SlowListenersEnded);
        Assert.Equal(1, hub.Listeners);
    }

    [Fact]
    public void A_stream_without_audio_has_nothing_to_subscribe_to()
    {
        var hub = new AudioHub(null);
        Assert.Null(hub.Subscribe(Start.ToUtc()));

        hub.BeginSession(Aac);
        hub.EndSession();

        Assert.Null(hub.Format);
        Assert.Null(hub.Subscribe(Start.ToUtc()));
    }

    [Fact]
    public void A_new_session_and_the_end_of_one_end_the_listeners_as_restarted_and_close_ends_them_as_closed()
    {
        AudioHub hub = Started();
        hub.Publish(Frame(0));
        using AudioSubscription first = hub.Subscribe(Start.ToUtc())!;
        hub.BeginSession(Aac);
        using AudioSubscription second = hub.Subscribe(Start.ToUtc())!;
        hub.EndSession();
        hub.BeginSession(Aac);
        using AudioSubscription third = hub.Subscribe(Start.ToUtc())!;
        hub.Close();

        Assert.Equal(LiveEnd.Restarted, first.End);
        Assert.Empty(second.Backlog);
        Assert.Equal(LiveEnd.Restarted, second.End);
        Assert.Equal(LiveEnd.Closed, third.End);
        Assert.Null(hub.Subscribe(Start.ToUtc()));
    }

    [Fact]
    public void The_hub_keeps_ten_seconds_under_its_byte_cap_inside_the_live_budget_and_gives_it_back_when_closed()
    {
        var budget = new LiveMemoryBudget(1024 * 1024);
        AudioHub hub = Started(budget);

        // 20 s of frames: only the last 10 s are kept.
        for (int i = 0; i < 313; i++)
        {
            hub.Publish(Frame(i));
        }

        using AudioSubscription all = hub.Subscribe(Start.ToUtc())!;
        TimeSpan kept = all.Backlog[^1].Time.Since(all.Backlog[0].Time);
        Assert.InRange(kept, TimeSpan.FromSeconds(9.9), AudioHub.Backlog);
        Assert.Equal(all.Backlog.Count * 100L, hub.KeptBytes);
        Assert.Equal(hub.KeptBytes, budget.UsedBytes);

        // Big frames: the byte cap holds.
        for (int i = 313; i < 330; i++)
        {
            hub.Publish(Frame(i, bytes: 32 * 1024));
        }

        Assert.InRange(hub.KeptBytes, 1, AudioHub.DefaultMaxBytes);
        Assert.Equal(hub.KeptBytes, budget.UsedBytes);
        hub.Close();
        Assert.Equal(0, budget.UsedBytes);
    }

    [Fact]
    public void A_budget_full_of_audio_still_lets_a_video_viewer_in_without_ending_anyone()
    {
        var budget = new LiveMemoryBudget(2000);
        AudioHub hub = Started(budget);
        using AudioSubscription listener = hub.Subscribe(Start.ToUtc())!;
        for (int i = 0; i < 20; i++)
        {
            hub.Publish(Frame(i));
        }

        Assert.Equal(budget.TotalBytes, budget.UsedBytes);
        var video = new LiveHub(1024 * 1024, budget: budget);
        video.BeginSession(VideoCodec.H264);
        video.Publish(Recording.RecorderHarness.Key(0));
        using LiveSubscription viewer = video.Subscribe()!;
        for (int i = 1; i < 10; i++)
        {
            video.Publish(Recording.RecorderHarness.Delta(i * Recording.RecorderHarness.F));
        }

        Assert.Equal(LiveEnd.None, viewer.End);
        Assert.Equal(0, budget.ViewersEnded);
        Assert.Equal(0, video.SlowViewersEnded);
        Assert.True(hub.GaveWay > 0);
        Assert.Equal(LiveEnd.None, listener.End);
        Assert.True(listener.Frames.TryRead(out _));
    }

    [Fact]
    public void A_listener_that_left_is_not_counted_as_cut()
    {
        AudioHub hub = Started();
        AudioSubscription leaving = hub.Subscribe(Start.ToUtc())!;
        leaving.Dispose();
        using AudioSubscription slow = hub.Subscribe(Start.ToUtc())!;
        for (int i = 0; i < 40; i++)
        {
            hub.Publish(Frame(i));
        }

        Assert.Equal(1, hub.SlowListenersEnded);
    }

    [Fact]
    public void Audio_gives_way_when_the_budget_is_spent_and_ends_no_video_viewer()
    {
        var budget = new LiveMemoryBudget(1000);
        var video = new LiveHub(1024 * 1024, budget: budget);
        video.BeginSession(VideoCodec.H264);
        video.Publish(Recording.RecorderHarness.Key(0));
        using LiveSubscription viewer = video.Subscribe()!;
        video.Publish(Recording.RecorderHarness.Delta(Recording.RecorderHarness.F));
        long videoHeld = budget.UsedBytes;
        AudioHub hub = Started(budget);
        using AudioSubscription listener = hub.Subscribe(Start.ToUtc())!;

        for (int i = 0; i < 30; i++)
        {
            hub.Publish(Frame(i));
        }

        Assert.Equal(LiveEnd.None, viewer.End);
        Assert.InRange(budget.UsedBytes, videoHeld, budget.TotalBytes);
        Assert.True(hub.KeptBytes <= budget.TotalBytes - videoHeld);
        Assert.True(listener.Frames.TryRead(out _));
    }
}
