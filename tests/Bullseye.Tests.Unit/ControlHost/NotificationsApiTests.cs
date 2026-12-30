using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class NotificationsApiTests
{
    private static readonly string[] CameraRows = ["camera_offline", "camera_online"];
    private static readonly string[] EventRows =
    [
        "onvif_profile_t.motion", "onvif_profile_t.tamper", "onvif_profile_t.audio_alarm", "onvif_profile_t.io_input",
        "onvif_profile_m.person", "onvif_profile_m.vehicle", "onvif_profile_m.face", "onvif_profile_m.plate", "onvif_profile_m.line_cross", "onvif_profile_m.intrusion",
        "server_analytics.person", "server_analytics.vehicle", "server_analytics.animal",
    ];
    private static readonly string[] HealthRows =
    [
        "camera_stream_down", "camera_stream_down_ended", "camera_stream_flapping", "camera_stream_flapping_ended",
        "recording_degraded", "recording_degraded_ended", "recording_gaps", "recording_gaps_ended",
    ];
    private static readonly string[] HealthGroups = [.. HealthRows.Select(_ => "cameras")];
    private static readonly string[] AllRows = ["camera_offline", "camera_online", "recorder_unreachable", "bullseye_offline", "storage_problem", .. HealthRows, "cameras_down_together", "cameras_down_together_ended", "mode_changed", "update_ended", "access_token_expiring", .. EventRows];
    private static readonly string[] Gate = ["gate"];
    private static readonly string[] Nowhere = ["nowhere"];
    private static readonly string[] Yard = ["yard"];

    private static async Task<ControlHostFixture> HostAsync(params INotificationChannel[] channels)
    {
        // The matrix's notes of the retired events.counted as they were until the camera alarms conversion: held back here.
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            CountedBox.Held(services);
            foreach (INotificationChannel channel in channels)
            {
                services.AddSingleton(channel);
            }
        });
        foreach (string id in new[] { "gate", "yard" })
        {
            host.Services.GetRequiredService<CameraStore>().Add(
                new CameraRecord(id, id, "Vendor", "Model", "192.0.2.50", null, null, null, host.Time.GetUtcNow()),
                new CameraSecret("u", "p", new Uri("rtsp://192.0.2.50/live"), null));
        }

        await UsersApiTests.SignInAdminAsync(host);
        return host;
    }

    /// <summary>Makes a view only user and signs a browser of their own in as them.</summary>
    private static async Task<HttpClient> VeraAsync(ControlHostFixture host, string[]? onlyCameras = null)
    {
        object viewScope = onlyCameras is null ? new { kind = "allExcept", cameras = Array.Empty<string>() } : new { kind = "noneExcept", cameras = onlyCameras };
        await UsersApiTests.CreateAsync(host.Client, new { name = "Userf", level = "viewOnly", viewScope, password = "a-long-enough-password" });
        HttpClient userf = host.NewBrowser(IPAddress.Parse("192.0.2.20"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(userf, "Userf");
        return userf;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> PutRulesAsync(HttpClient client, object rules, object? cameras = null) =>
        await UsersApiTests.ReadAsync(await client.PutAsJsonAsync("api/v1/notifications/rules", new { rules, cameras = cameras ?? new { kind = "allExcept", cameras = Array.Empty<string>() } }));

    private static string[] Triggers(JsonElement answer) => [.. answer.GetProperty("rules").EnumerateArray().Select(row => row.GetProperty("trigger").GetString()!)];

    private static JsonElement Row(JsonElement answer, string trigger) => answer.GetProperty("rules").EnumerateArray().Single(row => row.GetProperty("trigger").GetString() == trigger);

    [Fact]
    public async Task A_user_reads_and_saves_only_their_own_rules()
    {
        await using ControlHostFixture host = await HostAsync();
        HttpClient userf = await VeraAsync(host);

        // Userf turns off her push for a camera going offline and narrows her cameras.
        (HttpStatusCode saved, JsonElement answer) = await PutRulesAsync(
            userf,
            new[] { new { trigger = "camera_offline", push = false, email = false }, new { trigger = "camera_online", push = true, email = false } },
            new { kind = "noneExcept", cameras = Gate });
        Assert.Equal(HttpStatusCode.OK, saved);
        Assert.False(Row(answer, "camera_offline").GetProperty("push").GetBoolean());
        Assert.True(Row(answer, "camera_online").GetProperty("push").GetBoolean());
        Assert.Equal("noneExcept", answer.GetProperty("cameras").GetProperty("kind").GetString());

        // She reads back what she saved.
        (_, JsonElement hers) = await UsersApiTests.ReadAsync(await userf.GetAsync("api/v1/notifications/rules"));
        Assert.False(Row(hers, "camera_offline").GetProperty("push").GetBoolean());
        Assert.Equal(Gate, hers.GetProperty("cameras").GetProperty("cameras").EnumerateArray().Select(camera => camera.GetString()));

        // The admin's rules are the admin's own: the defaults, untouched.
        (_, JsonElement admins) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/notifications/rules"));
        Assert.True(Row(admins, "camera_offline").GetProperty("push").GetBoolean());
        Assert.True(Row(admins, "camera_offline").GetProperty("email").GetBoolean());
        Assert.Equal("allExcept", admins.GetProperty("cameras").GetProperty("kind").GetString());
    }

    [Fact]
    public async Task A_non_admin_gets_only_the_camera_rows_the_recorder_row_the_outage_row_and_the_mode_row()
    {
        await using ControlHostFixture host = await HostAsync();
        HttpClient userf = await VeraAsync(host);

        (_, JsonElement hers) = await UsersApiTests.ReadAsync(await userf.GetAsync("api/v1/notifications/rules"));
        (_, JsonElement admins) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/notifications/rules"));

        // As decided: the recorder not answering and an outage are listed for everyone, off by default; storage is for admins.
        Assert.Equal([.. CameraRows, "recorder_unreachable", "bullseye_offline", .. HealthRows, "mode_changed", .. EventRows], Triggers(hers));
        Assert.Equal(["cameras", "cameras", "system", "system", .. HealthGroups, "system", .. EventGroups], hers.GetProperty("rules").EnumerateArray().Select(row => row.GetProperty("group").GetString()));
        Assert.False(Row(hers, "recorder_unreachable").GetProperty("push").GetBoolean());
        Assert.False(Row(hers, "recorder_unreachable").GetProperty("email").GetBoolean());
        Assert.False(Row(hers, "bullseye_offline").GetProperty("push").GetBoolean());
        Assert.False(Row(hers, "bullseye_offline").GetProperty("email").GetBoolean());
        Assert.True(Row(admins, "bullseye_offline").GetProperty("push").GetBoolean());
        Assert.True(Row(admins, "bullseye_offline").GetProperty("email").GetBoolean());
        Assert.Equal(AllRows, Triggers(admins));
        Assert.Equal(["cameras", "cameras", "system", "system", "system", .. HealthGroups, "system", "system", "system", "system", "system", .. EventGroups], admins.GetProperty("rules").EnumerateArray().Select(row => row.GetProperty("group").GetString()));

        // Her matrix is the default one: push for a camera offline, the camera-event defaults, nothing by e-mail.
        Assert.True(Row(hers, "camera_offline").GetProperty("push").GetBoolean());
        Assert.False(Row(hers, "camera_offline").GetProperty("email").GetBoolean());
        Assert.False(Row(hers, "camera_online").GetProperty("push").GetBoolean());
    }

    private static readonly string[] EventGroups = [.. EventRows.Select(row => row[..row.IndexOf('.', StringComparison.Ordinal)])];

    [Fact]
    public async Task The_rules_list_the_camera_event_rows_in_their_two_groups_in_the_documented_order()
    {
        await using ControlHostFixture host = await HostAsync();

        (_, JsonElement admins) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/notifications/rules"));

        string[] events = [.. Triggers(admins).Where(trigger => trigger.Contains('.', StringComparison.Ordinal))];
        Assert.Equal(EventRows, events);
        Assert.Equal(4, EventGroups.Count(group => group == "onvif_profile_t"));
        Assert.Equal(6, EventGroups.Count(group => group == "onvif_profile_m"));
        Assert.Equal("onvif_profile_t", Row(admins, "onvif_profile_t.motion").GetProperty("group").GetString());
        Assert.Equal("onvif_profile_m", Row(admins, "onvif_profile_m.person").GetProperty("group").GetString());
        Assert.False(Row(admins, "onvif_profile_t.motion").GetProperty("push").GetBoolean());
        Assert.True(Row(admins, "onvif_profile_t.tamper").GetProperty("push").GetBoolean());
        Assert.True(Row(admins, "onvif_profile_m.intrusion").GetProperty("push").GetBoolean());
    }

    [Fact]
    public async Task Our_detectors_alert_rows_are_listed_in_a_group_of_their_own_and_each_user_can_switch_one_off()
    {
        await using ControlHostFixture host = await HostAsync();
        HttpClient userf = await VeraAsync(host);
        (_, JsonElement before) = await UsersApiTests.ReadAsync(await userf.GetAsync("api/v1/notifications/rules"));
        Assert.Equal("server_analytics", Row(before, "server_analytics.person").GetProperty("group").GetString());
        Assert.True(Row(before, "server_analytics.person").GetProperty("push").GetBoolean());

        // The admin switches the person row off for themself; Userf's stays as it was.
        using HttpResponseMessage saved = await host.Client.PutAsJsonAsync("api/v1/notifications/rules", new
        {
            rules = new[] { new { trigger = "server_analytics.person", push = false, email = false } },
            cameras = new { kind = "allExcept", cameras = Array.Empty<string>() },
        });
        (_, JsonElement admins) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/notifications/rules"));
        (_, JsonElement hers) = await UsersApiTests.ReadAsync(await userf.GetAsync("api/v1/notifications/rules"));

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.False(Row(admins, "server_analytics.person").GetProperty("push").GetBoolean());
        Assert.True(Row(admins, "server_analytics.vehicle").GetProperty("push").GetBoolean());
        Assert.True(Row(hers, "server_analytics.person").GetProperty("push").GetBoolean());
    }

    [Fact]
    public async Task A_camera_event_row_says_when_its_type_is_switched_off_for_recording()
    {
        await using ControlHostFixture host = await HostAsync();
        Assert.True(host.Services.GetRequiredService<SettingsStore>().SaveGlobal(new SettingsLayer
        {
            EventRecording = new Dictionary<string, bool>(StringComparer.Ordinal) { ["events.record.onvif_profile_t.motion"] = false },
        }).IsSaved);

        (_, JsonElement admins) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/notifications/rules"));

        Assert.True(Row(admins, "onvif_profile_t.motion").GetProperty("recordedOff").GetBoolean());
        Assert.True(Row(admins, "onvif_profile_t.io_input").GetProperty("recordedOff").GetBoolean());
        string[] others = [.. Triggers(admins).Where(trigger => trigger is not "onvif_profile_t.motion" and not "onvif_profile_t.io_input")];
        Assert.All(others, trigger => Assert.False(Row(admins, trigger).GetProperty("recordedOff").GetBoolean()));
    }

    [Fact]
    public async Task A_detected_type_that_is_an_alert_on_no_camera_is_not_an_alert_on_all_of_them()
    {
        await using ControlHostFixture host = await HostAsync();

        (_, JsonElement admins) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/notifications/rules"));

        // By default only Profile M, the server's analytics and tamper alert: motion is detected on both cameras and alerts on none.
        JsonElement motion = Row(admins, "onvif_profile_t.motion");
        Assert.True(motion.GetProperty("alertOff").GetBoolean());
        Assert.Equal(2, motion.GetProperty("cameras").GetInt32());
        Assert.Equal(2, motion.GetProperty("alertOffCameras").GetInt32());
        Assert.Equal(0, motion.GetProperty("recordedOffCameras").GetInt32());
        // A type that is not detected says that instead, and a server row says neither and counts no camera.
        JsonElement input = Row(admins, "onvif_profile_t.io_input");
        Assert.True(input.GetProperty("recordedOff").GetBoolean());
        Assert.False(input.GetProperty("alertOff").GetBoolean());
        Assert.Equal(2, input.GetProperty("recordedOffCameras").GetInt32());
        JsonElement offline = Row(admins, "camera_offline");
        Assert.False(offline.GetProperty("alertOff").GetBoolean());
        Assert.Equal(0, offline.GetProperty("cameras").GetInt32());
    }

    [Fact]
    public async Task A_camera_that_makes_a_type_an_alert_leaves_it_not_an_alert_on_the_others_only()
    {
        await using ControlHostFixture host = await HostAsync();
        Assert.True(host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer
        {
            EventRecording = new Dictionary<string, bool>(StringComparer.Ordinal) { ["events.record.onvif_profile_t.io_input"] = true },
        }).IsSaved);
        CountedBox.Set(host.Services, null, CountedBox.Own("gate", new CountedEvent(EventSource.OnvifProfileT, "motion")));

        (_, JsonElement admins) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/notifications/rules"));

        // Motion alerts on the gate, so the row can notify: it is not an alert on 1 of 2 cameras, not on all of them.
        JsonElement motion = Row(admins, "onvif_profile_t.motion");
        Assert.False(motion.GetProperty("alertOff").GetBoolean());
        Assert.Equal(1, motion.GetProperty("alertOffCameras").GetInt32());
        Assert.Equal(2, motion.GetProperty("cameras").GetInt32());
        // The gate detects its input signal; the yard follows the global default, off.
        JsonElement input = Row(admins, "onvif_profile_t.io_input");
        Assert.False(input.GetProperty("recordedOff").GetBoolean());
        Assert.Equal(1, input.GetProperty("recordedOffCameras").GetInt32());
        Assert.Equal(1, input.GetProperty("alertOffCameras").GetInt32());
    }

    [Fact]
    public async Task A_type_that_alerts_on_every_camera_is_off_on_none_of_them()
    {
        await using ControlHostFixture host = await HostAsync();

        (_, JsonElement admins) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/notifications/rules"));

        JsonElement tamper = Row(admins, "onvif_profile_t.tamper");
        Assert.False(tamper.GetProperty("recordedOff").GetBoolean());
        Assert.False(tamper.GetProperty("alertOff").GetBoolean());
        Assert.Equal(0, tamper.GetProperty("recordedOffCameras").GetInt32());
        Assert.Equal(0, tamper.GetProperty("alertOffCameras").GetInt32());
        Assert.Equal(2, tamper.GetProperty("cameras").GetInt32());
    }

    [Fact]
    public async Task A_scoped_user_counts_only_the_cameras_they_may_see()
    {
        await using ControlHostFixture host = await HostAsync();
        CountedBox.Set(host.Services, null, CountedBox.Own("yard", new CountedEvent(EventSource.OnvifProfileT, "motion")));
        HttpClient userf = await VeraAsync(host, Gate);

        (_, JsonElement rules) = await UsersApiTests.ReadAsync(await userf.GetAsync("api/v1/notifications/rules"));

        // Userf sees only the gate, where motion is not an alert; the yard, where it is, is not hers to count.
        JsonElement motion = Row(rules, "onvif_profile_t.motion");
        Assert.True(motion.GetProperty("alertOff").GetBoolean());
        Assert.Equal(1, motion.GetProperty("cameras").GetInt32());
    }

    [Fact]
    public async Task The_input_row_is_switched_off_for_recording_by_default_until_the_global_layer_switches_it_on()
    {
        await using ControlHostFixture host = await HostAsync();
        (_, JsonElement before) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/notifications/rules"));
        Assert.True(host.Services.GetRequiredService<SettingsStore>().SaveGlobal(new SettingsLayer
        {
            EventRecording = new Dictionary<string, bool>(StringComparer.Ordinal) { ["events.record.onvif_profile_t.io_input"] = true },
        }).IsSaved);

        (_, JsonElement after) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/notifications/rules"));

        Assert.True(Row(before, "onvif_profile_t.io_input").GetProperty("recordedOff").GetBoolean());
        Assert.False(Row(after, "onvif_profile_t.io_input").GetProperty("recordedOff").GetBoolean());
    }

    [Fact]
    public async Task A_non_admin_gets_the_camera_and_camera_event_rows_and_not_the_system_rows()
    {
        await using ControlHostFixture host = await HostAsync();
        HttpClient userf = await VeraAsync(host);

        (_, JsonElement hers) = await UsersApiTests.ReadAsync(await userf.GetAsync("api/v1/notifications/rules"));

        Assert.Subset(Triggers(hers).ToHashSet(), EventRows.ToHashSet());
        Assert.DoesNotContain("storage_problem", Triggers(hers));
        Assert.DoesNotContain("access_token_expiring", Triggers(hers));
        Assert.True(Row(hers, "onvif_profile_m.person").GetProperty("push").GetBoolean());
        Assert.False(Row(hers, "onvif_profile_t.motion").GetProperty("push").GetBoolean());
    }

    [Fact]
    public async Task A_user_with_rules_saved_before_this_task_gets_the_defaults_for_the_new_rows()
    {
        await using ControlHostFixture host = await HostAsync();
        // Saved rules: one changed row, stored as text, and none for any camera event.
        await PutRulesAsync(host.Client, new[] { new { trigger = "camera_online", push = false, email = false } });

        (_, JsonElement admins) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/notifications/rules"));

        Assert.False(Row(admins, "camera_online").GetProperty("push").GetBoolean());
        Assert.Equal(AllRows, Triggers(admins));
        Assert.True(Row(admins, "onvif_profile_t.tamper").GetProperty("push").GetBoolean());
        Assert.False(Row(admins, "onvif_profile_t.audio_alarm").GetProperty("push").GetBoolean());
    }

    [Fact]
    public async Task Saving_a_row_that_is_not_a_trigger_is_422()
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode vendor, _) = await PutRulesAsync(host.Client, new[] { new { trigger = "onvif_profile_t.vendor.RuleEngine/CellMotion", push = true, email = false } });
        (HttpStatusCode pooled, _) = await PutRulesAsync(host.Client, new[] { new { trigger = "person", push = true, email = false } });
        (HttpStatusCode wrongSource, _) = await PutRulesAsync(host.Client, new[] { new { trigger = "onvif_profile_t.person", push = true, email = false } });
        (HttpStatusCode good, _) = await PutRulesAsync(host.Client, new[] { new { trigger = "onvif_profile_t.motion", push = true, email = false } });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, vendor);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, pooled);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongSource);
        Assert.Equal(HttpStatusCode.OK, good);
    }

    [Fact]
    public async Task Saving_a_system_row_as_a_non_admin_is_refused()
    {
        await using ControlHostFixture host = await HostAsync();
        HttpClient userf = await VeraAsync(host);

        (HttpStatusCode status, JsonElement problem) = await PutRulesAsync(
            userf,
            new[] { new { trigger = "camera_offline", push = false, email = false }, new { trigger = "storage_problem", push = true, email = true } });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("urn:bullseye:problem:validation", problem.GetProperty("type").GetString());
        Assert.Contains(problem.GetProperty("errors").EnumerateArray(), error => error.GetProperty("path").GetString() == "rules");

        // Nothing of it was saved, not even the row that was allowed.
        (_, JsonElement hers) = await UsersApiTests.ReadAsync(await userf.GetAsync("api/v1/notifications/rules"));
        Assert.True(Row(hers, "camera_offline").GetProperty("push").GetBoolean());
    }

    [Fact]
    public async Task A_non_admin_may_turn_the_recorder_not_answering_on_and_is_then_told()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        HttpClient userf = await VeraAsync(host, Gate);
        string veraId = host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Name == "Userf").Id;

        (HttpStatusCode status, JsonElement answer) = await PutRulesAsync(userf, new[] { new { trigger = "recorder_unreachable", push = true, email = false } });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(Row(answer, "recorder_unreachable").GetProperty("push").GetBoolean());

        DateTimeOffset now = host.Time.GetUtcNow();
        var down = new BoxEvent("000000000000aaaaaaaaaaaaaaaa", EventSources.System, SystemEventKinds.RecorderUnreachable, null, EventSeverity.Error, now, null, "The recorder process does not answer.", new Dictionary<string, string>());
        await host.Services.GetRequiredService<NotificationDispatcher>().HandleAsync(new EventChange(down, EventPhase.Started), CancellationToken.None);

        Assert.Contains(veraId, push.Calls.Select(call => call.UserId));
        Assert.All(push.Calls, call => Assert.Equal("The recorder is not answering", call.Notice.Title));
    }

    [Fact]
    public async Task A_user_who_turns_mode_changed_on_is_told_when_the_mode_is_switched()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        HttpClient userf = await VeraAsync(host, Gate);
        string veraId = host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Name == "Userf").Id;
        (_, JsonElement before) = await UsersApiTests.ReadAsync(await userf.GetAsync("api/v1/notifications/rules"));
        Assert.False(Row(before, "mode_changed").GetProperty("push").GetBoolean());

        (HttpStatusCode status, _) = await PutRulesAsync(userf, new[] { new { trigger = "mode_changed", push = true, email = false } });
        Assert.Equal(HttpStatusCode.OK, status);
        (HttpStatusCode switched, _) = await UsersApiTests.ReadAsync(await host.Client.PutAsJsonAsync("api/v1/modes/active", new { mode = "away", hold = "indefinite" }));
        Assert.Equal(HttpStatusCode.OK, switched);

        BoxEvent change = Assert.Single(host.Events.List(new EventQuery(null, null, EventSources.System, SystemEventKinds.ModeChanged, null, null, 10)));
        await host.Services.GetRequiredService<NotificationDispatcher>().HandleAsync(new EventChange(change, EventPhase.Started), CancellationToken.None);

        FakeNotificationChannel.Call told = Assert.Single(push.Calls, call => call.UserId == veraId);
        Assert.Equal("Mode changed", told.Notice.Title);
        Assert.Equal("Away, switched by admin, until changed.", told.Notice.Body);
        Assert.DoesNotContain("·", told.Notice.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_the_rows_a_user_changed_are_stored_so_the_rest_follow_later_defaults()
    {
        await using ControlHostFixture host = await HostAsync();

        // Both rows are sent, one as the admin default and one changed.
        await PutRulesAsync(host.Client, new[] { new { trigger = "camera_offline", push = true, email = true }, new { trigger = "camera_online", push = false, email = false } });

        using Microsoft.Data.Sqlite.SqliteConnection connection = host.Services.GetRequiredService<ControlDatabase>().Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT trigger FROM notification_rules;";
        using Microsoft.Data.Sqlite.SqliteDataReader reader = command.ExecuteReader();
        List<string> stored = [];
        while (reader.Read())
        {
            stored.Add(reader.GetString(0));
        }

        Assert.Equal(["camera_online"], stored);
    }

    [Fact]
    public async Task A_rule_or_a_camera_that_does_not_exist_is_refused_with_the_field_named()
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode unknownRule, JsonElement ruleProblem) = await PutRulesAsync(host.Client, new[] { new { trigger = "no_such_trigger", push = true, email = true } });
        (HttpStatusCode twice, _) = await PutRulesAsync(host.Client, new[] { new { trigger = "camera_offline", push = true, email = true }, new { trigger = "camera_offline", push = false, email = true } });
        (HttpStatusCode unknownCamera, JsonElement cameraProblem) = await PutRulesAsync(host.Client, Array.Empty<object>(), new { kind = "noneExcept", cameras = Nowhere });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknownRule);
        Assert.Equal("rules", ruleProblem.GetProperty("errors")[0].GetProperty("path").GetString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, twice);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknownCamera);
        Assert.Equal("cameras", cameraProblem.GetProperty("errors")[0].GetProperty("path").GetString());
        Assert.DoesNotContain("nowhere", cameraProblem.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_scoped_user_cannot_tell_a_camera_outside_their_scope_from_one_that_does_not_exist()
    {
        await using ControlHostFixture host = await HostAsync();
        HttpClient userf = await VeraAsync(host, Gate);

        (HttpStatusCode outside, JsonElement outsideProblem) = await PutRulesAsync(userf, Array.Empty<object>(), new { kind = "noneExcept", cameras = Yard });
        (HttpStatusCode missing, JsonElement missingProblem) = await PutRulesAsync(userf, Array.Empty<object>(), new { kind = "noneExcept", cameras = Nowhere });
        (HttpStatusCode own, _) = await PutRulesAsync(userf, Array.Empty<object>(), new { kind = "noneExcept", cameras = Gate });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, outside);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missing);
        Assert.Equal(missingProblem.GetProperty("errors").ToString(), outsideProblem.GetProperty("errors").ToString());
        Assert.Equal(HttpStatusCode.OK, own);
    }

    [Fact]
    public async Task Each_row_says_why_a_channel_is_unavailable()
    {
        await using ControlHostFixture host = await HostAsync();

        (_, JsonElement answer) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/notifications/rules"));

        Assert.All(
            answer.GetProperty("rules").EnumerateArray(),
            row =>
            {
                Assert.False(row.GetProperty("pushAvailable").GetBoolean());
                Assert.False(row.GetProperty("emailAvailable").GetBoolean());
                Assert.Contains("Push", row.GetProperty("unavailableReason").GetString(), StringComparison.Ordinal);
                Assert.Contains("E-mail", row.GetProperty("unavailableReason").GetString(), StringComparison.Ordinal);
            });
    }

    [Fact]
    public async Task A_channel_that_can_reach_the_user_is_available_and_one_that_cannot_says_why()
    {
        var push = new FakeNotificationChannel("push");
        var email = new FakeNotificationChannel("email") { Unavailable = "Add your e-mail address to get e-mail." };
        await using ControlHostFixture host = await HostAsync(push, email);

        (_, JsonElement answer) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/notifications/rules"));

        JsonElement row = Row(answer, "camera_offline");
        Assert.True(row.GetProperty("pushAvailable").GetBoolean());
        Assert.False(row.GetProperty("emailAvailable").GetBoolean());
        Assert.Equal("Add your e-mail address to get e-mail.", row.GetProperty("unavailableReason").GetString());
    }

    [Fact]
    public async Task The_test_route_sends_to_the_signed_in_user_only()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        HttpClient userf = await VeraAsync(host);
        string veraId = host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Name == "Userf").Id;

        (HttpStatusCode status, JsonElement answer) = await UsersApiTests.ReadAsync(await userf.PostAsJsonAsync("api/v1/notifications/test", new { channel = "push" }));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(1, answer.GetProperty("sent").GetInt32());
        Assert.Equal(0, answer.GetProperty("failed").GetInt32());
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("problem").ValueKind);
        FakeNotificationChannel.Call call = Assert.Single(push.Calls);
        Assert.Equal(veraId, call.UserId);
        Assert.Equal("Test notification", call.Notice.Title);
        Assert.Equal("Notifications from Bullseye reach this device.", call.Notice.Body);
    }

    [Fact]
    public async Task The_test_route_says_so_when_the_channel_is_unavailable_fails_or_is_not_a_channel()
    {
        var push = new FakeNotificationChannel("push") { Outcome = _ => DeliveryOutcome.Failed };
        await using ControlHostFixture host = await HostAsync(push);

        // E-mail is not registered at all.
        (_, JsonElement none) = await UsersApiTests.ReadAsync(await host.Client.PostAsJsonAsync("api/v1/notifications/test", new { channel = "email" }));
        Assert.Equal(0, none.GetProperty("sent").GetInt32());
        Assert.Equal(0, none.GetProperty("failed").GetInt32());
        Assert.Equal("E-mail is not set up on this server.", none.GetProperty("problem").GetString());

        // Push is, and fails.
        (_, JsonElement failed) = await UsersApiTests.ReadAsync(await host.Client.PostAsJsonAsync("api/v1/notifications/test", new { channel = "push" }));
        Assert.Equal(1, failed.GetProperty("failed").GetInt32());
        Assert.Equal("The service did not answer.", failed.GetProperty("problem").GetString());

        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(await host.Client.PostAsJsonAsync("api/v1/notifications/test", new { channel = "pigeon" }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("channel", problem.GetProperty("errors")[0].GetProperty("path").GetString());
    }
}
