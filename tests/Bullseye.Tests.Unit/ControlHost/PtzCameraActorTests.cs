using System.Collections.Concurrent;
using Bullseye.Control.Host.Ptz;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The camera's actor on its own, against a camera made of two functions and a clock the test moves: what is sent, and when, for a lost client, a stale
/// stop, a hung move, a stop that fails, a burst of moves, a zoom let go, a script that is taken over, a lease that ran out and an end of the actor.
/// </summary>
public sealed class PtzCameraActorTests : IDisposable
{
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 22, 8, 0, 0, TimeSpan.Zero));
    private readonly Camera _camera = new();
    private readonly PtzOptions _options = new() { MinInterval = TimeSpan.Zero, ScriptWait = TimeSpan.FromMilliseconds(300) };
    private PtzCameraActor? _actor;

    private PtzCameraActor Actor => _actor ??= new PtzCameraActor("gate", _options, _time, _camera.Move, _camera.Stop, (_, kind) => _camera.Logs.Enqueue(kind));

    public void Dispose() => _actor?.Dispose();

    private sealed class Camera
    {
        private int _stops;
        private int _attempts;

        public ConcurrentQueue<PtzVelocity> Moves { get; } = new();

        public ConcurrentQueue<string> Logs { get; } = new();

        /// <summary>When set, a move waits for it (and ends when the send is given up on).</summary>
        public TaskCompletionSource? MoveHangs { get; set; }

        public int StopFailures { get; set; }

        public int Stops => Volatile.Read(ref _stops);

        public int StopAttempts => Volatile.Read(ref _attempts);

        public async Task Move(string id, PtzVelocity velocity, TimeSpan timeout, CancellationToken cancellationToken)
        {
            Moves.Enqueue(velocity);
            if (MoveHangs is { } hang)
            {
                await hang.Task.WaitAsync(cancellationToken);
            }
        }

        public Task Stop(string id, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _attempts);
            if (StopFailures > 0)
            {
                StopFailures--;
                throw new InvalidOperationException("no answer");
            }

            Interlocked.Increment(ref _stops);
            return Task.CompletedTask;
        }
    }

    private static async Task WaitForAsync(Func<bool> condition, string what)
    {
        for (int i = 0; i < 300 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), what);
    }

    /// <summary>Moves the clock by a step and gives the loop time to work.</summary>
    private async Task AdvanceAsync(TimeSpan by)
    {
        _time.Advance(by);
        await Task.Delay(60);
    }

    private static readonly TimeSpan Half = TimeSpan.FromMilliseconds(500);

    [Fact]
    public async Task A_move_followed_by_silence_is_stopped_when_its_time_is_up()
    {
        Assert.True(await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None));

        await AdvanceAsync(TimeSpan.FromMilliseconds(750));
        Assert.Equal(0, _camera.Stops);
        await AdvanceAsync(TimeSpan.FromMilliseconds(500));

        await WaitForAsync(() => _camera.Stops == 1, "the camera was left moving");
        await AdvanceAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(1, _camera.Stops);
        Assert.False(Actor.MayBeMoving);
    }

    [Fact]
    public async Task A_newer_move_puts_the_time_back()
    {
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        await AdvanceAsync(TimeSpan.FromMilliseconds(600));
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);

        await AdvanceAsync(TimeSpan.FromMilliseconds(600));
        Assert.Equal(0, _camera.Stops);
        await AdvanceAsync(TimeSpan.FromMilliseconds(600));

        await WaitForAsync(() => _camera.Stops == 1, "no stop after the last move");
    }

    [Fact]
    public async Task A_stop_that_is_posted_before_a_newer_move_leaves_the_camera_moving_and_no_stop_follows_the_move()
    {
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);

        Actor.PostStop();
        Task<bool> newer = Actor.MoveAsync(new PtzVelocity(-1, 0, 0), Half, 2, CancellationToken.None);
        Assert.True(await newer);
        await AdvanceAsync(TimeSpan.FromMilliseconds(300));

        Assert.Equal(1, _camera.Stops);
        Assert.Equal(new PtzVelocity(-1, 0, 0), _camera.Moves.Last());
        Assert.True(Actor.MayBeMoving);
    }

    [Fact]
    public async Task A_move_that_hangs_is_given_up_on_and_the_camera_is_stopped_and_stopped_again_for_the_one_that_can_still_arrive()
    {
        _camera.MoveHangs = new TaskCompletionSource();
        Task<bool> move = Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);
        await Task.Delay(100);
        Assert.False(move.IsCompleted);

        await AdvanceAsync(_options.SendTimeout);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => move);
        await WaitForAsync(() => _camera.Stops == 1, "no stop after a move that hung");
        await AdvanceAsync(_options.TickInterval);
        await WaitForAsync(() => _camera.Stops == 2, "no second stop for the request that can still arrive");
        await AdvanceAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(2, _camera.Stops);
        Assert.False(Actor.MayBeMoving);
    }

    [Fact]
    public async Task A_move_the_camera_refused_is_followed_by_a_stop()
    {
        _camera.MoveHangs = null;
        var failing = new PtzCameraActor("gate", _options, _time, (_, _, _, _) => throw new InvalidOperationException("refused"), _camera.Stop, (_, kind) => _camera.Logs.Enqueue(kind));
        using PtzCameraActor __ = failing;

        await Assert.ThrowsAsync<InvalidOperationException>(() => failing.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None));

        await WaitForAsync(() => _camera.Stops == 1, "no stop after a move that was refused");
    }

    [Fact]
    public async Task A_stop_that_fails_is_tried_again_until_it_goes_through()
    {
        _camera.StopFailures = 3;
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);

        for (int i = 0; i < 40 && _camera.Stops == 0; i++)
        {
            await AdvanceAsync(TimeSpan.FromMilliseconds(250));
        }

        Assert.Equal(1, _camera.Stops);
        Assert.Equal(4, _camera.StopAttempts);
        Assert.Equal(3, _camera.Logs.Count);
        Assert.False(Actor.MayBeMoving);
    }

    [Fact]
    public async Task A_stop_asked_for_by_a_person_that_cannot_be_sent_is_told_to_them_and_goes_on_being_tried()
    {
        _camera.StopFailures = 1;

        await Assert.ThrowsAsync<InvalidOperationException>(() => Actor.StopAsync(CancellationToken.None));
        for (int i = 0; i < 10 && _camera.Stops == 0; i++)
        {
            await AdvanceAsync(TimeSpan.FromMilliseconds(250));
        }

        Assert.Equal(1, _camera.Stops);
    }

    [Fact]
    public async Task Ten_moves_that_queue_behind_a_slow_one_send_only_the_newest()
    {
        _camera.MoveHangs = new TaskCompletionSource();
        Task<bool> first = Actor.MoveAsync(new PtzVelocity(0.1, 0, 0), Half, 1, CancellationToken.None);
        await WaitForAsync(() => _camera.Moves.Count == 1, "the first move was not sent");

        var queued = new List<Task<bool>>();
        for (int i = 2; i <= 11; i++)
        {
            queued.Add(Actor.MoveAsync(new PtzVelocity(i / 10.0, 0, 0), Half, 1, CancellationToken.None));
        }

        await Task.Delay(100);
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
        await AdvanceAsync(TimeSpan.FromMilliseconds(1000));
        Assert.Equal(0, _camera.Stops);
        await AdvanceAsync(TimeSpan.FromMilliseconds(500));
        await WaitForAsync(() => _camera.Stops == 1, "the pan was not stopped at its time");
    }

    [Fact]
    public async Task A_zoom_let_go_with_nothing_else_moving_is_a_stop()
    {
        await Actor.ZoomAsync(1, Half, 1, CancellationToken.None);

        await Actor.ZoomAsync(0, Half, 1, CancellationToken.None);

        await WaitForAsync(() => _camera.Stops == 1, "no stop after the zoom let go");
        Assert.Single(_camera.Moves);
    }

    [Fact]
    public async Task A_stop_posted_during_a_script_cancels_it_and_the_camera_is_stopped_when_it_ends()
    {
        PtzScriptHandle script = await Actor.BeginScriptAsync(CancellationToken.None);
        Assert.False(script.Token.IsCancellationRequested);

        Actor.PostStop();

        Assert.True(script.Token.IsCancellationRequested);
        script.Dispose();
        await WaitForAsync(() => _camera.Stops >= 1, "no stop after a script that was taken over");
    }

    [Fact]
    public async Task A_script_that_ends_by_itself_is_followed_by_no_stop_and_one_that_starts_stops_what_was_moving()
    {
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);

        PtzScriptHandle script = await Actor.BeginScriptAsync(CancellationToken.None);
        Assert.Equal(1, _camera.Stops);
        script.Dispose();
        await AdvanceAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(1, _camera.Stops);
    }

    [Fact]
    public async Task A_move_that_arrives_during_a_script_waits_and_after_the_wait_is_turned_away()
    {
        PtzScriptHandle script = await Actor.BeginScriptAsync(CancellationToken.None);

        PtzProblemException busy = await Assert.ThrowsAsync<PtzProblemException>(() => Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None));
        script.Dispose();

        Assert.Equal(409, busy.Status);
        await Task.Delay(100);
        Assert.Empty(_camera.Moves);
    }

    [Fact]
    public async Task A_second_script_waits_for_the_first_and_then_goes_on_or_is_turned_away()
    {
        PtzScriptHandle first = await Actor.BeginScriptAsync(CancellationToken.None);
        Task<PtzScriptHandle> second = Actor.BeginScriptAsync(CancellationToken.None);
        await Task.Delay(100);
        Assert.False(second.IsCompleted);
        first.Dispose();
        using PtzScriptHandle ran = await second.WaitAsync(TimeSpan.FromSeconds(5));

        PtzProblemException busy = await Assert.ThrowsAsync<PtzProblemException>(() => Actor.BeginScriptAsync(CancellationToken.None));

        Assert.Equal(409, busy.Status);
    }

    [Fact]
    public async Task A_lease_that_ran_out_stops_the_camera_only_if_no_newer_lease_made_the_move()
    {
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), TimeSpan.FromSeconds(1), 5, CancellationToken.None);

        Actor.PostLeaseExpired(4);
        await Task.Delay(100);
        Assert.Equal(0, _camera.Stops);
        Actor.PostLeaseExpired(5);

        await WaitForAsync(() => _camera.Stops == 1, "an expired lease was not stopped");
    }

    [Fact]
    public async Task An_actor_that_ends_sends_a_last_stop_if_the_camera_may_be_moving_and_none_if_not()
    {
        await Actor.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);

        Actor.Dispose();

        Assert.Equal(1, _camera.Stops);
        var quiet = new PtzCameraActor("yard", _options, _time, _camera.Move, _camera.Stop, (_, _) => { });
        quiet.Dispose();
        Assert.Equal(1, _camera.Stops);
    }

    [Fact]
    public async Task Cameras_have_actors_of_their_own_and_one_that_hangs_holds_back_none_of_the_others()
    {
        var hung = new Camera { MoveHangs = new TaskCompletionSource() };
        var fine = new Camera();
        using var slow = new PtzCameraActor("slow", _options, _time, hung.Move, hung.Stop, (_, _) => { });
        using var quick = new PtzCameraActor("quick", _options, _time, fine.Move, fine.Stop, (_, _) => { });
        Task<bool> stuck = slow.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None);

        Assert.True(await quick.MoveAsync(new PtzVelocity(1, 0, 0), Half, 1, CancellationToken.None));
        quick.PostStop();

        await WaitForAsync(() => fine.Stops == 1, "a hung camera held back another");
        await AdvanceAsync(_options.SendTimeout);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stuck);
    }
}
