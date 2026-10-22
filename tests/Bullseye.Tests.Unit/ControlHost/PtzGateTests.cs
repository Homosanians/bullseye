using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>Moves held to ten a second with a burst coalesced to the latest, and the open sessions kept per camera.</summary>
public class PtzGateTests
{
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 22, 8, 0, 0, TimeSpan.Zero));
    private readonly List<string> _sent = [];

    private PtzCommandGate Gate() => new(_time, new PtzOptions());

    private Func<CancellationToken, Task> Send(string name) => _ =>
    {
        lock (_sent)
        {
            _sent.Add(name);
        }

        return Task.CompletedTask;
    };

    [Fact]
    public async Task The_first_command_is_sent_at_once_and_the_next_waits_for_the_tenth_of_a_second()
    {
        PtzCommandGate gate = Gate();
        Assert.True(await gate.RunAsync("gate", Send("a"), CancellationToken.None));

        Task<bool> second = gate.RunAsync("gate", Send("b"), CancellationToken.None);
        TimeSpan asked = await _time.NextDelayAsync();
        Assert.Equal(["a"], _sent);
        _time.Advance(asked);

        Assert.True(await second);
        Assert.Equal(["a", "b"], _sent);
        Assert.Equal(TimeSpan.FromMilliseconds(100), asked);
    }

    [Fact]
    public async Task A_burst_sends_the_first_and_the_latest_and_answers_the_rest_as_superseded()
    {
        PtzCommandGate gate = Gate();
        await gate.RunAsync("gate", Send("a"), CancellationToken.None);

        Task<bool> b = gate.RunAsync("gate", Send("b"), CancellationToken.None);
        Task<bool> c = gate.RunAsync("gate", Send("c"), CancellationToken.None);
        Task<bool> d = gate.RunAsync("gate", Send("d"), CancellationToken.None);
        _time.Advance(await _time.NextDelayAsync());

        Assert.False(await b);
        Assert.False(await c);
        Assert.True(await d);
        Assert.Equal(["a", "d"], _sent);
    }

    [Fact]
    public async Task Ten_commands_in_a_second_are_all_sent_when_they_arrive_ten_apart_and_no_more_than_ten_are_ever_sent()
    {
        PtzCommandGate gate = Gate();

        for (int i = 0; i < 10; i++)
        {
            Assert.True(await gate.RunAsync("gate", Send(i.ToString(System.Globalization.CultureInfo.InvariantCulture)), CancellationToken.None));
            _time.Advance(TimeSpan.FromMilliseconds(100));
        }

        Assert.Equal(10, _sent.Count);
    }

    [Fact]
    public async Task A_stop_drops_the_command_that_waits()
    {
        PtzCommandGate gate = Gate();
        await gate.RunAsync("gate", Send("a"), CancellationToken.None);
        Task<bool> waiting = gate.RunAsync("gate", Send("b"), CancellationToken.None);
        await _time.NextDelayAsync();

        gate.Cancel("gate");
        _time.Advance(TimeSpan.FromSeconds(1));

        Assert.False(await waiting);
        Assert.Equal(["a"], _sent);
    }

    [Fact]
    public async Task Two_cameras_do_not_hold_each_other()
    {
        PtzCommandGate gate = Gate();
        await gate.RunAsync("gate", Send("gate"), CancellationToken.None);

        Assert.True(await gate.RunAsync("yard", Send("yard"), CancellationToken.None));
        Assert.Equal(["gate", "yard"], _sent);
    }

    [Fact]
    public async Task A_command_that_fails_fails_for_its_own_caller_only()
    {
        PtzCommandGate gate = Gate();
        await Assert.ThrowsAsync<InvalidOperationException>(() => gate.RunAsync("gate", _ => throw new InvalidOperationException(), CancellationToken.None));

        Task<bool> next = gate.RunAsync("gate", Send("b"), CancellationToken.None);
        _time.Advance(await _time.NextDelayAsync());

        Assert.True(await next);
    }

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
            new PtzOptions());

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
}
