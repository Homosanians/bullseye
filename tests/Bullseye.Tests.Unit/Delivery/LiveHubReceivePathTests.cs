using System.Buffers;
using System.Reflection;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Tests.Unit.Mp4;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Delivery;

/// <summary>
/// The receive thread never waits for the hub: not for a thread that holds its lock, however
/// long, not for viewers that join and leave, and not for anything that goes wrong inside it.
/// </summary>
public class LiveHubReceivePathTests
{
    private const int TestTimeout = 120_000;

    // Far longer than a publish takes, far shorter than the test's timeout: a publish that waits
    // for the lock is still waiting when this has passed.
    private static readonly TimeSpan Prompt = TimeSpan.FromSeconds(5);

    private static LiveHub Started(long maxViewerBytes = LiveHub.DefaultMaxViewerBytes)
    {
        var hub = new LiveHub(1024 * 1024, maxViewerBytes);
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

    /// <summary>
    /// Runs <paramref name="receive"/> as the receive thread would while another thread holds the
    /// hub's lock, and has it done before the lock is let go of, or fails.
    /// </summary>
    private static async Task WhileTheLockIsHeld(LiveHub hub, Action receive, Action? whileStillHeld = null)
    {
        using var holding = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var holder = new Thread(() =>
        {
            hub.Enter();
            holding.Set();
            release.Wait();
            hub.Exit();
        });
        holder.Start();
        try
        {
            Assert.True(holding.Wait(Prompt));
            Task received = Task.Run(receive);
            Assert.True(await Task.WhenAny(received, Task.Delay(Prompt)) == received, "The receive thread waited for the hub's lock.");
            await received;
            whileStillHeld?.Invoke();
        }
        finally
        {
            release.Set();
            holder.Join();
        }
    }

    [Fact(Timeout = TestTimeout)]
    public async Task Publishing_does_not_wait_for_a_thread_that_holds_the_lock_and_the_frames_arrive_in_order_when_it_lets_go()
    {
        LiveHub hub = Started();
        hub.Publish(Key(0));
        using LiveSubscription subscription = hub.Subscribe()!;
        AccessUnit[] frames = [.. Enumerable.Range(1, 10).Select(i => Delta(i * F))];

        await WhileTheLockIsHeld(
            hub,
            () =>
            {
                foreach (AccessUnit frame in frames)
                {
                    hub.Publish(frame);
                }
            },
            () => Assert.Empty(Drain(subscription)));

        // Whoever held the lock handed the frames on before letting go of it.
        Assert.Equal(frames, Drain(subscription));
        Assert.Equal(LiveEnd.None, subscription.End);
        Assert.Equal(0, hub.PendingOverflows);
    }

    [Fact(Timeout = TestTimeout)]
    public async Task A_session_that_begins_or_ends_does_not_wait_for_the_lock_either_and_takes_its_place_among_the_frames()
    {
        LiveHub hub = Started();
        hub.Publish(Key(0));
        using LiveSubscription before = hub.Subscribe()!;
        AccessUnit key = Key(S, VideoCodec.H265);

        await WhileTheLockIsHeld(hub, () =>
        {
            hub.Publish(Delta(F));
            hub.EndSession();
            hub.BeginSession(VideoCodec.H265);
            hub.Publish(key);
        });

        Assert.Equal(LiveEnd.Restarted, before.End);
        Assert.Single(Drain(before));
        Assert.Equal(VideoCodec.H265, hub.Codec);
        using LiveSubscription after = hub.Subscribe()!;
        Assert.Equal([key], after.Backlog);
        Assert.Equal(VideoCodec.H265, after.Codec);
    }

    [Fact(Timeout = TestTimeout)]
    public async Task When_more_frames_wait_for_the_lock_than_there_is_room_for_the_viewers_are_ended_and_nothing_grows()
    {
        LiveHub hub = Started();
        hub.Publish(Key(0));
        using LiveSubscription subscription = hub.Subscribe()!;
        const int Published = LiveHub.MaxPendingFrames + 50;

        await WhileTheLockIsHeld(hub, () =>
        {
            for (int i = 1; i <= Published; i++)
            {
                hub.Publish(Delta(i * F));
            }
        });

        // The frames there was room for arrived, in order; then the break, as for any discontinuity.
        Assert.Equal(LiveEnd.Restarted, subscription.End);
        Assert.Equal(Enumerable.Range(1, LiveHub.MaxPendingFrames).Select(i => At(i * F)), Drain(subscription).Select(unit => unit.Time));
        Assert.Equal(1, hub.PendingOverflows);
        Assert.Equal(0, hub.Viewers);

        // Nothing to start from on the far side of the frames that were dropped, until a keyframe.
        hub.Publish(Delta((Published + 1) * F));
        Assert.Null(hub.Subscribe());
        AccessUnit key = Key((Published + 2) * F);
        hub.Publish(key);
        using LiveSubscription after = hub.Subscribe()!;
        Assert.Equal([key], after.Backlog);
        Assert.Equal(1, hub.PendingOverflows);
    }

    [Fact(Timeout = TestTimeout)]
    public async Task The_frames_that_wait_for_the_lock_are_bounded_in_bytes_too()
    {
        int frame = Delta(0).Data.Length;
        LiveHub hub = Started(maxViewerBytes: 4L * frame);
        hub.Publish(Key(0));
        using LiveSubscription subscription = hub.Subscribe()!;

        await WhileTheLockIsHeld(hub, () =>
        {
            for (int i = 1; i <= 10; i++)
            {
                hub.Publish(Delta(i * F));
            }
        });

        Assert.Equal(LiveEnd.Restarted, subscription.End);
        Assert.Equal(4, Drain(subscription).Count);
        Assert.Equal(1, hub.PendingOverflows);
    }

    [Fact(Timeout = TestTimeout)]
    public async Task What_fails_inside_the_hub_does_not_reach_the_receive_thread()
    {
        LiveHub hub = Started();
        hub.Publish(Key(0));
        using LiveSubscription subscription = hub.Subscribe()!;

        // A hub broken from outside, since nothing a frame holds breaks it: without its cache, fanning a frame out fails.
        FieldInfo cache = typeof(LiveHub).GetField("_cache", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object whole = cache.GetValue(hub)!;
        cache.SetValue(hub, null);
        await Task.Run(() => hub.Publish(Delta(F)));
        cache.SetValue(hub, whole);

        Assert.Equal(1, hub.Faults);

        // And the stream goes on.
        AccessUnit next = Delta(2 * F);
        hub.Publish(next);
        Assert.Equal([next], Drain(subscription));
    }

    [Fact(Timeout = TestTimeout)]
    public async Task A_keyframe_whose_bytes_cannot_even_be_read_is_counted_and_the_receive_thread_goes_on()
    {
        LiveHub hub = Started();
        hub.Publish(Key(0));
        using LiveSubscription before = hub.Subscribe()!;
        using var broken = new UnreadableMemory(64);

        await Task.Run(() => hub.Publish(new AccessUnit(At(F), true, broken.Memory)));

        Assert.Equal(1, hub.Faults);
        Assert.Equal(LiveEnd.Restarted, before.End);
        Assert.Null(hub.Subscribe());
    }

    /// <summary>Memory that throws when it is looked at.</summary>
    private sealed class UnreadableMemory(int length) : MemoryManager<byte>
    {
        public override Memory<byte> Memory => CreateMemory(length);

        public override Span<byte> GetSpan() => throw new NotSupportedException("These bytes cannot be read.");

        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();

        public override void Unpin()
        {
        }

        protected override void Dispose(bool disposing)
        {
        }
    }
}
