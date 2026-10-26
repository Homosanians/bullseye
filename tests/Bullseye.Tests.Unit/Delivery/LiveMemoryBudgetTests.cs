using System.Net.WebSockets;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Tests.Unit.Mp4;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Delivery;

/// <summary>The memory every live viewer of a process shares, across hubs; and what a session says of how it ended.</summary>
public class LiveMemoryBudgetTests
{
    private static LiveHub Started(LiveMemoryBudget budget)
    {
        var hub = new LiveHub(1024 * 1024, budget: budget);
        hub.BeginSession(VideoCodec.H264);
        hub.Publish(Key(0));
        return hub;
    }

    [Fact]
    public void A_feed_gives_way_before_a_viewer_that_holds_more_and_a_frame_for_a_feed_never_ends_a_viewer()
    {
        int frame = Delta(0).Data.Length;
        var budget = new LiveMemoryBudget(6L * frame);
        LiveHub gate = Started(budget);
        LiveHub yard = Started(budget);
        using LiveSubscription viewer = gate.Subscribe()!;
        for (int i = 1; i <= 4; i++)
        {
            gate.Publish(Delta(i * F));
        }

        // The yard's feed holds two frames, the gate's viewer four: the budget is spent.
        using LiveSubscription feed = yard.Subscribe(LiveSubscriptionKind.Feed)!;
        yard.Publish(Delta(F));
        yard.Publish(Delta(2 * F));
        Assert.Equal(6L * frame, budget.UsedBytes);

        // A frame for the viewer ends the feed, which holds less; what the feed held is given back at once.
        gate.Publish(Delta(5 * F));
        Assert.Equal(LiveEnd.TooSlow, feed.End);
        Assert.Equal(LiveEnd.None, viewer.End);
        Assert.Equal(5L * frame, budget.UsedBytes);

        // A second feed, past what is left, ends itself and not the viewer, though the viewer holds the most.
        using LiveSubscription second = yard.Subscribe(LiveSubscriptionKind.Feed)!;
        yard.Publish(Delta(3 * F));
        yard.Publish(Delta(4 * F));
        Assert.Equal(LiveEnd.TooSlow, second.End);
        Assert.Equal(LiveEnd.None, viewer.End);
        Assert.Equal(2, yard.FeedsCut);
        Assert.Equal(2, yard.FeedsCutForMemory);
        Assert.Equal(0, gate.SlowViewersEnded);
    }

    [Fact]
    public void A_cut_feed_lets_go_of_the_frames_it_had_not_read_and_keeps_what_its_writer_holds_charged_until_disposed()
    {
        int frame = Delta(0).Data.Length;
        var budget = new LiveMemoryBudget(1024L * frame);
        var hub = new LiveHub(1024 * 1024, maxViewerBytes: 10L * frame, budget: budget);
        hub.BeginSession(VideoCodec.H264);
        hub.Publish(Key(0));
        LiveSubscription feed = hub.Subscribe(LiveSubscriptionKind.Feed)!;

        // Its writer has read one frame and is stuck writing it; nine more wait in its channel; the eleventh is past its cap.
        hub.Publish(Delta(F));
        Assert.True(feed.Frames.TryRead(out AccessUnit? held));
        for (int i = 2; i <= 11; i++)
        {
            hub.Publish(Delta(i * F));
        }

        Assert.Equal(LiveEnd.TooSlow, feed.End);
        Assert.Equal(0, feed.Frames.Count);
        Assert.Equal(frame, budget.UsedBytes);

        feed.Taken(held);
        Assert.Equal(0, budget.UsedBytes);
        feed.Dispose();
        Assert.Equal(0, budget.UsedBytes);
    }

    [Fact]
    public void A_frame_is_charged_when_offered_and_given_back_when_taken()
    {
        int frame = Delta(0).Data.Length;
        var budget = new LiveMemoryBudget(100L * frame);
        LiveHub hub = Started(budget);
        using LiveSubscription viewer = hub.Subscribe()!;

        hub.Publish(Delta(F));
        hub.Publish(Delta(2 * F));
        Assert.Equal(2L * frame, budget.UsedBytes);

        Assert.True(viewer.Frames.TryRead(out AccessUnit? first));
        viewer.Taken(first);
        Assert.Equal(frame, budget.UsedBytes);
    }

    [Fact]
    public void When_the_budget_is_spent_the_viewer_that_holds_the_most_is_ended_on_its_own_camera_and_one_that_keeps_up_goes_on()
    {
        int frame = Delta(0).Data.Length;
        var budget = new LiveMemoryBudget(5L * frame);
        LiveHub gate = Started(budget);
        LiveHub yard = Started(budget);
        using LiveSubscription stalled = gate.Subscribe()!;
        LiveSubscription keepsUp = yard.Subscribe()!;
        for (int i = 1; i <= 5; i++)
        {
            gate.Publish(Delta(i * F));
        }

        Assert.Equal(5L * frame, budget.UsedBytes);

        // The budget is spent by the stalled viewer of the gate; the yard's viewer, which takes every frame, is offered the next.
        for (int i = 1; i <= 3; i++)
        {
            yard.Publish(Delta(i * F));
            Assert.True(keepsUp.Frames.TryRead(out AccessUnit? taken));
            keepsUp.Taken(taken);
        }

        Assert.Equal(LiveEnd.None, keepsUp.End);
        Assert.Equal(LiveEnd.TooSlow, stalled.End);
        Assert.Equal((1L, 1L), (budget.Refusals, budget.ViewersEnded));

        // The gate's hub learns of it at its next frame, and counts it as its own.
        gate.Publish(Delta(6 * F));
        Assert.Equal((1L, 1L), (gate.SlowViewersEnded, gate.ViewersEndedForMemory));
        Assert.Equal((0L, 0L), (yard.SlowViewersEnded, yard.ViewersEndedForMemory));
        stalled.Dispose();
        keepsUp.Dispose();
        Assert.Equal(0, budget.UsedBytes);
    }

    [Fact]
    public void Viewers_are_ended_the_largest_first_until_the_frame_fits_and_the_budget_is_never_passed()
    {
        int frame = Delta(0).Data.Length;
        var budget = new LiveMemoryBudget(4L * frame);
        LiveHub gate = Started(budget);
        LiveHub yard = Started(budget);
        LiveHub porch = Started(budget);
        using LiveSubscription atGate = gate.Subscribe()!;
        using LiveSubscription atYard = yard.Subscribe()!;
        using LiveSubscription atPorch = porch.Subscribe()!;
        gate.Publish(Delta(F));
        gate.Publish(Delta(2 * F));
        yard.Publish(Delta(F));
        yard.Publish(Delta(2 * F));

        // A frame three times the others' size: ending one of the two viewers that hold half each does not make room for it.
        porch.Publish(Delta(F) with { Data = (byte[])[.. Delta(F).Data.Span, .. new byte[2 * frame]] });

        Assert.Equal((LiveEnd.TooSlow, LiveEnd.TooSlow, LiveEnd.None), (atGate.End, atYard.End, atPorch.End));
        Assert.Equal(3L * frame, budget.UsedBytes);
        Assert.Equal((1L, 2L), (budget.Refusals, budget.ViewersEnded));
    }

    [Fact]
    public void When_the_viewer_offered_the_frame_holds_the_most_it_is_the_one_ended()
    {
        int frame = Delta(0).Data.Length;
        var budget = new LiveMemoryBudget(5L * frame);
        LiveHub gate = Started(budget);
        LiveHub yard = Started(budget);
        using LiveSubscription atGate = gate.Subscribe()!;
        using LiveSubscription atYard = yard.Subscribe()!;
        gate.Publish(Delta(F));
        gate.Publish(Delta(2 * F));
        for (int i = 1; i <= 4; i++)
        {
            yard.Publish(Delta(i * F));
        }

        Assert.Equal(LiveEnd.None, atGate.End);
        Assert.Equal(LiveEnd.TooSlow, atYard.End);
        Assert.Equal((1L, 1L), (yard.SlowViewersEnded, yard.ViewersEndedForMemory));
        Assert.Equal(5L * frame, budget.UsedBytes);
    }

    [Fact]
    public void A_viewer_that_is_disposed_gives_back_everything_it_held_once()
    {
        int frame = Delta(0).Data.Length;
        var budget = new LiveMemoryBudget(100L * frame);
        LiveHub hub = Started(budget);
        LiveSubscription viewer = hub.Subscribe()!;
        for (int i = 1; i <= 4; i++)
        {
            hub.Publish(Delta(i * F));
        }

        Assert.True(viewer.Frames.TryRead(out AccessUnit? first));
        viewer.Dispose();
        viewer.Dispose();

        // A frame read before the dispose and taken after it is not given back a second time.
        viewer.Taken(first);
        Assert.Equal(0, budget.UsedBytes);
    }

    [Fact]
    public void A_viewer_ended_at_its_own_cap_holds_nothing_of_the_frame_it_was_ended_at()
    {
        int frame = Delta(0).Data.Length;
        var budget = new LiveMemoryBudget(100L * frame);
        var hub = new LiveHub(1024 * 1024, maxViewerBytes: 2L * frame, budget: budget);
        hub.BeginSession(VideoCodec.H264);
        hub.Publish(Key(0));
        using LiveSubscription viewer = hub.Subscribe()!;

        for (int i = 1; i <= 3; i++)
        {
            hub.Publish(Delta(i * F));
        }

        Assert.Equal(LiveEnd.TooSlow, viewer.End);
        Assert.Equal(0, hub.ViewersEndedForMemory);
        Assert.Equal(2L * frame, budget.UsedBytes);
        viewer.Dispose();
        Assert.Equal(0, budget.UsedBytes);
    }

    [Fact]
    public async Task What_a_session_ends_with_is_told_to_its_host()
    {
        var hub = new LiveHub(1024 * 1024);
        hub.BeginSession(VideoCodec.H264);
        hub.Publish(Key(0));
        hub.Publish(Delta(F));
        await using LiveViewer viewer = await LiveViewer.ConnectAsync();
        Task<LiveSessionOutcome> session = LiveSession.RunAsync(viewer.Server, hub.Subscribe()!, CancellationToken.None).WaitAsync(LiveViewer.Patience);
        await viewer.UntilAsync(3);

        // Nothing but a parameter set: the writer refuses it, and the session says why it closed with 4001.
        hub.Publish(new AccessUnit(At(2 * F), false, TestStreams.AnnexB(TestStreams.Pps264)));
        hub.Publish(Delta(3 * F));

        Assert.Equal((WebSocketCloseStatus)LiveSession.CloseRestarted, await viewer.ClosedAsync());
        LiveSessionOutcome outcome = await session;
        Assert.Equal(LiveSession.CloseRestarted, outcome.CloseCode);
        Assert.NotNull(outcome.Fault);
        Assert.False(outcome.ViewerGone);
    }

    [Fact]
    public async Task A_session_whose_viewer_left_says_so()
    {
        var hub = new LiveHub(1024 * 1024);
        hub.BeginSession(VideoCodec.H264);
        hub.Publish(Key(0));
        await using LiveViewer viewer = await LiveViewer.ConnectAsync(reading: false);
        Task<LiveSessionOutcome> session = LiveSession.RunAsync(viewer.Server, hub.Subscribe()!, CancellationToken.None).WaitAsync(LiveViewer.Patience);

        await viewer.Client.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None).WaitAsync(LiveViewer.Patience);

        LiveSessionOutcome outcome = await session;
        Assert.Null(outcome.Fault);
        Assert.True(outcome.ViewerGone);
    }

    [Fact]
    public void A_mark_posted_after_the_holders_last_look_and_before_it_lets_go_is_applied_by_its_look_after_letting_go()
    {
        var hub = new LiveHub(1024 * 1024);
        hub.BeginSession(VideoCodec.H264);
        hub.Publish(Key(0));
        using LiveSubscription viewer = hub.Subscribe()!;
        bool posted = false;
        hub.BeforeRelease = () =>
        {
            if (posted)
            {
                return;
            }

            posted = true;

            // The receive thread, elsewhere: its try of the lock fails, for this thread holds it, so it only queues.
            Task.Run(hub.EndSession).Wait();
            Assert.Equal(LiveEnd.None, viewer.End);
        };

        // A reader takes the lock and lets go of it.
        _ = hub.Codec;
        _ = hub.Viewers;

        Assert.True(posted);
        Assert.Equal(LiveEnd.Restarted, viewer.End);
    }
}
