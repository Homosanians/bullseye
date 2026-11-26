using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Updates;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// <c>GET updates</c>, <c>POST updates/check</c> and <c>POST updates/install</c> (release plumbing, Task 8): admins only. The answer says
/// the running version, the newest release offered and its notes, whether the updater is there and what it does, and how the last update
/// ended, and never a token or a path. An install writes one request for the updater and is audited with the admin who asked.
/// </summary>
public sealed class UpdatesApiTests : IDisposable
{
    private const string Api = "api/v1/updates";

    private readonly TempDirectory _updates = new();
    private readonly UpdateCheckTests.FakeGitHub _github = new();
    private readonly ModelLibraryTests.CapturedAudit _audit = new();

    public void Dispose() => _updates.Dispose();

    private Task<ControlHostFixture> StartAsync() => ControlHostFixture.StartAsync(
        services =>
        {
            // The named client's own handler, so what the app adds to each request is what GitHub would see.
            services.AddHttpClient(UpdateCheck.ClientName).ConfigurePrimaryHttpMessageHandler(() => _github);
            services.RemoveAll<IAuditLog>();
            services.AddSingleton<IAuditLog>(_audit);
        },
        options: started => started with { UpdatesDirectory = _updates.Path, ComposeContract = 1 });

    private void Heartbeat(ControlHostFixture host) => File.WriteAllText(
        Path.Combine(_updates.Path, "updater.json"),
        $$"""{"version":"0.1.0","at":"{{host.Time.GetUtcNow().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)}}"}""");

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        using (response)
        {
            string body = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {body}");
            return JsonDocument.Parse(body).RootElement.Clone();
        }
    }

    private static async Task<string?> ReasonAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        using (response)
        {
            Assert.Equal(expected, response.StatusCode);
            JsonElement problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
            Assert.Equal("urn:bullseye:problem:update", problem.GetProperty("type").GetString());
            return problem.GetProperty("reason").GetString();
        }
    }

    [Fact]
    public async Task Only_admins_reach_the_update_routes()
    {
        await using ControlHostFixture host = await StartAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync(Api)).StatusCode);
        await host.SignInAsync();
        using (Microsoft.Data.Sqlite.SqliteConnection connection = host.Services.GetRequiredService<ControlDatabase>().Connect())
        using (Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE users SET role = 'Editor';";
            command.ExecuteNonQuery();
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.GetAsync(Api)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.PostAsync(Api + "/check", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.PostAsJsonAsync(Api + "/install", new { target = "0.2.0" })).StatusCode);
        Assert.Empty(_github.Requests);
        Assert.False(File.Exists(Path.Combine(_updates.Path, "request.json")));
    }

    [Fact]
    public async Task Before_any_check_the_answer_has_the_running_version_and_no_release()
    {
        await using ControlHostFixture host = await StartAsync();
        await host.SignInAsync();

        JsonElement updates = await JsonAsync(await host.Client.GetAsync(Api));

        Assert.Equal(
            ["running", "channel", "check", "lastCheck", "lastCheckResult", "available", "updater", "updaterStep", "lastResult", "manualSteps"],
            updates.EnumerateObject().Select(property => property.Name));
        Assert.Equal(ProductVersion.Current.ToString(), updates.GetProperty("running").GetString());
        Assert.Equal(("stable", true, "absent"), (updates.GetProperty("channel").GetString(), updates.GetProperty("check").GetBoolean(), updates.GetProperty("updater").GetString()));
        Assert.Equal(JsonValueKind.Null, updates.GetProperty("available").ValueKind);
        Assert.Equal(JsonValueKind.Null, updates.GetProperty("lastCheck").ValueKind);
        Assert.Empty(_github.Requests);
    }

    [Fact]
    public async Task Check_now_finds_the_release_and_install_writes_one_audited_request()
    {
        await using ControlHostFixture host = await StartAsync();
        await host.SignInAsync();
        string newest = NewerThanRunning();
        _github.List = UpdateCheckTests.ListJson(("v" + newest, false));
        _github.Manifests.Clear();
        _github.Manifests["v" + newest] = UpdateCheckTests.ManifestJson(newest, minUpgradeFrom: (ProductVersion.Current with { Commit = null }).ToString());
        Heartbeat(host);

        JsonElement checkedNow = await JsonAsync(await host.Client.PostAsync(Api + "/check", null));
        JsonElement available = checkedNow.GetProperty("available");
        Assert.Equal((newest, true, false, "idle"), (available.GetProperty("version").GetString(), available.GetProperty("oneClick").GetBoolean(), available.GetProperty("breaking").GetBoolean(), checkedNow.GetProperty("updater").GetString()));
        Assert.Equal("https://github.com/Homosanians/bullseye/releases/tag/v" + newest, available.GetProperty("notes").GetString());
        Assert.Equal("ok", checkedNow.GetProperty("lastCheckResult").GetString());
        Assert.Contains("BULLSEYE_VERSION=" + newest, checkedNow.GetProperty("manualSteps").GetString(), StringComparison.Ordinal);

        JsonElement asked = await JsonAsync(await host.Client.PostAsJsonAsync(Api + "/install", new { target = newest }));
        Assert.Equal("busy", asked.GetProperty("updater").GetString());
        string request = File.ReadAllText(Path.Combine(_updates.Path, "request.json"));
        Assert.Contains($"\"target\":\"{newest}\"", request, StringComparison.Ordinal);
        AuditEntry entry = Assert.Single(_audit.Entries, entry => entry.Action == AuditActions.UpdateRequested);
        Assert.Equal((ControlHostFixture.AdminUser, "done"), (entry.ActorName, entry.Outcome));
        Assert.Contains(newest, entry.Description, StringComparison.Ordinal);

        // One request at a time: a second is refused and the first stays as it was written.
        Assert.Equal("pending", await ReasonAsync(await host.Client.PostAsJsonAsync(Api + "/install", new { target = newest }), HttpStatusCode.Conflict));
        Assert.Equal(request, File.ReadAllText(Path.Combine(_updates.Path, "request.json")));
        Assert.Single(_audit.Entries, entry => entry.Action == AuditActions.UpdateRequested);

        // No path and no token in any answer.
        string body = await host.Client.GetStringAsync(Api);
        Assert.DoesNotContain(_updates.Path.Replace("\\", "\\\\", StringComparison.Ordinal), body, StringComparison.Ordinal);
        Assert.DoesNotContain("/updates", body, StringComparison.Ordinal);
        Assert.DoesNotContain("token", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Only_the_release_offered_with_one_click_can_be_installed()
    {
        await using ControlHostFixture host = await StartAsync();
        await host.SignInAsync();
        string newest = NewerThanRunning();

        Assert.Equal("not-offered", await ReasonAsync(await host.Client.PostAsJsonAsync(Api + "/install", new { target = newest }), HttpStatusCode.Conflict));

        _github.List = UpdateCheckTests.ListJson(("v" + newest, false));
        _github.Manifests.Clear();
        _github.Manifests["v" + newest] = UpdateCheckTests.ManifestJson(newest, compose: 2);
        Heartbeat(host);
        await JsonAsync(await host.Client.PostAsync(Api + "/check", null));

        Assert.Equal("manual-only", await ReasonAsync(await host.Client.PostAsJsonAsync(Api + "/install", new { target = newest }), HttpStatusCode.Conflict));
        Assert.Equal("not-offered", await ReasonAsync(await host.Client.PostAsJsonAsync(Api + "/install", new { target = "99.0.0" }), HttpStatusCode.Conflict));
        Assert.False(File.Exists(Path.Combine(_updates.Path, "request.json")));
        Assert.DoesNotContain(_audit.Entries, entry => entry.Action == AuditActions.UpdateRequested);
    }

    [Fact]
    public async Task With_the_check_off_check_now_sends_nothing()
    {
        await using ControlHostFixture host = await StartAsync();
        await host.SignInAsync();
        Assert.True(host.Services.GetRequiredService<SettingsStore>().SaveGlobal(new SettingsLayer { UpdatesCheck = false }).IsSaved);

        Assert.Equal("check-off", await ReasonAsync(await host.Client.PostAsync(Api + "/check", null), HttpStatusCode.Conflict));
        JsonElement updates = await JsonAsync(await host.Client.GetAsync(Api));

        Assert.False(updates.GetProperty("check").GetBoolean());
        Assert.Empty(_github.Requests);
    }

    // A release above whatever this build reports (0.0.0-dev in a plain build, X.Y.Z in a release build).
    private static string NewerThanRunning() => (ProductVersion.Current.Major + 1).ToString(CultureInfo.InvariantCulture) + ".0.0";
}
