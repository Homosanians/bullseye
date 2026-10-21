using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Tests.Unit.Media;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Delivery;

/// <summary>
/// A viewer for whom the camera was asked for a keyframe (Task 49): it starts at the new keyframe
/// when that comes within the wait, and from the cached group as before when it does not.
/// </summary>
public class LiveStartTests
{
    private static LiveHub Started(params AccessUnit[] units)
    {
        var hub = new LiveHub(4 * 1024 * 1024);
        hub.BeginSession(VideoCodec.H264);
        foreach (AccessUnit unit in units)
        {
            hub.Publish(unit);
        }

        return hub;
    }

    /// <summary>A keyframe and then a frame every F up to <paramref name="ticks"/>.</summary>
    private static AccessUnit[] Group(long ticks) =>
        [Key(0), .. Enumerable.Range(1, (int)(ticks / F)).Select(i => Delta(i * F))];

    private static string Text(LiveViewer viewer) => viewer.Messages[0].Text;

    [Fact]
    public async Task A_viewer_whose_camera_was_asked_for_a_keyframe_starts_at_it_when_it_comes_in_time()
    {
        // Four seconds cached: worth waiting for.
        LiveHub hub = Started(Group(4 * S));
        var time = new ManualTimeProvider(StartUtc);
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        LiveSubscription subscription = hub.Subscribe()!;
        Task session = LiveSession.RunAsync(viewer.Server, subscription, CancellationToken.None, start: new LiveStart(time) { KeyframeAsked = true });
        await time.NextDelayAsync();

        hub.Publish(Delta((4 * S) + F));
        hub.Publish(Key((4 * S) + (2 * F)));
        hub.Publish(Delta((4 * S) + (3 * F)));
        hub.Publish(Delta((4 * S) + (4 * F)));

        // The description, the init segment, the new keyframe and the frame after it.
        await viewer.UntilAsync(4);
        hub.Close();
        await viewer.ClosedAsync();
        await session.WaitAsync(LiveViewer.Patience);

        // The stream starts at the new keyframe: nothing before it to decode, and nothing to skip.
        Assert.Equal(
            LiveFragmenterTests.Description((4 * S) + (2 * F), backlogTicks: 0).TrimEnd('}') + ",\"keyframe\":\"fresh\"}",
            Text(viewer));
        Assert.Equal([Fragment(0, F, 1), Fragment(F, F, 1)], viewer.Scan().Fragments);
    }

    [Fact]
    public async Task A_viewer_whose_keyframe_does_not_come_in_time_starts_at_the_cached_one_with_the_frames_that_came_meanwhile()
    {
        LiveHub hub = Started(Group(4 * S));
        var time = new ManualTimeProvider(StartUtc);
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        LiveSubscription subscription = hub.Subscribe()!;

        // Two frames come after the cached group, before the session starts: it reads them as it
        // begins to wait, before it lets go of its thread.
        hub.Publish(Delta((4 * S) + F));
        hub.Publish(Delta((4 * S) + (2 * F)));
        Task session = LiveSession.RunAsync(viewer.Server, subscription, CancellationToken.None, start: new LiveStart(time) { KeyframeAsked = true });
        Assert.Equal(LiveStart.DefaultWait, await time.NextDelayAsync());

        time.Advance(LiveStart.DefaultWait);

        // 101 cached frames and the two that came: all but the newest are sent.
        await viewer.UntilAsync(2 + 102);
        hub.Close();
        await viewer.ClosedAsync();
        await session.WaitAsync(LiveViewer.Patience);

        // backlogMs reaches the newest frame sent at once, the ones that came during the wait included.
        Assert.Equal(LiveFragmenterTests.Description(0, backlogTicks: (4 * S) + (2 * F)).TrimEnd('}') + ",\"keyframe\":\"missed\"}", Text(viewer));
        Assert.Equal(102, viewer.Scan().Fragments.Count);
    }

    [Fact]
    public async Task A_short_cached_group_is_sent_at_once_even_when_a_keyframe_was_asked_for()
    {
        // Two seconds cached, as a camera with a short group of pictures has: decoded about as fast as a keyframe would come.
        LiveHub hub = Started(Group(2 * S));
        var time = new ManualTimeProvider(StartUtc);
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        LiveSubscription subscription = hub.Subscribe()!;
        Task session = LiveSession.RunAsync(viewer.Server, subscription, CancellationToken.None, start: new LiveStart(time) { KeyframeAsked = true });

        await viewer.UntilAsync(2 + 50);
        hub.Close();
        await viewer.ClosedAsync();
        await session.WaitAsync(LiveViewer.Patience);

        Assert.Equal(LiveFragmenterTests.Description(0, backlogTicks: 2 * S), Text(viewer));
    }

    [Fact]
    public async Task A_viewer_that_leaves_while_waiting_for_its_keyframe_ends_the_session_and_gives_its_place_back()
    {
        LiveHub hub = Started(Group(4 * S));
        var time = new ManualTimeProvider(StartUtc);
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        LiveSubscription subscription = hub.Subscribe()!;
        Task<LiveSessionOutcome> session = LiveSession.RunAsync(viewer.Server, subscription, CancellationToken.None, start: new LiveStart(time) { KeyframeAsked = true });
        await time.NextDelayAsync();
        hub.Publish(Delta((4 * S) + F));

        await viewer.Client.CloseOutputAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        LiveSessionOutcome outcome = await session.WaitAsync(LiveViewer.Patience);

        Assert.True(outcome.ViewerGone);
        Assert.Equal(0, hub.Viewers);
        Assert.Empty(viewer.Messages);
    }

    [Fact]
    public async Task A_restart_while_waiting_closes_the_viewer_with_4001_and_sends_nothing()
    {
        LiveHub hub = Started(Group(4 * S));
        var time = new ManualTimeProvider(StartUtc);
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        LiveSubscription subscription = hub.Subscribe()!;
        Task session = LiveSession.RunAsync(viewer.Server, subscription, CancellationToken.None, start: new LiveStart(time) { KeyframeAsked = true });
        await time.NextDelayAsync();

        hub.BeginSession(VideoCodec.H264);

        Assert.Equal((System.Net.WebSockets.WebSocketCloseStatus)LiveSession.CloseRestarted, await viewer.ClosedAsync());
        await session.WaitAsync(LiveViewer.Patience);
        Assert.Empty(viewer.Messages);
    }
}
