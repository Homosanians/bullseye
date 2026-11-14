using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Armed was removed (F8 item 1): no setting, service or route of it is left, and a box that stored
/// <c>alerts.armed</c> or <c>alerts.arm_schedule</c> before still starts, reads and saves its settings.
/// </summary>
public class ArmedRemovedTests
{
    private const string Stored = """{"retention.total_days":14,"alerts.armed":false,"alerts.arm_schedule":["111111111111111111111111","000000000000000000000000","000000000000000000000000","000000000000000000000000","000000000000000000000000","000000000000000000000000","000000000000000000000000"]}""";

    [Fact]
    public void No_setting_of_armed_is_in_the_catalog()
    {
        Assert.DoesNotContain(SettingCatalog.All, setting => setting.Path.StartsWith("alerts.arm", StringComparison.Ordinal));
    }

    [Fact]
    public async Task No_service_or_route_of_armed_is_left()
    {
        IServiceCollection? registered = null;
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services => registered = services);

        await host.SignInAsync();
        JsonNode document = JsonNode.Parse(await host.Client.GetStringAsync("openapi/v1.json"))!;
        IEnumerable<string> paths = document["paths"]!.AsObject().Select(path => path.Key);
        IEnumerable<string> schemas = document["components"]!["schemas"]!.AsObject().Select(schema => schema.Key);

        Assert.DoesNotContain(registered!, service => service.ServiceType.Name.Contains("Armed", StringComparison.Ordinal));
        Assert.DoesNotContain("/api/v1/armed", paths);
        Assert.DoesNotContain(schemas, name => name.StartsWith("Armed", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/armed")).StatusCode);
    }

    [Fact]
    public void A_stored_armed_or_arm_schedule_is_left_out_without_a_problem_and_a_change_to_it_is_one()
    {
        var storedProblems = new List<SettingProblem>();
        SettingsLayer stored = SettingsCodec.Parse(Stored, storedProblems);
        var changeProblems = new List<SettingProblem>();
        SettingsCodec.Apply(SettingsLayer.Empty, JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{ "alerts.armed": true }""")!, changeProblems);

        Assert.Empty(storedProblems);
        Assert.Equal(new SettingsLayer { RetentionTotalDays = 14 }, stored);
        Assert.Equal("alerts.armed", Assert.Single(changeProblems).Path);
    }

    [Fact]
    public async Task A_box_with_a_stored_armed_reads_and_saves_its_settings_and_the_save_drops_it()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        Run(host, $"INSERT INTO settings (scope, json, updated_ms) VALUES ('global', '{Stored}', 0);");

        using HttpResponseMessage read = await host.Client.GetAsync("api/v1/settings");
        JsonElement settings = await read.Content.ReadFromJsonAsync<JsonElement>();
        using HttpResponseMessage refused = await host.Client.PatchAsJsonAsync("api/v1/settings", new { values = new Dictionary<string, object?> { ["alerts.armed"] = true } });
        using HttpResponseMessage saved = await host.Client.PatchAsJsonAsync("api/v1/settings", new { values = new Dictionary<string, object?> { [SettingPaths.RetentionTotalDays] = 20 } });

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.False(settings.GetProperty("unreadable").GetBoolean());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.DoesNotContain("alerts.arm", StoredJson(host), StringComparison.Ordinal);
    }

    private static void Run(ControlHostFixture host, string sql)
    {
        using SqliteConnection connection = host.Services.GetRequiredService<ControlDatabase>().Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static string StoredJson(ControlHostFixture host)
    {
        using SqliteConnection connection = host.Services.GetRequiredService<ControlDatabase>().Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT json FROM settings WHERE scope = 'global';";
        return (string)command.ExecuteScalar()!;
    }
}
