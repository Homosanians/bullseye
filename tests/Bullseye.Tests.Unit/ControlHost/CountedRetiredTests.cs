using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The camera alarms conversion: <c>events.counted</c> is retired the way Armed was (PR 150): no setting of it is left, a stored value is read without a problem
/// and dropped at the next save, and a change to it is refused. After the conversion "Camera alarms" is an ordinary public filter.
/// </summary>
public sealed class CountedRetiredTests
{
    private const string Stored = """{"retention.total_days":14,"events.counted":[{"source":"onvif_profile_t","kind":"motion"}]}""";

    [Fact]
    public void No_setting_of_counted_is_in_the_catalog_and_a_stored_one_is_left_out_without_a_problem()
    {
        Assert.DoesNotContain(SettingCatalog.All, setting => setting.Path == SettingPaths.CountedEvents);
        var problems = new List<SettingProblem>();
        Assert.Equal(new SettingsLayer { RetentionTotalDays = 14 }, SettingsCodec.Parse(Stored, problems));
        Assert.Empty(problems);
        var changeProblems = new List<SettingProblem>();
        SettingsCodec.Apply(SettingsLayer.Empty, JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{ "events.counted": [] }""")!, changeProblems);
        Assert.Equal(SettingPaths.CountedEvents, Assert.Single(changeProblems).Path);
    }

    [Fact]
    public async Task A_box_with_a_stored_counted_list_reads_and_saves_its_settings_and_the_save_drops_it_after_taking_it()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(CountedBox.Held);
        await host.SignInAsync();
        Run(host, $"DELETE FROM meta WHERE key = '{CountedLists.MetaKey}'; INSERT INTO settings (scope, json, updated_ms) VALUES ('global', '{Stored}', 0);");

        using HttpResponseMessage read = await host.Client.GetAsync("api/v1/settings");
        JsonElement settings = await read.Content.ReadFromJsonAsync<JsonElement>();
        using HttpResponseMessage refused = await host.Client.PatchAsJsonAsync("api/v1/settings", new { values = new Dictionary<string, object?> { [SettingPaths.CountedEvents] = Array.Empty<object>() } });
        using HttpResponseMessage saved = await host.Client.PatchAsJsonAsync("api/v1/settings", new { values = new Dictionary<string, object?> { [SettingPaths.RetentionTotalDays] = 20 } });

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.False(settings.GetProperty("unreadable").GetBoolean());
        Assert.DoesNotContain(settings.GetProperty("values").EnumerateArray(), value => value.GetProperty("path").GetString() == SettingPaths.CountedEvents);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.DoesNotContain("events.counted", Scalar(host, "SELECT json FROM settings WHERE scope = 'global';"), StringComparison.Ordinal);
        Assert.Contains("motion", Scalar(host, $"SELECT value FROM meta WHERE key = '{CountedLists.MetaKey}';"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task After_the_conversion_Camera_alarms_is_an_ordinary_public_filter_an_admin_renames_and_deletes_and_a_viewer_may_not()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        Filter alarms = host.Services.GetRequiredService<FilterStore>().All().Single(filter => filter.Name == CameraAlarmsPlan.AlarmsName);
        Assert.Null(alarms.BuiltIn);

        // A viewer may read it, and neither change nor delete it.
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, host.Client);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync($"api/v1/filters/{alarms.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.DeleteAsync($"api/v1/filters/{alarms.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.PutAsJsonAsync($"api/v1/filters/{alarms.Id}", new { name = "Mine now" })).StatusCode);

        // The admin renames and deletes it, as any public filter.
        await host.SignInAsync();
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PutAsJsonAsync($"api/v1/filters/{alarms.Id}", new { name = "Doorbell and tamper" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"api/v1/filters/{alarms.Id}")).StatusCode);
        Assert.Null(host.Services.GetRequiredService<FilterStore>().Find(alarms.Id));
    }

    [Fact]
    public async Task A_user_made_after_the_conversion_is_given_Camera_alarms_by_push_as_their_rows_would_have()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        Filter alarms = host.Services.GetRequiredService<FilterStore>().All().Single(filter => filter.Name == CameraAlarmsPlan.AlarmsName);

        UserRecord vic = host.Services.GetRequiredService<AccountStore>().CreateUser(
            new NewUser("vic", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password"));

        Assert.Equal(["push"], host.Services.GetRequiredService<SubscriptionStore>().Of(vic.Id, alarms.Id)!.Channels);
    }

    private static void Run(ControlHostFixture host, string sql)
    {
        using SqliteConnection connection = host.Services.GetRequiredService<ControlDatabase>().Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static string Scalar(ControlHostFixture host, string sql)
    {
        using SqliteConnection connection = host.Services.GetRequiredService<ControlDatabase>().Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return (string)command.ExecuteScalar()!;
    }
}
