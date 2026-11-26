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

    // A release build, 0.1.0: a development build (0.0.0-*) is never offered an update.
    private Task<ControlHostFixture> StartAsync(string running = "0.1.0+abc1234") => ControlHostFixture.StartAsync(
        services =>
        {
            Assert.True(ProductVersion.TryParse(running, out ProductVersion version));
            services.RemoveAll<UpdateCheck>();
            services.AddSingleton(provider => UpdateCheck.Create(provider, version));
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
            ["running", "note", "channel", "check", "lastCheck", "lastCheckResult", "available", "updater", "updaterStep", "lastResult", "manualSteps", "lastAutomatic", "auto"],
            updates.EnumerateObject().Select(property => property.Name));
        Assert.Equal("0.1.0+abc1234", updates.GetProperty("running").GetString());
        Assert.Equal(JsonValueKind.Null, updates.GetProperty("note").ValueKind);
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
        _github.Manifests["v" + newest] = UpdateCheckTests.ManifestJson(newest);
        Heartbeat(host);

        JsonElement checkedNow = await JsonAsync(await host.Client.PostAsync(Api + "/check", null));
        JsonElement available = checkedNow.GetProperty("available");
        Assert.Equal((newest, true, false, "idle"), (available.GetProperty("version").GetString(), available.GetProperty("oneClick").GetBoolean(), available.GetProperty("breaking").GetBoolean(), checkedNow.GetProperty("updater").GetString()));
        Assert.Equal("https://github.com/Homosanians/bullseye/releases/tag/v" + newest, available.GetProperty("notes").GetString());
        Assert.Equal("ok", checkedNow.GetProperty("lastCheckResult").GetString());
        // The release date the schedule waits on (updates.min_age_days); Update now, below, never waits on it.
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), available.GetProperty("published").GetDateTimeOffset());
        Assert.Equal("notify", checkedNow.GetProperty("auto").GetString());
        Assert.Contains("BULLSEYE_VERSION=" + newest, checkedNow.GetProperty("manualSteps").GetString(), StringComparison.Ordinal);

        JsonElement asked = await JsonAsync(await host.Client.PostAsJsonAsync(Api + "/install", new { target = newest }));
        Assert.Equal("busy", asked.GetProperty("updater").GetString());
        string request = File.ReadAllText(Path.Combine(_updates.Path, "request.json"));
        Assert.Contains($"\"target\":\"{newest}\"", request, StringComparison.Ordinal);
        string adminId = host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Name == ControlHostFixture.AdminUser).Id;
        Assert.Contains($"\"requestedBy\":\"{adminId}\"", request, StringComparison.Ordinal);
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

    [Theory]
    [InlineData("0.0.0-lan+abc1234")]
    [InlineData("0.0.0-dev")]
    [InlineData("0.0.0-edge+abc1234")]
    public async Task A_development_build_is_never_offered_an_update(string running)
    {
        await using ControlHostFixture host = await StartAsync(running);
        await host.SignInAsync();
        _github.List = UpdateCheckTests.ListJson(("v0.2.0", false));
        _github.Manifests["v0.2.0"] = UpdateCheckTests.ManifestJson("0.2.0", minUpgradeFrom: "0.0.0");
        Heartbeat(host);

        JsonElement updates = await JsonAsync(await host.Client.PostAsync(Api + "/check", null));

        Assert.Equal("development build: updates come from its own deploy", updates.GetProperty("note").GetString());
        Assert.Equal(JsonValueKind.Null, updates.GetProperty("available").ValueKind);
        Assert.Equal(JsonValueKind.Null, updates.GetProperty("manualSteps").ValueKind);
        Assert.Equal("development-build", await ReasonAsync(await host.Client.PostAsJsonAsync(Api + "/install", new { target = "0.2.0" }), HttpStatusCode.Conflict));
        Assert.False(File.Exists(Path.Combine(_updates.Path, "request.json")));
        Assert.DoesNotContain(_audit.Entries, entry => entry.Action == AuditActions.UpdateRequested);
    }

    // Task 10: the last automatic attempt, from the updater's history, beside the last outcome (which says when it was automatic).
    [Fact]
    public async Task The_last_automatic_attempt_is_in_the_answer()
    {
        await using ControlHostFixture host = await StartAsync();
        await host.SignInAsync();
        Heartbeat(host);
        File.WriteAllText(
            Path.Combine(_updates.Path, "history"),
            """
            {"id":"01JDA2B3C4D5E6F7G8H9JKMNPQ","state":"rolled-back","from":"0.1.0","to":"0.2.0","requestedBy":"schedule","at":"2026-11-30T03:20:00Z"}
            {"id":"01JDA2B3C4D5E6F7G8H9JKMNPR","state":"refused","from":"0.1.0","to":"0.2.0","requestedBy":"0123456789abcdef0123456789abcdef","at":"2026-12-01T10:00:00Z"}

            """);

        JsonElement updates = await JsonAsync(await host.Client.GetAsync(Api));

        JsonElement automatic = updates.GetProperty("lastAutomatic");
        Assert.Equal(("rolled-back", "0.1.0", "0.2.0", true), (automatic.GetProperty("state").GetString(), automatic.GetProperty("from").GetString(), automatic.GetProperty("to").GetString(), automatic.GetProperty("automatic").GetBoolean()));
        Assert.Equal(JsonValueKind.Null, automatic.GetProperty("error").ValueKind);
    }

    // Every automatic outcome (installed, rolled back, failed) is an admin's notice: a system event about no camera,
    // so only admins see it and are told (update_ended), audited as the system, once per update however often Bullseye looks or
    // restarts. Not one an admin asked for, nor an interrupted or refused one. No name or address in it.
    [Fact]
    public async Task An_automatic_outcome_is_one_admin_event_and_audited_as_the_system()
    {
        await using ControlHostFixture host = await StartAsync();
        Heartbeat(host);
        string at = host.Time.GetUtcNow().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        File.WriteAllText(
            Path.Combine(_updates.Path, "history"),
            $$"""
            {"id":"01JDA2B3C4D5E6F7G8H9JKMNP1","state":"done","from":"0.1.0","to":"0.2.0","requestedBy":"schedule","at":"{{at}}"}
            {"id":"01JDA2B3C4D5E6F7G8H9JKMNP2","state":"rolled-back","from":"0.2.0","to":"0.3.0","requestedBy":"schedule","at":"{{at}}"}
            {"id":"01JDA2B3C4D5E6F7G8H9JKMNP3","state":"failed","from":"0.2.0","to":"0.3.1","requestedBy":"schedule","at":"{{at}}"}
            {"id":"01JDA2B3C4D5E6F7G8H9JKMNP4","state":"interrupted","from":"0.2.0","to":"0.3.2","requestedBy":"schedule","at":"{{at}}"}
            {"id":"01JDA2B3C4D5E6F7G8H9JKMNP5","state":"refused","from":"0.2.0","to":"0.3.3","requestedBy":"schedule","at":"{{at}}"}
            {"id":"01JDA2B3C4D5E6F7G8H9JKMNP6","state":"failed","from":"0.2.0","to":"0.3.4","requestedBy":"0123456789abcdef0123456789abcdef","at":"{{at}}"}

            """);

        AutoUpdate schedule = host.Services.GetRequiredService<AutoUpdate>();
        schedule.RunOnce();
        schedule.RunOnce();

        IReadOnlyList<Bullseye.Control.Domain.Events.BoxEvent> told = host.Events.List(new EventQuery(null, null, "system", "update_ended", null, null, 50));
        Assert.Equal(
            ["failed 0.3.1", "rolled-back 0.3.0", "updated 0.2.0"],
            told.Select(e => e.Data["outcome"] + " " + e.Data["to"]).Order(StringComparer.Ordinal));
        Assert.All(told, e => Assert.Null(e.CameraId));
        Assert.All(told, e => Assert.DoesNotContain(ControlHostFixture.AdminUser, e.Message, StringComparison.Ordinal));
        Assert.Equal(3, _audit.Entries.Count(entry => entry.Action == "update_ended" && entry.ActorKind == "system" && entry.ActorName == AutoUpdate.ActorName));

        // A restart reads the same history: nothing is told twice.
        new AutoUpdate(
            host.Services.GetRequiredService<UpdaterLink>(),
            () => new AutoUpdateSettings(UpdateAuto.Notify, new TimeOnly(3, 0), TimeZoneInfo.Utc, UpdateChannel.Stable, 3),
            () => null,
            false,
            _audit,
            host.Time,
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            AutoUpdate.TellerOf(host.Services)).RunOnce();
        Assert.Equal(3, host.Events.List(new EventQuery(null, null, "system", "update_ended", null, null, 50)).Count);
        Assert.Equal(3, _audit.Entries.Count(entry => entry.Action == "update_ended"));
    }

    private static string NewerThanRunning() => "0.2.0";
}
