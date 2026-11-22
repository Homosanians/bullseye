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

    [Fact]
    public void AnEventFromBeforeARestartEndsOnlyOnceItsSourceMeasuredAgain()
    {
        using var logs = new LogsHarness();
        var bus = new ListBus();
        var before = new OpenEvents(logs.Events, bus, logs.Time, logs.Loggers);
        before.Ensure(EventSources.System, "camera_clock_drift", "gate", AlertKinds.CameraClockDrift, EventSeverity.Warning, "The clock of Gate is 12 s off.",
            data: new Dictionary<string, string> { ["from_alert"] = AlertKinds.CameraClockDrift });

        // A new process: the drift is not measured yet, so no alert is raised, and that says nothing.
        var events = new OpenEvents(logs.Events, bus, logs.Time, logs.Loggers);
        bool measured = false;
        var watch = new HealthAlertEvents(() => [], () => true, events, (kind, camera) => measured, logs.Time, logs.Loggers);
        watch.Pass();
        logs.Time.Advance(HealthAlertEvents.SettleTime);
        watch.Pass();
        logs.Time.Advance(TimeSpan.FromMinutes(10));
        watch.Pass();
        Assert.Single(events.Open());

        // Measured again and clear: the event ends.
        measured = true;
        watch.Pass();
        Assert.Empty(events.Open());
    }

    [Fact]
    public void AMessageThatChangesAtTheSameSeverityIsRewrittenAtMostHourly()
    {
        using var logs = new LogsHarness();
        var bus = new ListBus();
        var events = new OpenEvents(logs.Events, bus, logs.Time, logs.Loggers);
        HealthAlertModel drift = new(AlertKinds.CameraClockDrift, "warning", "The clock of Gate is 12 s off.", "gate", logs.Time.GetUtcNow());
        var watch = new HealthAlertEvents(() => [drift], () => true, events, (_, _) => true, logs.Time, logs.Loggers);
        watch.Pass();
        logs.Time.Advance(HealthAlertEvents.SettleTime);
        watch.Pass();
        Assert.Equal(1, bus.Count);

        // Read again 10 minutes later, a second further off: nothing is written or published.
        drift = drift with { Message = "The clock of Gate is 13 s off." };
        logs.Time.Advance(TimeSpan.FromMinutes(10));
        watch.Pass();
        Assert.Equal(1, bus.Count);
        Assert.Equal("The clock of Gate is 12 s off.", Assert.Single(events.Open()).Message);

        // An hour on, the message is brought up to date once.
        logs.Time.Advance(TimeSpan.FromMinutes(50));
        watch.Pass();
        watch.Pass();
        Assert.Equal(2, bus.Count);
        Assert.Equal("The clock of Gate is 13 s off.", Assert.Single(events.Open()).Message);

        // A change of severity is written at once.
        drift = drift with { Severity = "error" };
        watch.Pass();
        Assert.Equal(3, bus.Count);
    }

    [Fact]
    public void MailIsKnownAgainOnceAMailWent()
    {
        using var logs = new LogsHarness();
        var mail = new Bullseye.Control.Host.Notifications.MailFailureAlerts();
        var known = new AlertSourcesKnown(logs.Time, mail: mail);

        Assert.False(known.Known(AlertKinds.MailFailing, null));
        mail.Succeeded();
        Assert.True(known.Known(AlertKinds.MailFailing, null));
        Assert.True(known.Known(AlertKinds.CameraNotRecorded, "gate"));
        Assert.False(known.Known(AlertKinds.AiModuleStuck, null));
        logs.Time.Advance(AlertSourcesKnown.AiLoadSettle);
        Assert.True(known.Known(AlertKinds.AiModuleStuck, null));
    }

    [Fact]
    public void A_deleted_cameras_alerts_are_known_to_be_gone()
    {
        using var logs = new LogsHarness();
        var known = new AlertSourcesKnown(logs.Time, ptz: new Bullseye.Control.Host.Ptz.PtzRoundTrips(), cameraExists: camera => camera == "gate");

        // The gate's PTZ has answered nothing since the start: not known yet. The deleted yard's alerts can never show again: known, and gone.
        Assert.False(known.Known(AlertKinds.PtzStopFailing, "gate"));
        Assert.True(known.Known(AlertKinds.PtzStopFailing, "yard"));
        Assert.True(known.Known(AlertKinds.CameraClockDrift, "yard"));

        var events = new OpenEvents(logs.Events, new ListBus(), logs.Time, logs.Loggers);
        events.Ensure(EventSources.System, "camera_clock_drift", "yard", AlertKinds.CameraClockDrift, EventSeverity.Warning, "The clock of Yard is 12 s off.",
            data: new Dictionary<string, string> { ["from_alert"] = AlertKinds.CameraClockDrift });
        var watch = new HealthAlertEvents(() => [], () => true, events, known.Known, logs.Time, logs.Loggers);
        watch.Pass();
        logs.Time.Advance(HealthAlertEvents.SettleTime);
        watch.Pass();

        Assert.Empty(events.Open());
    }

    private sealed class ListBus : IEventBus
    {
        private readonly List<EventChange> _changes = [];

        public int Count => _changes.Count;

        public void Publish(EventChange change) => _changes.Add(change);

        public IDisposable Subscribe(string name, Func<EventChange, CancellationToken, ValueTask> handler) => throw new NotSupportedException();
    }
}
