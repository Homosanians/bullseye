using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.Ingest;

public class SessionWatchdogTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    private readonly ManualTimeProvider _time = new(Start);

    /// <summary>Moves virtual time on in the watchdog's own steps, waiting each time until it is waiting again.</summary>
    private async Task AdvanceAsync(Task<RtspEndReason> watching, TimeSpan total, Action? beforeEachStep = null)
    {
        TimeSpan done = TimeSpan.Zero;
        while (done < total && !watching.IsCompleted)
        {
            Task<TimeSpan> nextDelay = _time.NextDelayAsync();
            await Task.WhenAny(nextDelay, watching);
            if (watching.IsCompleted)
            {
                return;
            }

            TimeSpan step = await nextDelay;
            beforeEachStep?.Invoke();
            _time.Advance(step);
            done += step;
        }
    }

    [Fact]
    public async Task Silence_for_the_whole_timeout_ends_with_timeout()
    {
        var watchdog = new SessionWatchdog(_time, Timeout);
        Task<RtspEndReason> watching = watchdog.WaitAsync(() => true, CancellationToken.None);

        await AdvanceAsync(watching, Timeout);

        Assert.Equal(RtspEndReason.Timeout, await watching.WaitAsync(Guard));
        Assert.Equal(Start + Timeout, _time.GetUtcNow());
    }

    [Fact]
    public async Task It_does_not_fire_before_the_timeout()
    {
        var watchdog = new SessionWatchdog(_time, Timeout);
        Task<RtspEndReason> watching = watchdog.WaitAsync(() => true, CancellationToken.None);

        await AdvanceAsync(watching, Timeout - TimeSpan.FromMilliseconds(500));
        await _time.NextDelayAsync(); // it has looked at the clock and gone back to waiting

        Assert.False(watching.IsCompleted);
    }

    [Fact]
    public async Task It_does_not_fire_while_packets_flow()
    {
        var watchdog = new SessionWatchdog(_time, Timeout);
        Task<RtspEndReason> watching = watchdog.WaitAsync(() => true, CancellationToken.None);

        await AdvanceAsync(watching, TimeSpan.FromMinutes(2), watchdog.PacketReceived);
        await _time.NextDelayAsync();

        Assert.False(watching.IsCompleted);
    }

    [Fact]
    public async Task It_fires_one_timeout_after_the_last_packet()
    {
        var watchdog = new SessionWatchdog(_time, Timeout);
        Task<RtspEndReason> watching = watchdog.WaitAsync(() => true, CancellationToken.None);
        await AdvanceAsync(watching, TimeSpan.FromSeconds(30), watchdog.PacketReceived);
        DateTimeOffset lastPacket = _time.GetUtcNow();
        watchdog.PacketReceived();

        await AdvanceAsync(watching, TimeSpan.FromSeconds(30));

        Assert.Equal(RtspEndReason.Timeout, await watching.WaitAsync(Guard));
        Assert.Equal(lastPacket + Timeout, _time.GetUtcNow());
    }

    [Fact]
    public async Task A_closed_connection_ends_with_closed_by_camera_without_waiting_for_the_timeout()
    {
        bool connected = true;
        var watchdog = new SessionWatchdog(_time, Timeout);
        Task<RtspEndReason> watching = watchdog.WaitAsync(() => connected, CancellationToken.None);
        await AdvanceAsync(watching, TimeSpan.FromSeconds(1), watchdog.PacketReceived);

        connected = false;
        await AdvanceAsync(watching, TimeSpan.FromSeconds(1));

        Assert.Equal(RtspEndReason.ClosedByCamera, await watching.WaitAsync(Guard));
        Assert.True(_time.GetUtcNow() < Start + TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task Cancelling_stops_the_wait_at_once()
    {
        using var cancel = new CancellationTokenSource();
        var watchdog = new SessionWatchdog(_time, Timeout);
        Task<RtspEndReason> watching = watchdog.WaitAsync(() => true, cancel.Token);
        await _time.NextDelayAsync();

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => watching.WaitAsync(Guard));
        Assert.Equal(Start, _time.GetUtcNow());
    }

    [Fact]
    public async Task Restarting_with_another_timeout_counts_that_timeout_from_the_restart()
    {
        // As a session does: a long timeout for the handshake, then the stream's own once it plays.
        var watchdog = new SessionWatchdog(_time, TimeSpan.FromSeconds(10));
        Task<RtspEndReason> watching = watchdog.WaitAsync(() => true, CancellationToken.None);
        await AdvanceAsync(watching, TimeSpan.FromSeconds(8));
        await _time.NextDelayAsync();
        Assert.False(watching.IsCompleted);

        watchdog.Restart(Timeout);
        DateTimeOffset restarted = _time.GetUtcNow();
        Assert.Equal(TimeSpan.Zero, watchdog.Silence);
        _time.Advance(TimeSpan.FromMilliseconds(250)); // the wait that was already running under the old timeout
        await AdvanceAsync(watching, TimeSpan.FromSeconds(30));

        Assert.Equal(RtspEndReason.Timeout, await watching.WaitAsync(Guard));
        Assert.Equal(restarted + Timeout, _time.GetUtcNow());
    }

    [Fact]
    public async Task A_timeout_read_from_a_source_is_followed_while_it_waits_without_starting_the_count_again()
    {
        // As a stream whose silence timeout is changed while it plays: the session goes on, the new value counts.
        TimeSpan current = TimeSpan.FromSeconds(40);
        var watchdog = new SessionWatchdog(_time, TimeSpan.FromSeconds(10));
        watchdog.Restart(() => current);
        Task<RtspEndReason> watching = watchdog.WaitAsync(() => true, CancellationToken.None);
        await AdvanceAsync(watching, TimeSpan.FromSeconds(12));
        Assert.False(watching.IsCompleted); // the fixed 10 s it was made with no longer count

        current = TimeSpan.FromSeconds(20);
        await AdvanceAsync(watching, TimeSpan.FromSeconds(60));

        Assert.Equal(RtspEndReason.Timeout, await watching.WaitAsync(Guard));
        Assert.Equal(Start + TimeSpan.FromSeconds(20), _time.GetUtcNow());
    }

    [Fact]
    public async Task A_source_that_gives_no_usable_timeout_leaves_the_last_usable_one_in_force()
    {
        TimeSpan current = Timeout;
        var watchdog = new SessionWatchdog(_time, TimeSpan.FromSeconds(10));
        watchdog.Restart(() => current);
        Task<RtspEndReason> watching = watchdog.WaitAsync(() => true, CancellationToken.None);
        await AdvanceAsync(watching, TimeSpan.FromSeconds(1));

        current = TimeSpan.Zero;
        await AdvanceAsync(watching, TimeSpan.FromSeconds(60));

        Assert.Equal(RtspEndReason.Timeout, await watching.WaitAsync(Guard));
        Assert.Equal(Start + Timeout, _time.GetUtcNow());
    }

    [Fact]
    public async Task A_source_whose_first_answer_is_not_usable_leaves_the_timeout_before_it_in_force_until_it_gives_one()
    {
        TimeSpan current = TimeSpan.Zero;
        var watchdog = new SessionWatchdog(_time, TimeSpan.FromSeconds(10));
        _time.Advance(TimeSpan.FromSeconds(3));

        watchdog.Restart(() => current); // does not throw: a session must not end over a setting
        Assert.Equal(TimeSpan.Zero, watchdog.Silence);
        Task<RtspEndReason> watching = watchdog.WaitAsync(() => true, CancellationToken.None);
        await AdvanceAsync(watching, TimeSpan.FromSeconds(4));
        current = Timeout;
        await AdvanceAsync(watching, TimeSpan.FromSeconds(60));

        Assert.Equal(RtspEndReason.Timeout, await watching.WaitAsync(Guard));
        Assert.Equal(Start + TimeSpan.FromSeconds(3) + Timeout, _time.GetUtcNow());
    }

    [Fact]
    public void Silence_is_the_time_since_the_last_packet()
    {
        var watchdog = new SessionWatchdog(_time, Timeout);
        _time.Advance(TimeSpan.FromSeconds(2));
        watchdog.PacketReceived();
        _time.Advance(TimeSpan.FromSeconds(3));

        Assert.Equal(TimeSpan.FromSeconds(3), watchdog.Silence);
    }
}
