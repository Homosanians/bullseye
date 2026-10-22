using System.Net.WebSockets;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using Bullseye.Tests.Unit.Mp4;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Delivery;

/// <summary>
/// A live session against a real WebSocket: what the viewer's end receives, and the status the
/// server closes with, which is how the viewer learns what to do next.
/// </summary>
public class LiveSessionTests
{
    private static LiveHub Started(params AccessUnit[] units)
    {
        var hub = new LiveHub(1024 * 1024);
        hub.BeginSession(VideoCodec.H264);
        foreach (AccessUnit unit in units)
        {
            hub.Publish(unit);
        }

        return hub;
    }

    private static Task<LiveSessionOutcome> Run(LiveViewer viewer, LiveSubscription subscription, TimeSpan? sendTimeout = null, CancellationToken cancellation = default) =>
        LiveSession.RunAsync(viewer.Server, subscription, cancellation, sendTimeout).WaitAsync(LiveViewer.Patience, CancellationToken.None);

    [Fact]
    public async Task A_viewer_gets_the_description_the_init_segment_and_then_one_fragment_per_frame_on_a_timeline_from_zero()
    {
        LiveHub hub = Started(Key(1000 * S), Delta((1000 * S) + F), Delta((1000 * S) + (2 * F)));
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        Task session = Run(viewer, hub.Subscribe()!);
        foreach (AccessUnit unit in (AccessUnit[])[Delta((1000 * S) + (3 * F)), Key(1001 * S), Delta((1001 * S) + F)])
        {
            hub.Publish(unit);
        }

        // Six frames: the description, the init segment, and a fragment for each frame but the newest.
        await viewer.UntilAsync(7);
        hub.Close();

        Assert.Equal(WebSocketCloseStatus.EndpointUnavailable, await viewer.ClosedAsync());
        await session;
        IReadOnlyList<ReceivedMessage> messages = viewer.Messages;
        Assert.Equal(7, messages.Count);
        Assert.True(messages[0].IsText);
        // The backlog was the keyframe and the two frames after it: it reaches two frames on.
        Assert.Equal(LiveFragmenterTests.Description(1000 * S, backlogTicks: 2 * F), messages[0].Text);
        Assert.Equal(["ftyp", "moov"], Mp4Box.Parse(messages[1].Payload).Select(box => box.Type));
        Assert.All(viewer.Fragments, fragment => Assert.Equal(["moof", "mdat"], Mp4Box.Parse(fragment.Payload).Select(box => box.Type)));
        Assert.Equal(
            [Fragment(0, F, 1), Fragment(F, F, 1), Fragment(2 * F, F, 1), Fragment(3 * F, S - (3 * F), 1), Fragment(S, F, 1)],
            viewer.Scan().Fragments);
        Assert.Equal(0, hub.Viewers);
    }

    [Fact]
    public async Task A_viewer_of_a_camera_that_sends_no_frame_is_told_the_connection_is_alive_and_gets_its_frames_all_the_same()
    {
        LiveHub hub = Started(Key(0), Delta(F));
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        Task<LiveSessionOutcome> session = LiveSession.RunAsync(viewer.Server, hub.Subscribe()!, CancellationToken.None, aliveInterval: TimeSpan.FromMilliseconds(40))
            .WaitAsync(LiveViewer.Patience, CancellationToken.None);

        // The description, the init segment, the first fragment, then silence from the camera.
        await viewer.UntilAsync(5);
        hub.Publish(Delta(2 * F));
        await viewer.UntilAsync(7);
        hub.Close();
        await viewer.ClosedAsync();
        await session;

        IReadOnlyList<ReceivedMessage> texts = [.. viewer.Messages.Skip(1).Where(message => message.IsText)];
        Assert.True(texts.Count >= 2);
        Assert.All(texts, message => Assert.Equal("{\"type\":\"alive\"}", message.Text));
        // Nothing of the picture was touched: a fragment per frame but the newest, as without it.
        Assert.Equal([Fragment(0, F, 1), Fragment(F, F, 1)], viewer.Scan().Fragments);
    }

    [Fact]
    public async Task A_viewer_is_told_when_the_cameras_clock_is_learnt_or_moves_and_not_otherwise()
    {
        LiveHub hub = Started(Key(0), Delta(F));
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        Task session = Run(viewer, hub.Subscribe()!);
        await viewer.UntilAsync(3);

        hub.CameraClock(At(F), StartUtc.AddMilliseconds(40 + 250));
        hub.Publish(Delta(2 * F));
        await viewer.UntilAsync(5);
        hub.CameraClock(At(2 * F), StartUtc.AddMilliseconds(80 + 250.4));
        hub.Publish(Delta(3 * F));
        await viewer.UntilAsync(6);
        hub.CameraClock(At(3 * F), StartUtc.AddMilliseconds(120 + 252));
        hub.Publish(Delta(4 * F));
        await viewer.UntilAsync(8);
        hub.Close();
        await viewer.ClosedAsync();
        await session;

        // The description, the init segment, a fragment; then the clock in front of the next
        // fragment, nothing for a move of less than a millisecond, and the next move.
        IReadOnlyList<ReceivedMessage> messages = viewer.Messages;
        Assert.Equal([true, false, false, true, false, false, true, false], messages.Select(message => message.IsText));
        Assert.Equal("{\"type\":\"clock\",\"cameraOffsetMs\":250}", messages[3].Text);
        Assert.Equal("{\"type\":\"clock\",\"cameraOffsetMs\":252}", messages[6].Text);
    }

    [Fact]
    public async Task A_new_ingest_session_closes_the_viewer_with_4001()
    {
        LiveHub hub = Started(Key(0), Delta(F));
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        Task session = Run(viewer, hub.Subscribe()!);
        await viewer.UntilAsync(3);

        hub.BeginSession(VideoCodec.H264);

        Assert.Equal((WebSocketCloseStatus)LiveSession.CloseRestarted, await viewer.ClosedAsync());
        await session;
    }

    [Theory]
    [InlineData(F)] // The same time again.
    [InlineData(0)] // Backward.
    [InlineData(F + (30 * S) + 1)] // More than thirty seconds on.
    public async Task A_frame_whose_time_does_not_join_up_closes_the_viewer_with_4001(long ticks)
    {
        LiveHub hub = Started(Key(0), Delta(F));
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        Task session = Run(viewer, hub.Subscribe()!);
        await viewer.UntilAsync(3);

        hub.Publish(Delta(ticks));

        Assert.Equal((WebSocketCloseStatus)LiveSession.CloseRestarted, await viewer.ClosedAsync());
        await session;

        // The frame before the break was never given a length, so it was never sent.
        Assert.Equal([Fragment(0, F, 1)], viewer.Scan().Fragments);
    }

    [Fact]
    public async Task A_picture_parameter_set_first_seen_in_front_of_another_frame_than_a_keyframe_closes_the_viewer_with_4001()
    {
        LiveHub hub = Started(Key(0), Delta(F));
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        Task session = Run(viewer, hub.Subscribe()!);

        hub.Publish(new AccessUnit(At(2 * F), false, TestStreams.AnnexB(TestStreams.OtherPps264, TestStreams.Slice264(idr: false))));
        hub.Publish(Delta(3 * F));

        Assert.Equal((WebSocketCloseStatus)LiveSession.CloseRestarted, await viewer.ClosedAsync());
        await session;
        Assert.Equal([Fragment(0, F, 1), Fragment(F, F, 1)], viewer.Scan().Fragments);
        Assert.Equal(0, hub.Viewers);
    }

    [Fact]
    public async Task A_frame_the_writer_cannot_write_closes_the_viewer_with_4001()
    {
        LiveHub hub = Started(Key(0), Delta(F));
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        Task session = Run(viewer, hub.Subscribe()!);

        // Nothing but a parameter set: there is no sample to write.
        hub.Publish(new AccessUnit(At(2 * F), false, TestStreams.AnnexB(TestStreams.Pps264)));
        hub.Publish(Delta(3 * F));

        Assert.Equal((WebSocketCloseStatus)LiveSession.CloseRestarted, await viewer.ClosedAsync());
        await session;
    }

    [Fact]
    public async Task A_viewer_that_was_cut_off_for_being_slow_is_closed_with_4002_and_sent_nothing_more()
    {
        int frame = Delta(0).Data.Length;
        var hub = new LiveHub(1024 * 1024, maxViewerBytes: 4L * frame);
        hub.BeginSession(VideoCodec.H264);
        hub.Publish(Key(0));
        LiveSubscription subscription = hub.Subscribe()!;
        for (int i = 1; i <= 10; i++)
        {
            hub.Publish(Delta(i * F));
        }

        Assert.Equal(LiveEnd.TooSlow, subscription.End);
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();

        await Run(viewer, subscription);

        Assert.Equal((WebSocketCloseStatus)LiveSession.CloseTooSlow, await viewer.ClosedAsync());
        Assert.Empty(viewer.Messages);
    }

    [Fact]
    public async Task A_viewer_that_stops_reading_while_frames_keep_coming_is_closed_with_4002_when_it_reads_again()
    {
        // Frames large enough, and buffers small enough, that the connection fills and the session's send waits.
        const int Size = 64 * 1024;
        var hub = new LiveHub(64L * Size, maxViewerBytes: 4L * Size);
        hub.BeginSession(VideoCodec.H264);
        hub.Publish(new AccessUnit(At(0), true, TestStreams.Keyframe264(Size)));
        await using LiveViewer viewer = await LiveViewer.ConnectAsync(reading: false, bufferBytes: 8 * 1024);
        LiveSubscription subscription = hub.Subscribe()!;
        Task session = Run(viewer, subscription);

        for (int i = 1; i <= 40; i++)
        {
            hub.Publish(new AccessUnit(At(i * F), false, TestStreams.Delta264(Size)));
        }

        Assert.Equal(LiveEnd.TooSlow, subscription.End);
        Assert.Equal(0, hub.Viewers);
        viewer.StartReading();

        Assert.Equal((WebSocketCloseStatus)LiveSession.CloseTooSlow, await viewer.ClosedAsync());
        await session;

        // What it was sent joins up, and stops well short of the forty frames.
        IReadOnlyList<Fragment> fragments = viewer.Scan().Fragments;
        Assert.InRange(fragments.Count, 0, 39);
        Assert.All(fragments.Select((fragment, index) => (fragment, index)), pair => Assert.Equal(Fragment(pair.index * F, F, 1), pair.fragment));
    }

    [Fact]
    public async Task A_viewer_that_never_reads_again_is_given_up_on_after_the_send_timeout()
    {
        const int Size = 64 * 1024;
        var hub = new LiveHub(64L * Size, maxViewerBytes: 64L * Size);
        hub.BeginSession(VideoCodec.H264);
        hub.Publish(new AccessUnit(At(0), true, TestStreams.Keyframe264(Size)));
        for (int i = 1; i <= 12; i++)
        {
            hub.Publish(new AccessUnit(At(i * F), false, TestStreams.Delta264(Size)));
        }

        await using LiveViewer viewer = await LiveViewer.ConnectAsync(reading: false, bufferBytes: 8 * 1024);

        await Run(viewer, hub.Subscribe()!, sendTimeout: TimeSpan.FromMilliseconds(300));

        Assert.Equal(WebSocketState.Aborted, viewer.Server.State);
        Assert.Equal(0, hub.Viewers);
    }

    [Fact]
    public async Task A_viewer_that_closes_ends_its_session_and_frees_its_place()
    {
        LiveHub hub = Started(Key(0), Delta(F));
        await using LiveViewer viewer = await LiveViewer.ConnectAsync(reading: false);
        Task session = Run(viewer, hub.Subscribe()!);
        Assert.Equal(1, hub.Viewers);

        await viewer.Client.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None).WaitAsync(LiveViewer.Patience);
        await session;

        Assert.Equal(WebSocketCloseStatus.NormalClosure, viewer.Client.CloseStatus);
        Assert.Equal(WebSocketState.Closed, viewer.Server.State);
        Assert.Equal(0, hub.Viewers);
    }

    [Fact]
    public async Task A_viewer_whose_connection_breaks_ends_its_session_without_an_error()
    {
        LiveHub hub = Started(Key(0), Delta(F));
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        Task session = Run(viewer, hub.Subscribe()!);
        await viewer.UntilAsync(3);

        viewer.Client.Abort();
        hub.Publish(Delta(2 * F));
        hub.Publish(Delta(3 * F));
        await session;

        Assert.Equal(0, hub.Viewers);
    }

    [Fact]
    public async Task What_happens_to_one_viewer_does_not_reach_another_or_the_stream()
    {
        LiveHub hub = Started(Key(0), Delta(F));
        await using LiveViewer broken = await LiveViewer.ConnectAsync();
        await using LiveViewer watching = await LiveViewer.ConnectAsync();
        Task brokenSession = Run(broken, hub.Subscribe()!);
        Task watchingSession = Run(watching, hub.Subscribe()!);
        await broken.UntilAsync(3);
        await watching.UntilAsync(3);

        // One viewer's connection breaks while frames keep coming.
        broken.Client.Abort();
        for (int i = 2; i <= 60; i++)
        {
            hub.Publish(Delta(i * F));
        }

        await brokenSession;

        // The other has every frame but the newest, in one piece, and is still being served.
        await watching.UntilAsync(2 + 60);
        Assert.Equal(Enumerable.Range(0, 60).Select(i => Fragment(i * F, F, 1)), watching.Scan().Fragments);
        Assert.Equal(1, hub.Viewers);

        // A frame a viewer's writer refuses ends that viewer's session, in the session.
        hub.Publish(new AccessUnit(At(61 * F), false, TestStreams.AnnexB(TestStreams.Pps264)));
        hub.Publish(Delta(62 * F));
        Assert.Equal((WebSocketCloseStatus)LiveSession.CloseRestarted, await watching.ClosedAsync());
        await watchingSession;

        // The stream took no harm: frames go on into the cache, and a new viewer starts at the next keyframe.
        Assert.Equal(0, hub.Viewers);
        Assert.Equal(0, hub.Faults);
        AccessUnit key = Key(63 * F);
        hub.Publish(key);
        using LiveSubscription next = hub.Subscribe()!;
        Assert.Equal([key], next.Backlog);
    }

    [Fact]
    public async Task A_session_given_a_connection_that_is_already_gone_ends_without_an_error()
    {
        LiveHub hub = Started(Key(0), Delta(F));
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        viewer.Server.Abort();

        await Run(viewer, hub.Subscribe()!);

        Assert.Equal(0, hub.Viewers);
    }

    [Fact]
    public async Task When_the_host_stops_the_viewer_is_closed_with_1001()
    {
        LiveHub hub = Started(Key(0), Delta(F));
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        using var stopping = new CancellationTokenSource();
        Task session = Run(viewer, hub.Subscribe()!, cancellation: stopping.Token);
        await viewer.UntilAsync(3);

        await stopping.CancelAsync();

        Assert.Equal(WebSocketCloseStatus.EndpointUnavailable, await viewer.ClosedAsync());
        await session;
        Assert.Equal(0, hub.Viewers);
    }

    [Fact]
    public async Task A_viewer_that_joins_at_a_keyframe_without_parameter_sets_is_described_by_the_sessions_configuration()
    {
        LiveHub hub = Started(Key(0), Delta(F), BareKey(S), Delta(S + F), Delta(S + (2 * F)));
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        Task session = Run(viewer, hub.Subscribe()!);

        await viewer.UntilAsync(4);
        hub.Close();
        await viewer.ClosedAsync();
        await session;

        Assert.Equal(LiveFragmenterTests.Description(S, backlogTicks: 2 * F), viewer.Messages[0].Text);
        Assert.Equal([Fragment(0, F, 1), Fragment(F, F, 1)], viewer.Scan().Fragments);
    }

    [Fact]
    public async Task The_viewer_may_send_what_it_likes_and_nothing_happens()
    {
        LiveHub hub = Started(Key(0), Delta(F));
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        Task session = Run(viewer, hub.Subscribe()!);

        await viewer.Client.SendAsync(new byte[1000].AsMemory(), WebSocketMessageType.Binary, endOfMessage: true, CancellationToken.None);
        hub.Publish(Delta(2 * F));
        await viewer.UntilAsync(4);
        hub.Close();

        Assert.Equal(WebSocketCloseStatus.EndpointUnavailable, await viewer.ClosedAsync());
        await session;
    }
}
