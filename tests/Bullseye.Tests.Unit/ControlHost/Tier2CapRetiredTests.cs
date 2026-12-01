using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The tier-2 hourly cap and the overnight budget were removed: background work is paced by the live load instead. A box that
/// stored <c>analysis.tier2_hourly_seconds</c> (globally or for a camera) or the overnight window and seconds still reads and saves its settings
/// with no problem, and the next save leaves them out.
/// </summary>
public class Tier2CapRetiredTests
{
    private const string StoredGlobal =
        """{"retention.total_days":14,"analysis.tier2_hourly_seconds":600,"analysis.overnight_from":"01:00","analysis.overnight_to":"06:00","analysis.overnight_seconds":3600}""";

    private const string StoredCamera = """{"analysis.tier2_hourly_seconds":5}""";

    private static readonly string[] Retired =
        ["analysis.tier2_hourly_seconds", "analysis.overnight_from", "analysis.overnight_to", "analysis.overnight_seconds"];

    [Fact]
    public void No_setting_of_the_cap_or_the_night_is_in_the_catalog()
    {
        Assert.DoesNotContain(SettingCatalog.All, setting => Retired.Contains(setting.Path));
        Assert.All(Retired, path => Assert.False(SettingsCodec.IsSetting(path)));
    }

    [Fact]
    public void Stored_cap_and_night_values_are_left_out_without_a_problem()
    {
        var globalProblems = new List<SettingProblem>();
        SettingsLayer global = SettingsCodec.Parse(StoredGlobal, globalProblems);
        var cameraProblems = new List<SettingProblem>();
        SettingsLayer camera = SettingsCodec.Parse(StoredCamera, cameraProblems);

        Assert.Empty(globalProblems);
        Assert.Empty(cameraProblems);
        Assert.Equal(new SettingsLayer { RetentionTotalDays = 14 }, global);
        Assert.Equal(SettingsLayer.Empty, camera);
    }

    [Fact]
    public async Task A_box_with_a_stored_cap_and_night_reads_and_saves_its_settings_and_the_save_drops_them()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        Run(host, $"INSERT INTO settings (scope, json, updated_ms) VALUES ('global', '{StoredGlobal}', 0);");

        using HttpResponseMessage read = await host.Client.GetAsync("api/v1/settings");
        JsonElement settings = await read.Content.ReadFromJsonAsync<JsonElement>();
        using HttpResponseMessage saved = await host.Client.PatchAsJsonAsync("api/v1/settings", new { values = new Dictionary<string, object?> { [SettingPaths.RetentionTotalDays] = 20 } });

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.False(settings.GetProperty("unreadable").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        string stored = StoredJson(host);
        Assert.All(Retired, path => Assert.DoesNotContain(path, stored, StringComparison.Ordinal));
    }

    [Fact]
    public void A_camera_layer_with_a_stored_cap_reads_and_saves_and_the_save_drops_it()
    {
        // PR 551 review: the camera layer too, where analysis.tier2_hourly_seconds could be set.
        using var logs = new LogsHarness();
        using var directory = new TempDirectory();
        using ControlDatabase control = ControlDatabase.Open(Path.Combine(directory.Path, ControlDatabase.FileName));
        new CameraStore(control, new SecretBox([.. Enumerable.Range(1, 32).Select(i => (byte)i)], SecretPurposes.CameraCredential), logs.Time).Add(
            new CameraRecord("gate", "Gate", "Acme", "Dome", "192.0.2.10", null, null, null, logs.Time.GetUtcNow()),
            new CameraSecret(string.Empty, string.Empty, new Uri("rtsp://192.0.2.10/main"), null));
        using (SqliteConnection connection = control.Connect())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = $"INSERT INTO settings (scope, json, updated_ms) VALUES ('camera:gate', '{StoredCamera}', 0);";
            command.ExecuteNonQuery();
        }

        var settings = new SettingsStore(control, logs.Time, logs.Meter);
        Assert.True(settings.SaveCamera("gate", new SettingsLayer { RetentionTotalDays = 9 }).IsSaved);

        using SqliteConnection read = control.Connect();
        using SqliteCommand stored = read.CreateCommand();
        stored.CommandText = "SELECT json FROM settings WHERE scope = 'camera:gate';";
        Assert.DoesNotContain("analysis.tier2_hourly_seconds", (string)stored.ExecuteScalar()!, StringComparison.Ordinal);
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
