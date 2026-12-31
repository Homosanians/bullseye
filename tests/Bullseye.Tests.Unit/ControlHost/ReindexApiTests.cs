using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The re-index API on a real control host. Admins only; a run over every camera needs its explicit flag.</summary>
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
                INSERT INTO objects (id, camera_id, source, label, start_ms, end_ms, updated_ms)
                VALUES ('0000000000000000000000000000car1', 'gate', 'server_analytics', 'vehicle', {From.AddMinutes(10).ToUnixTimeMilliseconds()}, {From.AddMinutes(11).ToUnixTimeMilliseconds()}, 1);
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

    /// <summary>
    /// The runs page newest first (the list needs paging): a page holds <c>limit</c> finished runs and a <c>next</c>
    /// cursor while older ones remain, and every page starts with the runs still waiting or running, however old.
    /// </summary>
    [Fact]
    public async Task The_runs_page_newest_first_with_a_cursor_and_runs_still_going_on_every_page()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddHostedService<Bullseye.Control.Host.Events.LogServices>());
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        SettingsStore settings = host.Services.GetRequiredService<SettingsStore>();
        settings.SaveCamera("gate", new SettingsLayer { Plates = true });
        settings.SaveCamera("yard", new SettingsLayer { Plates = true });
        await host.SignInAsync();

        // One run still going (gate has a track to read), the oldest of all.
        LogDatabase logs = host.Services.GetRequiredService<LogDatabase>();
        logs.Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                INSERT INTO objects (id, camera_id, source, label, start_ms, end_ms, updated_ms)
                VALUES ('0000000000000000000000000000car1', 'gate', 'server_analytics', 'vehicle', {From.AddMinutes(10).ToUnixTimeMilliseconds()}, {From.AddMinutes(11).ToUnixTimeMilliseconds()}, 1);
                """;
            return command.ExecuteNonQuery();
        });
        string going = (await (await host.Client.PostAsJsonAsync("api/v1/reindex", new { module = "plates", camera = "gate", from = From, to = From.AddHours(1) }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;

        // Five finished runs (yard has nothing to read, so each is done at once), two of them asked in the same millisecond.
        var done = new List<string>();
        for (int index = 0; index < 5; index++)
        {
            JsonElement run = await (await host.Client.PostAsJsonAsync("api/v1/reindex", new { module = "plates", camera = "yard", from = From, to = From.AddHours(1) }))
                .Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("done", run.GetProperty("state").GetString());
            done.Add(run.GetProperty("id").GetString()!);
        }

        long at = From.AddDays(1).ToUnixTimeMilliseconds();
        Execute(host, $"UPDATE reindex_runs SET requested_ms = {at} WHERE id = '{going}';");
        long[] asked = [at + 5, at + 4, at + 4, at + 2, at + 1];
        for (int index = 0; index < done.Count; index++)
        {
            Execute(host, $"UPDATE reindex_runs SET requested_ms = {asked[index]} WHERE id = '{done[index]}';");
        }

        string[] newestFirst = [done[0], .. new[] { done[1], done[2] }.OrderByDescending(id => id, StringComparer.Ordinal), done[3], done[4]];

        JsonElement first = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/reindex?limit=2");
        Assert.Equal([going, newestFirst[0], newestFirst[1]], Ids(first));
        string next = first.GetProperty("next").GetString()!;

        JsonElement second = await host.Client.GetFromJsonAsync<JsonElement>($"api/v1/reindex?limit=2&before={Uri.EscapeDataString(next)}");
        Assert.Equal([going, newestFirst[2], newestFirst[3]], Ids(second));
        next = second.GetProperty("next").GetString()!;

        JsonElement last = await host.Client.GetFromJsonAsync<JsonElement>($"api/v1/reindex?limit=2&before={Uri.EscapeDataString(next)}");
        Assert.Equal([going, newestFirst[4]], Ids(last));
        Assert.False(last.TryGetProperty("next", out _));

        // Without a limit, one page of up to 50 holds them all.
        JsonElement whole = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/reindex");
        Assert.Equal([going, .. newestFirst], Ids(whole));
        Assert.False(whole.TryGetProperty("next", out _));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.GetAsync("api/v1/reindex?limit=0")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.GetAsync("api/v1/reindex?limit=201")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.GetAsync("api/v1/reindex?before=nonsense")).StatusCode);
    }

    private static string[] Ids(JsonElement page) => [.. page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()!)];

    private static void Execute(ControlHostFixture host, string sql) =>
        host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            return command.ExecuteNonQuery();
        });

    [Fact]
    public async Task A_user_who_is_not_an_admin_may_not_start_a_run()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https: false);
        MediaLinkTests.AddCamera(host, "gate");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = true });
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.65"));
        await ScopedUser.ViewOnly("userf", "gate").SignInAsync(host, viewer);

        using HttpResponseMessage refused = await viewer.PostAsJsonAsync("api/v1/reindex", new { module = "plates", camera = "gate", from = From, to = From.AddHours(1) });

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    /// <summary>A run that settles between the read of the runs going and the read of the finished ones is listed once, as finished.</summary>
    [Fact]
    public async Task A_run_that_settles_while_a_page_is_read_is_listed_once()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddHostedService<Bullseye.Control.Host.Events.LogServices>());
        MediaLinkTests.AddCamera(host, "gate");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = true });
        await host.SignInAsync();
        host.Services.GetRequiredService<LogDatabase>().Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                INSERT INTO objects (id, camera_id, source, label, start_ms, end_ms, updated_ms)
                VALUES ('0000000000000000000000000000car1', 'gate', 'server_analytics', 'vehicle', {From.AddMinutes(10).ToUnixTimeMilliseconds()}, {From.AddMinutes(11).ToUnixTimeMilliseconds()}, 1);
                """;
            return command.ExecuteNonQuery();
        });
        string going = (await (await host.Client.PostAsJsonAsync("api/v1/reindex", new { module = "plates", camera = "gate", from = From, to = From.AddHours(1) }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        ReindexJobs runs = host.Services.GetRequiredService<ReindexJobs>();
        runs.BetweenPageReads = () =>
        {
            runs.BetweenPageReads = null;
            runs.Cancel(going);
        };

        JsonElement page = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/reindex");

        Assert.Equal([going], Ids(page));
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
