using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>1f Task 15: the re-index API on a real control host. Admins only; a run over every camera needs its explicit flag.</summary>
public sealed class ReindexApiTests
{
    private static readonly DateTimeOffset From = new(2026, 10, 24, 6, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task An_admin_starts_lists_finds_and_cancels_a_run()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddHostedService<Bullseye.Control.Host.Events.LogServices>());
        MediaLinkTests.AddCamera(host, "gate");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = true });
        await host.SignInAsync();

        using HttpResponseMessage started = await host.Client.PostAsJsonAsync("api/v1/reindex", new { module = "plates", camera = "gate", from = From, to = From.AddHours(1) });
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        JsonElement run = await started.Content.ReadFromJsonAsync<JsonElement>();
        string id = run.GetProperty("id").GetString()!;
        Assert.Equal(("gate", "done", 0), (run.GetProperty("camera").GetString(), run.GetProperty("state").GetString(), run.GetProperty("objectsTotal").GetInt32()));

        JsonElement listed = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/reindex");
        Assert.Equal(id, Assert.Single(listed.GetProperty("items").EnumerateArray()).GetProperty("id").GetString());
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync($"api/v1/reindex/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsync($"api/v1/reindex/{id}/cancel", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/reindex/none")).StatusCode);
        JsonElement stale = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/reindex/stale");
        // Every module with tier-2 work is listed, plates among them.
        Assert.Contains(stale.GetProperty("items").EnumerateArray(), item => item.GetProperty("module").GetString() == "plates");

        // A run still going: cancelled once and audited once; the admin is shown by name, stored by id.
        LogDatabase logs = host.Services.GetRequiredService<LogDatabase>();
        logs.Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                INSERT INTO objects (id, camera_id, source, label, start_ms, updated_ms)
                VALUES ('0000000000000000000000000000car1', 'gate', 'server_analytics', 'vehicle', {From.AddMinutes(10).ToUnixTimeMilliseconds()}, 1);
                """;
            return command.ExecuteNonQuery();
        });
        JsonElement going = await (await host.Client.PostAsJsonAsync("api/v1/reindex", new { module = "plates", camera = "gate", from = From, to = From.AddHours(1) }))
            .Content.ReadFromJsonAsync<JsonElement>();
        string goingId = going.GetProperty("id").GetString()!;
        Assert.Equal(1, going.GetProperty("objectsTotal").GetInt32());
        Assert.NotEqual(ControlHostFixture.AdminUser, Scalar(host, $"SELECT requested_by FROM reindex_runs WHERE id = '{goingId}';"));
        Assert.Equal(ControlHostFixture.AdminUser, going.GetProperty("requestedBy").GetString());

        JsonElement cancelled = await (await host.Client.PostAsync($"api/v1/reindex/{goingId}/cancel", null)).Content.ReadFromJsonAsync<JsonElement>();
        await host.Client.PostAsync($"api/v1/reindex/{goingId}/cancel", null);

        Assert.Equal("cancelled", cancelled.GetProperty("state").GetString());
        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        StoredAudit entry = Assert.Single(audit, entry => entry.Action == "reindex_cancelled");
        Assert.Contains(goingId, entry.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_user_who_is_not_an_admin_may_not_start_a_run()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https: false);
        MediaLinkTests.AddCamera(host, "gate");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = true });
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.65"));
        await ScopedUser.ViewOnly("vera", "gate").SignInAsync(host, viewer);

        using HttpResponseMessage refused = await viewer.PostAsJsonAsync("api/v1/reindex", new { module = "plates", camera = "gate", from = From, to = From.AddHours(1) });

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    private static string? Scalar(ControlHostFixture host, string sql)
    {
        using Microsoft.Data.Sqlite.SqliteConnection connection = host.Services.GetRequiredService<ControlDatabase>().Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar()?.ToString();
    }

    [Fact]
    public async Task Every_camera_needs_the_explicit_flag_and_a_camera_with_the_module_off_is_refused()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https: false);
        MediaLinkTests.AddCamera(host, "gate");
        await host.SignInAsync();

        using HttpResponseMessage noCamera = await host.Client.PostAsJsonAsync("api/v1/reindex", new { module = "plates", from = From, to = From.AddHours(1) });
        using HttpResponseMessage off = await host.Client.PostAsJsonAsync("api/v1/reindex", new { module = "plates", camera = "gate", from = From, to = From.AddHours(1) });
        using HttpResponseMessage unknown = await host.Client.PostAsJsonAsync("api/v1/reindex", new { module = "none", camera = "gate", from = From, to = From.AddHours(1) });
        using HttpResponseMessage all = await host.Client.PostAsJsonAsync("api/v1/reindex", new { module = "plates", allCameras = true, from = From, to = From.AddHours(1) });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, noCamera.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, off.StatusCode);
        Assert.Equal(Problems.ModuleOff, (await off.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString());
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, all.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await all.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("camera").ValueKind);
    }
}
