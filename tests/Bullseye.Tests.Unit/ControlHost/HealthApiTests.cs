using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Contracts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

public partial class HealthApiTests
{
    private static async Task<ControlHostFixture> SignedInAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        return host;
    }

    private static async Task<JsonElement> HealthAsync(ControlHostFixture host) =>
        JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/health")).RootElement;

    private static IEnumerable<(string? Kind, string? Camera, string? Severity)> Alerts(JsonElement health) =>
        health.GetProperty("alerts").EnumerateArray().Select(alert => (alert.GetProperty("kind").GetString(), alert.GetProperty("cameraId").GetString(), alert.GetProperty("severity").GetString()));

    private static async Task<JsonElement> FirstDeviceAsync(ControlHostFixture host) =>
        JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/devices")).RootElement.GetProperty("items")[0];

    private static async Task SetGateAsync(ControlHostFixture host, Wire.StreamStatusState state)
    {
        host.Media.Status.Streams.Clear();
        host.Media.Status.Streams.Add(new Wire.StreamStatus { CameraId = "gate", Role = Wire.StreamRole.Main, State = state });
        await host.SyncAsync();
    }

    [Fact]
    public async Task A_camera_that_was_online_and_stopped_is_a_warning_at_once_and_an_error_after_the_offline_delay()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        await SetGateAsync(host, Wire.StreamStatusState.Receiving);
        Assert.Equal("online", (await FirstDeviceAsync(host)).GetProperty("status").GetString());
        Assert.DoesNotContain(Alerts(await HealthAsync(host)), alert => alert.Camera == "gate");

        await SetGateAsync(host, Wire.StreamStatusState.Reconnecting);
        JsonElement dropped = await FirstDeviceAsync(host);
        Assert.Equal(("connecting", true), (dropped.GetProperty("status").GetString(), dropped.GetProperty("dropped").GetBoolean()));
        Assert.Contains((AlertKinds.CameraReconnecting, "gate", "warning"), Alerts(await HealthAsync(host)));

        host.Time.StepWallClock(TimeSpan.FromSeconds(61));
        await host.SyncAsync();
        Assert.Equal("unreachable", (await FirstDeviceAsync(host)).GetProperty("status").GetString());
        (string? Kind, string? Camera, string? Severity)[] alerts = [.. Alerts(await HealthAsync(host)).Where(alert => alert.Camera == "gate")];
        Assert.Equal([(AlertKinds.CameraOffline, "gate", "error")], alerts);

        await SetGateAsync(host, Wire.StreamStatusState.Receiving);
        Assert.DoesNotContain(Alerts(await HealthAsync(host)), alert => alert.Camera == "gate");
    }

    [Fact]
    public async Task A_camera_that_never_connected_raises_nothing_before_the_offline_delay_and_is_offline_after_it()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        await SetGateAsync(host, Wire.StreamStatusState.Reconnecting);

        JsonElement starting = await FirstDeviceAsync(host);
        Assert.Equal(("connecting", false), (starting.GetProperty("status").GetString(), starting.GetProperty("dropped").GetBoolean()));
        Assert.DoesNotContain(Alerts(await HealthAsync(host)), alert => alert.Camera == "gate");

        host.Time.StepWallClock(TimeSpan.FromSeconds(61));
        await host.SyncAsync();
        Assert.Equal("unreachable", (await FirstDeviceAsync(host)).GetProperty("status").GetString());
        Assert.Contains((AlertKinds.CameraOffline, "gate", "error"), Alerts(await HealthAsync(host)));
    }

    [Fact]
    public async Task A_camera_whose_ptz_stop_keeps_failing_has_a_warning_that_goes_when_the_stop_goes_through()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        await host.SyncAsync();
        var stops = host.Services.GetRequiredService<Bullseye.Control.Host.Ptz.PtzStopAlerts>();

        Assert.DoesNotContain(Alerts(await HealthAsync(host)), alert => alert.Kind == AlertKinds.PtzStopFailing);
        stops.Raise("gate", host.Time.GetUtcNow());
        stops.Raise("elsewhere", host.Time.GetUtcNow());

        Assert.Contains(("ptz-stop-failing", "gate", "warning"), Alerts(await HealthAsync(host)));
        Assert.Single(Alerts(await HealthAsync(host)), alert => alert.Kind == AlertKinds.PtzStopFailing);
        stops.Clear("gate");
        Assert.DoesNotContain(Alerts(await HealthAsync(host)), alert => alert.Kind == AlertKinds.PtzStopFailing);
    }

    [Fact]
    public async Task Readiness_needs_no_session_and_says_only_that_the_box_and_the_media_core_answer()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        await host.SyncAsync();

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/health/ready");
        string body = await response.Content.ReadAsStringAsync();

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("""{"ready":true,"mediaCore":"answers"}""", body);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task A_media_core_that_is_away_leaves_the_box_ready_and_says_so()
    {
        // Ruled: an unready container is restarted by an autoheal, and a restart would stop the recording too.
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        host.Media.Down = true;
        await host.SyncAsync();

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/health/ready");

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("""{"ready":true,"mediaCore":"away"}""", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_stop_waits_at_most_five_seconds_for_requests_in_flight_so_it_fits_the_containers()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        Assert.Equal(TimeSpan.FromSeconds(5), host.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.Extensions.Hosting.HostOptions>>().Value.ShutdownTimeout);
    }

    [Fact]
    public async Task Readiness_never_waits_for_the_link_nor_makes_it_ask_the_media_core()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SyncAsync();
        int asked = host.Media.StatusCalls;

        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(System.Net.HttpStatusCode.OK, (await host.Client.GetAsync("api/v1/health/ready")).StatusCode);
        }

        Assert.Equal(asked, host.Media.StatusCalls);
    }

    [Fact]
    public async Task With_nothing_wrong_health_is_ok_and_shows_storage()
    {
        await using ControlHostFixture host = await SignedInAsync();
        host.Media.Status.Storage = new Wire.StorageStatus { LimitBytes = 900, UsedBytes = 300, ReachDays = 45.04 };
        await host.SyncAsync();

        JsonElement health = await HealthAsync(host);

        Assert.Equal("ok", health.GetProperty("status").GetString());
        Assert.Empty(health.GetProperty("alerts").EnumerateArray());
        Assert.Equal((45.0, JsonValueKind.Null), (health.GetProperty("storage").GetProperty("reachDays").GetDouble(), health.GetProperty("storage").GetProperty("filesystemBytes").ValueKind));
        Assert.False(health.GetProperty("storage").GetProperty("limitedByFreeSpace").GetBoolean());
    }

    [Fact]
    public async Task A_limit_capped_by_free_space_is_shown_as_such_and_is_no_problem_on_its_own()
    {
        await using ControlHostFixture host = await SignedInAsync();
        host.Media.Status.Storage = new Wire.StorageStatus { LimitBytes = 500, UsedBytes = 300, FilesystemBytes = 500, ReachDays = 45, LimitCapped = true };
        await host.SyncAsync();

        JsonElement health = await HealthAsync(host);

        Assert.Equal("ok", health.GetProperty("status").GetString());
        Assert.Empty(health.GetProperty("alerts").EnumerateArray());
        Assert.Equal((500, true), (health.GetProperty("storage").GetProperty("limitBytes").GetInt64(), health.GetProperty("storage").GetProperty("limitedByFreeSpace").GetBoolean()));
    }

    [Fact]
    public async Task Health_carries_the_space_held_by_cases_and_null_where_the_recorder_does_not_say()
    {
        await using ControlHostFixture host = await SignedInAsync();
        host.Media.Status.Storage = new Wire.StorageStatus { LimitBytes = 900, UsedBytes = 600, LockedBytes = 340, CasesOnlyBytes = 120 };
        await host.SyncAsync();
        JsonElement said = (await HealthAsync(host)).GetProperty("storage");
        Assert.Equal((340, 120), (said.GetProperty("lockedBytes").GetInt64(), said.GetProperty("casesOnlyBytes").GetInt64()));

        host.Media.Status.Storage = new Wire.StorageStatus { LimitBytes = 900, UsedBytes = 600 };
        await host.SyncAsync();
        JsonElement older = (await HealthAsync(host)).GetProperty("storage");
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (older.GetProperty("lockedBytes").ValueKind, older.GetProperty("casesOnlyBytes").ValueKind));
    }

    [Fact]
    public async Task Health_carries_the_media_cores_alerts_and_storage_and_the_worst_severity_decides()
    {
        await using ControlHostFixture host = await SignedInAsync();
        await UseDaysAsync(host);
        MediaLinkTests.AddCamera(host, "gate");
        host.Media.Status.Storage = new Wire.StorageStatus { LimitBytes = 900, UsedBytes = 300, FilesystemBytes = 1000, ReachDays = 12.5 };
        host.Media.Status.Alerts.Add(new Wire.Alert { Kind = "disk-too-slow", Severity = Wire.AlertSeverity.Warning, Message = "Footage was dropped.", CameraId = "gate", SinceUnixMs = 1_791_878_400_000 });
        await host.SyncAsync();

        JsonElement health = await HealthAsync(host);

        Assert.Equal("warning", health.GetProperty("status").GetString());
        JsonElement first = health.GetProperty("alerts")[0];
        Assert.Equal(("disk-too-slow", "gate", "Footage was dropped."), (first.GetProperty("kind").GetString(), first.GetProperty("cameraId").GetString(), first.GetProperty("message").GetString()));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_791_878_400_000), first.GetProperty("since").GetDateTimeOffset());
        Assert.Equal("retention-target-not-met", health.GetProperty("alerts")[1].GetProperty("kind").GetString());
        Assert.Equal((900, 300, 1000, 12.5, 30), (health.GetProperty("storage").GetProperty("limitBytes").GetInt64(), health.GetProperty("storage").GetProperty("usedBytes").GetInt64(), health.GetProperty("storage").GetProperty("filesystemBytes").GetInt64(), health.GetProperty("storage").GetProperty("reachDays").GetDouble(), health.GetProperty("storage").GetProperty("totalDays").GetInt32()));
    }

    [Fact]
    public async Task The_retention_target_is_not_said_twice_when_the_media_core_says_it_itself()
    {
        await using ControlHostFixture host = await SignedInAsync();
        await UseDaysAsync(host);
        host.Media.Status.Storage = new Wire.StorageStatus { LimitBytes = 900, UsedBytes = 300, ReachDays = 12.5 };
        host.Media.Status.Alerts.Add(new Wire.Alert { Kind = AlertKinds.RetentionLimitNotMet, Severity = Wire.AlertSeverity.Warning, Message = "The limit holds 12 days." });
        await host.SyncAsync();

        Assert.Equal([AlertKinds.RetentionLimitNotMet], Alerts(await HealthAsync(host)).Select(alert => alert.Kind));
    }

    private static async Task UseDaysAsync(ControlHostFixture host)
    {
        (HttpStatusCode status, _, _) = await AdoptionApiTests.SendAsync(host.Client, HttpMethod.Patch, "settings", new { values = new Dictionary<string, object> { ["retention.strategy"] = "days" } });
        Assert.Equal(HttpStatusCode.OK, status);
    }

    [Fact]
    public async Task Under_the_automatic_retention_the_days_asked_for_are_never_short_of_space()
    {
        // The default strategy is the automatic one: the box manages the proportion, so the days cannot be too many for the disk.
        await using ControlHostFixture host = await SignedInAsync();
        host.Media.Status.Storage = new Wire.StorageStatus { LimitBytes = 900, UsedBytes = 300, FilesystemBytes = 1000, ReachDays = 0.5, Strategy = Wire.RetentionStrategy.Space };
        await host.SyncAsync();

        JsonElement health = await HealthAsync(host);

        Assert.Empty(health.GetProperty("alerts").EnumerateArray());
        Assert.Equal("ok", health.GetProperty("status").GetString());
        Assert.Equal("space", health.GetProperty("storage").GetProperty("strategy").GetString());
    }

    [Fact]
    public async Task Short_recording_history_is_an_info_alert_that_does_not_make_the_box_a_warning()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        host.Media.Status.Storage = new Wire.StorageStatus { LimitBytes = 900, UsedBytes = 300, Strategy = Wire.RetentionStrategy.Space };
        host.Media.Status.Alerts.Add(new Wire.Alert { Kind = AlertKinds.RetentionShortHistory, Severity = Wire.AlertSeverity.Info, Message = "Short.", CameraId = "gate" });
        await host.SyncAsync();

        JsonElement health = await HealthAsync(host);

        Assert.Equal([(AlertKinds.RetentionShortHistory, "gate", "info")], Alerts(health));
        Assert.Equal("ok", health.GetProperty("status").GetString());
    }

    [Fact]
    public async Task The_estimated_history_of_each_stream_is_given_with_the_storage_figures()
    {
        await using ControlHostFixture host = await SignedInAsync();
        host.Media.Status.Storage = new Wire.StorageStatus { LimitBytes = 900, UsedBytes = 300, Strategy = Wire.RetentionStrategy.Space };
        host.Media.Status.Storage.Estimates.Add(new Wire.StreamEstimate { CameraId = "gate", Role = Wire.StreamRole.Main, BudgetBytes = 400, UsedBytes = 350, DailyBytes = 100, EstimatedDays = 4, OldestUnixMs = 1_791_878_400_000 });
        host.Media.Status.Storage.Estimates.Add(new Wire.StreamEstimate { CameraId = "gate", Role = Wire.StreamRole.Sub, BudgetBytes = 500, UsedBytes = 50 });
        await host.SyncAsync();

        JsonElement streams = (await HealthAsync(host)).GetProperty("storage").GetProperty("streams");

        Assert.Equal(2, streams.GetArrayLength());
        Assert.Equal(("gate", "main", 400, 100.0, 4.0), (streams[0].GetProperty("cameraId").GetString(), streams[0].GetProperty("stream").GetString(), streams[0].GetProperty("budgetBytes").GetInt64(), streams[0].GetProperty("bytesPerDay").GetDouble(), streams[0].GetProperty("estimatedDays").GetDouble()));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_791_878_400_000), streams[0].GetProperty("oldest").GetDateTimeOffset());

        // A stream still being measured has no estimate.
        Assert.Equal(JsonValueKind.Null, streams[1].GetProperty("estimatedDays").ValueKind);
        Assert.Equal(JsonValueKind.Null, streams[1].GetProperty("oldest").ValueKind);
    }

    [Fact]
    public async Task The_event_footage_each_stream_keeps_is_given_with_the_storage_figures_and_none_when_its_mode_keeps_none()
    {
        await using ControlHostFixture host = await SignedInAsync();
        host.Media.Status.Storage = new Wire.StorageStatus { LimitBytes = 900, UsedBytes = 300, Strategy = Wire.RetentionStrategy.Days };
        host.Media.Status.Storage.Estimates.Add(new Wire.StreamEstimate { CameraId = "gate", Role = Wire.StreamRole.Main, UsedBytes = 250, EventUsedBytes = 120, EventOldestUnixMs = 1_791_878_400_000, ContinuousOldestUnixMs = 1_791_964_800_000 });
        host.Media.Status.Storage.Estimates.Add(new Wire.StreamEstimate { CameraId = "gate", Role = Wire.StreamRole.Sub, UsedBytes = 50 });
        await host.SyncAsync();

        JsonElement streams = (await HealthAsync(host)).GetProperty("storage").GetProperty("streams");

        Assert.Equal(120, streams[0].GetProperty("eventUsedBytes").GetInt64());
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_791_878_400_000), streams[0].GetProperty("eventOldest").GetDateTimeOffset());

        // The sub stream's mode keeps no event footage: null, not zero.
        Assert.Equal(JsonValueKind.Null, streams[1].GetProperty("eventUsedBytes").ValueKind);
        Assert.Equal(JsonValueKind.Null, streams[1].GetProperty("eventOldest").ValueKind);

        // The oldest continuous footage beside it: absent from the core's answer, null.
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_791_964_800_000), streams[0].GetProperty("continuousOldest").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, streams[1].GetProperty("continuousOldest").ValueKind);
    }

    [Fact]
    public async Task A_deleted_camera_whose_footage_is_still_there_is_named_with_the_storage_figures_and_one_with_no_footage_is_not()
    {
        await using ControlHostFixture host = await SignedInAsync();
        CameraStore cameras = host.Services.GetRequiredService<CameraStore>();
        foreach (string id in new[] { "gate", "yard", "shed" })
        {
            MediaLinkTests.AddCamera(host, id);
        }

        cameras.Rename("yard", "Bakery");
        cameras.Delete("yard");
        cameras.Delete("shed");
        host.Media.Status.Storage = new Wire.StorageStatus { LimitBytes = 900, UsedBytes = 300, Strategy = Wire.RetentionStrategy.Space };
        host.Media.Status.Storage.Estimates.Add(new Wire.StreamEstimate { CameraId = "gate", Role = Wire.StreamRole.Main, BudgetBytes = 400, UsedBytes = 200 });
        host.Media.Status.Storage.Estimates.Add(new Wire.StreamEstimate { CameraId = "yard", Role = Wire.StreamRole.Main, BudgetBytes = 400, UsedBytes = 100, Settled = true });
        await host.SyncAsync();

        JsonElement deleted = (await HealthAsync(host)).GetProperty("storage").GetProperty("deletedCameras");

        // The shed is retired still, so it is left out for having no footage, not for being forgotten.
        Assert.Contains(cameras.RetiredIds(), id => id.Id == "shed");
        JsonElement yard = Assert.Single(deleted.EnumerateArray());
        Assert.Equal(("yard", "Bakery"), (yard.GetProperty("cameraId").GetString(), yard.GetProperty("name").GetString()));
        Assert.Equal(host.Time.GetUtcNow(), yard.GetProperty("deletedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Under_fixed_days_a_deleted_camera_whose_footage_is_still_there_is_named_too_so_its_footage_can_be_deleted()
    {
        await using ControlHostFixture host = await SignedInAsync();
        CameraStore cameras = host.Services.GetRequiredService<CameraStore>();
        MediaLinkTests.AddCamera(host, "yard");
        cameras.Delete("yard");
        host.Media.Status.Storage = new Wire.StorageStatus { LimitBytes = 900, UsedBytes = 300, Strategy = Wire.RetentionStrategy.Days };
        host.Media.Status.Storage.Estimates.Add(new Wire.StreamEstimate { CameraId = "yard", Role = Wire.StreamRole.Main, UsedBytes = 100 });
        await host.SyncAsync();

        JsonElement deleted = (await HealthAsync(host)).GetProperty("storage").GetProperty("deletedCameras");

        Assert.Equal("yard", Assert.Single(deleted.EnumerateArray()).GetProperty("cameraId").GetString());
    }

    [Fact]
    public async Task An_alert_names_a_camera_only_by_the_id_of_a_device_that_exists()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        foreach (string camera in new[] { "gate", "deleted-long-ago", "../not an id" })
        {
            host.Media.Status.Alerts.Add(new Wire.Alert { Kind = AlertKinds.RetentionDeleteFailed, Severity = Wire.AlertSeverity.Warning, Message = "A file could not be deleted.", CameraId = camera });
        }

        await host.SyncAsync();

        Assert.Equal(["gate", null, null], Alerts(await HealthAsync(host)).Select(alert => alert.Camera));
    }

    [Fact]
    public async Task A_superseded_push_shows_the_refusals_of_the_one_that_was_applied()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        host.Media.AnswerOutcome = Wire.ApplyOutcome.Superseded;
        host.Media.Refuse["gate"] = "No.";
        await host.SyncAsync();
        host.Media.Status.Cameras.Clear();
        await host.SyncAsync();

        Assert.Equal([(AlertKinds.CameraRefused, "gate", "error")], Alerts(await HealthAsync(host)));
    }

    [Fact]
    public async Task A_severity_or_a_kind_from_a_newer_media_core_is_shown_as_a_warning_by_its_message()
    {
        await using ControlHostFixture host = await SignedInAsync();
        host.Media.Status.Alerts.Add(new Wire.Alert { Kind = "from-the-future", Severity = (Wire.AlertSeverity)7, Message = "Something new." });
        await host.SyncAsync();

        JsonElement health = await HealthAsync(host);

        Assert.Equal(("from-the-future", null, "warning"), Assert.Single(Alerts(health)));
        Assert.Equal(host.Time.GetUtcNow(), health.GetProperty("alerts")[0].GetProperty("since").GetDateTimeOffset());
    }

    [Fact]
    public async Task An_alert_keeps_the_time_it_was_first_seen()
    {
        await using ControlHostFixture host = await SignedInAsync();
        host.Media.Down = true;
        await host.SyncAsync();
        DateTimeOffset first = (await HealthAsync(host)).GetProperty("alerts")[0].GetProperty("since").GetDateTimeOffset();

        host.Time.StepWallClock(TimeSpan.FromMinutes(3));
        await host.SyncAsync();
        JsonElement later = (await HealthAsync(host)).GetProperty("alerts")[0];

        Assert.Equal(("media-core-unreachable", first), (later.GetProperty("kind").GetString(), later.GetProperty("since").GetDateTimeOffset()));
    }

    [Fact]
    public async Task A_camera_that_needs_its_login_is_said_by_id_also_while_the_media_core_is_away()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.SpoilLogin(host, "gate");
        host.Media.Down = true;
        await host.SyncAsync();

        Assert.Equal(
            [(AlertKinds.MediaCoreUnreachable, null, "error"), (AlertKinds.CameraNeedsLogin, "gate", "error")],
            Alerts(await HealthAsync(host)));
    }

    [Fact]
    public async Task A_camera_kept_as_it_runs_for_its_login_is_said_once_as_needing_its_login()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        await host.SyncAsync();
        MediaLinkTests.SpoilLogin(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        host.Link.Changed();
        await host.SyncAsync();

        Assert.Equal(
            [(AlertKinds.CameraNeedsLogin, "gate", "error")],
            Alerts(await HealthAsync(host)));
    }

    [Fact]
    public async Task A_camera_that_needs_its_login_and_never_ran_is_said_not_to_be_recorded()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.SpoilLogin(host, "gate");
        await host.SyncAsync();

        JsonElement alert = Assert.Single((await HealthAsync(host)).GetProperty("alerts").EnumerateArray());

        Assert.Equal((AlertKinds.CameraNeedsLogin, "gate"), (alert.GetProperty("kind").GetString(), alert.GetProperty("cameraId").GetString()));
        Assert.EndsWith("It is not recorded until its login is entered again.", alert.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camera_that_needs_its_login_and_runs_is_said_to_go_on_with_the_login_it_had()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        await host.SyncAsync();
        MediaLinkTests.SpoilLogin(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        host.Link.Changed();
        await host.SyncAsync();

        JsonElement alert = Assert.Single((await HealthAsync(host)).GetProperty("alerts").EnumerateArray());

        Assert.Contains("goes on with the login it last had", alert.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camera_the_media_core_refused_is_said_with_its_reason_and_what_it_runs()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        await host.SyncAsync();
        host.Media.Refuse["gate"] = "Its stream address is not one the recorder can use.";
        host.Services.GetRequiredService<CameraStore>().ReplaceSecret("gate", new CameraSecret("viewer", "x", new Uri("rtsp://192.0.2.10/other"), null));
        host.Link.Changed();
        await host.SyncAsync();

        JsonElement alert = Assert.Single((await HealthAsync(host)).GetProperty("alerts").EnumerateArray());

        Assert.Equal((AlertKinds.CameraRefused, "gate", "error"), (alert.GetProperty("kind").GetString(), alert.GetProperty("cameraId").GetString(), alert.GetProperty("severity").GetString()));
        Assert.Equal("The recorder refused this camera's new settings and goes on with those of version 1: Its stream address is not one the recorder can use.", alert.GetProperty("message").GetString());
    }

    [Fact]
    public async Task A_refusal_from_a_media_core_that_reports_no_cameras_is_taken_from_its_answer()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        host.Media.Refuse["gate"] = "No.";
        await host.SyncAsync();
        host.Media.Status.Cameras.Clear();
        await host.SyncAsync();

        Assert.Equal([(AlertKinds.CameraRefused, "gate", "error")], Alerts(await HealthAsync(host)));
    }

    [Fact]
    public async Task A_camera_the_media_core_has_nothing_of_once_it_runs_this_version_is_not_recorded()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");

        // Not pushed yet: nothing to say.
        Assert.Empty(Alerts(await HealthAsync(host)));

        await host.SyncAsync();
        host.Media.Status.Cameras.Clear();
        await host.SyncAsync();

        Assert.Equal([(AlertKinds.CameraNotRecorded, "gate", "error")], Alerts(await HealthAsync(host)));
    }

    [Fact]
    public async Task A_configuration_refused_whole_is_said_with_the_reason()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        host.Media.RefuseWhole = "The segment length must be 2 to 600 seconds.";
        await host.SyncAsync();

        JsonElement alert = Assert.Single((await HealthAsync(host)).GetProperty("alerts").EnumerateArray());

        Assert.Equal(AlertKinds.ConfigurationRefused, alert.GetProperty("kind").GetString());
        Assert.EndsWith("The segment length must be 2 to 600 seconds.", alert.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_database_found_behind_the_media_core_that_stops_nothing_is_said_as_a_warning()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        host.Media.Status.AppliedVersion = 9;
        host.Media.Status.Cameras.Add(new Wire.CameraState { CameraId = "gate", RunsVersion = 9 });
        await host.SyncAsync();

        Assert.Equal([(AlertKinds.DatabaseBehindMediaCore, null, "warning")], Alerts(await HealthAsync(host)));
    }

    [Fact]
    public async Task A_replacement_that_would_stop_recording_is_said_as_an_error_with_the_way_out()
    {
        await using ControlHostFixture host = await SignedInAsync();
        host.Media.Status.AppliedVersion = 9;
        host.Media.Status.Cameras.Add(new Wire.CameraState { CameraId = "gate", RunsVersion = 9 });
        await host.SyncAsync();

        JsonElement alert = Assert.Single((await HealthAsync(host)).GetProperty("alerts").EnumerateArray());

        Assert.Equal((AlertKinds.ConfigurationReplacementHeld, "error"), (alert.GetProperty("kind").GetString(), alert.GetProperty("severity").GetString()));
        Assert.Contains("would stop recording 1 camera(s)", alert.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("POST api/v1/media/replace", alert.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stored_settings_that_cannot_be_read_and_a_damaged_camera_record_are_said()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        using (SqliteConnection connection = host.Services.GetRequiredService<ControlDatabase>().Connect())
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = """
                INSERT INTO settings (scope, json, updated_ms, revision) VALUES ('global', '{"no.such.setting": 1}', 0, 1);
                UPDATE cameras SET created_ms = 'not a time' WHERE id = 'gate';
                """;
            command.ExecuteNonQuery();
        }

        await host.SyncAsync();

        Assert.Equal(
            [(AlertKinds.SettingsUnreadable, null, "warning"), (AlertKinds.CameraRecordDamaged, "gate", "warning")],
            Alerts(await HealthAsync(host)));
    }

    [Fact]
    public async Task No_health_answer_holds_an_address_or_a_login()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        MediaLinkTests.SpoilLogin(host, "yard");
        host.Media.Refuse["gate"] = "Refused.";
        await host.SyncAsync();

        string text = await host.Client.GetStringAsync("api/v1/health");

        Assert.DoesNotContain("192.0.2.10", text, StringComparison.Ordinal);
        Assert.DoesNotContain("rtsp", text, StringComparison.Ordinal);
        Assert.DoesNotContain("viewer", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_alert_kind_constant_is_in_the_list_and_the_media_cores_are_the_ones_the_contract_names()
    {
        string[] constants =
        [
            .. typeof(AlertKinds).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
                .Where(field => field.IsLiteral && field.FieldType == typeof(string))
                .Select(field => (string)field.GetRawConstantValue()!),
        ];
        Assert.Equal(constants.Order(StringComparer.Ordinal), AlertKinds.All.Order(StringComparer.Ordinal));

        string proto = File.ReadAllText(SolutionFiles.File("src", "Bullseye.Contracts", "media_core.proto"));
        Match comment = ProtoKinds().Match(proto);
        Assert.True(comment.Success);
        string[] named = [.. Regex.Matches(comment.Groups["list"].Value, "[a-z]+(?:-[a-z]+)+").Select(match => match.Value)];
        Assert.Equal(named, AlertKinds.MediaCore);
        Assert.Subset(AlertKinds.All.ToHashSet(), AlertKinds.MediaCore.ToHashSet());
    }

    [GeneratedRegex(@"for example (?<list>[a-z\-,\s/]+)\. The set grows", RegexOptions.Singleline)]
    private static partial Regex ProtoKinds();

    [GeneratedRegex(@"export const ALERT_KINDS = \[(?<list>[^\]]*)\]", RegexOptions.Singleline)]
    private static partial Regex WebKinds();

    [Fact]
    public async Task A_model_the_ai_host_refused_is_an_alert_that_names_the_model_and_the_cameras_it_affects()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        var ai = (FakeAiHost)host.Services.GetRequiredService<IAiHost>();
        ai.Reply = _ => new Bullseye.Contracts.Ai.ApplyAnalysisReply { RefusedModel = "slow-model" };
        var settings = host.Services.GetRequiredService<SettingsStore>();
        settings.SaveGlobal(settings.Global() with { DetectionModel = "slow-model" });
        settings.SaveCamera("gate", new SettingsLayer { DetectionEnabled = true });
        await host.SyncAsync();
        await host.Services.GetRequiredService<AnalysisConfigurationPusher>().SyncOnceAsync(CancellationToken.None);

        JsonElement alert = Assert.Single(
            (await HealthAsync(host)).GetProperty("alerts").EnumerateArray(),
            alert => alert.GetProperty("kind").GetString() == AlertKinds.AiModelRefused);

        Assert.Equal("warning", alert.GetProperty("severity").GetString());
        Assert.Equal(JsonValueKind.Null, alert.GetProperty("cameraId").ValueKind);
        string message = alert.GetProperty("message").GetString()!;
        Assert.Contains("slow-model", message, StringComparison.Ordinal);
        Assert.Contains("gate", message, StringComparison.Ordinal);
        Assert.DoesNotContain("yard", message, StringComparison.Ordinal);

        // The next push the AI host takes whole ends the alert.
        ai.Reply = null;
        settings.SaveGlobal(settings.Global() with { DetectionModel = "yolo11n" });
        await host.Services.GetRequiredService<AnalysisConfigurationPusher>().SyncOnceAsync(CancellationToken.None);
        Assert.DoesNotContain(Alerts(await HealthAsync(host)), alert => alert.Kind == AlertKinds.AiModelRefused);
    }

    [Fact]
    public async Task A_camera_the_ai_host_refused_is_an_alert_for_that_camera_and_none_is_raised_while_all_is_taken()
    {
        await using ControlHostFixture host = await SignedInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        var ai = (FakeAiHost)host.Services.GetRequiredService<IAiHost>();
        var settings = host.Services.GetRequiredService<SettingsStore>();
        settings.SaveGlobal(settings.Global() with { DetectionEnabled = true });
        await host.SyncAsync();
        var pusher = host.Services.GetRequiredService<AnalysisConfigurationPusher>();
        await pusher.SyncOnceAsync(CancellationToken.None);
        Assert.DoesNotContain(Alerts(await HealthAsync(host)), alert => alert.Kind == AlertKinds.AiModelRefused);

        ai.Reply = _ => new Bullseye.Contracts.Ai.ApplyAnalysisReply { RefusedCameras = { "yard" } };
        settings.SaveCamera("yard", new SettingsLayer { DetectionRateFps = 3 });
        await pusher.SyncOnceAsync(CancellationToken.None);

        JsonElement alert = Assert.Single(
            (await HealthAsync(host)).GetProperty("alerts").EnumerateArray(),
            alert => alert.GetProperty("kind").GetString() == AlertKinds.AiModelRefused);
        Assert.Equal("yard", alert.GetProperty("cameraId").GetString());
        Assert.Contains("yard", alert.GetProperty("message").GetString()!, StringComparison.Ordinal);
    }

    [Fact]
    public void The_server_and_the_web_app_know_the_same_alert_kinds()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Bullseye.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        string types = File.ReadAllText(Path.Combine(directory.FullName, "web", "src", "api", "types.ts"));
        Match list = WebKinds().Match(types);
        Assert.True(list.Success);
        string[] web = [.. Regex.Matches(list.Groups["list"].Value, "'([a-z-]+)'").Select(match => match.Groups[1].Value)];

        Assert.Equal(AlertKinds.All, web);
        Assert.Equal(AlertKinds.All.Count, AlertKinds.All.Distinct().Count());
    }
}
