using System.Threading.Channels;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>What the AI host is told about each PTZ camera's home (1d D26), with the AI host in memory.</summary>
public sealed class PtzHomeTrackerTests
{
    private static readonly PtzCapabilities Reporting = PtzCapabilities.Untested with { CanReportPosition = true, CanAbsolute = true };

    private sealed record Rig(ControlHostFixture Host, FakeAiHost Ai, PtzHomeTracker Tracker) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();

        public PtzCommandFact Move(string camera) => new(camera, PtzCommandKind.Move, PtzOperation.Move, PtzHolder.Session("alice"), Host.Time.GetUtcNow());

        public PtzCommandFact Home(string camera, bool matches) => new(camera, PtzCommandKind.HomeReached, PtzOperation.GoHome, PtzHolder.Session("alice"), Host.Time.GetUtcNow(), matches);

        public PtzCommandFact Held(string camera) => new(camera, PtzCommandKind.Move, PtzOperation.Move, PtzHolder.Session("alice"), Host.Time.GetUtcNow(), Holds: TimeSpan.FromSeconds(5));

        public PtzCommandFact Stop(string camera) => new(camera, PtzCommandKind.Stop, PtzOperation.Stop, PtzHolder.Session("alice"), Host.Time.GetUtcNow());

        /// <summary>A second tracker on the same stores, with its own AI host in memory and the poll's reads from <paramref name="read"/>; a test drives its passes.</summary>
        public PtzHomeTracker Own(FakeAiHost ai, Func<string, CancellationToken, Task<bool?>> read, TimeProvider? time = null, Action? storesRead = null) => new(
            Host.Services.GetRequiredService<PtzService>(),
            Host.Services.GetRequiredService<PtzStore>(),
            Host.Services.GetRequiredService<PtzLeases>(),
            Host.Services.GetRequiredService<CameraStore>(),
            Host.Services.GetRequiredService<SettingsStore>(),
            ai,
            time ?? Host.Time,
            Host.Logs.CreateLogger("test"),
            read,
            storesRead);
    }

    /// <summary>
    /// The host's clock, which can be made to move on just before a timer is armed: the clock moving between the loop's read of it and the arming of its
    /// timer, as it does when another thread advances it in steps (each timer on the test clock is one) or on a busy machine.
    /// </summary>
    private sealed class ClockThatMovesWhileArming(Media.ManualTimeProvider inner) : TimeProvider
    {
        private long _moveOnArm;

        public Channel<TimeSpan> Armed { get; } = Channel.CreateUnbounded<TimeSpan>();

        public override long TimestampFrequency => inner.TimestampFrequency;

        /// <summary>The next timer armed moves the clock on by <paramref name="by"/> first.</summary>
        public void MoveOnNextArm(TimeSpan by) => Interlocked.Exchange(ref _moveOnArm, by.Ticks);

        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();

        public override long GetTimestamp() => inner.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime > TimeSpan.Zero && dueTime != Timeout.InfiniteTimeSpan && Interlocked.Exchange(ref _moveOnArm, 0) is > 0 and long by)
            {
                inner.Advance(TimeSpan.FromTicks(by));
            }

            ITimer timer = inner.CreateTimer(callback, state, dueTime, period);
            Armed.Writer.TryWrite(dueTime);
            return timer;
        }
    }

    private static async Task<Rig> RigAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        return new Rig(host, (FakeAiHost)host.Services.GetRequiredService<IAiHost>(), host.Services.GetRequiredService<PtzHomeTracker>());
    }

    private static void AddPtzCamera(Rig rig, string id, bool detection, PtzCapabilities? capabilities = null, bool storedHome = true)
    {
        MediaLinkTests.AddCamera(rig.Host, id);
        PtzStore ptz = rig.Host.Services.GetRequiredService<PtzStore>();
        if (capabilities is not null)
        {
            ptz.SaveCapabilities(id, capabilities);
        }

        if (storedHome)
        {
            ptz.Save(id, [new StoredPreset(PtzKeys.Home, PtzPresetKind.Position, "Home", new PtzPoint(0.1, 0.2, 0), null, null, false, rig.Host.Time.GetUtcNow())]);
        }

        if (detection)
        {
            rig.Host.Services.GetRequiredService<SettingsStore>().SaveCamera(id, new SettingsLayer { DetectionEnabled = true });
        }
    }

    [Fact]
    public async Task Each_change_is_sent_to_the_ai_host()
    {
        await using Rig rig = await RigAsync();
        AddPtzCamera(rig, "gate", detection: true, Reporting);
        AddPtzCamera(rig, "yard", detection: false, Reporting);

        rig.Tracker.Record(rig.Move("yard"));
        rig.Tracker.Record(rig.Move("gate"));
        await ClockRig.UntilAsync(() => rig.Ai.PtzStates.Contains(("gate", false, true)));

        // No new move for the settle time: no longer moving, still away.
        rig.Host.Time.Advance(PtzHomeState.SettleAfter);
        await ClockRig.UntilAsync(() => rig.Ai.PtzStates.Contains(("gate", false, false)));

        rig.Tracker.Record(rig.Home("gate", matches: true));
        await ClockRig.UntilAsync(() => rig.Ai.PtzStates.Contains(("gate", true, false)));

        // A fact that changes nothing is not sent; a camera with detection off is never sent.
        rig.Tracker.Record(rig.Home("gate", matches: true));
        await rig.Tracker.RunOnceAsync(CancellationToken.None);
        Assert.Equal([("gate", false, true), ("gate", false, false), ("gate", true, false)], rig.Ai.PtzStates);
        Assert.Equal(PtzHolder.Session("alice"), rig.Tracker.LastMove("gate")?.Holder);
    }

    [Fact]
    public async Task The_state_is_sent_again_after_a_reconnection()
    {
        await using Rig rig = await RigAsync();
        AddPtzCamera(rig, "gate", detection: true, Reporting);
        rig.Tracker.Record(rig.Home("gate", matches: true));
        await ClockRig.UntilAsync(() => rig.Ai.PtzStates.Count == 1);

        rig.Ai.RaiseConnected();

        await ClockRig.UntilAsync(() => rig.Ai.PtzStates.Count == 2);
        Assert.Equal(("gate", true, false), rig.Ai.PtzStates[1]);
    }

    [Fact]
    public async Task An_ai_host_that_does_not_answer_is_asked_again_on_the_next_pass_but_never_in_a_loop()
    {
        await using Rig rig = await RigAsync();
        AddPtzCamera(rig, "gate", detection: true, Reporting);
        rig.Ai.PtzUnavailable = true;

        rig.Tracker.Record(rig.Move("gate"));
        await ClockRig.UntilAsync(() => rig.Ai.PtzAttempts >= 1);

        // A wake already pending may be one more pass (one more try); after that nothing wakes the loop, and it does not try again by itself.
        await Task.Delay(200);
        int attempts = rig.Ai.PtzAttempts;
        await Task.Delay(300);
        Assert.Equal(attempts, rig.Ai.PtzAttempts);
        Assert.InRange(attempts, 1, 2);
        Assert.DoesNotContain(rig.Host.Logs.Lines, line => line.Level >= LogLevel.Warning && line.Message.Contains("PTZ", StringComparison.Ordinal));

        // A call that timed out on a live link raises no reconnection: the next pass tries once more.
        rig.Ai.PtzUnavailable = false;
        await rig.Tracker.RunOnceAsync(CancellationToken.None);
        Assert.Equal([("gate", false, true)], rig.Ai.PtzStates);
    }

    [Fact]
    public async Task A_held_joystick_move_is_one_move_to_the_ai_host_until_its_stop()
    {
        await using Rig rig = await RigAsync();
        AddPtzCamera(rig, "gate", detection: true, Reporting);

        // Held for ten seconds, refreshed every 2.5 s: longer than the settle time, shorter than the camera's timeout.
        for (int refresh = 0; refresh < 4; refresh++)
        {
            // Each refresh is passed on before the clock moves, so that no refresh can hide a state between two.
            rig.Tracker.Record(rig.Held("gate"));
            await rig.Tracker.RunOnceAsync(CancellationToken.None);
            rig.Host.Time.Advance(TimeSpan.FromSeconds(2.5));
            await rig.Tracker.RunOnceAsync(CancellationToken.None);
        }

        rig.Tracker.Record(rig.Stop("gate"));
        await rig.Tracker.RunOnceAsync(CancellationToken.None);
        rig.Host.Time.Advance(PtzHomeState.SettleAfter);
        await ClockRig.UntilAsync(() => rig.Ai.PtzStates.Count >= 2);
        await rig.Tracker.RunOnceAsync(CancellationToken.None);

        Assert.Equal([("gate", false, true), ("gate", false, false)], rig.Ai.PtzStates);
    }

    [Fact]
    public async Task A_held_move_with_no_stop_ends_when_the_cameras_timeout_runs_out()
    {
        await using Rig rig = await RigAsync();
        AddPtzCamera(rig, "gate", detection: true, Reporting);

        rig.Tracker.Record(rig.Held("gate"));
        await ClockRig.UntilAsync(() => rig.Ai.PtzStates.Count == 1);
        rig.Host.Time.Advance(TimeSpan.FromSeconds(5));
        await rig.Tracker.RunOnceAsync(CancellationToken.None);
        Assert.Equal([("gate", false, true)], rig.Ai.PtzStates);

        rig.Host.Time.Advance(PtzHomeState.SettleAfter);
        await ClockRig.UntilAsync(() => rig.Ai.PtzStates.Count == 2);
        Assert.Equal(("gate", false, false), rig.Ai.PtzStates[1]);
    }

    [Fact]
    public async Task A_read_that_hangs_on_one_camera_does_not_hold_back_another_cameras_move()
    {
        await using Rig rig = await RigAsync();
        AddPtzCamera(rig, "gate", detection: true, Reporting);
        AddPtzCamera(rig, "yard", detection: true, Reporting);
        var ai = new FakeAiHost();
        var hung = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using PtzHomeTracker tracker = rig.Own(ai, (camera, _) => camera == "gate" ? hung.Task : Task.FromResult<bool?>(true));

        // The first pass starts the poll: the gate's read never answers.
        await tracker.RunOnceAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        tracker.Record(rig.Move("yard"));
        await tracker.RunOnceAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains(("yard", false, true), ai.PtzStates);
        hung.SetResult(null);
    }

    [Fact]
    public async Task A_camera_whose_detection_is_switched_on_is_read_at_once_not_at_the_next_poll()
    {
        await using Rig rig = await RigAsync();
        AddPtzCamera(rig, "gate", detection: false, Reporting);
        var ai = new FakeAiHost();
        int reads = 0;
        using PtzHomeTracker tracker = rig.Own(ai, (_, _) =>
        {
            Interlocked.Increment(ref reads);
            return Task.FromResult<bool?>(true);
        });
        await tracker.RunOnceAsync(CancellationToken.None);
        Assert.Equal(0, Volatile.Read(ref reads));

        rig.Host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { DetectionEnabled = true });
        await tracker.RunOnceAsync(CancellationToken.None);

        await ClockRig.UntilAsync(() => Volatile.Read(ref reads) == 1);
        await ClockRig.UntilAsync(() => ai.PtzStates.Contains(("gate", true, false)));
    }

    [Fact]
    public async Task A_deleted_camera_is_forgotten()
    {
        await using Rig rig = await RigAsync();
        AddPtzCamera(rig, "gate", detection: true, Reporting);
        rig.Tracker.Record(rig.Move("gate"));
        await ClockRig.UntilAsync(() => rig.Ai.PtzStates.Count == 1);

        rig.Host.Services.GetRequiredService<CameraStore>().Delete("gate");
        await rig.Tracker.RunOnceAsync(CancellationToken.None);

        Assert.Null(rig.Tracker.LastMove("gate"));
    }

    [Fact]
    public async Task Only_ptz_cameras_with_detection_on_are_polled()
    {
        await using Rig rig = await RigAsync();
        AddPtzCamera(rig, "gate", detection: true, Reporting);
        AddPtzCamera(rig, "yard", detection: false, Reporting);
        AddPtzCamera(rig, "door", detection: true, capabilities: null);
        AddPtzCamera(rig, "mast", detection: true, PtzCapabilities.Untested);
        AddPtzCamera(rig, "pole", detection: true, Reporting, storedHome: false);

        // A fixed camera, one with detection off, one that reports no position and one with no home to compare with are not asked.
        Assert.Equal(["gate"], rig.Tracker.PollTargets());

        // Nor is a camera in the middle of a move.
        rig.Tracker.Record(rig.Move("gate"));
        Assert.Empty(rig.Tracker.PollTargets());
        rig.Host.Time.Advance(PtzHomeState.SettleAfter);
        Assert.Equal(["gate"], rig.Tracker.PollTargets());
    }

    [Fact]
    public async Task A_camera_whose_read_has_yet_to_answer_is_still_a_poll_target_and_is_not_read_twice()
    {
        await using Rig rig = await RigAsync();
        AddPtzCamera(rig, "gate", detection: true, Reporting);
        var hung = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0;
        using PtzHomeTracker tracker = rig.Own(new FakeAiHost(), (_, _) =>
        {
            Interlocked.Increment(ref reads);
            return hung.Task;
        });

        await tracker.RunOnceAsync(CancellationToken.None);
        Assert.Equal(["gate"], tracker.PollTargets());

        // The next poll comes while the first read hangs: no second read of the camera.
        rig.Host.Time.Advance(PtzHomeTracker.PollEvery);
        await tracker.RunOnceAsync(CancellationToken.None);
        Assert.Equal(1, Volatile.Read(ref reads));
        hung.SetResult(null);
    }

    [Fact]
    public async Task The_end_of_a_move_is_sent_on_time_even_when_the_clock_moves_while_the_loop_arms_its_wait()
    {
        await using Rig rig = await RigAsync();
        AddPtzCamera(rig, "gate", detection: true, Reporting);
        var ai = new FakeAiHost();
        var clock = new ClockThatMovesWhileArming(rig.Host.Time);
        using PtzHomeTracker tracker = rig.Own(ai, (_, _) => Task.FromResult<bool?>(null), clock);
        await tracker.StartAsync(CancellationToken.None);
        try
        {
            // The loop waits for its next poll; then a move, and the clock moves a second on while the loop arms the wait for the move's end.
            while (await clock.Armed.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)) != PtzHomeTracker.PollEvery)
            {
            }

            clock.MoveOnNextArm(TimeSpan.FromSeconds(1));
            tracker.Record(rig.Move("gate"));
            while (await clock.Armed.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)) != PtzHomeState.SettleAfter)
            {
            }

            // The rest of the settle time: the move has ended, and no later step of the clock is needed to say so.
            rig.Host.Time.Advance(PtzHomeState.SettleAfter - TimeSpan.FromSeconds(1));

            await ClockRig.UntilAsync(() => ai.PtzStates.Contains(("gate", false, false)));
            Assert.Equal([("gate", false, true), ("gate", false, false)], ai.PtzStates);
        }
        finally
        {
            await tracker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Detection_switched_on_while_the_stores_are_read_is_not_lost_to_that_read()
    {
        await using Rig rig = await RigAsync();
        AddPtzCamera(rig, "gate", detection: false, Reporting);
        var ai = new FakeAiHost();
        int changes = 0;
        using PtzHomeTracker tracker = rig.Own(ai, (_, _) => Task.FromResult<bool?>(null), storesRead: () =>
        {
            // Once, after the stores were read with detection off: the switch lands between that read and its being kept.
            if (Interlocked.Increment(ref changes) == 1)
            {
                rig.Host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { DetectionEnabled = true });
            }
        });

        await tracker.RunOnceAsync(CancellationToken.None);
        tracker.Record(rig.Move("gate"));
        await tracker.RunOnceAsync(CancellationToken.None);

        Assert.Contains(("gate", false, true), ai.PtzStates);
    }
}
