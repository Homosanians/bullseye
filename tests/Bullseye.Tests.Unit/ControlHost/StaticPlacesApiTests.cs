using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Plates precision, Task 5: admins list a module's static places (candidates, learned and blocked) per camera or on every camera, and
/// forget one by its id: scoped to the module, idempotent, audited once, its sightings cleared, and no read or crop touched. Places are
/// made through the store; no plate text is involved.
/// </summary>
public sealed class StaticPlacesApiTests
{
    private const string Places = "api/v1/plates/static-places";
    private static readonly (double X, double Y, double W, double H) Clock = (0.75, 0.0, 0.2, 0.05);
    private static readonly (double X, double Y, double W, double H) Sign = (0.1, 0.8, 0.1, 0.05);

    private static async Task<ControlHostFixture> StartAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = true });
        await host.SignInAsync();
        return host;
    }

    /// <summary>Five tracks over 2 h 5 min at <paramref name="box"/>, the vehicles each at its own place: a learned place of the module on the camera.</summary>
    private static StaticPlace Learn(ControlHostFixture host, string camera, (double X, double Y, double W, double H) box, string module = "plates", string prefix = "o")
    {
        StaticPlaceStore store = host.Services.GetRequiredService<StaticPlaceStore>();
        DateTimeOffset start = host.Time.GetUtcNow() - TimeSpan.FromHours(3);
        for (int track = 0; track < StaticPlaces.MinTracks; track++)
        {
            store.Sighted(module, camera, box, $"{prefix}{track}", start + TimeSpan.FromMinutes(track * 31.25), (0.02 + (track * 0.19), 0.5, 0.17 + (track * 0.19), 0.75));
        }

        return store.Places(module, camera).Single(place => place.X == box.X && place.Y == box.Y);
    }

    private static long Count(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // The test's own statements.
        command.CommandText = sql;
#pragma warning restore CA2100
        return (long)command.ExecuteScalar()!;
    }

    private static long Sightings(ControlHostFixture host, string placeId)
    {
        using SqliteConnection connection = host.Services.GetRequiredService<ControlDatabase>().Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM tier2_static_sightings WHERE place_id = $place;";
        command.Parameters.AddWithValue("$place", placeId);
        return (long)command.ExecuteScalar()!;
    }

    private static long Enrichments(ControlHostFixture host)
    {
        using SqliteConnection connection = host.Services.GetRequiredService<LogDatabase>().Connect();
        return Count(connection, "SELECT COUNT(*) FROM enrichments;");
    }

    private static JsonElement[] Items(JsonElement body) => [.. body.GetProperty("items").EnumerateArray()];

    [Fact]
    public async Task Only_admins_list_places()
    {
        await using ControlHostFixture host = await StartAsync();
        StaticPlace place = Learn(host, "gate", Clock);

        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.71"));
        await ScopedUser.ViewOnly("vera", "gate").SignInAsync(host, viewer);
        using HttpResponseMessage listed = await viewer.GetAsync(Places);
        using HttpResponseMessage forgot = await viewer.DeleteAsync($"{Places}/{place.Id}");

        Assert.Equal(HttpStatusCode.Forbidden, listed.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forgot.StatusCode);
        Assert.Single(host.Services.GetRequiredService<StaticPlaceStore>().Learned("plates", "gate"));
    }

    [Fact]
    public async Task The_list_holds_every_state_with_its_camera_and_last_seen_and_narrows_to_a_camera()
    {
        await using ControlHostFixture host = await StartAsync();
        StaticPlaceStore store = host.Services.GetRequiredService<StaticPlaceStore>();
        StaticPlace learned = Learn(host, "gate", Clock);
        DateTimeOffset now = host.Time.GetUtcNow();
        store.Sighted("plates", "gate", Sign, "once", now - TimeSpan.FromMinutes(5));
        store.Blocked("plates", "yard", (0.4, 0.6, 0.1, 0.05), now - TimeSpan.FromMinutes(1));
        Learn(host, "gate", (0.5, 0.5, 0.1, 0.05), module: "faces", prefix: "f");

        JsonElement[] all = Items(await host.Client.GetFromJsonAsync<JsonElement>(Places));
        JsonElement[] gate = Items(await host.Client.GetFromJsonAsync<JsonElement>($"{Places}?camera=gate"));

        Assert.Equal(3, all.Length);
        Assert.Equal(["blocked", "candidate", "learned"], all.Select(item => item.GetProperty("state").GetString()).Order(StringComparer.Ordinal));
        JsonElement one = Assert.Single(all, item => item.GetProperty("id").GetString() == learned.Id);
        Assert.Equal("gate", one.GetProperty("camera").GetString());
        Assert.Equal("gate", one.GetProperty("cameraName").GetString());
        Assert.Equal(learned.LastSeen, one.GetProperty("lastSeenAt").GetDateTimeOffset());
        Assert.Equal(learned.Learned, one.GetProperty("learnedAt").GetDateTimeOffset());
        Assert.Equal(Clock.W, one.GetProperty("box").GetProperty("width").GetDouble(), 6);
        Assert.Equal(StaticPlaces.MinTracks, one.GetProperty("tracks").GetInt32());
        Assert.Equal(2, gate.Length);
        Assert.All(gate, item => Assert.Equal("gate", item.GetProperty("camera").GetString()));
    }

    [Fact]
    public async Task Forget_is_id_scoped_idempotent_and_clears_evidence()
    {
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        StaticPlaceStore store = host.Services.GetRequiredService<StaticPlaceStore>();
        StaticPlace gone = Learn(host, "gate", Clock);
        StaticPlace kept = Learn(host, "yard", Clock, prefix: "y");
        EnrichmentCropStore crops = host.Services.GetRequiredService<EnrichmentCropStore>();
        string crop = Path.Combine(crops.Folder, crops.Write("plates", "gate", host.Time.GetUtcNow(), "c1", [0xFF, 0xD8, 1]));
        long enrichments = Enrichments(host);

        using HttpResponseMessage first = await host.Client.DeleteAsync($"{Places}/{gone.Id}");
        using HttpResponseMessage second = await host.Client.DeleteAsync($"{Places}/{gone.Id}");

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        Assert.Empty(store.Places("plates", "gate"));
        Assert.Equal(kept.Id, Assert.Single(store.Learned("plates", "yard")).Id);
        Assert.Equal(0, Sightings(host, gone.Id));
        Assert.Equal(StaticPlaces.MinTracks, Sightings(host, kept.Id));

        // Its sightings went with it: one more unfitted read at the same box starts a candidate, not a learned place.
        store.Sighted("plates", "gate", Clock, "next", host.Time.GetUtcNow(), (0.1, 0.5, 0.2, 0.7));
        StaticPlace fresh = Assert.Single(store.Places("plates", "gate"));
        Assert.Null(fresh.Learned);
        Assert.Equal(1, fresh.Tracks);

        Assert.Equal(enrichments, Enrichments(host));
        Assert.True(File.Exists(crop));

        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        StoredAudit row = Assert.Single(audit, entry => entry.Action == "static_place_forgotten");
        Assert.Contains("on-screen text place on gate", row.Description, StringComparison.Ordinal);
        Assert.Contains("Plates", row.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Forgetting_a_blocked_spot_makes_it_learnable_again()
    {
        await using ControlHostFixture host = await StartAsync();
        StaticPlaceStore store = host.Services.GetRequiredService<StaticPlaceStore>();
        store.Blocked("plates", "gate", Clock, host.Time.GetUtcNow() - TimeSpan.FromHours(4));
        StaticPlace blocked = Assert.Single(store.Places("plates", "gate"));
        Assert.NotNull(blocked.Blocked);

        using HttpResponseMessage forgot = await host.Client.DeleteAsync($"{Places}/{blocked.Id}");
        Assert.Equal(HttpStatusCode.NoContent, forgot.StatusCode);

        StaticPlace learned = Learn(host, "gate", Clock);
        Assert.NotNull(learned.Learned);
        Assert.Null(learned.Blocked);
    }

    [Fact]
    public async Task A_place_of_another_module_is_not_forgotten()
    {
        await using ControlHostFixture host = await StartAsync();
        StaticPlace faces = Learn(host, "gate", Clock, module: "faces", prefix: "f");

        using HttpResponseMessage forgot = await host.Client.DeleteAsync($"{Places}/{faces.Id}");

        Assert.Equal(HttpStatusCode.NoContent, forgot.StatusCode);
        Assert.Single(host.Services.GetRequiredService<StaticPlaceStore>().Learned("faces", "gate"));
        Assert.Empty(Items(await host.Client.GetFromJsonAsync<JsonElement>(Places)));
    }
}
