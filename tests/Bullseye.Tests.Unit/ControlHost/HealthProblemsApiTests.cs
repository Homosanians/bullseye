using System.Globalization;
using System.Net;
using System.Text.Json;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Health;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>System, Health: the open problems, dismissing a warning, and the event list by severity.</summary>
public sealed class HealthProblemsApiTests
{
    private static async Task<ControlHostFixture> SignedInAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        return host;
    }

    private static OpenEvents Open(ControlHostFixture host) => host.Services.GetRequiredService<OpenEvents>();

    private static BoxEvent Raise(ControlHostFixture host, string kind, string? camera, string key, EventSeverity severity, IReadOnlyDictionary<string, string>? data = null)
    {
        BoxEvent raised = Open(host).Ensure(EventSources.System, kind, camera, key, severity, $"{camera ?? "The server"} has a problem.", data: data);
        host.Time.Advance(TimeSpan.FromSeconds(1));
        return raised;
    }

    private static async Task<JsonElement> GetAsync(ControlHostFixture host, string path)
    {
        using HttpResponseMessage response = await host.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private static async Task<HttpStatusCode> DismissAsync(ControlHostFixture host, string id)
    {
        using HttpResponseMessage response = await host.Client.PostAsync($"api/v1/health/problems/{id}/dismiss", null);
        return response.StatusCode;
    }

    private static string[] Ids(JsonElement problems) => [.. problems.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("event").GetProperty("id").GetString()!)];

    private static JsonElement Problem(JsonElement problems, string id) => problems.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("event").GetProperty("id").GetString() == id);

    private static IEnumerable<(string? Kind, string? Camera)> HealthAlerts(JsonElement health) =>
        health.GetProperty("alerts").EnumerateArray().Select(alert => (alert.GetProperty("kind").GetString(), alert.GetProperty("cameraId").GetString()));

    [Fact]
    public async Task ListsOpenSystemEvents()
    {
        await using ControlHostFixture host = await SignedInAsync();
        BoxEvent offline = Raise(host, SystemEventKinds.CameraOffline, "gate", "camera", EventSeverity.Error, new Dictionary<string, string> { [HealthData.Count] = "3", [HealthData.LostSeconds] = "720" });
        BoxEvent degraded = Raise(host, SystemEventKinds.RecordingDegraded, "yard", "main", EventSeverity.Warning);
        BoxEvent ended = Raise(host, SystemEventKinds.CameraStreamFlapping, "yard", "sub", EventSeverity.Warning);
        Open(host).Close(EventSources.System, SystemEventKinds.CameraStreamFlapping, "yard", "sub");
        BoxEvent cleared = Raise(host, SystemEventKinds.CameraStreamDown, "gate", "sub", EventSeverity.Warning);
        Open(host).Note(EventSources.System, SystemEventKinds.CameraStreamDown, "gate", "sub", HealthData.ClearedAt, host.Time.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
        Raise(host, SystemEventKinds.RecorderUnreachable, null, "recorder", EventSeverity.Error, new Dictionary<string, string> { [OutageData.Quiet] = "true" });
        Raise(host, SystemEventKinds.CameraOffline, "gone", "camera", EventSeverity.Error);

        JsonElement problems = await GetAsync(host, "api/v1/health/problems");

        // Newest first; the ended, the cleared, the quiet and the deleted camera's are left out.
        Assert.Equal([degraded.Id, offline.Id], Ids(problems));
        Assert.DoesNotContain(ended.Id, Ids(problems));
        Assert.DoesNotContain(cleared.Id, Ids(problems));
        JsonElement first = Problem(problems, offline.Id);
        Assert.Equal((3, 720L, false), (first.GetProperty("count").GetInt32(), first.GetProperty("lostSeconds").GetInt64(), first.GetProperty("dismissed").GetBoolean()));
        Assert.Equal("error", first.GetProperty("event").GetProperty("severity").GetString());
        Assert.Equal(1, Problem(problems, degraded.Id).GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task DismissWarningMarks()
    {
        await using ControlHostFixture host = await SignedInAsync();
        await ReceivingAsync(host, "yard");
        BoxEvent degraded = Raise(host, SystemEventKinds.RecordingDegraded, "yard", "main", EventSeverity.Warning);
        Assert.Contains((AlertKinds.RecordingDegraded, "yard"), HealthAlerts(await GetAsync(host, "api/v1/health")));

        Assert.Equal(HttpStatusCode.NoContent, await DismissAsync(host, degraded.Id));

        BoxEvent held = Assert.Single(Open(host).Open(), e => e.Id == degraded.Id);
        Assert.False(string.IsNullOrEmpty(held.Data.GetValueOrDefault(HealthData.DismissedBy)));
        Assert.True(long.TryParse(held.Data.GetValueOrDefault(HealthData.DismissedAt), NumberStyles.Integer, CultureInfo.InvariantCulture, out long at));
        Assert.Equal(host.Time.GetUtcNow().ToUnixTimeMilliseconds(), at);
        Assert.True(Problem(await GetAsync(host, "api/v1/health/problems"), degraded.Id).GetProperty("dismissed").GetBoolean());
        Assert.DoesNotContain((AlertKinds.RecordingDegraded, "yard"), HealthAlerts(await GetAsync(host, "api/v1/health")));
    }

    [Fact]
    public async Task DismissSendsNoNotice()
    {
        await using ControlHostFixture host = await SignedInAsync();
        BoxEvent degraded = Raise(host, SystemEventKinds.RecordingDegraded, "yard", "main", EventSeverity.Warning, new Dictionary<string, string> { [HealthData.Told] = HealthData.Yes });

        Assert.Equal(HttpStatusCode.NoContent, await DismissAsync(host, degraded.Id));

        // The update the dismissal publishes brings only its own facts: no trigger opens on it.
        BoxEvent dismissed = Open(host).Open().Single(e => e.Id == degraded.Id);
        Assert.Null(NotificationRules.TriggerOf(new EventChange(dismissed, EventPhase.Updated) { NewFacts = [HealthData.DismissedBy, HealthData.DismissedAt] }));
    }

    [Fact]
    public async Task DismissErrorIs409()
    {
        await using ControlHostFixture host = await SignedInAsync();
        BoxEvent offline = Raise(host, SystemEventKinds.CameraOffline, "gate", "camera", EventSeverity.Error);

        Assert.Equal(HttpStatusCode.Conflict, await DismissAsync(host, offline.Id));
        Assert.False(Open(host).Open().Single(e => e.Id == offline.Id).Data.ContainsKey(HealthData.DismissedBy));
    }

    [Fact]
    public async Task DismissEndedIs404()
    {
        await using ControlHostFixture host = await SignedInAsync();
        BoxEvent ended = Raise(host, SystemEventKinds.CameraStreamFlapping, "yard", "sub", EventSeverity.Warning);
        Open(host).Close(EventSources.System, SystemEventKinds.CameraStreamFlapping, "yard", "sub");
        BoxEvent cleared = Raise(host, SystemEventKinds.RecordingDegraded, "gate", "main", EventSeverity.Warning);
        Open(host).Note(EventSources.System, SystemEventKinds.RecordingDegraded, "gate", "main", HealthData.ClearedAt, host.Time.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));

        Assert.Equal(HttpStatusCode.NotFound, await DismissAsync(host, ended.Id));
        Assert.Equal(HttpStatusCode.NotFound, await DismissAsync(host, cleared.Id));
        Assert.Equal(HttpStatusCode.NotFound, await DismissAsync(host, "no-such-event"));
    }

    [Fact]
    public async Task ReopenedIsNotDismissed()
    {
        await using ControlHostFixture host = await SignedInAsync();
        BoxEvent first = Raise(host, SystemEventKinds.CameraStreamFlapping, "yard", "sub", EventSeverity.Warning);
        Assert.Equal(HttpStatusCode.NoContent, await DismissAsync(host, first.Id));
        Open(host).Close(EventSources.System, SystemEventKinds.CameraStreamFlapping, "yard", "sub");

        BoxEvent again = Raise(host, SystemEventKinds.CameraStreamFlapping, "yard", "sub", EventSeverity.Warning);

        Assert.NotEqual(first.Id, again.Id);
        Assert.False(Problem(await GetAsync(host, "api/v1/health/problems"), again.Id).GetProperty("dismissed").GetBoolean());
    }

    [Fact]
    public async Task RelapseKeepsDismissed()
    {
        await using ControlHostFixture host = await SignedInAsync();
        BoxEvent degraded = Raise(host, SystemEventKinds.RecordingDegraded, "yard", "main", EventSeverity.Warning);
        Assert.Equal(HttpStatusCode.NoContent, await DismissAsync(host, degraded.Id));

        // Cleared, then back within health.merge_within: the same event, as the health pass marks a relapse.
        Open(host).Note(EventSources.System, SystemEventKinds.RecordingDegraded, "yard", "main", HealthData.ClearedAt, host.Time.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
        Open(host).Mark(EventSources.System, SystemEventKinds.RecordingDegraded, "yard", "main", new Dictionary<string, string> { [HealthData.ClearedAt] = string.Empty, [HealthData.Count] = "2" });

        JsonElement problem = Problem(await GetAsync(host, "api/v1/health/problems"), degraded.Id);
        Assert.Equal((true, 2), (problem.GetProperty("dismissed").GetBoolean(), problem.GetProperty("count").GetInt32()));
    }

    [Fact]
    public async Task EscalatedIsNotDismissed()
    {
        await using ControlHostFixture host = await SignedInAsync();
        await ReceivingAsync(host, "yard");
        BoxEvent down = Raise(host, SystemEventKinds.CameraStreamDown, "yard", "main", EventSeverity.Warning);
        Assert.Equal(HttpStatusCode.NoContent, await DismissAsync(host, down.Id));

        // The same problem grows into an error: an error is never dismissed, so it shows again everywhere.
        Raise(host, SystemEventKinds.CameraStreamDown, "yard", "main", EventSeverity.Error);

        Assert.False(Problem(await GetAsync(host, "api/v1/health/problems"), down.Id).GetProperty("dismissed").GetBoolean());
        Assert.Contains((AlertKinds.CameraStreamDown, "yard"), HealthAlerts(await GetAsync(host, "api/v1/health")));

        // Back to a warning on the same event: the dismissal was cleared when it became an error, so it shows still.
        Raise(host, SystemEventKinds.CameraStreamDown, "yard", "main", EventSeverity.Warning);

        Assert.False(Problem(await GetAsync(host, "api/v1/health/problems"), down.Id).GetProperty("dismissed").GetBoolean());
        Assert.Contains((AlertKinds.CameraStreamDown, "yard"), HealthAlerts(await GetAsync(host, "api/v1/health")));
        Assert.False(host.Events.Find(down.Id)!.Data.ContainsKey(HealthData.DismissedBy));
    }

    [Fact]
    public async Task DismissedAlertEventStaysOpen()
    {
        await using ControlHostFixture host = await SignedInAsync();
        await ReceivingAsync(host, "gate");
        HealthAlertEvents alerts = host.Services.GetRequiredService<HealthAlertEvents>();
        alerts.Pass();
        host.Time.Advance(HealthAlertEvents.SettleTime);
        await host.SyncAsync();
        host.Services.GetRequiredService<Bullseye.Control.Host.Store.CameraStore>().SetOfferedCertificate("gate", new Bullseye.Control.Host.Store.CameraCertificate(new string('a', 64), "CN=gate", host.Time.GetUtcNow().AddDays(-1), host.Time.GetUtcNow().AddDays(365)));
        alerts.Pass();
        BoxEvent changed = Assert.Single(Open(host).Open(), e => e.Kind == "camera_certificate_changed");

        Assert.Equal(HttpStatusCode.NoContent, await DismissAsync(host, changed.Id));
        alerts.Pass();

        // Still open (the alert holds), and gone from the health indicator.
        Assert.Single(Open(host).Open(), e => e.Id == changed.Id);
        Assert.DoesNotContain((AlertKinds.CameraCertificateChanged, "gate"), HealthAlerts(await GetAsync(host, "api/v1/health")));
    }

    [Fact]
    public async Task ViewerIs403()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, host.Client);
        BoxEvent degraded = Raise(host, SystemEventKinds.RecordingDegraded, "gate", "main", EventSeverity.Warning);

        using HttpResponseMessage list = await host.Client.GetAsync("api/v1/health/problems");
        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, await DismissAsync(host, degraded.Id));
    }

    [Fact]
    public async Task SeverityFiltersEvents()
    {
        await using ControlHostFixture host = await SignedInAsync();
        BoxEvent error = Raise(host, SystemEventKinds.CameraOffline, "gate", "camera", EventSeverity.Error);
        BoxEvent warning = Raise(host, SystemEventKinds.RecordingDegraded, "yard", "main", EventSeverity.Warning);

        JsonElement errors = await GetAsync(host, "api/v1/events?source=system&severity=error");
        JsonElement both = await GetAsync(host, "api/v1/events?source=system&severity=error&severity=warning");

        Assert.Equal([error.Id], errors.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()));
        Assert.Equal([warning.Id, error.Id], both.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()));
        using HttpResponseMessage refused = await host.Client.GetAsync("api/v1/events?severity=loud");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
    }

    [Fact]
    public async Task EventsCarryCountAndLost()
    {
        await using ControlHostFixture host = await SignedInAsync();
        Raise(host, SystemEventKinds.CameraOffline, "gate", "camera", EventSeverity.Error, new Dictionary<string, string> { [HealthData.Count] = "3", [HealthData.LostSeconds] = "720" });
        Raise(host, SystemEventKinds.StorageProblem, null, "disk-too-slow", EventSeverity.Warning);

        JsonElement[] items = [.. (await GetAsync(host, "api/v1/events?source=system")).GetProperty("items").EnumerateArray()];

        JsonElement storage = items[0];
        JsonElement offline = items[1];
        Assert.Equal((3, 720L), (offline.GetProperty("count").GetInt32(), offline.GetProperty("lostSeconds").GetInt64()));
        Assert.False(storage.TryGetProperty("count", out _));
        Assert.False(storage.TryGetProperty("lostSeconds", out _));
    }

    private static async Task ReceivingAsync(ControlHostFixture host, string camera)
    {
        host.Media.Status.Streams.Clear();
        host.Media.Status.Streams.Add(new Wire.StreamStatus { CameraId = camera, Role = Wire.StreamRole.Main, State = Wire.StreamStatusState.Receiving });
        await host.SyncAsync();
    }
}
