using System.Collections.Concurrent;
using Bullseye.Control.Host.Ptz;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The camera's actor on its own, against a camera made of two functions and a clock the test moves. Nothing here sleeps: the test waits for the loop to be idle
/// (<c>WhenIdleAsync</c>) or for the code to be waiting on the clock (<c>UntilAsync</c>), and moves the clock itself.
/// </summary>
public sealed class PtzCameraActorTests : IAsyncDisposable
{
    private static readonly TimeSpan Half = TimeSpan.FromMilliseconds(500);

    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 22, 8, 0, 0, TimeSpan.Zero));
    private readonly Camera _camera = new();
    private PtzOptions _options = new() { MinInterval = TimeSpan.Zero, DirectionGap = TimeSpan.Zero, ScriptWait = TimeSpan.FromSeconds(30) };
    private PtzCameraActor? _actor;

    private readonly PtzStopAlerts _alerts = new();

    private PtzCameraActor Actor => _actor ??= new PtzCameraActor("gate", _options, _time, _camera.Move, _camera.Stop, (_, kind) => _camera.Logs.Enqueue(kind), null, (_, tries) => _camera.Recovered.Enqueue(tries), _alerts, _camera.Prepare, superseded: (_, tries) => _camera.Superseded.Enqueue(tries));

    public async ValueTask DisposeAsync()
    {
        _camera.ReleaseAll();
        if (_actor is not null)
        {
            await _actor.DisposeAsync();
        }
    }

    private sealed class Camera
    {
        private int _stops;
        private int _attempts;

        public ConcurrentQueue<PtzVelocity> Moves { get; } = new();

        public ConcurrentQueue<string> Logs { get; } = new();

        public ConcurrentQueue<int> Recovered { get; } = new();

        public ConcurrentQueue<int> Superseded { get; } = new();

        /// <summary>A move waits for this, and ends when its token is cancelled.</summary>
        public TaskCompletionSource? MoveHangs { get; set; }

        /// <summary>A move waits for this and does not look at its token at all.</summary>
        public TaskCompletionSource? MoveIgnores { get; set; }

        /// <summary>A stop waits for this and does not look at its token at all.</summary>
        public TaskCompletionSource? StopIgnores { get; set; }

        public TaskCompletionSource MoveStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource StopSeen { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>While set, the camera's session is not ready: what waits for it waits for this.</summary>
        public TaskCompletionSource? Opening { get; set; }

        public TaskCompletionSource PrepareStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Prepare(string id, CancellationToken cancellationToken)
        {
            PrepareStarted.TrySetResult();
            return Opening?.Task ?? Task.CompletedTask;
        }

        public int StopFailures { get; set; }

        public int Stops => Volatile.Read(ref _stops);

        public int StopAttempts => Volatile.Read(ref _attempts);

        /// <summary>The timeout each move was sent to the camera with, in the order of <see cref="Moves"/>.</summary>
        public ConcurrentQueue<TimeSpan> Timeouts { get; } = new();

        public async Task Move(string id, PtzVelocity velocity, TimeSpan timeout, CancellationToken cancellationToken)
        {
            Timeouts.Enqueue(timeout);
            Moves.Enqueue(velocity);

            // What this move waits for is read before the test is told it began: the test clears it the moment it hears.
            TaskCompletionSource? ignored = MoveIgnores;
            TaskCompletionSource? hangs = MoveHangs;
            MoveStarted.TrySetResult();
            if (ignored is { } ignores)
            {
                await ignores.Task;
            }

            if (hangs is { } hang)
            {
                await hang.Task.WaitAsync(cancellationToken);
            }
        }

        public async Task Stop(string id, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _attempts);
            StopSeen.TrySetResult();
            if (StopIgnores is { } ignores)
            {
                await ignores.Task;
            }

            if (StopFailures > 0)
            {
                StopFailures--;
                throw new InvalidOperationException("no answer");
            }

            Interlocked.Increment(ref _stops);
        }

        public void ReleaseAll()
        {
            MoveHangs?.TrySetResult();
            MoveIgnores?.TrySetResult();
            StopIgnores?.TrySetResult();
        }
    }

    private async Task IdleAsync()
    {
        try
        {
            await Actor.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"idle never came: attempts={_camera.StopAttempts} stops={_camera.Stops} moves={_camera.Moves.Count} timers={_time.ActiveTimers} logs={string.Join("/", _camera.Logs)} dead={Actor.IsDead}");
        }
    }

    /// <summary>Moves the clock and waits until the loop has dealt with everything that came of it.</summary>
    private async Task StepAsync(TimeSpan by)
    {
        _time.Advance(by);
        await IdleAsync();
    }

    /// <summary>Waits until a send is waiting on the clock: the tick of a camera that may be moving, and the limit of the send.</summary>
    private Task HungAsync() => _time.UntilAsync(time => time.ActiveTimers >= 2);

    // ---- the clock

    [Fact]
    public async Task A_move_followed_by_silence_is_stopped_when_its_time_is_up()
    {
        Assert.True(await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None));

        await StepAsync(TimeSpan.FromMilliseconds(750));
        Assert.Equal(0, _camera.Stops);
        await StepAsync(TimeSpan.FromMilliseconds(500));

        Assert.Equal(1, _camera.Stops);
        await StepAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(1, _camera.Stops);
        Assert.False(Actor.MayBeMoving);
    }

    [Fact]
    public async Task A_newer_move_puts_the_time_back()
    {
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        await StepAsync(TimeSpan.FromMilliseconds(600));
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);

        await StepAsync(TimeSpan.FromMilliseconds(600));
        Assert.Equal(0, _camera.Stops);
        await StepAsync(TimeSpan.FromMilliseconds(600));

        Assert.Equal(1, _camera.Stops);
    }

    // ---- promptness

    [Fact]
    public async Task A_stop_right_after_a_move_is_sent_at_once_whatever_the_minimum_interval()
    {
        _options = new PtzOptions { MinInterval = TimeSpan.FromMilliseconds(100), ScriptWait = TimeSpan.FromSeconds(30) };
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);

        await Actor.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        // The clock was not moved: nothing waited for the hundred milliseconds.
        Assert.Equal(1, _camera.Stops);
        Assert.False(Actor.MayBeMoving);
    }

    [Fact]
    public async Task A_move_in_a_new_direction_waits_only_for_the_direction_gap_and_not_for_the_minimum_interval()
    {
        _options = new PtzOptions { MinInterval = TimeSpan.FromMilliseconds(100), DirectionGap = TimeSpan.FromMilliseconds(20), ScriptWait = TimeSpan.FromSeconds(30) };
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        Task<bool> turned = Actor.MoveAsync(new PtzVelocity(0, 1, 0), Half, 1, CancellationToken.None);

        await _time.UntilAsync(time => time.ActiveTimers >= 2);
        Assert.False(turned.IsCompleted);
        _time.Advance(TimeSpan.FromMilliseconds(20));

        Assert.True(await turned.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal([new PtzVelocity(1, 0, 0), new PtzVelocity(0, 1, 0)], _camera.Moves.ToArray());
    }

    [Fact]
    public async Task A_stop_posted_while_a_move_waits_out_the_direction_gap_drops_that_move_and_the_camera_ends_stopped()
    {
        _options = new PtzOptions { MinInterval = TimeSpan.FromMilliseconds(100), DirectionGap = TimeSpan.FromMilliseconds(20), ScriptWait = TimeSpan.FromSeconds(30) };
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        Task<bool> turned = Actor.MoveAsync(new PtzVelocity(0, 1, 0), Half, 1, CancellationToken.None);
        await _time.UntilAsync(time => time.ActiveTimers >= 2);

        Actor.PostStop();
        _time.Advance(TimeSpan.FromMilliseconds(20));

        Assert.False(await turned.WaitAsync(TimeSpan.FromSeconds(30)));
        await IdleAsync();
        Assert.Equal([new PtzVelocity(1, 0, 0)], _camera.Moves.ToArray());
        Assert.Equal(1, _camera.Stops);
        Assert.False(Actor.MayBeMoving);
    }

    [Fact]
    public async Task The_same_move_again_within_the_minimum_interval_is_not_sent_again_and_still_keeps_the_camera_moving()
    {
        _options = new PtzOptions { MinInterval = TimeSpan.FromMilliseconds(100), DirectionGap = TimeSpan.Zero, ScriptWait = TimeSpan.FromSeconds(30) };
        TimeSpan hundred = TimeSpan.FromMilliseconds(100);
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), hundred, 1, CancellationToken.None, TimeSpan.Zero);
        _time.Advance(TimeSpan.FromMilliseconds(50));

        Assert.True(await Actor.MoveAsync(new PtzVelocity(1, 0, 0), hundred, 1, CancellationToken.None, TimeSpan.Zero));
        await IdleAsync();

        Assert.Single(_camera.Moves);

        // Its time was renewed from the second one: the first would have run out at 100 ms, and it is 110 ms.
        await StepAsync(TimeSpan.FromMilliseconds(60));
        Assert.Equal(0, _camera.Stops);
        await StepAsync(TimeSpan.FromMilliseconds(50));
        Assert.Equal(1, _camera.Stops);
    }

    [Fact]
    public async Task The_same_pulse_after_the_minimum_interval_is_sent_again()
    {
        _options = new PtzOptions { MinInterval = TimeSpan.FromMilliseconds(100), DirectionGap = TimeSpan.Zero, ScriptWait = TimeSpan.FromSeconds(30) };
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None, TimeSpan.Zero);
        _time.Advance(TimeSpan.FromMilliseconds(120));

        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None, TimeSpan.Zero);

        Assert.Equal(2, _camera.Moves.Count);
        Assert.All(_camera.Timeouts, timeout => Assert.Equal(Half, timeout));
    }

    [Fact]
    public async Task A_held_move_goes_to_the_camera_with_the_held_timeout_and_the_pages_resends_reach_it_only_when_its_refresh_is_due()
    {
        _options = new PtzOptions { MinInterval = TimeSpan.FromMilliseconds(100), DirectionGap = TimeSpan.Zero, ScriptWait = TimeSpan.FromSeconds(30) };
        TimeSpan second = TimeSpan.FromSeconds(1);
        await Actor.MoveAsync(new PtzVelocity(-0.5, 0, 0), second, 1, CancellationToken.None);

        // The page resends every 300 ms; the camera has the move for five seconds and hears nothing more until two have gone.
        for (int i = 0; i < 6; i++)
        {
            await StepAsync(TimeSpan.FromMilliseconds(300));
            Assert.True(await Actor.MoveAsync(new PtzVelocity(-0.5, 0, 0), second, 1, CancellationToken.None));
        }

        Assert.Single(_camera.Moves);
        await StepAsync(TimeSpan.FromMilliseconds(300));
        await Actor.MoveAsync(new PtzVelocity(-0.5, 0, 0), second, 1, CancellationToken.None);

        Assert.Equal(2, _camera.Moves.Count);
        Assert.All(_camera.Timeouts, timeout => Assert.Equal(_options.HeldCameraTimeout, timeout));
        Assert.Equal(0, _camera.StopAttempts);
    }

    [Fact]
    public async Task A_ten_second_hold_is_one_move_the_camera_never_runs_out_of_and_no_stop_reaches_it_before_the_release()
    {
        _options = new PtzOptions { DirectionGap = TimeSpan.Zero, ScriptWait = TimeSpan.FromSeconds(30) };
        TimeSpan second = TimeSpan.FromSeconds(1);
        var sentAt = new List<TimeSpan>();
        DateTimeOffset began = _time.GetUtcNow();
        for (TimeSpan held = TimeSpan.Zero; held < TimeSpan.FromSeconds(10); held += TimeSpan.FromMilliseconds(300))
        {
            int before = _camera.Moves.Count;
            await Actor.MoveAsync(new PtzVelocity(0, 0.5, 0), second, 1, CancellationToken.None);
            if (_camera.Moves.Count > before)
            {
                sentAt.Add(_time.GetUtcNow() - began);
            }

            await StepAsync(TimeSpan.FromMilliseconds(300));
        }

        Assert.Equal(0, _camera.StopAttempts);
        Assert.True(Actor.MayBeMoving);
        // Every send comes well inside the timeout of the one before it: the camera never stops between two.
        Assert.All(sentAt.Zip(sentAt.Skip(1)), pair => Assert.True(pair.Second - pair.First < _options.HeldCameraTimeout, $"{pair.First} to {pair.Second}"));
        Assert.True(TimeSpan.FromSeconds(10) - sentAt[^1] < _options.HeldCameraTimeout);
        Assert.InRange(sentAt.Count, 2, 6);

        await Actor.StopAsync(TimeSpan.Zero, CancellationToken.None);
        Assert.Equal(1, _camera.Stops);
    }

    [Fact]
    public async Task A_hold_whose_resends_stop_is_stopped_after_the_moves_own_time_and_the_grace_even_with_the_long_camera_timeout()
    {
        _options = new PtzOptions { DirectionGap = TimeSpan.Zero, ScriptWait = TimeSpan.FromSeconds(30) };
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), TimeSpan.FromSeconds(1), 1, CancellationToken.None);

        await StepAsync(TimeSpan.FromMilliseconds(1000));
        Assert.Equal(0, _camera.Stops);
        await StepAsync(TimeSpan.FromMilliseconds(300));
        await StepAsync(TimeSpan.FromMilliseconds(250));

        Assert.Equal(1, _camera.Stops);
    }

    [Fact]
    public async Task A_refresh_the_camera_is_slow_to_answer_keeps_the_hold_going_and_the_stop_at_the_end_is_sent_twice()
    {
        // The refresh due before the next resend of the page, which keeps the watchdog alive meanwhile.
        _options = new PtzOptions { DirectionGap = TimeSpan.Zero, ScriptWait = TimeSpan.FromSeconds(30), HeldRefresh = TimeSpan.FromMilliseconds(200) };
        TimeSpan second = TimeSpan.FromSeconds(1);
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), second, 1, CancellationToken.None);
        await StepAsync(TimeSpan.FromMilliseconds(300));

        _camera.MoveIgnores = new TaskCompletionSource();
        Task<bool> refresh = Actor.MoveAsync(new PtzVelocity(1, 0, 0), second, 1, CancellationToken.None);
        await _time.UntilAsync(time => _camera.Moves.Count == 2);
        await HungAsync();
        _time.Advance(_options.SendTimeout);

        Assert.True(await refresh.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal(0, _camera.StopAttempts);
        Assert.True(Actor.MayBeMoving);
        _camera.MoveIgnores.SetResult();

        await Actor.StopAsync(TimeSpan.Zero, CancellationToken.None);
        await StepAsync(_options.TickInterval);
        Assert.Equal(2, _camera.Stops);
    }

    [Fact]
    public async Task The_time_of_a_move_is_counted_from_the_cameras_answer_and_not_from_the_start_of_a_slow_send()
    {
        _camera.MoveIgnores = new TaskCompletionSource();
        Task<bool> move = Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        await _camera.MoveStarted.Task;

        // The send takes 600 ms, longer than the move's own time (500 ms) and nearly all of its time with the watchdog's grace (750 ms).
        _time.Advance(TimeSpan.FromMilliseconds(600));
        _camera.MoveIgnores.SetResult();
        Assert.True(await move.WaitAsync(TimeSpan.FromSeconds(30)));
        await IdleAsync();
        Assert.Equal(0, _camera.Stops);

        await StepAsync(TimeSpan.FromMilliseconds(500));
        Assert.Equal(0, _camera.Stops);
        await StepAsync(TimeSpan.FromMilliseconds(500));
        Assert.Equal(1, _camera.Stops);
    }

    [Fact]
    public async Task A_nudge_ends_when_its_own_short_time_is_up_and_not_at_the_next_quarter_second()
    {
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), TimeSpan.FromMilliseconds(100), 1, CancellationToken.None, TimeSpan.Zero);

        await StepAsync(TimeSpan.FromMilliseconds(110));

        Assert.Equal(1, _camera.Stops);
        Assert.False(Actor.MayBeMoving);
    }

    [Fact]
    public async Task A_timed_nudge_of_the_real_length_is_stopped_at_about_its_length_with_the_default_tick()
    {
        _options = new PtzOptions { MinInterval = TimeSpan.Zero, DirectionGap = TimeSpan.Zero, ScriptWait = TimeSpan.FromSeconds(30) };
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), TimeSpan.FromMilliseconds(Bullseye.Control.Domain.Ptz.PtzNudge.TimedMilliseconds), 1, CancellationToken.None, TimeSpan.Zero);

        await StepAsync(TimeSpan.FromMilliseconds(Bullseye.Control.Domain.Ptz.PtzNudge.TimedMilliseconds + 5));

        // The quarter-second tick alone would have found the move not yet over at 250 ms and stopped it at 500.
        Assert.Equal(1, _camera.Stops);
    }

    [Fact]
    public async Task A_move_says_how_long_it_waited_for_the_camera_s_session_and_how_long_its_send_took()
    {
        _camera.Opening = new TaskCompletionSource();
        _camera.MoveIgnores = new TaskCompletionSource();
        Task<(bool Sent, PtzSendTiming Timing)> move = Actor.MoveTimedAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        await _camera.PrepareStarted.Task;
        _time.Advance(TimeSpan.FromMilliseconds(80));
        _camera.Opening.SetResult();
        await _camera.MoveStarted.Task;
        _time.Advance(TimeSpan.FromMilliseconds(30));
        _camera.MoveIgnores.SetResult();

        (bool sent, PtzSendTiming timing) = await move.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(sent);
        Assert.Equal(TimeSpan.FromMilliseconds(80), timing.Queue);
        Assert.Equal(TimeSpan.FromMilliseconds(30), timing.Send);
    }

    [Fact]
    public async Task Every_answered_send_is_reported_with_what_it_was_and_how_long_it_took()
    {
        var sent = new ConcurrentQueue<(string Kind, TimeSpan Took)>();
        await using var actor = new PtzCameraActor("gate", _options, _time, _camera.Move, _camera.Stop, (_, kind) => _camera.Logs.Enqueue(kind), null, null, _alerts, _camera.Prepare, (_, kind, took) => sent.Enqueue((kind, took)));

        await actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        await actor.StopAsync(CancellationToken.None);

        Assert.Equal(["move", "stop"], sent.Select(item => item.Kind).ToArray());
    }

    [Fact]
    public async Task A_stop_that_is_posted_before_a_newer_move_leaves_the_camera_moving_and_no_stop_follows_the_move()
    {
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);

        Actor.PostStop();
        Task<bool> newer = Actor.MoveAsync(new PtzVelocity(-1, 0, 0), Half, 2, CancellationToken.None);
        Assert.True(await newer);
        await IdleAsync();

        Assert.Equal(1, _camera.Stops);
        Assert.Equal(new PtzVelocity(-1, 0, 0), _camera.Moves.Last());
        Assert.True(Actor.MayBeMoving);
    }

    [Fact]
    public async Task A_move_that_a_stop_follows_in_the_same_batch_is_not_sent()
    {
        _camera.MoveHangs = new TaskCompletionSource();
        Task<bool> first = Actor.MoveAsync(new PtzVelocity(0.1, 0, 0), Half, 1, CancellationToken.None);
        await _camera.MoveStarted.Task;
        _camera.MoveHangs = null;

        // The loop is in the first move's send; these queue together, and the stop pre-empts that send.
        Task<bool> dropped = Actor.MoveAsync(new PtzVelocity(0.9, 0, 0), Half, 1, CancellationToken.None);
        Actor.PostStop();

        Assert.False(await dropped.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.False(await first.WaitAsync(TimeSpan.FromSeconds(30)));
        await IdleAsync();
        Assert.Equal([new PtzVelocity(0.1, 0, 0)], _camera.Moves);
    }

    [Fact]
    public async Task A_stop_pre_empts_a_send_that_a_slow_camera_has_not_answered_and_a_second_stop_follows_for_the_move_that_can_still_arrive()
    {
        // The camera takes the move and does not answer (PTZ round 2: a stop waited up to the send's limit behind it).
        _camera.MoveIgnores = new TaskCompletionSource();
        Task<bool> move = Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        await HungAsync();

        // The clock is not moved: the stop goes out at once.
        await Actor.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(await move.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal(1, _camera.Stops);

        await StepAsync(_options.TickInterval);
        Assert.Equal(2, _camera.Stops);
        Assert.False(Actor.MayBeMoving);
    }

    [Fact]
    public async Task Speed_changes_that_queue_behind_a_slow_send_come_to_the_newest_alone()
    {
        _camera.MoveIgnores = new TaskCompletionSource();
        Task<bool> first = Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        await HungAsync();

        // The same way, faster: no turn, so the slow answer is waited for and only the newest goes out after it.
        Task<bool> second = Actor.MoveAsync(new PtzVelocity(0.5, 0, 0), Half, 1, CancellationToken.None);
        Task<bool> third = Actor.MoveAsync(new PtzVelocity(0.8, 0, 0), Half, 1, CancellationToken.None);
        _camera.MoveIgnores.SetResult();

        Assert.True(await first.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.False(await second.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.True(await third.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal([new PtzVelocity(1, 0, 0), new PtzVelocity(0.8, 0, 0)], _camera.Moves.ToArray());
    }

    [Fact]
    public async Task A_turn_goes_out_at_once_without_waiting_for_a_slow_camera_to_answer_the_old_direction()
    {
        // The camera takes the move and does not answer (a direction change once waited one round trip of a slow camera).
        _camera.MoveIgnores = new TaskCompletionSource();
        Task<bool> first = Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        await HungAsync();
        _camera.MoveIgnores = null;

        // The clock is not moved: the turn does not wait for the old answer or the send's limit.
        Assert.True(await Actor.MoveAsync(new PtzVelocity(-1, 0, 0), Half, 1, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.False(await first.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal([new PtzVelocity(1, 0, 0), new PtzVelocity(-1, 0, 0)], _camera.Moves.ToArray());
        Assert.Equal(0, _camera.Stops);
        Assert.True(Actor.MayBeMoving);
    }

    [Fact]
    public async Task After_a_turn_the_pages_next_resend_of_the_new_direction_reaches_the_camera_in_case_the_old_one_landed_late()
    {
        _options = new PtzOptions { DirectionGap = TimeSpan.Zero, ScriptWait = TimeSpan.FromSeconds(30) };
        TimeSpan second = TimeSpan.FromSeconds(1);
        _camera.MoveIgnores = new TaskCompletionSource();
        Task<bool> first = Actor.MoveAsync(new PtzVelocity(1, 0, 0), second, 1, CancellationToken.None);
        await HungAsync();
        _camera.MoveIgnores = null;
        Assert.True(await Actor.MoveAsync(new PtzVelocity(-1, 0, 0), second, 1, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.False(await first.WaitAsync(TimeSpan.FromSeconds(30)));

        // The old direction may land after the new one: the resend 300 ms later is sent, though its refresh is not due for two seconds.
        await StepAsync(TimeSpan.FromMilliseconds(300));
        await Actor.MoveAsync(new PtzVelocity(-1, 0, 0), second, 1, CancellationToken.None);
        Assert.Equal([new PtzVelocity(1, 0, 0), new PtzVelocity(-1, 0, 0), new PtzVelocity(-1, 0, 0)], _camera.Moves.ToArray());

        // And then the hold goes on as any other: the next resend waits for its refresh.
        await StepAsync(TimeSpan.FromMilliseconds(300));
        await Actor.MoveAsync(new PtzVelocity(-1, 0, 0), second, 1, CancellationToken.None);
        Assert.Equal(3, _camera.Moves.Count);
        Assert.Equal(0, _camera.Stops);
    }

    [Fact]
    public async Task Turning_back_to_the_direction_the_camera_had_while_the_turn_was_slow_to_answer_sends_that_direction_again()
    {
        _options = new PtzOptions { DirectionGap = TimeSpan.Zero, ScriptWait = TimeSpan.FromSeconds(30) };
        TimeSpan second = TimeSpan.FromSeconds(1);
        var right = new PtzVelocity(1, 0, 0);
        var left = new PtzVelocity(-1, 0, 0);
        Assert.True(await Actor.MoveAsync(right, second, 1, CancellationToken.None));
        await StepAsync(TimeSpan.FromMilliseconds(300));

        // The turn to the left is slow to answer, and the person turns back to the right before it is: the left may still land after it.
        int timers = _time.ActiveTimers;
        var slow = new TaskCompletionSource();
        _camera.MoveIgnores = slow;
        Task<bool> turn = Actor.MoveAsync(left, second, 1, CancellationToken.None);
        await _time.UntilAsync(time => _camera.Moves.Count == 2 && time.ActiveTimers > timers);
        _camera.MoveIgnores = null;
        Assert.True(await Actor.MoveAsync(right, second, 1, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.False(await turn.WaitAsync(TimeSpan.FromSeconds(30)));
        slow.SetResult();

        // The right goes to the camera again, though it was the last move the camera answered and its refresh is not due for two seconds.
        Assert.Equal([right, left, right], _camera.Moves.ToArray());
        Assert.Equal(0, _camera.Stops);
    }

    [Fact]
    public async Task After_a_refresh_the_camera_gave_up_on_the_pages_very_next_resend_is_sent_to_the_camera()
    {
        _options = new PtzOptions { DirectionGap = TimeSpan.Zero, ScriptWait = TimeSpan.FromSeconds(30) };
        TimeSpan second = TimeSpan.FromSeconds(1);
        var up = new PtzVelocity(0, 1, 0);
        await Actor.MoveAsync(up, second, 1, CancellationToken.None);
        for (int i = 0; i < 6; i++)
        {
            await StepAsync(TimeSpan.FromMilliseconds(300));
            await Actor.MoveAsync(up, second, 1, CancellationToken.None);
        }

        Assert.Single(_camera.Moves);

        // The refresh at 2.1 s is not answered within the send's limit.
        await StepAsync(TimeSpan.FromMilliseconds(300));
        int timers = _time.ActiveTimers;
        var slow = new TaskCompletionSource();
        _camera.MoveIgnores = slow;
        Task<bool> refresh = Actor.MoveAsync(up, second, 1, CancellationToken.None);
        await _time.UntilAsync(time => _camera.Moves.Count == 2 && time.ActiveTimers > timers);
        _camera.MoveIgnores = null;
        _time.Advance(_options.SendTimeout);
        Assert.True(await refresh.WaitAsync(TimeSpan.FromSeconds(30)));
        slow.SetResult();
        await IdleAsync();

        // The camera's own timeout runs from the first send: the resend that comes next goes to it at once, and once it is answered the hold goes on as before.
        Assert.True(await Actor.MoveAsync(up, second, 1, CancellationToken.None));
        Assert.Equal(3, _camera.Moves.Count);
        await StepAsync(TimeSpan.FromMilliseconds(300));
        await Actor.MoveAsync(up, second, 1, CancellationToken.None);
        Assert.Equal(3, _camera.Moves.Count);
        Assert.Equal(0, _camera.StopAttempts);
    }

    [Fact]
    public async Task A_tap_whose_move_and_stop_come_together_still_moves_for_the_minimum_and_then_stops()
    {
        _camera.Opening = new TaskCompletionSource();

        // The session is not ready: the tap's move and its stop queue together.
        Task<bool> move = Actor.MoveAsync(new PtzVelocity(-0.4, 0, 0), Half, 1, CancellationToken.None);
        Task stop = Actor.StopAsync(TimeSpan.FromMilliseconds(400), CancellationToken.None);
        _camera.Opening.SetResult();

        Assert.True(await move.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal([new PtzVelocity(-0.4, 0, 0)], _camera.Moves.ToArray());
        await _time.UntilAsync(time => time.ActiveTimers >= 2);
        Assert.False(stop.IsCompleted);
        Assert.Equal(0, _camera.Stops);

        _time.Advance(TimeSpan.FromMilliseconds(400));
        await stop.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(1, _camera.Stops);
    }

    [Fact]
    public async Task A_person_s_stop_after_the_minimum_goes_out_at_once()
    {
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        _time.Advance(TimeSpan.FromMilliseconds(450));

        await Actor.StopAsync(TimeSpan.FromMilliseconds(400), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(1, _camera.Stops);
    }

    [Fact]
    public async Task A_move_that_waits_behind_a_slow_camera_is_let_go_of_and_never_answered_as_busy()
    {
        _options = new PtzOptions { MinInterval = TimeSpan.Zero, DirectionGap = TimeSpan.Zero, ScriptWait = TimeSpan.FromMilliseconds(200) };
        _camera.MoveIgnores = new TaskCompletionSource();
        Task<bool> first = Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        await HungAsync();

        // The loop is inside the slow send for longer than the script wait (wall clock, as the wait is).
        // The same way at another speed (no turn, which would not wait at all).
        Assert.False(await Actor.MoveAsync(new PtzVelocity(0.5, 0, 0), Half, 1, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30)));
        _camera.MoveIgnores.SetResult();
        Assert.True(await first.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task A_script_taken_over_is_told_so_before_the_loop_goes_on_without_it()
    {
        PtzScriptHandle travel = await Actor.BeginScriptAsync(CancellationToken.None, yieldsToMoves: true);
        Task loopWentOn = Actor.WhenIdleAsync();

        // Runs while the travel is being told. A loop that goes on by then ends the script as one that finished by itself, and a script ended like that
        // before it was told is never told: it watches the newer travel to its end and answers that it arrived.
        bool wentOnFirst = false;
        using CancellationTokenRegistration told = travel.Token.Register(() => wentOnFirst = loopWentOn.Wait(TimeSpan.FromSeconds(1)));
        Task<PtzScriptHandle> newer = Actor.BeginScriptAsync(CancellationToken.None, yieldsToMoves: true);

        Assert.True(travel.Token.IsCancellationRequested);
        Assert.False(wentOnFirst, "the loop went on before the script was told that it was taken over");
        travel.Dispose();
        (await newer.WaitAsync(TimeSpan.FromSeconds(30))).Dispose();
    }

    [Fact]
    public async Task A_newer_step_takes_over_from_the_step_that_runs_and_from_one_that_waits_without_a_busy_answer()
    {
        _options = new PtzOptions { MinInterval = TimeSpan.Zero, DirectionGap = TimeSpan.Zero, ScriptWait = TimeSpan.FromSeconds(20) };
        PtzScriptHandle first = await Actor.BeginScriptAsync(CancellationToken.None, yieldsToMoves: true);

        // Two more come while the first runs: the newest takes over from both, at once and not after the script wait.
        Task<PtzScriptHandle> second = Actor.BeginScriptAsync(CancellationToken.None, yieldsToMoves: true);
        Task<PtzScriptHandle> third = Actor.BeginScriptAsync(CancellationToken.None, yieldsToMoves: true);
        Assert.True(first.Token.IsCancellationRequested);
        Assert.False(first.TimedOut);
        first.Dispose();

        using PtzScriptHandle newest = await third.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(newest.Token.IsCancellationRequested);
        using PtzScriptHandle skipped = await second.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(skipped.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task A_step_behind_a_script_that_does_not_yield_is_still_told_it_is_busy()
    {
        _options = new PtzOptions { MinInterval = TimeSpan.Zero, DirectionGap = TimeSpan.Zero, ScriptWait = TimeSpan.FromMilliseconds(200) };
        using PtzScriptHandle save = await Actor.BeginScriptAsync(CancellationToken.None);

        PtzProblemException busy = await Assert.ThrowsAsync<PtzProblemException>(() => Actor.BeginScriptAsync(CancellationToken.None, yieldsToMoves: true));

        Assert.Equal(409, busy.Status);
        Assert.False(save.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task A_script_that_runs_past_its_limit_says_it_timed_out_and_not_that_it_was_taken_over()
    {
        using PtzScriptHandle script = await Actor.BeginScriptAsync(CancellationToken.None, TimeSpan.FromSeconds(1), yieldsToMoves: true);
        await _time.UntilAsync(time => time.ActiveTimers >= 1);

        _time.Advance(TimeSpan.FromSeconds(1));
        await IdleAsync();

        Assert.True(script.Token.IsCancellationRequested);
        Assert.True(script.TimedOut);
    }

    [Fact]
    public async Task A_person_s_move_takes_over_from_a_step_or_a_preset_travel_but_not_from_a_script_that_does_not_yield()
    {
        using (PtzScriptHandle step = await Actor.BeginScriptAsync(CancellationToken.None, yieldsToMoves: true))
        {
            Task<bool> move = Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
            Assert.True(step.Token.IsCancellationRequested);
            step.Dispose();
            Assert.True(await move.WaitAsync(TimeSpan.FromSeconds(30)));
        }

        using PtzScriptHandle save = await Actor.BeginScriptAsync(CancellationToken.None);
        Task<bool> held = Actor.MoveAsync(new PtzVelocity(-1, 0, 0), Half, 1, CancellationToken.None);
        Assert.False(save.Token.IsCancellationRequested);
        save.Dispose();
        Assert.True(await held.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task A_pulse_a_script_gave_up_on_is_stopped_once_more_when_it_lands()
    {
        var landing = new TaskCompletionSource();
        using (PtzScriptHandle script = await Actor.BeginScriptAsync(CancellationToken.None, yieldsToMoves: true))
        {
            script.MayStillLand(landing.Task);
        }

        await IdleAsync();
        int before = _camera.Stops;
        landing.SetResult();
        await IdleAsync();

        Assert.Equal(before + 1, _camera.Stops);
    }

    [Fact]
    public async Task A_pulse_a_script_gave_up_on_does_not_stop_a_move_that_came_after_it_when_it_lands()
    {
        var landing = new TaskCompletionSource();
        using (PtzScriptHandle script = await Actor.BeginScriptAsync(CancellationToken.None, yieldsToMoves: true))
        {
            script.MayStillLand(landing.Task);
        }

        await IdleAsync();
        Assert.True(await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None));
        await IdleAsync();
        int before = _camera.Stops;
        landing.SetResult();
        await IdleAsync();

        // The person's move came after the script: the late landing is theirs to stop, not the box's.
        Assert.Equal(before, _camera.Stops);
    }

    // ---- sends that do not come back

    [Fact]
    public async Task A_move_that_hangs_is_given_up_on_and_the_camera_is_stopped_and_stopped_again_for_the_one_that_can_still_arrive()
    {
        _camera.MoveHangs = new TaskCompletionSource();
        Task<bool> move = Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        await HungAsync();

        await StepAsync(_options.SendTimeout);

        await Assert.ThrowsAnyAsync<Exception>(() => move);
        Assert.Equal(1, _camera.Stops);
        await StepAsync(_options.TickInterval);
        Assert.Equal(2, _camera.Stops);
        await StepAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(2, _camera.Stops);
        Assert.False(Actor.MayBeMoving);
    }

    [Fact]
    public async Task A_move_that_ignores_its_token_and_never_comes_back_cannot_hold_the_loop()
    {
        _camera.MoveIgnores = new TaskCompletionSource();
        Task<bool> move = Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        await HungAsync();

        await StepAsync(_options.SendTimeout);

        await Assert.ThrowsAsync<TimeoutException>(() => move);
        Assert.Equal(1, _camera.Stops);
        Assert.True(Actor.MayBeMoving);
        _camera.MoveIgnores = null;
        Assert.True(await Actor.MoveAsync(new PtzVelocity(-1, 0, 0), Half, 1, CancellationToken.None));
        await Actor.StopAsync(CancellationToken.None);
        Assert.False(Actor.IsDead);
    }

    [Fact]
    public async Task A_stop_does_not_wait_behind_a_send_that_hangs_and_the_loop_goes_on()
    {
        _camera.MoveIgnores = new TaskCompletionSource();
        Task<bool> move = Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        await HungAsync();

        await Actor.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(await move.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.True(_camera.Stops >= 1);
        _camera.MoveIgnores.SetResult();
        Assert.True(await Actor.MoveAsync(new PtzVelocity(-1, 0, 0), Half, 1, CancellationToken.None));
        Assert.False(Actor.IsDead);
    }

    [Fact]
    public async Task A_stop_that_does_not_come_back_is_given_up_on_and_tried_again()
    {
        _camera.StopIgnores = new TaskCompletionSource();
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        Task stop = Actor.StopAsync(CancellationToken.None);
        await HungAsync();

        await StepAsync(_options.StopSendTimeout);

        await Assert.ThrowsAsync<TimeoutException>(() => stop);
        _camera.StopIgnores = null;
        for (int i = 0; i < 20 && _camera.Stops == 0; i++)
        {
            await StepAsync(TimeSpan.FromMilliseconds(250));
        }

        Assert.Equal(1, _camera.Stops);
        Assert.False(Actor.MayBeMoving);
    }

    [Fact]
    public async Task A_stop_that_fails_is_tried_again_until_it_goes_through()
    {
        _camera.StopFailures = 3;
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);

        for (int i = 0; i < 40 && _camera.Stops == 0; i++)
        {
            await StepAsync(TimeSpan.FromMilliseconds(250));
        }

        Assert.Equal(1, _camera.Stops);
        Assert.Equal(4, _camera.StopAttempts);
        Assert.Single(_camera.Logs);
        Assert.Equal([4], _camera.Recovered);
        Assert.False(Actor.MayBeMoving);
    }

    [Fact]
    public void A_move_may_take_three_seconds_and_a_stop_two_and_a_half_by_default_and_a_failed_stop_backs_off_up_to_five_seconds()
    {
        var defaults = new PtzOptions();

        Assert.Equal(TimeSpan.FromSeconds(3), defaults.SendTimeout);
        Assert.Equal(TimeSpan.FromSeconds(2.5), defaults.StopSendTimeout);
        Assert.Equal(TimeSpan.FromSeconds(5), defaults.StopBackoffMax);
        Assert.Equal(TimeSpan.FromSeconds(60), defaults.StopAlertAfter);
    }

    [Fact]
    public async Task A_send_is_given_up_on_only_after_the_send_timeout_option()
    {
        _options = new PtzOptions { MinInterval = TimeSpan.Zero, ScriptWait = TimeSpan.FromSeconds(30), SendTimeout = TimeSpan.FromSeconds(8) };
        _camera.MoveIgnores = new TaskCompletionSource();
        Task<bool> move = Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        await HungAsync();

        // The loop is inside the send, so it is not idle until the limit: the clock is moved without waiting for it.
        _time.Advance(TimeSpan.FromSeconds(7));
        await HungAsync();
        Assert.False(move.IsCompleted);
        _time.Advance(TimeSpan.FromSeconds(1.5));

        await Assert.ThrowsAsync<TimeoutException>(() => move);
    }

    [Fact]
    public async Task A_lost_clients_camera_is_stopped_within_the_moves_limit_and_the_stops_whose_sum_is_the_documented_bound()
    {
        Assert.Equal(TimeSpan.FromSeconds(5.5), _options.SendTimeout + _options.StopSendTimeout);
        _camera.MoveIgnores = new TaskCompletionSource();
        Task<bool> move = Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        await HungAsync();

        // The client is gone and the move's send hangs: at the move's limit it is given up on and the stop goes out, in this much time at the most.
        await StepAsync(_options.SendTimeout);

        await Assert.ThrowsAsync<TimeoutException>(() => move);
        Assert.Equal(1, _camera.Stops);
        Assert.Equal(_options.SendTimeout, TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task A_stop_that_hangs_behind_a_lost_clients_move_is_given_up_on_by_the_documented_bound()
    {
        _camera.MoveIgnores = new TaskCompletionSource();
        _camera.StopIgnores = new TaskCompletionSource();
        Task<bool> move = Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        await HungAsync();
        _time.Advance(_options.SendTimeout);
        await Assert.ThrowsAsync<TimeoutException>(() => move);
        await _time.UntilAsync(_ => _camera.StopAttempts >= 1);

        // The stop is being waited for; at its own limit, 5.5 s from the start, it is given up on and the loop is free.
        await StepAsync(_options.StopSendTimeout);

        Assert.Equal(0, _camera.Stops);
        Assert.Equal(1, _camera.StopAttempts);
    }

    [Fact]
    public async Task A_stop_decided_while_a_move_waits_for_a_slow_session_means_the_move_is_never_sent_and_the_stop_goes_when_the_session_is_ready()
    {
        _camera.Opening = new TaskCompletionSource();
        Task<bool> move = Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        await _camera.PrepareStarted.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Task stop = Actor.StopAsync(CancellationToken.None);

        Assert.False(await move.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.False(stop.IsCompleted);
        Assert.Equal(0, _camera.StopAttempts);

        _camera.Opening.SetResult();
        await stop.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Empty(_camera.Moves);
        Assert.Equal(1, _camera.Stops);
    }

    [Fact]
    public async Task A_slow_session_is_no_part_of_a_moves_time()
    {
        _camera.Opening = new TaskCompletionSource();
        Task<bool> move = Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        await Task.Yield();

        _time.Advance(TimeSpan.FromSeconds(20));
        Assert.False(move.IsCompleted);
        _camera.Opening.SetResult();

        Assert.True(await move.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Single(_camera.Moves);
    }

    [Fact]
    public async Task A_run_of_failed_stops_goes_on_across_a_handover_with_no_new_line_and_the_same_minute()
    {
        _options = new PtzOptions { MinInterval = TimeSpan.Zero, ScriptWait = TimeSpan.FromSeconds(30), SendTimeout = TimeSpan.FromMilliseconds(300) };
        _camera.StopFailures = int.MaxValue;
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        for (int i = 0; i < 4 * 40; i++)
        {
            await StepAsync(TimeSpan.FromMilliseconds(250));
        }

        Assert.Single(_camera.Logs);
        Actor.KillLoop();
        await Actor.LoopEnded.WaitAsync(TimeSpan.FromSeconds(30));
        await using var after = new PtzCameraActor("gate", _options, _time, _camera.Move, _camera.Stop, (_, kind) => _camera.Logs.Enqueue(kind), Actor, (_, tries) => _camera.Recovered.Enqueue(tries), _alerts, _camera.Prepare);
        await after.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30));

        for (int i = 0; i < 4 * 15; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(250));
            await after.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30));
        }

        // 55 s since the first failure: the timer was not started again by the new actor.
        Assert.Empty(_alerts.Current());
        for (int i = 0; i < 4 * 15; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(250));
            await after.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30));
        }

        Assert.Single(_alerts.Current());
        Assert.Single(_camera.Logs);
        _camera.StopFailures = 0;
        for (int i = 0; i < 4 * 8 && _camera.Stops == 0; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(250));
            await after.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30));
        }

        Assert.Equal(1, _camera.Stops);
        Assert.Single(_camera.Recovered);
        Assert.Single(_camera.Logs);
        Assert.Empty(_alerts.Current());
    }

    [Fact]
    public async Task A_run_of_failed_stops_that_ends_by_disposal_logs_one_closing_line_and_clears_the_alert()
    {
        _options = new PtzOptions { MinInterval = TimeSpan.Zero, ScriptWait = TimeSpan.FromSeconds(30), DisposeBound = TimeSpan.FromMilliseconds(200) };
        _camera.StopFailures = int.MaxValue;
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        for (int i = 0; i < 4 * 70; i++)
        {
            await StepAsync(TimeSpan.FromMilliseconds(250));
        }

        Assert.Single(_alerts.Current());
        Assert.Single(_camera.Logs);

        await Actor.DisposeAsync();

        Assert.Equal(2, _camera.Logs.Count);
        Assert.Matches("^stop-not-sent-after-[0-9]+-tries$", _camera.Logs.Last());
        Assert.Empty(_alerts.Current());
    }

    [Fact]
    public async Task A_stop_that_keeps_failing_backs_off_to_five_seconds_and_logs_one_line_and_then_the_number_of_tries()
    {
        _camera.StopFailures = int.MaxValue;
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);

        for (int i = 0; i < 4 * 20; i++)
        {
            await StepAsync(TimeSpan.FromMilliseconds(250));
        }

        int before = _camera.StopAttempts;
        for (int i = 0; i < 4 * 20; i++)
        {
            await StepAsync(TimeSpan.FromMilliseconds(250));
        }

        int inTwentySeconds = _camera.StopAttempts - before;
        Assert.InRange(inTwentySeconds, 3, 5);
        Assert.Single(_camera.Logs);
        Assert.Empty(_camera.Recovered);

        _camera.StopFailures = 0;
        for (int i = 0; i < 4 * 6 && _camera.Stops == 0; i++)
        {
            await StepAsync(TimeSpan.FromMilliseconds(250));
        }

        Assert.Equal(1, _camera.Stops);
        Assert.Single(_camera.Logs);
        Assert.Equal([_camera.StopAttempts], _camera.Recovered);
    }

    [Fact]
    public async Task A_stop_that_has_failed_for_a_minute_raises_the_alert_and_the_first_one_that_goes_through_ends_it()
    {
        _camera.StopFailures = int.MaxValue;
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);

        for (int i = 0; i < 4 * 55; i++)
        {
            await StepAsync(TimeSpan.FromMilliseconds(250));
        }

        Assert.Empty(_alerts.Current());
        for (int i = 0; i < 4 * 10; i++)
        {
            await StepAsync(TimeSpan.FromMilliseconds(250));
        }

        (string camera, DateTimeOffset since) = Assert.Single(_alerts.Current());
        Assert.Equal("gate", camera);
        Assert.True(_time.GetUtcNow() - since >= TimeSpan.FromSeconds(60));
        Assert.Single(_camera.Logs);

        _camera.StopFailures = 0;
        for (int i = 0; i < 4 * 6 && _camera.Stops == 0; i++)
        {
            await StepAsync(TimeSpan.FromMilliseconds(250));
        }

        Assert.Empty(_alerts.Current());
        Assert.Single(_camera.Recovered);
    }

    [Fact]
    public async Task A_stop_asked_for_by_a_person_that_cannot_be_sent_is_told_to_them_and_goes_on_being_tried()
    {
        _camera.StopFailures = 1;

        await Assert.ThrowsAsync<InvalidOperationException>(() => Actor.StopAsync(CancellationToken.None));
        for (int i = 0; i < 10 && _camera.Stops == 0; i++)
        {
            await StepAsync(TimeSpan.FromMilliseconds(250));
        }

        Assert.Equal(1, _camera.Stops);
    }

    [Fact]
    public async Task A_move_the_camera_refused_is_followed_by_a_stop()
    {
        using var failing = new PtzCameraActor("gate", _options, _time, (_, _, _, _) => throw new InvalidOperationException("refused"), _camera.Stop, (_, kind) => _camera.Logs.Enqueue(kind));

        await Assert.ThrowsAsync<InvalidOperationException>(() => failing.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None));
        await failing.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(1, _camera.Stops);
    }

    // ---- coalescing, zoom

    [Fact]
    public async Task Ten_moves_that_queue_behind_a_slow_one_send_only_the_newest()
    {
        _camera.MoveHangs = new TaskCompletionSource();
        Task<bool> first = Actor.MoveAsync(new PtzVelocity(0.1, 0, 0), Half, 1, CancellationToken.None);
        await _camera.MoveStarted.Task;

        var queued = new List<Task<bool>>();
        for (int i = 2; i <= 11; i++)
        {
            queued.Add(Actor.MoveAsync(new PtzVelocity(i / 10.0, 0, 0), Half, 1, CancellationToken.None));
        }

        _camera.MoveHangs.SetResult();
        _camera.MoveHangs = null;

        Assert.True(await first);
        bool[] sent = await Task.WhenAll(queued);
        Assert.Equal(2, _camera.Moves.Count);
        Assert.Equal(new PtzVelocity(1.1, 0, 0), _camera.Moves.Last());
        Assert.Equal(1, sent.Count(item => item));
        Assert.True(sent[^1]);
    }

    [Fact]
    public async Task A_zoom_that_is_let_go_in_a_pan_leaves_the_pan_going_and_it_is_stopped_at_its_own_time()
    {
        await Actor.MoveAsync(new PtzVelocity(0.5, 0, 0), TimeSpan.FromMilliseconds(800), 1, CancellationToken.None);
        await Actor.ZoomAsync(1, TimeSpan.FromMilliseconds(100), 1, CancellationToken.None);
        Assert.Equal(new PtzVelocity(0.5, 0, 1), _camera.Moves.Last());

        await Actor.ZoomAsync(0, TimeSpan.FromMilliseconds(100), 1, CancellationToken.None);

        Assert.Equal(new PtzVelocity(0.5, 0, 0), _camera.Moves.Last());
        Assert.Equal(0, _camera.Stops);
        await StepAsync(TimeSpan.FromMilliseconds(1000));
        Assert.Equal(0, _camera.Stops);
        await StepAsync(TimeSpan.FromMilliseconds(500));
        Assert.Equal(1, _camera.Stops);
    }

    [Fact]
    public async Task A_zoom_let_go_with_nothing_else_moving_is_a_stop()
    {
        await Actor.ZoomAsync(1, Half, 1, CancellationToken.None);

        await Actor.ZoomAsync(0, Half, 1, CancellationToken.None);
        await IdleAsync();

        Assert.Equal(1, _camera.Stops);
        Assert.Single(_camera.Moves);
    }

    [Fact]
    public async Task A_caller_who_gives_up_while_the_loop_is_held_has_its_move_dropped()
    {
        PtzScriptHandle script = await Actor.BeginScriptAsync(CancellationToken.None);
        using var gaveUp = new CancellationTokenSource();
        Task<bool> move = Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, gaveUp.Token);
        await gaveUp.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => move);
        script.Dispose();
        await IdleAsync();

        Assert.Empty(_camera.Moves);
    }

    // ---- scripts

    [Fact]
    public async Task A_stop_posted_during_a_script_cancels_it_and_the_camera_is_stopped_when_it_ends()
    {
        PtzScriptHandle script = await Actor.BeginScriptAsync(CancellationToken.None);
        Assert.False(script.Token.IsCancellationRequested);

        Actor.PostStop();

        Assert.True(script.Token.IsCancellationRequested);
        script.Dispose();
        await IdleAsync();
        Assert.True(_camera.Stops >= 1);
    }

    [Fact]
    public async Task A_script_that_ends_by_itself_is_followed_by_no_stop_and_one_that_starts_stops_what_was_moving()
    {
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);

        PtzScriptHandle script = await Actor.BeginScriptAsync(CancellationToken.None);
        Assert.Equal(1, _camera.Stops);
        script.Dispose();
        await StepAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(1, _camera.Stops);
    }

    /// <summary>A held move, then a refresh the camera is slow to answer: one more stop is owed after the next, since the refresh may still land.</summary>
    private async Task OweOneMoreStopAsync()
    {
        _options = new PtzOptions { DirectionGap = TimeSpan.Zero, ScriptWait = TimeSpan.FromSeconds(30), HeldRefresh = TimeSpan.FromMilliseconds(200) };
        TimeSpan second = TimeSpan.FromSeconds(1);
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), second, 1, CancellationToken.None);
        await StepAsync(TimeSpan.FromMilliseconds(300));
        _camera.MoveIgnores = new TaskCompletionSource();
        Task<bool> refresh = Actor.MoveAsync(new PtzVelocity(1, 0, 0), second, 1, CancellationToken.None);
        await _time.UntilAsync(time => _camera.Moves.Count == 2);
        await HungAsync();
        _time.Advance(_options.SendTimeout);
        Assert.True(await refresh.WaitAsync(TimeSpan.FromSeconds(30)));
        _camera.MoveIgnores.SetResult();
    }

    [Fact]
    public async Task A_stop_still_owed_for_a_slow_move_is_not_sent_after_a_script_whose_own_move_the_camera_answered()
    {
        await OweOneMoreStopAsync();

        // A preset travel: the camera is stopped once before it, and answers the travel.
        PtzScriptHandle script = await Actor.BeginScriptAsync(CancellationToken.None, yieldsToMoves: true);
        Assert.Equal(1, _camera.Stops);
        script.Moved();
        script.Dispose();
        await IdleAsync();

        // The travel is the camera's last word: the stop that was owed would cut it short.
        await StepAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, _camera.StopAttempts);
        Assert.False(Actor.MayBeMoving);
    }

    [Fact]
    public async Task A_stop_that_failed_before_a_script_is_not_tried_again_after_the_scripts_answered_move_and_its_alert_goes()
    {
        // A camera whose stop does not answer in time (as a Dahua's often does): the stop before the preset travel fails, and the alert is up at once.
        _options = new PtzOptions { MinInterval = TimeSpan.Zero, DirectionGap = TimeSpan.Zero, ScriptWait = TimeSpan.FromSeconds(30), StopAlertAfter = TimeSpan.Zero };
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        _camera.StopFailures = 1;
        PtzScriptHandle script = await Actor.BeginScriptAsync(CancellationToken.None, yieldsToMoves: true);
        Assert.Equal(1, _camera.StopAttempts);
        Assert.Single(_alerts.Current());
        script.Moved();
        script.Dispose();
        await IdleAsync();

        await StepAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, _camera.StopAttempts);
        Assert.False(Actor.MayBeMoving);
        Assert.Empty(_alerts.Current());
        Assert.Equal([1], _camera.Superseded.ToArray());
    }

    [Fact]
    public async Task A_stop_still_owed_is_sent_after_a_script_that_never_moved_the_camera()
    {
        await OweOneMoreStopAsync();

        // A preset save, or a travel that failed before its move: the move before it may still be landing, so the owed stop goes out.
        PtzScriptHandle script = await Actor.BeginScriptAsync(CancellationToken.None, yieldsToMoves: true);
        script.Dispose();
        await IdleAsync();
        await StepAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(2, _camera.Stops);
        Assert.False(Actor.MayBeMoving);
    }

    [Fact]
    public async Task A_move_that_arrives_during_a_script_waits_and_after_the_wait_is_turned_away()
    {
        // The two tests that want the wait to run out: the product waits on the real clock there, so these keep it short.
        _options = new PtzOptions { MinInterval = TimeSpan.Zero, ScriptWait = TimeSpan.FromMilliseconds(100) };
        PtzScriptHandle script = await Actor.BeginScriptAsync(CancellationToken.None);

        PtzProblemException busy = await Assert.ThrowsAsync<PtzProblemException>(() => Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None));
        script.Dispose();
        await IdleAsync();

        Assert.Equal(409, busy.Status);
        Assert.Empty(_camera.Moves);
    }

    [Fact]
    public async Task A_second_script_waits_for_the_first_and_then_goes_on_or_is_turned_away()
    {
        _options = new PtzOptions { MinInterval = TimeSpan.Zero, ScriptWait = TimeSpan.FromSeconds(30) };
        PtzScriptHandle first = await Actor.BeginScriptAsync(CancellationToken.None);
        Task<PtzScriptHandle> second = Actor.BeginScriptAsync(CancellationToken.None);
        await Task.Yield();
        Assert.False(second.IsCompleted);
        first.Dispose();
        using PtzScriptHandle ran = await second.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(ran.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task A_second_script_is_turned_away_after_the_wait()
    {
        _options = new PtzOptions { MinInterval = TimeSpan.Zero, ScriptWait = TimeSpan.FromMilliseconds(100) };
        PtzScriptHandle first = await Actor.BeginScriptAsync(CancellationToken.None);

        PtzProblemException busy = await Assert.ThrowsAsync<PtzProblemException>(() => Actor.BeginScriptAsync(CancellationToken.None));
        first.Dispose();
        await IdleAsync();

        Assert.Equal(409, busy.Status);
    }

    [Fact]
    public async Task A_script_whose_caller_gave_up_while_it_waited_is_let_go_and_does_not_hold_the_loop()
    {
        _options = new PtzOptions { MinInterval = TimeSpan.Zero, ScriptWait = TimeSpan.FromSeconds(30) };
        PtzScriptHandle first = await Actor.BeginScriptAsync(CancellationToken.None);
        using var gaveUp = new CancellationTokenSource();
        Task<PtzScriptHandle> second = Actor.BeginScriptAsync(gaveUp.Token);
        await gaveUp.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);

        first.Dispose();
        await IdleAsync();

        Assert.True(await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None));
    }

    [Fact]
    public async Task A_script_that_is_never_given_back_is_cancelled_at_its_limit_and_the_loop_goes_on()
    {
        PtzScriptHandle forgotten = await Actor.BeginScriptAsync(CancellationToken.None, TimeSpan.FromSeconds(5));
        Task idle = Actor.WhenIdleAsync();
        await _time.UntilAsync(time => time.ActiveTimers >= 1);
        Assert.False(idle.IsCompleted);

        _time.Advance(TimeSpan.FromSeconds(5));

        await idle.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(forgotten.Token.IsCancellationRequested);
        Assert.True(_camera.Stops >= 1);
        Assert.True(await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None));
        forgotten.Dispose();
    }

    // ---- leases

    [Fact]
    public async Task A_lease_that_ran_out_stops_the_camera_only_if_no_newer_lease_made_the_move()
    {
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), TimeSpan.FromSeconds(1), 5, CancellationToken.None);

        Actor.PostLeaseExpired(4);
        await IdleAsync();
        Assert.Equal(0, _camera.Stops);
        Actor.PostLeaseExpired(5);
        await IdleAsync();

        Assert.Equal(1, _camera.Stops);
    }

    // ---- the loop and its end

    [Fact]
    public async Task A_message_that_fails_is_failed_on_its_own_and_the_loop_goes_on()
    {
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        int thrown = 0;
        Actor.FaultInjection = kind =>
        {
            if (kind == "StopCommand" && Interlocked.Increment(ref thrown) == 1)
            {
                throw new InvalidOperationException("boom");
            }
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => Actor.StopAsync(CancellationToken.None));
        Assert.False(Actor.IsDead);
        Assert.True(await Actor.MoveAsync(new PtzVelocity(-1, 0, 0), Half, 1, CancellationToken.None));
        await Actor.StopAsync(CancellationToken.None);

        Assert.Equal(1, _camera.Stops);
        Assert.False(Actor.IsDead);
        Assert.Contains("InvalidOperationException", _camera.Logs);
    }

    [Fact]
    public async Task A_logger_that_throws_does_not_end_the_loop()
    {
        using var noisy = new PtzCameraActor("gate", _options, _time, _camera.Move, _camera.Stop, (_, _) => throw new InvalidOperationException("log"));
        _camera.StopFailures = 1;

        await Assert.ThrowsAsync<InvalidOperationException>(() => noisy.StopAsync(CancellationToken.None));

        Assert.False(noisy.IsDead);
        await noisy.StopAsync(CancellationToken.None);
        Assert.Equal(1, _camera.Stops);
    }

    [Fact]
    public async Task A_loop_that_ends_sends_a_last_stop_is_dead_and_refuses_what_is_posted_to_it()
    {
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);

        Actor.KillLoop();
        await Actor.LoopEnded.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(Actor.IsDead);
        Assert.Equal(1, _camera.Stops);
        Assert.Throws<PtzActorDeadException>(() => Actor.PostStop());
        await Assert.ThrowsAsync<PtzActorDeadException>(() => Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None));
        await Assert.ThrowsAsync<PtzActorDeadException>(() => Actor.BeginScriptAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Whatever_waited_in_the_queue_of_a_loop_that_ended_is_told_so()
    {
        PtzScriptHandle script = await Actor.BeginScriptAsync(CancellationToken.None);
        Actor.KillLoop();
        Task<bool> waiting = Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);

        script.Dispose();
        await Actor.LoopEnded.WaitAsync(TimeSpan.FromSeconds(30));

        await Assert.ThrowsAsync<PtzActorDeadException>(() => waiting);
    }

    [Fact]
    public async Task An_actor_that_is_disposed_sends_a_last_stop_if_the_camera_may_be_moving_and_none_if_not()
    {
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);

        await Actor.DisposeAsync();

        Assert.Equal(1, _camera.Stops);
        var quiet = new PtzCameraActor("yard", _options, _time, _camera.Move, _camera.Stop, (_, _) => { });
        await quiet.DisposeAsync();
        Assert.Equal(1, _camera.Stops);
    }

    [Fact]
    public async Task Disposal_cancels_a_running_script_and_does_not_wait_for_it()
    {
        PtzScriptHandle script = await Actor.BeginScriptAsync(CancellationToken.None);

        await Actor.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(script.Token.IsCancellationRequested);
        Assert.True(_camera.Stops >= 1);
        script.Dispose();
    }

    [Fact]
    public async Task Disposal_through_a_send_that_hangs_still_ends_and_stops_the_camera()
    {
        _camera.MoveIgnores = new TaskCompletionSource();
        Task<bool> move = Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        await HungAsync();
        ValueTask dispose = Actor.DisposeAsync();

        _time.Advance(_options.SendTimeout);
        await dispose.AsTask().WaitAsync(TimeSpan.FromSeconds(30));

        await Assert.ThrowsAsync<TimeoutException>(() => move);
        Assert.True(_camera.Stops >= 1);
    }

    [Fact]
    public async Task Disposal_with_a_stop_that_hangs_ends_within_its_bound()
    {
        _options = new PtzOptions { MinInterval = TimeSpan.Zero, DisposeBound = TimeSpan.FromMilliseconds(300), ScriptWait = TimeSpan.FromSeconds(30) };
        _camera.StopIgnores = new TaskCompletionSource();
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);

        await Actor.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(0, _camera.Stops);
        Assert.True(_camera.StopAttempts >= 1);
    }

    [Fact]
    public async Task Disposal_honours_the_one_more_stop_a_move_given_up_on_calls_for()
    {
        _camera.MoveHangs = new TaskCompletionSource();
        Task<bool> move = Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        await HungAsync();
        _time.Advance(_options.SendTimeout);
        await Assert.ThrowsAnyAsync<Exception>(() => move);
        await IdleAsync();
        Assert.Equal(1, _camera.Stops);

        await Actor.DisposeAsync();

        Assert.Equal(2, _camera.Stops);
    }

    [Fact]
    public async Task Cameras_have_actors_of_their_own_and_one_that_hangs_holds_back_none_of_the_others()
    {
        var hung = new Camera { MoveIgnores = new TaskCompletionSource() };
        var fine = new Camera();
        await using var slow = new PtzCameraActor("slow", _options, _time, hung.Move, hung.Stop, (_, _) => { });
        await using var quick = new PtzCameraActor("quick", _options, _time, fine.Move, fine.Stop, (_, _) => { });
        Task<bool> stuck = slow.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        await hung.MoveStarted.Task;
        await HungAsync();

        Assert.True(await quick.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None));
        await quick.StopAsync(CancellationToken.None);

        Assert.Equal(1, fine.Stops);
        _time.Advance(_options.SendTimeout);
        await Assert.ThrowsAsync<TimeoutException>(() => stuck);
        hung.ReleaseAll();
    }

    // ---- the handover between an actor that ended and the one that follows

    /// <summary>An actor whose loop ended while its last stop did not get through: the camera may still be moving.</summary>
    private async Task<PtzCameraActor> LeftMovingAsync(Camera camera)
    {
        camera.StopIgnores = new TaskCompletionSource();
        var before = new PtzCameraActor("gate", _options, _time, camera.Move, camera.Stop, (_, _) => { });
        await before.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        before.KillLoop();
        while (!before.LoopEnded.IsCompleted)
        {
            _time.Advance(_options.SendTimeout);
            await Task.WhenAny(before.LoopEnded, Task.Delay(20));
        }

        Assert.True(before.MayBeMoving);
        return before;
    }

    [Fact]
    public async Task A_successor_that_inherits_may_be_moving_stops_the_camera_at_once()
    {
        var first = new Camera();
        PtzCameraActor before = await LeftMovingAsync(first);
        var second = new Camera();

        await using var after = new PtzCameraActor("gate", _options, _time, second.Move, second.Stop, (_, _) => { }, before);
        await after.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(1, second.Stops);
        Assert.False(after.MayBeMoving);
        first.ReleaseAll();
    }

    [Fact]
    public async Task A_successor_of_an_actor_that_stopped_cleanly_sends_nothing()
    {
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        Actor.KillLoop();
        await Actor.LoopEnded.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(Actor.MayBeMoving);
        var second = new Camera();

        await using var after = new PtzCameraActor("gate", _options, _time, second.Move, second.Stop, (_, _) => { }, Actor);
        await after.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(0, second.StopAttempts);
    }

    [Fact]
    public async Task A_successor_sends_nothing_until_the_loop_before_it_is_gone()
    {
        var first = new Camera { StopIgnores = new TaskCompletionSource() };
        await using var before = new PtzCameraActor("gate", _options, _time, first.Move, first.Stop, (_, _) => { });
        await before.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        before.KillLoop();
        await _time.UntilAsync(time => time.ActiveTimers >= 1);
        var second = new Camera();
        await using var after = new PtzCameraActor("gate", _options, _time, second.Move, second.Stop, (_, _) => { }, before);

        Task<bool> waiting = after.MoveAsync(new PtzVelocity(-1, 0, 0), Half, 2, CancellationToken.None);
        await Task.Delay(150);
        Assert.False(waiting.IsCompleted);
        Assert.Empty(second.Moves);

        while (!before.LoopEnded.IsCompleted)
        {
            _time.Advance(_options.SendTimeout);
            await Task.WhenAny(before.LoopEnded, Task.Delay(20));
        }

        Assert.True(await waiting.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Single(second.Moves);
        first.ReleaseAll();
    }

    [Fact]
    public async Task A_successor_goes_on_after_its_bound_when_the_loop_before_it_does_not_end_and_stops_the_camera()
    {
        _options = new PtzOptions { MinInterval = TimeSpan.Zero, HandoverBound = TimeSpan.FromMilliseconds(200), ScriptWait = TimeSpan.FromSeconds(30) };
        var first = new Camera { StopIgnores = new TaskCompletionSource() };
        await using var before = new PtzCameraActor("gate", _options, _time, first.Move, first.Stop, (_, _) => { });
        await before.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        before.KillLoop();
        await _time.UntilAsync(time => time.ActiveTimers >= 1);
        var second = new Camera();

        await using var after = new PtzCameraActor("gate", _options, _time, second.Move, second.Stop, (_, _) => { }, before);
        await second.StopSeen.Task.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(before.LoopEnded.IsCompleted);
        first.ReleaseAll();
    }

    // ---- scripts and disposal

    [Fact]
    public void A_script_handle_taken_after_the_script_ended_is_a_script_that_is_over()
    {
        var cancel = new CancellationTokenSource();
        var release = new TaskCompletionSource();
        cancel.Dispose();

        using var handle = new PtzScriptHandle(cancel, release, CancellationToken.None);

        Assert.True(handle.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task Disposal_cancels_the_scripts_that_wait_as_well_as_the_one_that_runs()
    {
        _options = new PtzOptions { MinInterval = TimeSpan.Zero, ScriptWait = TimeSpan.FromSeconds(30) };
        PtzScriptHandle running = await Actor.BeginScriptAsync(CancellationToken.None);
        Task<PtzScriptHandle> queued = Actor.BeginScriptAsync(CancellationToken.None);

        await Actor.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(running.Token.IsCancellationRequested);
        try
        {
            using PtzScriptHandle second = await queued.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(second.Token.IsCancellationRequested);
        }
        catch (PtzActorDeadException)
        {
            // Turned away: as good.
        }

        running.Dispose();
    }

    [Fact]
    public async Task Disposal_of_an_actor_that_is_already_dead_waits_for_its_loop()
    {
        Actor.KillLoop();
        await Actor.LoopEnded.WaitAsync(TimeSpan.FromSeconds(30));

        await Actor.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));
        await Actor.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(Actor.LoopEnded.IsCompleted);
    }
}
