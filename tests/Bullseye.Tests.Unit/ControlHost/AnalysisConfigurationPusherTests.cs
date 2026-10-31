using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Google.Protobuf;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using AnalysisConfiguration = Bullseye.Contracts.Ai.AnalysisConfiguration;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class AnalysisConfigurationPusherTests
{
    [Fact]
    public async Task A_setting_change_pushes_a_new_version()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var ai = (FakeAiHost)host.Services.GetRequiredService<IAiHost>();
        var settings = host.Services.GetRequiredService<SettingsStore>();
        MediaLinkTests.AddCamera(host, "gate");

        settings.SaveGlobal(settings.Global() with { DetectionEnabled = true });
        AnalysisConfiguration first = await ai.NextAsync(pushed => pushed.Cameras.Any(camera => camera.CameraId == "gate" && camera.Detector));

        settings.SaveCamera("gate", new SettingsLayer { DetectionRateFps = 7 });
        AnalysisConfiguration second = await ai.NextAsync(pushed => pushed.Cameras.Any(camera => camera.CameraId == "gate" && camera.RateFps == 7));

        Assert.True(second.Version > first.Version);
        Assert.Equal(host.Services.GetRequiredService<ControlDatabase>().SiteId(), second.SiteId);

        // What goes to the AI host names cameras by id: no address, no login, no path on this box's disk.
        string sent = JsonFormatter.Default.Format(second);
        Assert.DoesNotContain("192.0.2", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("rtsp", sent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(host.Services.GetRequiredService<ControlOptions>().DataDirectory, sent, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_reconnection_pushes_the_current_version()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var ai = (FakeAiHost)host.Services.GetRequiredService<IAiHost>();
        var settings = host.Services.GetRequiredService<SettingsStore>();
        MediaLinkTests.AddCamera(host, "gate");
        host.Services.GetRequiredService<ZoneStore>().Replace(
            "gate",
            [new Zone("z-1", "Path", ZoneKind.Alert, [new ZonePoint(0, 0), new ZonePoint(1, 0), new ZonePoint(1, 1)], [DetectorLabels.Person], null, null, "accent")]);
        settings.SaveGlobal(settings.Global() with { DetectionEnabled = true });
        AnalysisConfiguration current = await ai.NextAsync(pushed => pushed.Cameras.Any(camera => camera.Zones.Count == 1));
        int pushes = ai.Applied.Count;

        // The AI host restarted: it may have come back with an older configuration, so the current one goes again, unchanged.
        ai.RaiseConnected();
        AnalysisConfiguration again = await ai.NextAsync(_ => ai.Applied.Count > pushes);

        Assert.Equal(current, again);
    }

    [Fact]
    public async Task A_failed_push_is_sent_again_with_no_change_and_no_reconnection()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var ai = (FakeAiHost)host.Services.GetRequiredService<IAiHost>();
        var settings = host.Services.GetRequiredService<SettingsStore>();
        MediaLinkTests.AddCamera(host, "gate");
        ai.FailuresLeft = 1;

        settings.SaveGlobal(settings.Global() with { DetectionEnabled = true });
        await ClockRig.UntilAsync(() => ai.Attempts >= 1);

        // Nothing changes and the link does not come back: only the clock moves, by the client's backoff.
        await ClockRig.UntilAsync(() =>
        {
            host.Time.Advance(AiHostClient.FirstBackoff);
            return ai.Applied.Count == 1;
        });

        Assert.True(ai.Attempts >= 2);
        Assert.Contains(ai.Last!.Cameras, camera => camera.CameraId == "gate" && camera.Detector);
    }

    [Fact]
    public async Task Turning_the_last_camera_off_sends_one_final_empty_configuration_and_then_nothing()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var ai = (FakeAiHost)host.Services.GetRequiredService<IAiHost>();
        var settings = host.Services.GetRequiredService<SettingsStore>();
        var pusher = host.Services.GetRequiredService<AnalysisConfigurationPusher>();
        MediaLinkTests.AddCamera(host, "gate");
        settings.SaveCamera("gate", new SettingsLayer { DetectionEnabled = true });
        AnalysisConfiguration on = await ai.NextAsync(pushed => pushed.Cameras.Any(camera => camera.Detector));

        settings.SaveCamera("gate", SettingsLayer.Empty);
        AnalysisConfiguration off = await ai.NextAsync(pushed => pushed.Cameras.Count == 0);
        await pusher.SyncOnceAsync(CancellationToken.None);

        // Once: later changes, with every camera still off, send nothing more.
        settings.SaveCamera("gate", new SettingsLayer { DetectionRateFps = 7 });
        await pusher.SyncOnceAsync(CancellationToken.None);
        ai.RaiseConnected();
        await pusher.SyncOnceAsync(CancellationToken.None);

        Assert.True(off.Version > on.Version);
        Assert.Equal(on.SiteId, off.SiteId);
        Assert.Equal(2, ai.Applied.Count);
        Assert.Equal(2, ai.Attempts);
        Assert.False(host.Services.GetRequiredService<AnalysisSupervisorMarker>().IsWanted);
    }

    [Fact]
    public async Task The_final_push_is_bounded_by_the_short_call_limit_as_it_switches_no_model()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var ai = (FakeAiHost)host.Services.GetRequiredService<IAiHost>();
        var settings = host.Services.GetRequiredService<SettingsStore>();
        MediaLinkTests.AddCamera(host, "gate");
        settings.SaveCamera("gate", new SettingsLayer { DetectionEnabled = true });
        await ai.NextAsync(pushed => pushed.Cameras.Any(camera => camera.Detector));

        settings.SaveCamera("gate", SettingsLayer.Empty);
        await ai.NextAsync(pushed => pushed.Cameras.Count == 0);

        // The pushes with cameras may wait for a model switch (the default, long limit); the final one may not.
        Assert.All(ai.Limits.SkipLast(1), limit => Assert.Null(limit));
        Assert.Equal(AiHostClient.CallTimeout, ai.Limits[^1]);
    }

    [Fact]
    public async Task A_final_push_that_breaks_unexpectedly_still_turns_the_marker_off()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var ai = (FakeAiHost)host.Services.GetRequiredService<IAiHost>();
        var settings = host.Services.GetRequiredService<SettingsStore>();
        var marker = host.Services.GetRequiredService<AnalysisSupervisorMarker>();
        MediaLinkTests.AddCamera(host, "gate");
        settings.SaveCamera("gate", new SettingsLayer { DetectionEnabled = true });
        await ai.NextAsync(pushed => pushed.Cameras.Any(camera => camera.Detector));
        Assert.True(marker.IsWanted);

        ai.BreakNext = () => new InvalidOperationException("The fake AI host broke.");
        settings.SaveCamera("gate", SettingsLayer.Empty);

        await ClockRig.UntilAsync(() => !marker.IsWanted);
        Assert.Null(ai.BreakNext);
    }

    [Fact]
    public async Task A_watch_that_faults_is_started_again_after_a_backoff()
    {
        var ai = new FakeAiHost { WatchFailuresLeft = 1 };
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<IAiHost>();
            services.AddSingleton<IAiHost>(ai);
        });

        await ClockRig.UntilAsync(() =>
        {
            host.Time.Advance(AiHostClient.FirstBackoff);
            return ai.Watches >= 2;
        });

        Assert.Equal(0, ai.WatchFailuresLeft);
    }
}
