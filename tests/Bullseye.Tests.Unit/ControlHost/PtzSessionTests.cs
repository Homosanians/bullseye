using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The open sessions kept per camera.</summary>
public class PtzSessionTests
{
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 22, 8, 0, 0, TimeSpan.Zero));

    // ---- sessions

    private sealed class FakePtz : IPtz
    {
        public PtzNode Node { get; } = new("node");

        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;

        public Task ContinuousMoveAsync(double pan, double tilt, double zoom, TimeSpan timeout, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(bool panTilt, bool zoom, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RelativeMoveAsync(PtzRelativeMove move, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task AbsoluteMoveAsync(PtzPosition position, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<PtzStatus> GetStatusAsync(CancellationToken cancellationToken) => Task.FromResult(new PtzStatus(null, PtzMoveState.Idle, PtzMoveState.Idle));

        public Task<IReadOnlyList<PtzPreset>> GetPresetsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<PtzPreset>>([]);

        public Task GotoPresetAsync(string token, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<string?> SetPresetAsync(string? name, string? token, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

        public Task RemovePresetAsync(string token, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task GotoHomeAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task SetHomeAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static PtzTarget Target(string password = "p") => new(new Uri("http://192.0.2.10/onvif/device_service"), "viewer", password, "main");

    [Fact]
    public async Task A_session_is_opened_once_and_used_again_until_it_has_been_idle_too_long()
    {
        int opened = 0;
        var made = new List<FakePtz>();
        using var sessions = new PtzSessions(
            (_, _) =>
            {
                opened++;
                var ptz = new FakePtz();
                made.Add(ptz);
                return Task.FromResult<OpenedPtz?>(new OpenedPtz(ptz, null));
            },
            _time,
            new PtzOptions { SessionIdle = TimeSpan.FromSeconds(60) });

        IPtz? first = await sessions.GetAsync("gate", Target(), CancellationToken.None);
        _time.Advance(TimeSpan.FromSeconds(30));
        IPtz? second = await sessions.GetAsync("gate", Target(), CancellationToken.None);
        _time.Advance(TimeSpan.FromSeconds(30));
        IPtz? third = await sessions.GetAsync("gate", Target(), CancellationToken.None);
        _time.Advance(TimeSpan.FromSeconds(61));
        IPtz? fourth = await sessions.GetAsync("gate", Target(), CancellationToken.None);

        Assert.Same(first, second);
        Assert.Same(first, third);
        Assert.NotSame(first, fourth);
        Assert.Equal(2, opened);
        Assert.True(made[0].Disposed);
    }

    [Fact]
    public async Task A_session_is_dropped_when_the_login_changed_or_it_is_invalidated()
    {
        int opened = 0;
        using var sessions = new PtzSessions((_, _) =>
        {
            opened++;
            return Task.FromResult<OpenedPtz?>(new OpenedPtz(new FakePtz(), null));
        }, _time, new PtzOptions());

        await sessions.GetAsync("gate", Target("one"), CancellationToken.None);
        await sessions.GetAsync("gate", Target("two"), CancellationToken.None);
        sessions.Invalidate("gate");
        await sessions.GetAsync("gate", Target("two"), CancellationToken.None);

        Assert.Equal(3, opened);
    }

    [Fact]
    public async Task A_caller_that_stops_waiting_for_a_slow_session_does_not_end_the_opening_and_the_next_caller_gets_the_session()
    {
        int opened = 0;
        CancellationToken seen = default;
        var release = new TaskCompletionSource();
        using var sessions = new PtzSessions(async (_, token) =>
        {
            opened++;
            seen = token;
            await release.Task.WaitAsync(token);
            return new OpenedPtz(new FakePtz(), null);
        }, _time, new PtzOptions());

        using var gaveUp = new CancellationTokenSource();
        Task<IPtz?> first = sessions.GetAsync("gate", Target(), gaveUp.Token);
        await gaveUp.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Task<IPtz?> second = sessions.GetAsync("gate", Target(), CancellationToken.None);
        release.SetResult();

        Assert.NotNull(await second);
        Assert.False(seen.IsCancellationRequested);
        Assert.Equal(1, opened);
        Assert.Equal(1, sessions.Open);
    }

    [Fact]
    public async Task A_camera_with_no_ptz_is_asked_again_and_two_requests_at_once_open_one_session()
    {
        int opened = 0;
        var release = new TaskCompletionSource();
        using var sessions = new PtzSessions(async (_, _) =>
        {
            opened++;
            await release.Task;
            return new OpenedPtz(new FakePtz(), null);
        }, _time, new PtzOptions());

        Task<IPtz?> a = sessions.GetAsync("gate", Target(), CancellationToken.None);
        Task<IPtz?> b = sessions.GetAsync("gate", Target(), CancellationToken.None);
        release.SetResult();

        Assert.Same(await a, await b);
        Assert.Equal(1, opened);

        using var none = new PtzSessions((_, _) => Task.FromResult<OpenedPtz?>(null), _time, new PtzOptions());
        Assert.Null(await none.GetAsync("gate", Target(), CancellationToken.None));
    }

    // ---- what an opening found, kept (PTZ round 2 review: a press after a pause paid the whole opening again)

    private static readonly PtzPlan Plan = new(new Uri("http://192.0.2.10/onvif/ptz_service"), "main", new PtzNode("node"));

    /// <summary>Sessions whose opening says what it found, and records what each opening was given.</summary>
    private PtzSessions Planned(List<PtzPlan?> given, PtzOptions? options = null) => new(
        (target, _) =>
        {
            given.Add(target.Reuse);
            return Task.FromResult<OpenedPtz?>(new OpenedPtz(new FakePtz(), null) { Plan = target.Reuse ?? Plan });
        },
        _time,
        options ?? new PtzOptions { SessionIdle = TimeSpan.FromMinutes(10) });

    [Fact]
    public async Task A_session_opened_again_after_a_pause_is_opened_from_what_the_first_opening_found()
    {
        var given = new List<PtzPlan?>();
        using PtzSessions sessions = Planned(given);
        await sessions.GetAsync("gate", Target(), CancellationToken.None);

        _time.Advance(TimeSpan.FromMinutes(11));
        await sessions.GetAsync("gate", Target(), CancellationToken.None);

        Assert.Equal([null, Plan], given);
    }

    [Fact]
    public async Task What_was_found_is_not_used_for_another_login_after_its_life_or_once_the_camera_failed()
    {
        var given = new List<PtzPlan?>();
        using PtzSessions sessions = Planned(given, new PtzOptions { SessionIdle = TimeSpan.FromMinutes(10), PlanLife = TimeSpan.FromMinutes(30) });
        await sessions.GetAsync("gate", Target(), CancellationToken.None);

        // Another login.
        sessions.Invalidate("gate");
        await sessions.GetAsync("gate", Target("other"), CancellationToken.None);

        // Past its life.
        _time.Advance(TimeSpan.FromMinutes(31));
        await sessions.GetAsync("gate", Target("other"), CancellationToken.None);

        // A refused login or no answer drops it.
        _time.Advance(TimeSpan.FromMinutes(11));
        sessions.Invalidate("gate");
        await sessions.GetAsync("gate", Target("other"), CancellationToken.None);

        Assert.Equal([null, null, null, null], given);
    }

    [Fact]
    public async Task A_session_opened_from_what_was_found_that_the_camera_turns_down_at_once_is_opened_from_the_start_next_time()
    {
        var given = new List<PtzPlan?>();
        using PtzSessions sessions = Planned(given);
        await sessions.GetAsync("gate", Target(), CancellationToken.None);
        _time.Advance(TimeSpan.FromMinutes(11));
        await sessions.GetAsync("gate", Target(), CancellationToken.None);

        // Its first command is refused (the profile is gone, say): the session and what was found go.
        sessions.Failed("gate");
        await sessions.GetAsync("gate", Target(), CancellationToken.None);

        Assert.Equal([null, Plan, null], given);
    }

    [Fact]
    public async Task A_session_opened_from_what_was_found_and_answered_once_is_kept_through_a_later_refusal()
    {
        var given = new List<PtzPlan?>();
        using PtzSessions sessions = Planned(given);
        await sessions.GetAsync("gate", Target(), CancellationToken.None);
        _time.Advance(TimeSpan.FromMinutes(11));
        await sessions.GetAsync("gate", Target(), CancellationToken.None);

        sessions.Answered("gate");
        sessions.Failed("gate");
        await sessions.GetAsync("gate", Target(), CancellationToken.None);

        Assert.Equal([null, Plan], given);
    }
}
