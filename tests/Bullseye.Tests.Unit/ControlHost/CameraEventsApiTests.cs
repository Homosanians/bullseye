using System.Net;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The camera's event path, the list of event kinds, and the alert of a camera whose events fail.</summary>
public sealed class CameraEventsApiTests
{
    private static async Task<JsonElement> GetAsync(HttpClient client, string path, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using HttpResponseMessage response = await client.GetAsync(path);
        Assert.Equal(expected, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private static void Raise(ControlHostFixture host, string source, string kind, string? camera, string key = "k")
    {
        host.Services.GetRequiredService<OpenEvents>().Ensure(source, kind, camera, key, EventSeverity.Info, "A message.");
        host.Time.Advance(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task The_path_route_gives_the_path_the_state_the_last_event_and_the_reason()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        var paths = host.Services.GetRequiredService<CameraEventPaths>();
        paths.Receiving("gate");
        paths.EventSeen("gate", host.Time.GetUtcNow());
        paths.None("yard", CameraEventPaths.NoEventsReason);

        JsonElement gate = await GetAsync(host.Client, "api/v1/devices/gate/events");
        JsonElement yard = await GetAsync(host.Client, "api/v1/devices/yard/events");

        Assert.Equal(("pullpoint", "receiving", JsonValueKind.Null), (gate.GetProperty("path").GetString(), gate.GetProperty("state").GetString(), gate.GetProperty("reason").ValueKind));
        Assert.Equal(host.Time.GetUtcNow(), gate.GetProperty("lastEventAt").GetDateTimeOffset());
        Assert.Equal(("none", "none", "This camera sends no events"), (yard.GetProperty("path").GetString(), yard.GetProperty("state").GetString(), yard.GetProperty("reason").GetString()));
        Assert.Equal(JsonValueKind.Null, yard.GetProperty("lastEventAt").ValueKind);
    }

    [Fact]
    public async Task A_camera_the_watch_has_not_looked_at_yet_has_no_path_and_is_checking()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        MediaLinkTests.AddCamera(host, "gate");

        JsonElement gate = await GetAsync(host.Client, "api/v1/devices/gate/events");

        Assert.Equal((JsonValueKind.Null, "checking", JsonValueKind.Null), (gate.GetProperty("path").ValueKind, gate.GetProperty("state").GetString(), gate.GetProperty("reason").ValueKind));
    }

    [Fact]
    public async Task An_event_seen_before_the_watch_found_a_path_leaves_the_camera_checking_not_none()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        host.Services.GetRequiredService<CameraEventPaths>().EventSeen("gate", host.Time.GetUtcNow());

        JsonElement gate = await GetAsync(host.Client, "api/v1/devices/gate/events");

        Assert.Equal((JsonValueKind.Null, "checking"), (gate.GetProperty("path").ValueKind, gate.GetProperty("state").GetString()));
    }

    [Fact]
    public async Task A_camera_that_never_worked_is_checking_while_subscribing_and_failing_and_reconnecting_only_after_it_worked()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        var paths = host.Services.GetRequiredService<CameraEventPaths>();

        paths.Subscribing("gate");
        JsonElement subscribing = await GetAsync(host.Client, "api/v1/devices/gate/events");
        paths.Failed("gate", "The camera does not answer.");
        JsonElement failed = await GetAsync(host.Client, "api/v1/devices/gate/events");
        paths.Receiving("gate");
        paths.Failed("gate", "The camera does not answer.");
        JsonElement reconnecting = await GetAsync(host.Client, "api/v1/devices/gate/events");

        Assert.Equal((JsonValueKind.Null, "checking"), (subscribing.GetProperty("path").ValueKind, subscribing.GetProperty("state").GetString()));
        Assert.Equal((JsonValueKind.Null, "checking", "The camera does not answer."), (failed.GetProperty("path").ValueKind, failed.GetProperty("state").GetString(), failed.GetProperty("reason").GetString()));
        Assert.Equal(("pullpoint", "failing"), (reconnecting.GetProperty("path").GetString(), reconnecting.GetProperty("state").GetString()));
    }

    [Fact]
    public async Task A_camera_confirmed_to_have_no_events_service_answers_none_with_its_reason()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        host.Services.GetRequiredService<CameraEventPaths>().None("gate", CameraEventPaths.NoEventsReason);

        JsonElement gate = await GetAsync(host.Client, "api/v1/devices/gate/events");

        Assert.Equal(("none", "none", CameraEventPaths.NoEventsReason), (gate.GetProperty("path").GetString(), gate.GetProperty("state").GetString(), gate.GetProperty("reason").GetString()));
    }

    [Fact]
    public async Task A_camera_still_checking_or_that_never_worked_raises_no_events_alert_however_long_it_takes()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        host.Services.GetRequiredService<CameraEventPaths>().Failed("yard", "The camera does not answer.");

        host.Time.Advance(TimeSpan.FromHours(1));

        Assert.Empty(await AlertCameras(host));
    }

    [Fact]
    public async Task The_path_route_needs_live_on_the_camera_and_the_camera_to_be_there()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");

        var liveOnly = ScopedUser.LiveOnly("ben", "gate");
        await liveOnly.SignInAsync(host, host.Client);
        await GetAsync(host.Client, "api/v1/devices/gate/events");
        await GetAsync(host.Client, "api/v1/devices/yard/events", HttpStatusCode.Forbidden);

        HttpClient other = host.NewBrowser(IPAddress.Parse("192.0.2.77"));
        await ScopedUser.Custom("cora", Permissions.Playback, "gate").SignInAsync(host, other);
        await GetAsync(other, "api/v1/devices/gate/events", HttpStatusCode.Forbidden);

        HttpClient admin = host.NewBrowser(IPAddress.Parse("192.0.2.78"));
        await ScopedUser.Admin("amy").SignInAsync(host, admin);
        await GetAsync(admin, "api/v1/devices/nothing/events", HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Event_kinds_lists_each_source_and_kind_once_sorted_by_source_then_kind()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        Raise(host, CameraEventSources.ProfileT, "motion", "gate", "a");
        Raise(host, CameraEventSources.ProfileT, "motion", "yard", "b");
        Raise(host, CameraEventSources.ProfileM, "person", "gate", "c");
        Raise(host, EventSources.System, SystemEventKinds.CameraOffline, "gate", "d");
        Raise(host, CameraEventSources.ProfileT, "audio_alarm", "gate", "e");

        JsonElement list = await GetAsync(host.Client, "api/v1/events/kinds");

        Assert.Equal(
            ["onvif_profile_m/person", "onvif_profile_t/audio_alarm", "onvif_profile_t/motion", "system/camera_offline"],
            list.GetProperty("items").EnumerateArray().Select(item => $"{item.GetProperty("source").GetString()}/{item.GetProperty("kind").GetString()}"));
    }

    [Fact]
    public async Task Event_kinds_carry_their_class_so_a_camera_status_report_is_not_an_alarm()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        Raise(host, CameraEventSources.ProfileT, "motion", "gate", "a");
        Raise(host, CameraEventSources.ProfileT, "vendor.Monitoring/ProcessorUsage", "gate", "b");
        Raise(host, CameraEventSources.ProfileT, "vendor.VideoSource/ImageTooBlurry/ImagingService", "gate", "c");
        Raise(host, CameraEventSources.ProfileM, "person", "gate", "d");
        Raise(host, EventSources.System, SystemEventKinds.StorageProblem, null, "e");

        JsonElement list = await GetAsync(host.Client, "api/v1/events/kinds");

        Assert.Equal(
            [
                "onvif_profile_m/person/alarm",
                "onvif_profile_t/motion/alarm",
                "onvif_profile_t/vendor.Monitoring/ProcessorUsage/status",
                "onvif_profile_t/vendor.VideoSource/ImageTooBlurry/ImagingService/alarm",
                "system/storage_problem/status",
            ],
            list.GetProperty("items").EnumerateArray().Select(item => $"{item.GetProperty("source").GetString()}/{item.GetProperty("kind").GetString()}/{item.GetProperty("class").GetString()}"));
    }

    [Fact]
    public async Task Event_kinds_lists_only_pairs_the_user_may_see()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        Raise(host, CameraEventSources.ProfileT, "motion", "gate", "a");
        Raise(host, CameraEventSources.ProfileM, "person", "yard", "b");
        Raise(host, EventSources.System, SystemEventKinds.StorageProblem, null, "c");
        Raise(host, EventSources.System, SystemEventKinds.RecorderUnreachable, null, "d");

        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, host.Client);
        JsonElement list = await GetAsync(host.Client, "api/v1/events/kinds");

        // The camera in scope, and the one box-wide event everyone sees; not another camera's person, not the storage problem.
        Assert.Equal(
            ["onvif_profile_t/motion", "system/recorder_unreachable"],
            list.GetProperty("items").EnumerateArray().Select(item => $"{item.GetProperty("source").GetString()}/{item.GetProperty("kind").GetString()}"));
    }

    [Fact]
    public async Task A_user_without_live_on_a_camera_sees_none_of_its_event_kinds()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        Raise(host, CameraEventSources.ProfileT, "motion", "gate", "a");

        await ScopedUser.Custom("cora", Permissions.Playback, "gate").SignInAsync(host, host.Client);
        JsonElement list = await GetAsync(host.Client, "api/v1/events/kinds");

        Assert.Empty(list.GetProperty("items").EnumerateArray());
    }

    private static async Task<string[]> CountedAsync(HttpClient client)
    {
        JsonElement list = await GetAsync(client, "api/v1/events/counted");
        return
        [
            .. list.GetProperty("items").EnumerateArray().Select(item =>
                item.GetProperty("camera").GetString() + ":" + string.Join(",", item.GetProperty("counted").EnumerateArray().Select(entry =>
                    entry.TryGetProperty("kind", out JsonElement kind) ? $"{entry.GetProperty("source").GetString()}.{kind.GetString()}" : entry.GetProperty("source").GetString()))),
        ];
    }

    [Fact]
    public async Task The_counted_list_gives_each_camera_its_effective_alert_types_with_its_override_until_the_conversion_and_none_after()
    {
        // events.counted is retired (F8 item 7): the route answers the lists as they stood until the camera alarms conversion.
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(CountedBox.Held);
        await host.SignInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        CountedBox.Set(host.Services, [new CountedEvent(EventSource.OnvifProfileT, "motion")], CountedBox.Own("yard", new CountedEvent(EventSource.OnvifProfileM)));

        Assert.Equal(["gate:onvif_profile_t.motion", "yard:onvif_profile_m"], (await CountedAsync(host.Client)).Order(StringComparer.Ordinal));

        Assert.NotNull(new Bullseye.Control.Host.Alerts.CameraAlarmsMigration(host.Services.GetRequiredService<ControlDatabase>(), host.Time,
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance).Run());
        Assert.Equal(["gate:", "yard:"], (await CountedAsync(host.Client)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_counted_list_holds_only_the_cameras_whose_events_the_user_may_see()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");

        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, host.Client);

        Assert.Equal(["gate"], (await CountedAsync(host.Client)).Select(line => line.Split(':')[0]));
    }

    [Fact]
    public async Task A_live_only_user_gets_the_alert_types_of_the_cameras_in_scope_and_no_others()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(CountedBox.Held);
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        CountedBox.Set(host.Services, [new CountedEvent(EventSource.OnvifProfileM, "person")], CountedBox.Own("gate", new CountedEvent(EventSource.OnvifProfileT, "tamper")));

        await ScopedUser.Custom("lena", Permissions.Live, "gate").SignInAsync(host, host.Client);

        Assert.Equal(["gate:onvif_profile_t.tamper"], await CountedAsync(host.Client));
    }

    [Fact]
    public async Task A_user_without_live_on_a_camera_gets_none_of_its_alert_types()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");

        await ScopedUser.Custom("cora", Permissions.Playback, "gate").SignInAsync(host, host.Client);

        Assert.Empty(await CountedAsync(host.Client));
    }

    [Fact]
    public async Task The_counted_list_needs_a_session()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/events/counted");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_camera_whose_events_failed_for_five_minutes_after_working_raises_the_alert_and_a_good_pull_clears_it()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        var paths = host.Services.GetRequiredService<CameraEventPaths>();
        paths.Receiving("gate");
        paths.Failed("gate", "The camera does not answer.");
        paths.Failed("yard", "The camera does not answer.");

        host.Time.Advance(TimeSpan.FromMinutes(4));
        Assert.DoesNotContain(await AlertCameras(host), camera => camera == "gate");

        host.Time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(["gate"], await AlertCameras(host));

        paths.Receiving("gate");
        Assert.Empty(await AlertCameras(host));
    }

    [Fact]
    public void The_new_alert_kind_is_one_the_box_knows()
    {
        Assert.Contains(AlertKinds.CameraEventsFailing, AlertKinds.All);
        Assert.Equal("camera-events-failing", AlertKinds.CameraEventsFailing);
    }

    private static async Task<string[]> AlertCameras(ControlHostFixture host)
    {
        JsonElement health = await GetAsync(host.Client, "api/v1/health");
        return
        [
            .. health.GetProperty("alerts").EnumerateArray()
                .Where(alert => alert.GetProperty("kind").GetString() == AlertKinds.CameraEventsFailing)
                .Select(alert => alert.GetProperty("cameraId").GetString()!),
        ];
    }
}
