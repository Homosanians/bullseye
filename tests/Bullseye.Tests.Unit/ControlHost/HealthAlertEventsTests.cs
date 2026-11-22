using System.Globalization;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Health;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The health alerts kept as system events, and the open health problems in <c>GET health</c>.</summary>
public sealed class HealthAlertEventsTests
{
    private static async Task<ControlHostFixture> SignedInAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        return host;
    }

    private static OpenEvents Open(ControlHostFixture host) => host.Services.GetRequiredService<OpenEvents>();

    private static HealthAlertEvents Alerts(ControlHostFixture host) => host.Services.GetRequiredService<HealthAlertEvents>();

    /// <summary>The media core has answered for longer than the settle time: alerts are kept as events from now.</summary>
    private static async Task SettledAsync(ControlHostFixture host)
    {
        await host.SyncAsync();
        Alerts(host).Pass();
        host.Time.Advance(HealthAlertEvents.SettleTime);
        await host.SyncAsync();
    }

    private static async Task ReceivingAsync(ControlHostFixture host, string camera)
    {
        host.Media.Status.Streams.Clear();
        host.Media.Status.Streams.Add(new Wire.StreamStatus { CameraId = camera, Role = Wire.StreamRole.Main, State = Wire.StreamStatusState.Receiving });
        await host.SyncAsync();
    }

    private static IEnumerable<(string? Kind, string? Camera, string? Severity)> HealthAlerts(System.Text.Json.JsonElement health) =>
        health.GetProperty("alerts").EnumerateArray().Select(alert => (alert.GetProperty("kind").GetString(), alert.GetProperty("cameraId").GetString(), alert.GetProperty("severity").GetString()));

    private static async Task<System.Text.Json.JsonElement> HealthAsync(ControlHostFixture host) =>
        System.Text.Json.JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/health")).RootElement;

    [Fact]
    public async Task CameraNotRecordedOpensAndCloses()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        await host.SyncAsync();
        host.Media.Status.Cameras.Clear();
        await SettledAsync(host);

        Alerts(host).Pass();
        BoxEvent open = Assert.Single(Open(host).Open(), e => e.Kind == "camera_not_recorded");
        Assert.Equal(("gate", EventSeverity.Error), (open.CameraId, open.Severity));

        // The recorder has the camera again: the alert is gone, and so is the event.
        await ReceivingAsync(host, "gate");
        Alerts(host).Pass();
        Assert.DoesNotContain(Open(host).Open(), e => e.Kind == "camera_not_recorded");
        Assert.NotNull(Assert.Single(host.Events.List(new EventQuery(null, null, null, null, null, null, 100)), e => e.Kind == "camera_not_recorded").EndUtc);
    }

    [Fact]
    public async Task StorageAlertsAreNotDuplicated()
    {
        await using ControlHostFixture host = await SignedInAsync();
        host.Media.Status.Alerts.Add(new Wire.Alert { Kind = AlertKinds.StorageFailing, Severity = Wire.AlertSeverity.Error, Message = "The disk fails." });
        await SettledAsync(host);

        Alerts(host).Pass();

        Assert.DoesNotContain(Open(host).Open(), e => e.Kind == "storage_failing");
    }

    [Fact]
    public async Task NothingIsKeptWhileTheRecorderIsSettling()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        await host.SyncAsync();
        host.Media.Status.Cameras.Clear();
        await host.SyncAsync();

        // Just answering after a start or a deploy: what the alerts say now may be the restart itself.
        Alerts(host).Pass();

        Assert.DoesNotContain(Open(host).Open(), e => e.Kind == "camera_not_recorded");
    }

    [Fact]
    public async Task OpenOfflineShowsInHealth()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        await ReceivingAsync(host, "gate");
        Open(host).Ensure(EventSources.System, SystemEventKinds.CameraOffline, "gate", "camera", EventSeverity.Error, "Gate stopped sending video.");

        Assert.Contains((AlertKinds.CameraOffline, "gate", "error"), HealthAlerts(await HealthAsync(host)));
    }

    [Fact]
    public async Task DismissedEventLeavesHealth()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        await ReceivingAsync(host, "gate");
        Open(host).Ensure(EventSources.System, SystemEventKinds.RecordingDegraded, "gate", "main", EventSeverity.Warning, "Gate is recording low quality only.");
        Assert.Contains((AlertKinds.RecordingDegraded, "gate", "warning"), HealthAlerts(await HealthAsync(host)));

        Open(host).Note(EventSources.System, SystemEventKinds.RecordingDegraded, "gate", "main", HealthData.DismissedBy, "admin");

        Assert.DoesNotContain(HealthAlerts(await HealthAsync(host)), alert => alert.Kind == AlertKinds.RecordingDegraded);
    }

    [Fact]
    public async Task ClearedIsNotActive()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        await ReceivingAsync(host, "gate");
        Open(host).Ensure(EventSources.System, SystemEventKinds.CameraOffline, "gate", "camera", EventSeverity.Error, "Gate stopped sending video.");
        DateTimeOffset cleared = host.Time.GetUtcNow().AddSeconds(-20);
        Open(host).Note(EventSources.System, SystemEventKinds.CameraOffline, "gate", "camera", HealthData.ClearedAt, cleared.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));

        Assert.DoesNotContain(HealthAlerts(await HealthAsync(host)), alert => alert.Kind == AlertKinds.CameraOffline);
        BoxEvent held = Assert.Single(Open(host).Open(), e => e.Kind == SystemEventKinds.CameraOffline);
        Assert.Null(held.EndUtc);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(cleared.ToUnixTimeMilliseconds()), EventsApi.Model(held).End);
    }

    [Fact]
    public void The_health_kinds_map_to_their_alert_kinds()
    {
        foreach (string kind in SystemEventKinds.Health)
        {
            Assert.Contains(kind.Replace('_', '-'), AlertKinds.All);
            Assert.Equal(kind, SystemEventKinds.OfHealthAlert(kind.Replace('_', '-')));
        }
    }
}
