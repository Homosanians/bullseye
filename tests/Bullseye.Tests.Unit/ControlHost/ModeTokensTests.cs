using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Home Assistant mode tokens (modes plan, Task 6): an admin makes a named token, shown once and stored as a hash; the token reads the mode
/// and switches it, and every other route refuses it with 401. A revoked token stops at once; failed tokens are throttled per source.
/// </summary>
public sealed class ModeTokensTests
{
    private const string Tokens = "api/v1/modes/tokens";
    private const string Modes = "api/v1/modes";
    private const string Active = "api/v1/modes/active";

    /// <summary>The routes a token may call; every other one refuses it.</summary>
    private static readonly string[] TokenRoutes = ["GET api/v1/modes", "PUT api/v1/modes/active", "DELETE api/v1/modes/active"];

    private static readonly string[] SwitchOnly = ["live", "switchMode"];

    private static async Task<(string Id, string Secret)> CreateAsync(ControlHostFixture host, string name = "Home Assistant")
    {
        (HttpStatusCode status, JsonElement body) = await UsersApiTests.ReadAsync(await host.Client.PostAsJsonAsync(Tokens, new { name }));
        Assert.Equal(HttpStatusCode.Created, status);
        return (body.GetProperty("token").GetProperty("id").GetString()!, body.GetProperty("secret").GetString()!);
    }

    private static HttpClient Bearer(ControlHostFixture host, string secret, string address = "192.0.2.30")
    {
        HttpClient client = host.NewBrowser(IPAddress.Parse(address));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        return client;
    }

    [Fact]
    public async Task SwitchesAndLogsTokenName()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        await UsersApiTests.SignInAdminAsync(host);
        (_, string secret) = await CreateAsync(host);
        HttpClient ha = Bearer(host, secret);

        (HttpStatusCode read, JsonElement modes) = await UsersApiTests.ReadAsync(await ha.GetAsync(Modes));
        (HttpStatusCode switched, JsonElement after) = await UsersApiTests.ReadAsync(await ha.PutAsJsonAsync(Active, new { mode = "away", hold = "indefinite" }));

        Assert.Equal(HttpStatusCode.OK, read);
        Assert.Equal("home", modes.GetProperty("active").GetProperty("mode").GetString());
        Assert.Equal(HttpStatusCode.OK, switched);
        Assert.Equal("away", after.GetProperty("active").GetProperty("mode").GetString());
        JsonElement by = after.GetProperty("manual").GetProperty("by");
        Assert.Equal(("token", "Home Assistant"), (by.GetProperty("kind").GetString(), by.GetProperty("name").GetString()));

        IReadOnlyList<BoxEvent> logged = host.Events.List(new EventQuery(null, null, EventSources.System, SystemEventKinds.ModeChanged, null, null, 10));
        Assert.Equal(["Away, switched by Home Assistant, until changed."], logged.Select(e => e.Message));
        Assert.Equal("token", logged[0].Data["by_kind"]);

        (HttpStatusCode back, _) = await UsersApiTests.ReadAsync(await ha.DeleteAsync(Active));
        Assert.Equal(HttpStatusCode.OK, back);

        (_, JsonElement list) = await UsersApiTests.ReadAsync(await host.Client.GetAsync(Tokens));
        Assert.Equal(JsonValueKind.String, list.GetProperty("items")[0].GetProperty("lastUsed").ValueKind);

        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        StoredAudit[] switches = [.. rows.Where(row => row.Action == AuditActions.SwitchedMode)];
        Assert.Equal(2, switches.Length);
        Assert.All(switches, row => Assert.Equal("Home Assistant", row.ActorName));
        Assert.All(switches, row => Assert.Equal("192.0.2.30", row.SourceAddress));
    }

    [Fact]
    public async Task RefusedElsewhere()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        await UsersApiTests.SignInAdminAsync(host);
        MediaLinkTests.AddCamera(host, "gate");
        (_, string secret) = await CreateAsync(host);
        HttpClient ha = Bearer(host, secret);

        // Every route of the host, open ones and the token routes themselves included: only the three answer the token.
        RouteEndpoint[] routes = [.. RouteRequests.ApiRoutes(host)];
        Assert.Contains(routes, route => RouteRequests.KeyOf(route) == "GET api/v1/modes/tokens");
        int allowed = 0;
        foreach (RouteEndpoint route in routes)
        {
            string key = RouteRequests.KeyOf(route).TrimEnd('/');
            if (RouteRequests.MethodOf(route) == "CONNECT")
            {
                continue;
            }

            using HttpRequestMessage request = RouteRequests.RequestFor(route, "gate");
            if (TokenRoutes.Contains(key) && request.Method == HttpMethod.Put)
            {
                request.Content = JsonContent.Create(new { mode = "away", hold = "schedule" });
            }

            using HttpResponseMessage response = await ha.SendAsync(request);
            if (TokenRoutes.Contains(key))
            {
                allowed++;
                Assert.True(response.StatusCode == HttpStatusCode.OK, $"{key} -> {(int)response.StatusCode}, but a token may call it");
            }
            else
            {
                Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{key} -> {(int)response.StatusCode}, but a token may not call it");
            }
        }

        Assert.Equal(TokenRoutes.Length, allowed);

        // The OpenAPI document (outside api/) and a route that does not exist refuse it as well.
        Assert.Equal(HttpStatusCode.Unauthorized, (await ha.GetAsync("openapi/v1.json")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ha.GetAsync("api/v1/no-such-route")).StatusCode);

        // A token with an admin's signed-in session is refused elsewhere all the same.
        HttpClient both = host.NewBrowser(IPAddress.Parse("192.0.2.31"));
        await UsersApiTests.SignInAdminAsync(host, both);
        both.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        Assert.Equal(HttpStatusCode.Unauthorized, (await both.GetAsync("api/v1/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await both.GetAsync("openapi/v1.json")).StatusCode);

        // GET devices twice more from the same source: one audit row for it, counted.
        await ha.GetAsync("api/v1/devices");
        await ha.GetAsync("api/v1/devices");
        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        StoredAudit[] devices = [.. rows.Where(row => row.Action == AuditActions.AccessRefused && row.SourceAddress == "192.0.2.30" && row.Description.Contains("GET api/v1/devices.", StringComparison.Ordinal))];
        Assert.Single(devices);
        Assert.Equal(3, devices[0].Count);
        Assert.All(rows, row => Assert.DoesNotContain(secret, row.Description, StringComparison.Ordinal));
    }

    [Fact]
    public async Task RevokedTokenRefused()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        (string id, string secret) = await CreateAsync(host);
        (_, string other) = await CreateAsync(host, "Second");
        HttpClient ha = Bearer(host, secret);
        Assert.Equal(HttpStatusCode.OK, (await ha.GetAsync(Modes)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"{Tokens}/{id}")).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await ha.GetAsync(Modes)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ha.PutAsJsonAsync(Active, new { mode = "away", hold = "schedule" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Bearer(host, other, "192.0.2.32").GetAsync(Modes)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.DeleteAsync($"{Tokens}/{id}")).StatusCode);
        Assert.Equal("home", host.Services.GetRequiredService<Bullseye.Control.Host.HomeAway.ModeClock>().Current.Mode);
    }

    [Fact]
    public async Task SecretShownOnce()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        await UsersApiTests.SignInAdminAsync(host);
        (HttpStatusCode status, JsonElement made) = await UsersApiTests.ReadAsync(await host.Client.PostAsJsonAsync(Tokens, new { name = "Home Assistant" }));
        Assert.Equal(HttpStatusCode.Created, status);
        string secret = made.GetProperty("secret").GetString()!;

        // 32 random bytes, base64url without padding.
        Assert.Equal(43, secret.Length);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", secret);
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

        await Bearer(host, secret).PutAsJsonAsync(Active, new { mode = "away", hold = "schedule" });
        await Bearer(host, secret + "x", "192.0.2.33").GetAsync(Modes);
        (_, JsonElement list) = await UsersApiTests.ReadAsync(await host.Client.GetAsync(Tokens));
        string listed = list.GetRawText();
        JsonElement item = list.GetProperty("items")[0];
        Assert.Equal("Home Assistant", item.GetProperty("name").GetString());
        Assert.False(item.TryGetProperty("secret", out _));
        Assert.False(item.TryGetProperty("hash", out _));

        // The database keeps the hash, never the secret.
        string stored = host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT group_concat(id || name || hash || created_by || created || ifnull(last_used, ''), '|') FROM mode_tokens;";
            return (string)command.ExecuteScalar()!;
        });
        Assert.Contains(hash, stored, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, stored, StringComparison.Ordinal);

        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        IReadOnlyList<BoxEvent> events = host.Events.List(new EventQuery(null, null, null, null, null, null, 100));
        string everything = string.Join('\n', [
            listed,
            host.Logs.Text,
            .. rows.Select(row => string.Join('|', row.Description, row.Target, row.ActorName, row.ActorId)),
            .. events.Select(e => e.Message + JsonSerializer.Serialize(e.Data)),
        ]);
        Assert.DoesNotContain(secret, everything, StringComparison.Ordinal);
        Assert.DoesNotContain(hash, everything, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(rows, row => row.Action == AuditActions.SettingsChanged && row.Description == "admin made the mode token Home Assistant.");
    }

    [Fact]
    public async Task OnlyAdminsManageTokens()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        (string id, _) = await CreateAsync(host);
        await UsersApiTests.CreateAsync(host.Client, new
        {
            name = "Fran",
            level = "custom",
            permissions = SwitchOnly,
            viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() },
            password = "a-long-enough-password",
        });
        HttpClient fran = host.NewBrowser(IPAddress.Parse("192.0.2.34"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(fran, "Fran");

        // A user who may switch the mode, and is no admin, may not manage its tokens.
        Assert.Equal(HttpStatusCode.OK, (await fran.PutAsJsonAsync(Active, new { mode = "away", hold = "schedule" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fran.GetAsync(Tokens)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fran.PostAsJsonAsync(Tokens, new { name = "Mine" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fran.DeleteAsync($"{Tokens}/{id}")).StatusCode);
    }

    [Fact]
    public async Task NameIsChecked()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        await CreateAsync(host);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PostAsJsonAsync(Tokens, new { name = "  " })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PostAsJsonAsync(Tokens, new { name = new string('a', 61) })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PostAsJsonAsync(Tokens, new { name = "home assistant" })).StatusCode);
    }

    [Fact]
    public async Task FailedTokensAreThrottledPerSource()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        (_, string secret) = await CreateAsync(host);
        HttpClient guesser = Bearer(host, "not-the-secret", "192.0.2.35");

        for (int attempt = 0; attempt < SignInThrottle.PairFailuresBeforeDelay; attempt++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await guesser.GetAsync(Modes)).StatusCode);
        }

        using HttpResponseMessage waiting = await guesser.GetAsync(Modes);
        Assert.Equal(HttpStatusCode.TooManyRequests, waiting.StatusCode);
        Assert.NotNull(waiting.Headers.RetryAfter);

        // The right secret from the same source waits too; from another source it is let in.
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Bearer(host, secret, "192.0.2.35").GetAsync(Modes)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Bearer(host, secret, "192.0.2.36").GetAsync(Modes)).StatusCode);

        host.Time.Advance(SignInThrottle.FirstDelay);
        Assert.Equal(HttpStatusCode.OK, (await Bearer(host, secret, "192.0.2.35").GetAsync(Modes)).StatusCode);
    }

    [Fact]
    public async Task AnEmptyOrMalformedBearerIsRefused()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        await CreateAsync(host);
        HttpClient client = host.NewBrowser(IPAddress.Parse("192.0.2.37"));

        using var empty = new HttpRequestMessage(HttpMethod.Get, Modes);
        empty.Headers.TryAddWithoutValidation("Authorization", "Bearer ");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(empty)).StatusCode);

        using var lower = new HttpRequestMessage(HttpMethod.Get, "api/v1/devices");
        lower.Headers.TryAddWithoutValidation("Authorization", "bearer anything");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(lower)).StatusCode);
    }
}
