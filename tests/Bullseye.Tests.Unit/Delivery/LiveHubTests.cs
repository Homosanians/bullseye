using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Tests.Unit.Mp4;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Delivery;

public class LiveHubTests
{
    private static LiveHub Started(long maxViewerBytes = LiveHub.DefaultMaxViewerBytes, int maxViewers = LiveHub.DefaultMaxViewers)
    {
        var hub = new LiveHub(1024 * 1024, maxViewerBytes, maxViewers);
        hub.BeginSession(VideoCodec.H264);
        return hub;
    }

    private static List<AccessUnit> Drain(LiveSubscription subscription)
    {
        var read = new List<AccessUnit>();
        while (subscription.Frames.TryRead(out AccessUnit? unit))
        {
            subscription.Taken(unit);
            read.Add(unit);
        }

        return read;
    }

    [Fact]
    public void The_cameras_clock_reaches_a_viewer_that_joins_and_every_viewer_when_it_moves()
    {
        LiveHub hub = Started();
        hub.Publish(Key(0));
        using LiveSubscription before = hub.Subscribe()!;
        Assert.Null(before.CameraOffset);

        // A sender report: the camera's clock says 08:00:01.250 for the frame at 08:00:01 on the timeline.
        hub.CameraClock(At(S), StartUtc.AddMilliseconds(1250));
        using LiveSubscription after = hub.Subscribe()!;

        Assert.Equal(TimeSpan.FromMilliseconds(250), after.CameraOffset);
        Assert.Equal(TimeSpan.FromMilliseconds(250), before.CameraOffset);
        hub.CameraClock(At(2 * S), StartUtc.AddMilliseconds(2249));
        Assert.Equal(TimeSpan.FromMilliseconds(249), before.CameraOffset);
    }

    [Fact]
    public void A_new_session_forgets_the_cameras_clock_and_one_before_any_session_is_not_kept()
    {
        var idle = new LiveHub(1024 * 1024);
        idle.CameraClock(At(0), StartUtc);
        idle.BeginSession(VideoCodec.H264);
        idle.Publish(Key(0));
        using (LiveSubscription first = idle.Subscribe()!)
        {
            Assert.Null(first.CameraOffset);
        }

        LiveHub hub = Started();
        hub.Publish(Key(0));
        hub.CameraClock(At(0), StartUtc.AddSeconds(1));
        hub.BeginSession(VideoCodec.H264);
        hub.Publish(Key(S));

        using LiveSubscription viewer = hub.Subscribe()!;
        Assert.Null(viewer.CameraOffset);
    }

    [Fact]
    public void Before_a_keyframe_there_is_nothing_to_subscribe_to()
    {
        var hub = new LiveHub(1024 * 1024);
        Assert.Null(hub.Subscribe());

        hub.BeginSession(VideoCodec.H264);
        hub.Publish(Delta(0));

        Assert.Null(hub.Subscribe());
    }

    [Fact]
    public void A_viewer_starts_with_the_cached_group_from_its_keyframe_and_then_gets_every_frame_once()
    {
        LiveHub hub = Started();
        AccessUnit[] early = [Key(0), Delta(F), Delta(2 * F)];
        foreach (AccessUnit unit in early)
        {
            hub.Publish(unit);
        }

        using LiveSubscription subscription = hub.Subscribe()!;
        AccessUnit[] late = [Delta(3 * F), Key(S), Delta(S + F)];
        foreach (AccessUnit unit in late)
        {
            hub.Publish(unit);
        }

        Assert.Equal(VideoCodec.H264, subscription.Codec);
        Assert.Equal(early, subscription.Backlog);
        Assert.Equal(late, Drain(subscription));
        Assert.Equal(1, hub.Viewers);
    }

    [Fact]
    public void A_viewer_that_does_not_read_is_cut_off_at_the_byte_cap()
    {
        int frame = Delta(0).Data.Length;
        LiveHub hub = Started(maxViewerBytes: 10L * frame);
        hub.Publish(Key(0));
        using LiveSubscription slow = hub.Subscribe()!;
        using LiveSubscription quick = hub.Subscribe()!;

        for (int i = 1; i <= 40; i++)
        {
            hub.Publish(Delta(i * F));
            Drain(quick);
        }

        Assert.Equal(LiveEnd.TooSlow, slow.End);

        // What was queued before the cut can still be read, and then the queue is at its end.
        Assert.InRange(Drain(slow).Count, 1, 10);
        Assert.True(slow.Frames.Completion.IsCompleted);
        Assert.Equal(LiveEnd.None, quick.End);
        Assert.Equal(1, hub.Viewers);
        Assert.Equal(1, hub.SlowViewersEnded);
    }

    [Fact]
    public void A_new_session_ends_every_subscription()
    {
        LiveHub hub = Started();
        hub.Publish(Key(0));
        using LiveSubscription first = hub.Subscribe()!;
        using LiveSubscription second = hub.Subscribe()!;

        hub.BeginSession(VideoCodec.H265);

        Assert.All((LiveSubscription[])[first, second], subscription =>
        {
            Assert.Equal(LiveEnd.Restarted, subscription.End);
            Assert.True(subscription.Frames.Completion.IsCompleted);
        });
        Assert.Equal(0, hub.Viewers);
        Assert.Equal(VideoCodec.H265, hub.Codec);
        // The old session's group is not offered to a viewer of the new one.
        Assert.Null(hub.Subscribe());
    }

    [Fact]
    public void When_the_session_ends_every_subscription_ends_and_there_is_nothing_to_subscribe_to_until_the_next_brings_a_keyframe()
    {
        LiveHub hub = Started();
        hub.Publish(Key(0));
        hub.Publish(Delta(F));
        using LiveSubscription before = hub.Subscribe()!;

        hub.EndSession();

        Assert.Equal(LiveEnd.Restarted, before.End);
        Assert.Equal(0, hub.Viewers);
        Assert.Null(hub.Subscribe());
        Assert.Equal(VideoCodec.H264, hub.Codec);
        Assert.Equal(0, hub.Cache.Bytes);
        Assert.Equal(0, hub.Breaks);

        // The next session starts wherever its clock is, and at its first keyframe with sets a viewer can start.
        hub.BeginSession(VideoCodec.H264);
        hub.Publish(BareKey(0));
        Assert.Null(hub.Subscribe());
        AccessUnit key = Key(F);
        hub.Publish(key);
        using LiveSubscription after = hub.Subscribe()!;
        Assert.Equal([key], after.Backlog);
    }

    [Fact]
    public void A_viewer_that_leaves_is_forgotten_and_closing_the_hub_ends_the_rest()
    {
        LiveHub hub = Started();
        hub.Publish(Key(0));
        LiveSubscription leaving = hub.Subscribe()!;
        using LiveSubscription staying = hub.Subscribe()!;

        leaving.Dispose();
        leaving.Dispose();
        Assert.Equal(1, hub.Viewers);

        hub.Close();

        Assert.Equal(LiveEnd.Closed, staying.End);
        Assert.Null(hub.Subscribe());
        hub.Publish(Delta(F));
    }

    [Fact]
    public async Task Publishing_and_subscribing_at_once_never_loses_or_repeats_a_frame()
    {
        LiveHub hub = Started();
        hub.Publish(Key(0));
        const int Frames = 20_000;
        Task publisher = Task.Run(() =>
        {
            for (int i = 1; i <= Frames; i++)
            {
                hub.Publish(i % 25 == 0 ? Key(i * F) : Delta(i * F));
            }
        });

        var seen = new List<long>();
        using (LiveSubscription subscription = hub.Subscribe()!)
        {
            seen.AddRange(subscription.Backlog.Select(unit => unit.Time.Ticks));
            await publisher;
            seen.AddRange(Drain(subscription).Select(unit => unit.Time.Ticks));
        }

        Assert.Equal(seen.Order(), seen);
        Assert.Equal(seen.Count, seen.Distinct().Count());
        Assert.All(seen.Zip(seen.Skip(1)), pair => Assert.Equal(F, pair.Second - pair.First));
        Assert.Equal(At(Frames * F).Ticks, seen[^1]);
    }

    [Fact]
    public void A_viewer_is_given_the_configuration_of_the_session_when_its_keyframe_carries_no_parameter_sets()
    {
        LiveHub hub = Started();
        hub.Publish(Key(0));
        hub.Publish(Delta(F));
        AccessUnit bare = BareKey(S);
        hub.Publish(bare);

        using LiveSubscription subscription = hub.Subscribe()!;

        Assert.Equal([bare], subscription.Backlog);
        Assert.Equal("avc1.64001F", subscription.Configuration.CodecString);
        Assert.Equal(640, subscription.Configuration.Width);
    }

    [Fact]
    public void A_session_that_has_shown_no_parameter_sets_has_nothing_to_subscribe_to()
    {
        LiveHub hub = Started();
        hub.Publish(BareKey(0));
        hub.Publish(Delta(F));

        Assert.Null(hub.Subscribe());
    }

    [Fact]
    public void A_keyframe_whose_parameter_sets_cannot_be_read_leaves_nothing_to_subscribe_to_until_a_good_one()
    {
        LiveHub hub = Started();
        hub.Publish(Key(0));
        using LiveSubscription before = hub.Subscribe()!;
        byte[] otherContent = [.. TestStreams.Pps264];
        otherContent[^1] ^= 0x10;

        // Two picture parameter sets of one number that differ: no configuration can be made of them.
        hub.Publish(new AccessUnit(At(S), true, TestStreams.AnnexB(TestStreams.Sps264, TestStreams.Pps264, otherContent, TestStreams.Slice264(idr: true))));

        Assert.Equal(LiveEnd.Restarted, before.End);
        Assert.Null(hub.Subscribe());

        // Nor does a keyframe without sets bring the old configuration back.
        hub.Publish(BareKey(2 * S));
        Assert.Null(hub.Subscribe());

        hub.Publish(Key(3 * S));
        using LiveSubscription after = hub.Subscribe()!;
        Assert.Equal("avc1.64001F", after.Configuration.CodecString);
    }

    [Fact]
    public void A_keyframe_with_other_parameter_sets_ends_every_subscription_and_the_next_viewer_gets_the_new_ones()
    {
        LiveHub hub = Started();
        hub.Publish(Key(0));
        hub.Publish(Delta(F));
        using LiveSubscription before = hub.Subscribe()!;
        AccessUnit other = OtherKey(S);

        hub.Publish(other);

        Assert.Equal(LiveEnd.Restarted, before.End);
        Assert.Empty(Drain(before));
        using LiveSubscription after = hub.Subscribe()!;
        Assert.Equal([other], after.Backlog);
        Assert.Equal(320, after.Configuration.Width);
        Assert.Equal(1, hub.Breaks);
    }

    [Theory]
    [InlineData(2 * F)] // The same time again.
    [InlineData(F)] // Backward.
    [InlineData((2 * F) + (30 * S) + 1)] // More than thirty seconds on: longer than a sample may last.
    public void A_frame_whose_time_does_not_join_up_ends_every_subscription_and_empties_the_cache(long ticks)
    {
        LiveHub hub = Started();
        hub.Publish(Key(0));
        hub.Publish(Delta(F));
        hub.Publish(Delta(2 * F));
        using LiveSubscription before = hub.Subscribe()!;

        hub.Publish(Delta(ticks));

        Assert.Equal(LiveEnd.Restarted, before.End);
        Assert.Empty(Drain(before));
        Assert.Equal(0, hub.Viewers);
        Assert.Null(hub.Subscribe());
        Assert.Equal(1, hub.Breaks);

        // The next keyframe is where a viewer can start again.
        AccessUnit key = Key(ticks + F);
        hub.Publish(key);
        using LiveSubscription after = hub.Subscribe()!;
        Assert.Equal([key], after.Backlog);
    }

    [Fact]
    public void A_step_of_exactly_thirty_seconds_joins_up()
    {
        LiveHub hub = Started();
        hub.Publish(Key(0));
        using LiveSubscription subscription = hub.Subscribe()!;

        hub.Publish(Delta(30 * S));

        Assert.Equal(LiveEnd.None, subscription.End);
        Assert.Single(Drain(subscription));
    }

    [Fact]
    public void A_keyframe_whose_time_does_not_join_up_is_where_the_next_viewer_starts()
    {
        LiveHub hub = Started();
        hub.Publish(Key(S));
        hub.Publish(Delta(S + F));
        using LiveSubscription before = hub.Subscribe()!;
        AccessUnit earlier = Key(0);

        hub.Publish(earlier);

        Assert.Equal(LiveEnd.Restarted, before.End);
        using LiveSubscription after = hub.Subscribe()!;
        Assert.Equal([earlier], after.Backlog);
    }

    [Fact]
    public void No_more_viewers_are_let_in_than_the_hub_has_places_and_a_place_is_free_again_when_its_viewer_is_disposed()
    {
        int frame = Delta(0).Data.Length;
        LiveHub hub = Started(maxViewerBytes: 2L * frame, maxViewers: 2);
        hub.Publish(Key(0));
        LiveSubscription first = hub.Subscribe()!;
        using LiveSubscription second = hub.Subscribe()!;

        Assert.Null(hub.Subscribe());
        Assert.Equal(1, hub.ViewersRefused);

        // Cut off, the first no longer gets frames, but until its session lets go of it, it still holds some.
        for (int i = 1; i <= 3; i++)
        {
            hub.Publish(Delta(i * F));
            Drain(second);
        }

        Assert.Equal(LiveEnd.TooSlow, first.End);
        Assert.Equal(1, hub.Viewers);
        Assert.Null(hub.Subscribe());

        first.Dispose();
        using LiveSubscription third = hub.Subscribe()!;
        Assert.Equal(2, hub.Viewers);
    }

    [Fact]
    public void A_viewer_lets_go_of_its_backlog_once_it_has_sent_it()
    {
        LiveHub hub = Started();
        hub.Publish(Key(0));
        using LiveSubscription subscription = hub.Subscribe()!;

        subscription.ReleaseBacklog();

        Assert.Empty(subscription.Backlog);
    }

    [Fact]
    public void Whatever_it_is_given_publishing_does_not_throw()
    {
        LiveHub hub = Started();
        hub.Publish(new AccessUnit(At(0), true, ReadOnlyMemory<byte>.Empty));
        hub.Publish(new AccessUnit(At(F), true, new byte[] { 0, 0, 1 }));
        hub.Publish(new AccessUnit(At(2 * F), true, new byte[] { 0, 0, 1, 0x67 }));
        hub.Publish(new AccessUnit(At(3 * F), true, TestStreams.AnnexB([0x67, 0xFF], [0x68], [0x65])));
        hub.BeginSession(VideoCodec.H265);
        hub.Publish(new AccessUnit(At(4 * F), true, new byte[] { 0, 0, 1, 0x40 }));
        hub.Publish(new AccessUnit(At(5 * F), true, TestStreams.AnnexB([0x40, 0x01], [0x42, 0x01, 0xFF], [0x44, 0x01], [0x26, 0x01, 0xAB])));

        Assert.Null(hub.Subscribe());
        Assert.Equal(0, hub.Faults);
    }

    [Fact]
    public void Frames_before_the_first_session_are_ignored()
    {
        var hub = new LiveHub(1024 * 1024);

        hub.Publish(Key(0));

        Assert.Null(hub.Codec);
        Assert.Null(hub.Subscribe());
        Assert.Equal(0, hub.Cache.Bytes);
    }

    [Fact]
    public async Task Viewers_that_come_and_go_while_frames_are_published_get_frames_that_join_up()
    {
        LiveHub hub = Started();
        hub.Publish(Key(0));
        const int Joins = 200;
        const int MostFrames = 20_000_000;
        int joined = 0;
        using var done = new CancellationTokenSource();
        Task<int>[] viewers =
        [
            .. Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
            {
                int joins = 0;
                while (!done.IsCancellationRequested)
                {
                    using LiveSubscription? subscription = hub.Subscribe();
                    if (subscription is null)
                    {
                        continue;
                    }

                    joins++;
                    Interlocked.Increment(ref joined);
                    var seen = subscription.Backlog.Select(unit => unit.Time.Ticks).ToList();
                    Assert.True(subscription.Backlog[0].IsKeyframe);
                    seen.AddRange(Drain(subscription).Select(unit => unit.Time.Ticks));
                    Assert.All(seen.Zip(seen.Skip(1)), pair => Assert.Equal(F, pair.Second - pair.First));
                }

                return joins;
            })),
        ];

        // The publisher never waits for a viewer, so it is the frames that go on until enough viewers got in.
        AccessUnit delta = Delta(0);
        for (long i = 1; i <= MostFrames && Volatile.Read(ref joined) < Joins; i++)
        {
            hub.Publish(i % 25 == 0 ? Key(i * F) : delta with { Time = At(i * F) });
        }

        await done.CancelAsync();
        int[] each = await Task.WhenAll(viewers);

        Assert.True(each.Sum() >= Joins, $"{each.Sum()} viewers joined.");
        Assert.Equal(0, hub.Viewers);
        Assert.Equal(0, hub.Faults);
    }
}
