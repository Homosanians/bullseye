using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Google.Protobuf;
using Microsoft.Extensions.DependencyInjection;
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
}
