using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

public class SettingsApiTests
{
    private const string Marker = "pasted-MARKER-text";

    private static readonly string[] InheritMaxDays = [SettingPaths.RetentionMaxDays];
    private static readonly string[] InheritTotalDays = [SettingPaths.RetentionTotalDays];
    private static readonly string[] InheritUnknown = ["no.such.setting"];
    private static readonly string[] InheritLogRules = [SettingPaths.LogRules];

    private static async Task<ControlHostFixture> HostAsync(bool withCamera = false)
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        if (withCamera)
        {
            host.Services.GetRequiredService<CameraStore>().Add(
                new CameraRecord("gate", "Gate", "CameraSim", "H264 Dual", "192.0.2.10", null, null, null, host.Time.GetUtcNow()),
                new CameraSecret(string.Empty, string.Empty, new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));
        }

        return host;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body, string Text)> PatchAsync(HttpClient client, string path, object body)
    {
        using HttpResponseMessage response = await client.PatchAsJsonAsync("api/v1/" + path, body);
        string text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, JsonDocument.Parse(text).RootElement.Clone(), text);
    }

    private static Task<(HttpStatusCode Status, JsonElement Body, string Text)> SetAsync(HttpClient client, string path, Dictionary<string, object?> values) =>
        PatchAsync(client, path, new { values });

    private static async Task<JsonElement> GetAsync(HttpClient client, string path) =>
        JsonDocument.Parse(await client.GetStringAsync("api/v1/" + path)).RootElement.Clone();

    private static JsonElement Value(JsonElement settings, string path) =>
        settings.GetProperty("values").EnumerateArray().Single(value => value.GetProperty("path").GetString() == path);

    private static (JsonElement Value, string? Source) Of(JsonElement settings, string path)
    {
        JsonElement value = Value(settings, path);
        return (value.GetProperty("value"), value.GetProperty("source").GetString());
    }

    private static long ConfigVersion(ControlHostFixture host) => host.Services.GetRequiredService<ControlDatabase>().ConfigVersion;

    private static void Run(ControlHostFixture host, string sql)
    {
        using SqliteConnection connection = host.Services.GetRequiredService<ControlDatabase>().Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public async Task A_fixed_size_over_what_the_disk_holds_for_recordings_is_refused_at_the_field_with_the_most_it_holds()
    {
        // Settings refuses a size bigger than the recordings volume can hold beside its other data and the reserve.
        await using ControlHostFixture host = await HostAsync();
        host.Media.Status.Storage = new Wire.StorageStatus { LimitBytes = 500_000_000_000, UsedBytes = 300_000_000_000, FilesystemBytes = 508_700_000_000, LimitCapped = true };
        await host.SyncAsync();

        (HttpStatusCode over, JsonElement problem, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.SpaceLimitBytes] = 512_000_000_000L });
        (HttpStatusCode most, _, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.SpaceLimitBytes] = 508_000_000_000L });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, over);
        JsonElement error = Assert.Single(problem.GetProperty("errors").EnumerateArray());
        Assert.Equal(SettingPaths.SpaceLimitBytes, error.GetProperty("path").GetString());

        // The most is rounded down to a whole GB, so the figure said can be typed and is taken.
        Assert.Equal("This disk holds at most 508 GB of recordings.", error.GetProperty("message").GetString());
        Assert.Equal(HttpStatusCode.OK, most);
    }

    [Fact]
    public async Task A_fixed_size_is_taken_as_it_is_while_the_disk_figures_are_not_known()
    {
        // The spec: when the filesystem figures cannot be read, the configured number is used alone.
        await using ControlHostFixture host = await HostAsync();
        host.Media.Status.Storage = new Wire.StorageStatus { LimitBytes = 500_000_000_000, UsedBytes = 300_000_000_000 };
        await host.SyncAsync();

        (HttpStatusCode status, _, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.SpaceLimitBytes] = 512_000_000_000L });

        Assert.Equal(HttpStatusCode.OK, status);
    }

    [Fact]
    public async Task Every_setting_is_listed_with_its_built_in_value_unit_description_and_the_layers_revision()
    {
        await using ControlHostFixture host = await HostAsync();

        JsonElement settings = await GetAsync(host.Client, "settings");

        Assert.Equal(SettingCatalog.All.Where(info => info.AllowedAt(SettingLayer.Global)).Select(info => info.Path), settings.GetProperty("values").EnumerateArray().Select(value => value.GetProperty("path").GetString()).Where(path => !EventRecordPaths.IsFamily(path)));
        JsonElement days = Value(settings, SettingPaths.RetentionTotalDays);
        Assert.Equal((30, "default", "days"), (days.GetProperty("value").GetInt32(), days.GetProperty("source").GetString(), days.GetProperty("unit").GetString()));
        Assert.False(string.IsNullOrEmpty(days.GetProperty("description").GetString()));
        Assert.Equal((JsonValueKind.Null, "default"), (Of(settings, SettingPaths.SpaceLimitBytes).Value.ValueKind, Of(settings, SettingPaths.SpaceLimitBytes).Source));
        Assert.Equal(JsonValueKind.Array, Of(settings, SettingPaths.CountedEvents).Value.ValueKind);
        Assert.Equal((0, false), (settings.GetProperty("revision").GetInt64(), settings.GetProperty("unreadable").GetBoolean()));
    }

    [Fact]
    public async Task A_change_is_saved_shown_as_global_and_pushed_to_the_media_core()
    {
        await using ControlHostFixture host = await HostAsync(withCamera: true);

        (HttpStatusCode status, JsonElement settings, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.RetentionTotalDays] = 14, [SettingPaths.SpaceLimitPercent] = 80 });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal((14, "global"), (Of(settings, SettingPaths.RetentionTotalDays).Value.GetInt32(), Of(settings, SettingPaths.RetentionTotalDays).Source));
        Assert.Equal(1, settings.GetProperty("revision").GetInt64());
        long version = ConfigVersion(host);
        Wire.DesiredConfiguration pushed = await host.Media.AppliedAsync(desired => desired.Version == version);
        Assert.Equal((14, 80d), (pushed.GlobalRetention.TotalDays, pushed.SpaceLimitPercent));
        Assert.Equal(14, Of(await GetAsync(host.Client, "settings"), SettingPaths.RetentionTotalDays).Value.GetInt32());
    }

    [Fact]
    public async Task The_three_states_of_an_optional_setting_are_a_value_unset_here_and_inherited()
    {
        await using ControlHostFixture host = await HostAsync(withCamera: true);

        (_, JsonElement global, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.RetentionMaxDays] = 60 });
        (_, JsonElement unset, _) = await SetAsync(host.Client, "devices/gate/settings", new() { [SettingPaths.RetentionMaxDays] = null });
        (HttpStatusCode status, JsonElement inherited, _) = await PatchAsync(host.Client, "devices/gate/settings", new { inherit = InheritMaxDays });

        Assert.Equal((60, "global"), (Of(global, SettingPaths.RetentionMaxDays).Value.GetInt32(), Of(global, SettingPaths.RetentionMaxDays).Source));
        Assert.Equal((JsonValueKind.Null, "camera"), (Of(unset, SettingPaths.RetentionMaxDays).Value.ValueKind, Of(unset, SettingPaths.RetentionMaxDays).Source));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal((60, "global"), (Of(inherited, SettingPaths.RetentionMaxDays).Value.GetInt32(), Of(inherited, SettingPaths.RetentionMaxDays).Source));

        (_, JsonElement globalUnset, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.RetentionMaxDays] = null });
        (_, JsonElement back, _) = await PatchAsync(host.Client, "settings", new { inherit = InheritMaxDays });
        Assert.Equal((JsonValueKind.Null, "global"), (Of(globalUnset, SettingPaths.RetentionMaxDays).Value.ValueKind, Of(globalUnset, SettingPaths.RetentionMaxDays).Source));
        Assert.Equal((JsonValueKind.Null, "default"), (Of(back, SettingPaths.RetentionMaxDays).Value.ValueKind, Of(back, SettingPaths.RetentionMaxDays).Source));
    }

    [Fact]
    public async Task Inherit_takes_an_ordinary_setting_back_to_the_default_and_a_null_for_it_is_a_422()
    {
        await using ControlHostFixture host = await HostAsync();
        await SetAsync(host.Client, "settings", new() { [SettingPaths.RetentionTotalDays] = 14 });

        (HttpStatusCode refused, JsonElement problem, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.RetentionTotalDays] = null });
        (HttpStatusCode status, JsonElement settings, _) = await PatchAsync(host.Client, "settings", new { inherit = InheritTotalDays });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused);
        Assert.Equal(SettingPaths.RetentionTotalDays, problem.GetProperty("errors")[0].GetProperty("path").GetString());
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal((30, "default"), (Of(settings, SettingPaths.RetentionTotalDays).Value.GetInt32(), Of(settings, SettingPaths.RetentionTotalDays).Source));
    }

    [Fact]
    public async Task A_path_both_set_and_inherited_and_an_unknown_path_to_inherit_are_422s()
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode both, JsonElement bothProblem, _) = await PatchAsync(host.Client, "settings", new { values = new Dictionary<string, object> { [SettingPaths.RetentionTotalDays] = 14 }, inherit = InheritTotalDays });
        (HttpStatusCode unknown, JsonElement unknownProblem, _) = await PatchAsync(host.Client, "settings", new { inherit = InheritUnknown });

        Assert.Equal((HttpStatusCode.UnprocessableEntity, SettingPaths.RetentionTotalDays), (both, bothProblem.GetProperty("errors")[0].GetProperty("path").GetString()));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "no.such.setting"), (unknown, unknownProblem.GetProperty("errors")[0].GetProperty("path").GetString()));
        Assert.Equal(0, ConfigVersion(host));
    }

    [Theory]
    [InlineData("retention.total_days", 0)]
    [InlineData("retention.total_days", 100_001)]
    [InlineData("retention.event_days", 2147483647)]
    [InlineData("storage.space_limit_percent", 150)]
    [InlineData("retention.total_days", "many")]
    [InlineData("recording.mode", "events_only")]
    [InlineData("no.such.setting", 1)]
    public async Task A_value_that_cannot_be_used_is_a_422_that_names_the_setting_and_nothing_is_saved(string path, object value)
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode status, JsonElement problem, _) = await SetAsync(host.Client, "settings", new() { [path] = value, [SettingPaths.RetentionHighQualityDays] = 5 });

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:validation"), (status, problem.GetProperty("type").GetString()));
        JsonElement error = Assert.Single(problem.GetProperty("errors").EnumerateArray(), error => error.GetProperty("path").GetString() == path);
        Assert.Equal(JsonValueKind.Null, error.GetProperty("cameraId").ValueKind);
        Assert.Equal(0, ConfigVersion(host));
        Assert.Equal(0, (await GetAsync(host.Client, "settings")).GetProperty("revision").GetInt64());
    }

    [Fact]
    public async Task Settings_that_contradict_each_other_are_refused_together()
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode status, JsonElement problem, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.RetentionTiered] = true, [SettingPaths.RetentionTotalDays] = 7, [SettingPaths.RetentionHighQualityDays] = 14 });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Contains(problem.GetProperty("errors").EnumerateArray(), error => error.GetProperty("path").GetString() == SettingPaths.RetentionHighQualityDays);
        Assert.Equal(0, ConfigVersion(host));
    }

    [Fact]
    public async Task A_global_change_that_makes_a_cameras_override_invalid_names_that_camera()
    {
        await using ControlHostFixture host = await HostAsync(withCamera: true);
        await SetAsync(host.Client, "devices/gate/settings", new() { [SettingPaths.RetentionTiered] = true, [SettingPaths.RetentionHighQualityDays] = 20 });
        long version = ConfigVersion(host);

        (HttpStatusCode status, JsonElement problem, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.RetentionTotalDays] = 10 });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        JsonElement error = Assert.Single(problem.GetProperty("errors").EnumerateArray());
        Assert.Equal((SettingPaths.RetentionHighQualityDays, "gate"), (error.GetProperty("path").GetString(), error.GetProperty("cameraId").GetString()));
        Assert.Equal(version, ConfigVersion(host));
    }

    [Fact]
    public async Task A_global_contradiction_is_reported_once_for_the_global_layer_not_again_for_each_camera_that_inherits_it()
    {
        await using ControlHostFixture host = await HostAsync(withCamera: true);
        await SetAsync(host.Client, "devices/gate/settings", new() { [SettingPaths.PreRoll] = 3 });

        (HttpStatusCode status, JsonElement problem, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.RetentionTiered] = true, [SettingPaths.RetentionTotalDays] = 7, [SettingPaths.RetentionHighQualityDays] = 14 });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        JsonElement error = Assert.Single(problem.GetProperty("errors").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, error.GetProperty("cameraId").ValueKind);
    }

    [Fact]
    public async Task A_stale_revision_is_a_409_before_anything_is_checked_and_nothing_is_saved()
    {
        await using ControlHostFixture host = await HostAsync();
        (_, JsonElement first, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.RetentionTotalDays] = 14 });
        long revision = first.GetProperty("revision").GetInt64();
        await SetAsync(host.Client, "settings", new() { [SettingPaths.RetentionTotalDays] = 20 });

        (HttpStatusCode stale, JsonElement problem, _) = await PatchAsync(host.Client, "settings", new { values = new Dictionary<string, object?> { [SettingPaths.RetentionTotalDays] = 0 }, revision });
        (HttpStatusCode current, JsonElement saved, _) = await PatchAsync(host.Client, "settings", new { values = new Dictionary<string, object?> { [SettingPaths.RetentionTotalDays] = 21 }, revision = revision + 1 });

        Assert.Equal((HttpStatusCode.Conflict, "urn:bullseye:problem:settings-changed"), (stale, problem.GetProperty("type").GetString()));
        Assert.Equal(HttpStatusCode.OK, current);
        Assert.Equal((21, revision + 2), (Of(saved, SettingPaths.RetentionTotalDays).Value.GetInt32(), saved.GetProperty("revision").GetInt64()));
    }

    [Fact]
    public async Task A_save_that_changes_nothing_keeps_the_revision_and_pushes_nothing()
    {
        await using ControlHostFixture host = await HostAsync(withCamera: true);
        (_, JsonElement first, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.RetentionTotalDays] = 14 });
        long version = ConfigVersion(host);
        await host.Media.AppliedAsync(desired => desired.Version == version);
        await host.SyncAsync();
        int applied = host.Media.Applied.Count;

        (HttpStatusCode status, JsonElement again, _) = await PatchAsync(host.Client, "settings", new { values = new Dictionary<string, object?> { [SettingPaths.RetentionTotalDays] = 14 }, revision = first.GetProperty("revision").GetInt64() });
        await host.SyncAsync();

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(first.GetProperty("revision").GetInt64(), again.GetProperty("revision").GetInt64());
        Assert.Equal(version, ConfigVersion(host));
        Assert.Equal(applied, host.Media.Applied.Count);
    }

    [Fact]
    public async Task A_change_the_recorder_does_not_hear_of_is_saved_without_a_push()
    {
        await using ControlHostFixture host = await HostAsync(withCamera: true);
        await host.SyncAsync();
        int applied = host.Media.Applied.Count;
        long version = ConfigVersion(host);

        (HttpStatusCode status, JsonElement settings, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.Jurisdiction] = "eu" });
        await host.SyncAsync();

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(("eu", "global"), (Of(settings, SettingPaths.Jurisdiction).Value.GetString(), Of(settings, SettingPaths.Jurisdiction).Source));
        Assert.Equal(version, ConfigVersion(host));
        Assert.Equal(applied, host.Media.Applied.Count);
    }

    [Fact]
    public async Task A_save_made_while_the_media_core_is_down_is_pushed_when_it_answers_again()
    {
        await using ControlHostFixture host = await HostAsync(withCamera: true);
        host.Media.Down = true;
        await host.SyncAsync();

        (HttpStatusCode status, _, _) = await SetAsync(host.Client, "devices/gate/settings", new() { [SettingPaths.RetentionTotalDays] = 90 });
        long version = ConfigVersion(host);
        host.Media.Down = false;
        await host.SyncAsync();

        Assert.Equal(HttpStatusCode.OK, status);
        Wire.DesiredConfiguration pushed = await host.Media.AppliedAsync(desired => desired.Version == version);
        Assert.Equal(90, pushed.Cameras.Single(camera => camera.Id == "gate").Retention.TotalDays);
    }

    [Fact]
    public async Task A_list_replaces_the_list_as_a_whole()
    {
        await using ControlHostFixture host = await HostAsync();
        object[] two = [new { source = "onvif_profile_m", kind = "person" }, new { source = "server_motion" }];
        object[] one = [new { source = "server_analytics" }];

        await SetAsync(host.Client, "settings", new() { [SettingPaths.CountedEvents] = two });
        (HttpStatusCode status, JsonElement settings, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.CountedEvents] = one });

        Assert.Equal(HttpStatusCode.OK, status);
        JsonElement counted = Assert.Single(Of(settings, SettingPaths.CountedEvents).Value.EnumerateArray());
        Assert.Equal("server_analytics", counted.GetProperty("source").GetString());
        Assert.False(counted.TryGetProperty("kind", out _));
    }

    [Fact]
    public async Task A_damaged_layer_is_shown_as_unreadable_and_a_save_over_it_is_a_409_unless_it_is_discarded()
    {
        await using ControlHostFixture host = await HostAsync();
        Run(host, "INSERT INTO settings (scope, json, updated_ms) VALUES ('global', '{\"retention.total_days\":14,\"retention.totl_days\":7}', 0);");

        JsonElement read = await GetAsync(host.Client, "settings");
        (HttpStatusCode refused, JsonElement problem, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.RetentionTotalDays] = 0 });
        (HttpStatusCode stale, JsonElement staleProblem, _) = await PatchAsync(host.Client, "settings", new { values = new Dictionary<string, object?> { [SettingPaths.RetentionTotalDays] = 0 }, revision = 5 });
        (HttpStatusCode invalid, _, _) = await PatchAsync(host.Client, "settings", new { values = new Dictionary<string, object?> { [SettingPaths.RetentionTotalDays] = 0 }, discardUnreadable = true });
        (HttpStatusCode saved, JsonElement settings, _) = await PatchAsync(host.Client, "settings", new { values = new Dictionary<string, object?> { [SettingPaths.RetentionTotalDays] = 20 }, discardUnreadable = true });

        Assert.True(read.GetProperty("unreadable").GetBoolean());
        Assert.Equal(14, Of(read, SettingPaths.RetentionTotalDays).Value.GetInt32());
        Assert.Equal((HttpStatusCode.Conflict, "urn:bullseye:problem:settings-unreadable"), (refused, problem.GetProperty("type").GetString()));
        Assert.Equal((HttpStatusCode.Conflict, "urn:bullseye:problem:settings-changed"), (stale, staleProblem.GetProperty("type").GetString()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid);
        Assert.Equal(HttpStatusCode.OK, saved);
        Assert.False(settings.GetProperty("unreadable").GetBoolean());
        Assert.Equal(20, Of(settings, SettingPaths.RetentionTotalDays).Value.GetInt32());
    }

    [Fact]
    public async Task A_cameras_override_shows_as_its_own_and_a_global_only_setting_cannot_be_set_on_a_camera()
    {
        await using ControlHostFixture host = await HostAsync(withCamera: true);

        (HttpStatusCode status, JsonElement settings, _) = await SetAsync(host.Client, "devices/gate/settings", new() { [SettingPaths.RetentionTotalDays] = 90 });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal((90, "camera"), (Of(settings, SettingPaths.RetentionTotalDays).Value.GetInt32(), Of(settings, SettingPaths.RetentionTotalDays).Source));
        (JsonElement globalDays, string? globalSource) = Of(await GetAsync(host.Client, "settings"), SettingPaths.RetentionTotalDays);
        Assert.Equal((30, "default"), (globalDays.GetInt32(), globalSource));
        long version = ConfigVersion(host);
        Wire.DesiredConfiguration pushed = await host.Media.AppliedAsync(desired => desired.Version == version);
        Assert.Equal(90, pushed.Cameras.Single(camera => camera.Id == "gate").Retention.TotalDays);

        (status, JsonElement problem, _) = await SetAsync(host.Client, "devices/gate/settings", new() { [SettingPaths.SpaceLimitPercent] = 50 });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        JsonElement error = problem.GetProperty("errors")[0];
        Assert.Equal(SettingPaths.SpaceLimitPercent, error.GetProperty("path").GetString());

        // A problem of the layer being saved names no camera: the client's own fields.
        Assert.Equal(JsonValueKind.Null, error.GetProperty("cameraId").ValueKind);
        Assert.Equal(1, (await GetAsync(host.Client, "devices/gate/settings")).GetProperty("revision").GetInt64());
    }

    [Fact]
    public async Task An_unknown_device_is_a_404_for_reading_and_for_saving()
    {
        await using ControlHostFixture host = await HostAsync(withCamera: true);

        using HttpResponseMessage read = await host.Client.GetAsync("api/v1/devices/yard/settings");
        (HttpStatusCode saved, JsonElement problem, _) = await SetAsync(host.Client, "devices/yard/settings", new() { [SettingPaths.RetentionTotalDays] = 9 });

        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal((HttpStatusCode.NotFound, "urn:bullseye:problem:not-found"), (saved, problem.GetProperty("type").GetString()));
    }

    [Fact]
    public async Task A_body_that_is_not_json_or_too_large_is_refused_before_it_is_read()
    {
        await using ControlHostFixture host = await HostAsync();

        using HttpResponseMessage text = await host.Client.PatchAsync("api/v1/settings", new StringContent("""{"values":{}}""", Encoding.UTF8, "text/plain"));
        string big = "{\"values\":{\"privacy.jurisdiction\":\"" + new string('x', 70 * 1024) + "\"}}";
        using HttpResponseMessage large = await host.Client.PatchAsync("api/v1/settings", new StringContent(big, Encoding.UTF8, "application/json"));
        using HttpResponseMessage broken = await host.Client.PatchAsync("api/v1/settings", new StringContent("""{"values":[1,2]}""", Encoding.UTF8, "application/json"));

        // The settings without "values" around them: refused, not taken for an empty change.
        using HttpResponseMessage unwrapped = await host.Client.PatchAsync("api/v1/settings", new StringContent("""{"retention.total_days":5}""", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, text.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, large.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, broken.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unwrapped.StatusCode);
    }

    [Fact]
    public async Task No_answer_and_no_log_line_repeats_a_submitted_value()
    {
        await using ControlHostFixture host = await HostAsync(withCamera: true);
        string longText = Marker + new string('y', 80);

        (HttpStatusCode kind, _, string kindText) = await SetAsync(host.Client, "settings", new() { [SettingPaths.CountedEvents] = new object[] { new { source = "onvif_profile_m", kind = "Upper-" + Marker } } });
        (HttpStatusCode jurisdiction, _, string jurisdictionText) = await SetAsync(host.Client, "settings", new() { [SettingPaths.Jurisdiction] = longText });
        (HttpStatusCode wrongKind, _, string wrongKindText) = await SetAsync(host.Client, "devices/gate/settings", new() { [SettingPaths.RetentionTotalDays] = Marker });
        (HttpStatusCode saved, _, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.Jurisdiction] = "eu-" + Marker });

        Assert.Equal((HttpStatusCode.UnprocessableEntity, HttpStatusCode.UnprocessableEntity, HttpStatusCode.UnprocessableEntity, HttpStatusCode.OK), (kind, jurisdiction, wrongKind, saved));
        Assert.All([kindText, jurisdictionText, wrongKindText, host.Logs.Text], text => Assert.DoesNotContain("marker", text, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Without_a_session_the_settings_are_neither_read_nor_changed()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        using HttpResponseMessage read = await host.Client.GetAsync("api/v1/settings");
        using HttpResponseMessage camera = await host.Client.GetAsync("api/v1/devices/gate/settings");
        using HttpResponseMessage change = await host.Client.PatchAsJsonAsync("api/v1/settings", new { values = new Dictionary<string, object> { [SettingPaths.RetentionTotalDays] = 3 } });

        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized), (read.StatusCode, camera.StatusCode, change.StatusCode));
        Assert.Equal(0, ConfigVersion(host));
    }

    [Fact]
    public async Task An_unknown_key_is_shown_cut_short_however_long_it_is()
    {
        await using ControlHostFixture host = await HostAsync();
        string key = "zzz-" + Marker + new string('k', 300);

        (HttpStatusCode status, JsonElement problem, string text) = await SetAsync(host.Client, "settings", new()
        {
            [key] = 1,
            [SettingPaths.CountedEvents] = new object[] { new Dictionary<string, object> { ["source"] = "server_motion", [key] = "x" } },
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        JsonElement[] errors = [.. problem.GetProperty("errors").EnumerateArray()];
        Assert.Equal(2, errors.Length);
        Assert.All(errors, error =>
        {
            Assert.True(error.GetProperty("path").GetString()!.Length <= Bullseye.Control.Host.Api.SettingsApi.MaxShownPathLength + 1);
            Assert.EndsWith("…", error.GetProperty("path").GetString(), StringComparison.Ordinal);
        });
        Assert.DoesNotContain(new string('k', 100), text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"values":{"retention.total_days":5,"retention.total_days":7}}""")]
    [InlineData("""{"values":{"events.counted":[{"source":"server_motion","source":"onvif_profile_m"}]}}""")]
    [InlineData("""{"values":{"retention.total_days":5},"values":{"retention.total_days":7}}""")]
    public async Task A_key_that_appears_twice_anywhere_in_the_body_is_a_400_and_nothing_is_saved(string body)
    {
        await using ControlHostFixture host = await HostAsync();

        using HttpResponseMessage response = await host.Client.PatchAsync("api/v1/settings", new StringContent(body, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, (await GetAsync(host.Client, "settings")).GetProperty("revision").GetInt64());
    }

    [Fact]
    public async Task Log_rules_are_refused_until_a_later_release_reads_them()
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode status, JsonElement problem, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.LogRules] = new object[] { new { level = "debug" } } });
        (HttpStatusCode inherit, _, _) = await PatchAsync(host.Client, "settings", new { inherit = InheritLogRules });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal(SettingPaths.LogRules, Assert.Single(problem.GetProperty("errors").EnumerateArray()).GetProperty("path").GetString());
        Assert.Equal(HttpStatusCode.OK, inherit);
        Assert.Equal(0, ConfigVersion(host));
    }

    [Fact]
    public async Task Each_scope_lists_only_the_settings_it_can_set()
    {
        await using ControlHostFixture host = await HostAsync(withCamera: true);

        string?[] global = [.. (await GetAsync(host.Client, "settings")).GetProperty("values").EnumerateArray().Select(value => value.GetProperty("path").GetString())];
        string?[] camera = [.. (await GetAsync(host.Client, "devices/gate/settings")).GetProperty("values").EnumerateArray().Select(value => value.GetProperty("path").GetString())];

        Assert.DoesNotContain(SettingPaths.DisabledAlertRules, global);
        Assert.Contains(SettingPaths.SpaceLimitPercent, global);
        Assert.Equal(SettingCatalog.All.Where(info => info.Levels.HasFlag(SettingLevels.Camera)).Select(info => info.Path), camera.Where(path => !EventRecordPaths.IsFamily(path)));
        Assert.DoesNotContain(SettingPaths.SpaceLimitPercent, camera);
        Assert.Contains(SettingPaths.RetentionTotalDays, camera);
    }

    [Theory]
    [InlineData("Viewer", HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    [InlineData("Editor", HttpStatusCode.Forbidden, HttpStatusCode.OK)]
    [InlineData("Admin", HttpStatusCode.OK, HttpStatusCode.OK)]
    public async Task The_global_settings_are_an_admins_and_a_cameras_are_an_editors(string role, HttpStatusCode global, HttpStatusCode camera)
    {
        await using ControlHostFixture host = await HostAsync(withCamera: true);
        Run(host, $"UPDATE users SET role = '{role}', edit_scope = '{{\"kind\":\"allExcept\",\"cameras\":[]}}';");

        using HttpResponseMessage readGlobal = await host.Client.GetAsync("api/v1/settings");
        (HttpStatusCode changeGlobal, _, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.RetentionTotalDays] = 9 });
        using HttpResponseMessage readCamera = await host.Client.GetAsync("api/v1/devices/gate/settings");
        (HttpStatusCode changeCamera, _, _) = await SetAsync(host.Client, "devices/gate/settings", new() { [SettingPaths.RetentionTotalDays] = 9 });

        Assert.Equal((global, global, camera, camera), (readGlobal.StatusCode, changeGlobal, readCamera.StatusCode, changeCamera));
    }

    [Fact]
    public async Task The_camera_routes_ask_about_the_camera_in_the_path_so_an_editor_outside_its_scope_is_denied()
    {
        await using ControlHostFixture host = await HostAsync(withCamera: true);
        RouteEndpoint[] routes = [.. host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Where(endpoint => endpoint.RoutePattern.RawText?.EndsWith("settings", StringComparison.Ordinal) == true)];
        var outside = new Principal(new User("u2", Role.Editor, CameraScope.All, CameraScope.AllExcept("gate")));
        var inside = new Principal(new User("u3", Role.Editor, CameraScope.All, CameraScope.All));

        Assert.Equal(4, routes.Length);
        foreach (RouteEndpoint route in routes)
        {
            AccessAction action = route.Metadata.GetMetadata<Access.ActionMetadata>()!.Action;
            bool camera = route.RoutePattern.RawText!.Contains("{id}", StringComparison.Ordinal);
            Assert.Equal(camera ? AccessAction.EditCamera : AccessAction.ChangeSystemSettings, action);
            Assert.False(AccessControl.Decide(outside, action, camera ? "gate" : null).Allowed);
            Assert.Equal(camera, AccessControl.Decide(inside, action, camera ? "gate" : null).Allowed);
        }
    }

    [Fact]
    public async Task A_camera_layer_can_be_damaged_stale_or_discarded_on_its_own()
    {
        await using ControlHostFixture host = await HostAsync(withCamera: true);
        Run(host, "INSERT INTO settings (scope, json, updated_ms) VALUES ('camera:gate', '{\"retention.total_days\":14,\"retention.totl_days\":7}', 0);");

        JsonElement global = await GetAsync(host.Client, "settings");
        JsonElement read = await GetAsync(host.Client, "devices/gate/settings");
        (HttpStatusCode refused, JsonElement problem, _) = await SetAsync(host.Client, "devices/gate/settings", new() { [SettingPaths.PreRoll] = 3 });
        (HttpStatusCode stale, JsonElement staleProblem, _) = await PatchAsync(host.Client, "devices/gate/settings", new { values = new Dictionary<string, object?> { [SettingPaths.PreRoll] = 3 }, revision = 7 });
        (HttpStatusCode globalSaved, _, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.PreRoll] = 4 });
        (HttpStatusCode saved, JsonElement settings, _) = await PatchAsync(host.Client, "devices/gate/settings", new { values = new Dictionary<string, object?> { [SettingPaths.PreRoll] = 3 }, discardUnreadable = true, revision = read.GetProperty("revision").GetInt64() });

        Assert.False(global.GetProperty("unreadable").GetBoolean());
        Assert.True(read.GetProperty("unreadable").GetBoolean());
        Assert.Equal((HttpStatusCode.Conflict, "urn:bullseye:problem:settings-unreadable"), (refused, problem.GetProperty("type").GetString()));
        Assert.Equal((HttpStatusCode.Conflict, "urn:bullseye:problem:settings-changed"), (stale, staleProblem.GetProperty("type").GetString()));
        Assert.Equal(HttpStatusCode.OK, globalSaved);
        Assert.Equal(HttpStatusCode.OK, saved);
        Assert.False(settings.GetProperty("unreadable").GetBoolean());
        Assert.Equal((3d, "camera"), (Of(settings, SettingPaths.PreRoll).Value.GetDouble(), Of(settings, SettingPaths.PreRoll).Source));
        Assert.Equal((14, "camera"), (Of(settings, SettingPaths.RetentionTotalDays).Value.GetInt32(), Of(settings, SettingPaths.RetentionTotalDays).Source));
        Assert.Equal(read.GetProperty("revision").GetInt64() + 1, settings.GetProperty("revision").GetInt64());
    }

    [Fact]
    public async Task A_camera_save_that_breaks_nothing_else_leaves_the_global_layer_and_other_cameras_alone()
    {
        await using ControlHostFixture host = await HostAsync(withCamera: true);
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("yard", "Yard", "CameraSim", "H264 Dual", "192.0.2.11", null, null, null, host.Time.GetUtcNow()),
            new CameraSecret(string.Empty, string.Empty, new Uri("rtsp://192.0.2.11/main"), new Uri("rtsp://192.0.2.11/sub")));
        await SetAsync(host.Client, "settings", new() { [SettingPaths.RetentionTotalDays] = 20 });
        long globalRevision = (await GetAsync(host.Client, "settings")).GetProperty("revision").GetInt64();

        (HttpStatusCode status, JsonElement gate, _) = await SetAsync(host.Client, "devices/gate/settings", new() { [SettingPaths.RetentionTiered] = true, [SettingPaths.RetentionHighQualityDays] = 10 });
        JsonElement yard = await GetAsync(host.Client, "devices/yard/settings");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal((true, "camera"), (Of(gate, SettingPaths.RetentionTiered).Value.GetBoolean(), Of(gate, SettingPaths.RetentionTiered).Source));
        Assert.Equal((20, "global"), (Of(gate, SettingPaths.RetentionTotalDays).Value.GetInt32(), Of(gate, SettingPaths.RetentionTotalDays).Source));
        Assert.Equal((false, "default", 0L), (Of(yard, SettingPaths.RetentionTiered).Value.GetBoolean(), Of(yard, SettingPaths.RetentionTiered).Source, yard.GetProperty("revision").GetInt64()));
        Assert.Equal(globalRevision, (await GetAsync(host.Client, "settings")).GetProperty("revision").GetInt64());
        long version = ConfigVersion(host);
        Wire.DesiredConfiguration pushed = await host.Media.AppliedAsync(desired => desired.Version == version);
        Assert.Equal((true, 10, false), (pushed.Cameras.Single(camera => camera.Id == "gate").Retention.Tiered, pushed.Cameras.Single(camera => camera.Id == "gate").Retention.HighQualityDays, pushed.Cameras.Single(camera => camera.Id == "yard").Retention.Tiered));
    }

    // The rules of isSettings, isFieldError and toProblem in web/src/api/shapes.ts, applied to real answers.
    private static bool IsScalar(JsonElement value) => value.ValueKind is JsonValueKind.Number or JsonValueKind.String or JsonValueKind.True or JsonValueKind.False;

    private static bool IsSettingData(JsonElement value) =>
        value.ValueKind == JsonValueKind.Null
        || IsScalar(value)
        || (value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(item =>
            item.ValueKind == JsonValueKind.String || (item.ValueKind == JsonValueKind.Object && item.EnumerateObject().All(member => IsScalar(member.Value)))));

    private static bool Is(JsonElement parent, string name, JsonValueKind kind) => parent.TryGetProperty(name, out JsonElement value) && value.ValueKind == kind;

    private static void AssertWebSettings(JsonElement settings)
    {
        Assert.True(Is(settings, "revision", JsonValueKind.Number));
        Assert.True(!settings.TryGetProperty("unreadable", out JsonElement unreadable) || unreadable.ValueKind is JsonValueKind.True or JsonValueKind.False);
        Assert.True(Is(settings, "values", JsonValueKind.Array));
        Assert.All(settings.GetProperty("values").EnumerateArray(), entry =>
        {
            Assert.True(Is(entry, "path", JsonValueKind.String) && Is(entry, "unit", JsonValueKind.String) && Is(entry, "description", JsonValueKind.String), entry.ToString());
            Assert.True(entry.TryGetProperty("value", out JsonElement value) && IsSettingData(value), entry.ToString());
            Assert.Contains(entry.GetProperty("source").GetString(), (string[])["default", "global", "camera"]);
        });
    }

    private static void AssertWebProblem(JsonElement problem)
    {
        Assert.True(Is(problem, "type", JsonValueKind.String) && Is(problem, "title", JsonValueKind.String) && Is(problem, "status", JsonValueKind.Number));
        if (problem.TryGetProperty("errors", out JsonElement errors))
        {
            Assert.Equal(JsonValueKind.Array, errors.ValueKind);
            Assert.All(errors.EnumerateArray(), error =>
            {
                Assert.True(Is(error, "path", JsonValueKind.String) && Is(error, "message", JsonValueKind.String));
                Assert.True(!error.TryGetProperty("cameraId", out JsonElement camera) || camera.ValueKind is JsonValueKind.Null or JsonValueKind.String);
            });
        }
    }

    [Fact]
    public async Task Real_answers_pass_the_web_apps_shape_guards()
    {
        await using ControlHostFixture host = await HostAsync(withCamera: true);
        await SetAsync(host.Client, "settings", new() { [SettingPaths.RetentionMaxDays] = null, [SettingPaths.CountedEvents] = new object[] { new { source = "onvif_profile_m", kind = "person" } } });
        await SetAsync(host.Client, "devices/gate/settings", new() { [SettingPaths.RetentionTiered] = true, [SettingPaths.RetentionHighQualityDays] = 20 });

        AssertWebSettings(await GetAsync(host.Client, "settings"));
        AssertWebSettings(await GetAsync(host.Client, "devices/gate/settings"));
        (HttpStatusCode invalid, JsonElement problem, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.RetentionTotalDays] = 10, [SettingPaths.SpaceLimitPercent] = 0 });
        (HttpStatusCode stale, JsonElement staleProblem, _) = await PatchAsync(host.Client, "settings", new { values = new Dictionary<string, object?>(), revision = 99 });

        Assert.Equal((HttpStatusCode.UnprocessableEntity, HttpStatusCode.Conflict), (invalid, stale));
        AssertWebProblem(problem);
        AssertWebProblem(staleProblem);
        Assert.Contains(problem.GetProperty("errors").EnumerateArray(), error => error.GetProperty("cameraId").ValueKind == JsonValueKind.String);
        Assert.Contains(problem.GetProperty("errors").EnumerateArray(), error => error.GetProperty("cameraId").ValueKind == JsonValueKind.Null);
    }
}
