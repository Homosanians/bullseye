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
    public async Task An_ai_host_that_is_not_dialled_is_not_asked_again_until_it_connects()
    {
        await using Rig rig = await RigAsync();
        AddPtzCamera(rig, "gate", detection: true, Reporting);
        rig.Ai.PtzUnavailable = true;

        rig.Tracker.Record(rig.Move("gate"));
        await ClockRig.UntilAsync(() => rig.Ai.PtzAttempts == 1);
        await rig.Tracker.RunOnceAsync(CancellationToken.None);
        await rig.Tracker.RunOnceAsync(CancellationToken.None);
        Assert.Equal(1, rig.Ai.PtzAttempts);
        Assert.DoesNotContain(rig.Host.Logs.Lines, line => line.Level >= LogLevel.Warning && line.Message.Contains("PTZ", StringComparison.Ordinal));

        rig.Ai.PtzUnavailable = false;
        rig.Ai.RaiseConnected();
        await ClockRig.UntilAsync(() => rig.Ai.PtzStates.Contains(("gate", false, true)));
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
}
