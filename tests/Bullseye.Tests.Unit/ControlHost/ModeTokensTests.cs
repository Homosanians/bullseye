using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Bullseye.Tests.Unit.ControlHost.Integration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Access tokens at the door, by the mode's routes: an admin makes a named token, shown once and stored as a hash; it reads the mode and
/// switches it as far as its rights go, and every route that takes no token refuses it with 401. A revoked token stops at once; failed
/// tokens are throttled per source.
/// </summary>
public sealed class ModeTokensTests
{
    private const string Tokens = "api/v1/modes/tokens";
    private const string Modes = "api/v1/modes";
    private const string Active = "api/v1/modes/active";

    /// <summary>The app's own routes a token may call; every other one of the app refuses it.</summary>
    private static readonly string[] TokenRoutes = ["GET api/v1/modes", "PUT api/v1/modes/active", "DELETE api/v1/modes/active"];

    /// <summary>The routes for programs, with the right each needs.</summary>
    private static readonly Dictionary<string, TokenRights> ForPrograms = RoutesTests.Routes.ToDictionary(route => route.Route, route => route.Needs);

    private static readonly string[] SwitchOnly = ["live", "switchMode"];

    private static async Task<(string Id, string Secret)> CreateAsync(ControlHostFixture host, string name = "Door keypad")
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
        (string id, string secret) = await CreateAsync(host);
        HttpClient keypad = Bearer(host, secret);

        (HttpStatusCode read, JsonElement modes) = await UsersApiTests.ReadAsync(await keypad.GetAsync(Modes));
        (HttpStatusCode switched, JsonElement after) = await UsersApiTests.ReadAsync(await keypad.PutAsJsonAsync(Active, new { mode = "away", hold = "indefinite" }));

        Assert.Equal(HttpStatusCode.OK, read);
        Assert.Equal("home", modes.GetProperty("active").GetProperty("mode").GetString());
        Assert.Equal(HttpStatusCode.OK, switched);
        Assert.Equal("away", after.GetProperty("active").GetProperty("mode").GetString());
        (_, JsonElement seen) = await UsersApiTests.ReadAsync(await host.Client.GetAsync(Modes));
        JsonElement by = seen.GetProperty("manual").GetProperty("by");
        Assert.Equal(("token", "Door keypad"), (by.GetProperty("kind").GetString(), by.GetProperty("name").GetString()));

        IReadOnlyList<BoxEvent> logged = host.Events.List(new EventQuery(null, null, EventSources.System, SystemEventKinds.ModeChanged, null, null, 10));
        Assert.Equal(["Away, switched by Door keypad, until changed."], logged.Select(e => e.Message));
        Assert.Equal("token", logged[0].Data["by_kind"]);

        (HttpStatusCode back, _) = await UsersApiTests.ReadAsync(await keypad.DeleteAsync(Active));
        Assert.Equal(HttpStatusCode.OK, back);

        (_, JsonElement list) = await UsersApiTests.ReadAsync(await host.Client.GetAsync(Tokens));
        Assert.Equal(JsonValueKind.String, list.GetProperty("items")[0].GetProperty("lastUsed").ValueKind);

        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        StoredAudit[] switches = [.. rows.Where(row => row.Action == AuditActions.SwitchedMode)];
        Assert.Equal(2, switches.Length);
        Assert.All(switches, row => Assert.Equal(("token", id, "Door keypad"), (row.ActorKind, row.ActorId, row.ActorName)));
        Assert.All(switches, row => Assert.Equal("192.0.2.30", row.SourceAddress));
    }

    [Fact]
    public async Task ExactlyTheThreeModeRoutesAndThoseForProgramsAcceptAToken()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        string[] marked =
        [
            .. host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
                .Where(endpoint => endpoint.Metadata.GetMetadata<TokenGate.AcceptsTokenMetadata>() is not null)
                .Select(endpoint => RouteRequests.KeyOf(endpoint).TrimEnd('/'))
                .Order(StringComparer.Ordinal),
        ];

        Assert.Equal(TokenRoutes.Concat(ForPrograms.Keys).Order(StringComparer.Ordinal), marked);
    }

    [Fact]
    public async Task RefusedElsewhere()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        await UsersApiTests.SignInAdminAsync(host);
        MediaLinkTests.AddCamera(host, "gate");
        (_, string secret) = await CreateAsync(host);
        HttpClient keypad = Bearer(host, secret);

        // The same walk with an admin's session beside the token: the session would let every route in, so a 401 there is the token
        // gate's, not the session gate's.
        HttpClient both = host.NewBrowser(IPAddress.Parse("192.0.2.31"));
        await UsersApiTests.SignInAdminAsync(host, both);
        both.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);

        // Every route of the host, open ones and the token routes themselves included: of the app's only the three answer the token, and of
        // those for programs only the one that needs no right and the mode. The others there know the token and name the right it lacks.
        RouteEndpoint[] routes = [.. RouteRequests.ApiRoutes(host)];
        Assert.Contains(routes, route => RouteRequests.KeyOf(route) == "GET api/v1/modes/tokens");
        foreach (HttpClient client in new[] { keypad, both })
        {
            int allowed = 0;
            foreach (RouteEndpoint route in routes)
            {
                string key = RouteRequests.KeyOf(route).TrimEnd('/');
                if (RouteRequests.MethodOf(route) == "CONNECT")
                {
                    continue;
                }

                using HttpRequestMessage request = RouteRequests.RequestFor(route, "gate");
                if ((TokenRoutes.Contains(key) || ForPrograms.ContainsKey(key)) && request.Method == HttpMethod.Put)
                {
                    request.Content = JsonContent.Create(new { mode = "away", hold = "schedule" });
                }

                using HttpResponseMessage response = await client.SendAsync(request);
                if (TokenRoutes.Contains(key))
                {
                    allowed++;
                    Assert.True(response.StatusCode == HttpStatusCode.OK, $"{key} -> {(int)response.StatusCode}, but a token may call it");
                }
                else if (ForPrograms.TryGetValue(key, out TokenRights needs))
                {
                    bool has = needs is TokenRights.None or TokenRights.SeeMode or TokenRights.SwitchMode;
                    (HttpStatusCode answered, JsonElement lacks) = await UsersApiTests.ReadAsync(response);
                    Assert.Equal((key, has ? HttpStatusCode.OK : HttpStatusCode.Forbidden), (key, answered));
                    if (!has)
                    {
                        Assert.Equal(Problems.TokenRightMissing, lacks.GetProperty("type").GetString());
                    }
                }
                else
                {
                    Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{key} -> {(int)response.StatusCode}, but a token may not call it");
                    (_, JsonElement problem) = await UsersApiTests.ReadAsync(response);
                    Assert.Equal(Problems.TokenRefused, problem.GetProperty("type").GetString());
                }
            }

            Assert.Equal(TokenRoutes.Length, allowed);

            // The OpenAPI document (outside api/) and a route that does not exist refuse it as well.
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("openapi/v1.json")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("api/v1/no-such-route")).StatusCode);
        }

        // GET devices twice more from the same source: one audit row for it, counted.
        await keypad.GetAsync("api/v1/devices");
        await keypad.GetAsync("api/v1/devices");
        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        StoredAudit[] devices = [.. rows.Where(row => row.Action == AuditActions.AccessRefused && row.SourceAddress == "192.0.2.30" && row.Description.Contains("GET api/v1/devices.", StringComparison.Ordinal))];
        Assert.Single(devices);
        Assert.Equal(3, devices[0].Count);
        Assert.All(rows, row => Assert.DoesNotContain(secret, row.Description, StringComparison.Ordinal));

        // Hundreds of refusals from one source: one warning for it in the window, not one per request.
        Assert.Single(RefusalWarnings(host, "192.0.2.30"));
        Assert.Single(RefusalWarnings(host, "192.0.2.31"));
    }

    private static CapturedLogs.Line[] RefusalWarnings(ControlHostFixture host, string source) =>
        [.. host.Logs.Lines.Where(line => line.Level == Microsoft.Extensions.Logging.LogLevel.Warning
            && line.Message.StartsWith($"An access token from {source} was refused", StringComparison.Ordinal))];

    [Fact]
    public async Task RefusalsFoldPerIpv6NetworkAndWarnOncePerWindow()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        await UsersApiTests.SignInAdminAsync(host);
        (_, string secret) = await CreateAsync(host);

        // Two addresses of one /64 are one source.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Bearer(host, secret, "2001:db8:1:2::10").GetAsync("api/v1/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Bearer(host, secret, "2001:db8:1:2::20").GetAsync("api/v1/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Bearer(host, secret, "2001:db8:1:3::10").GetAsync("api/v1/devices")).StatusCode);
        Assert.Equal(2, host.Logs.Lines.Count(line => line.Level == Microsoft.Extensions.Logging.LogLevel.Warning
            && line.Message.StartsWith("An access token from 2001:db8:1:", StringComparison.Ordinal)));

        // After the window, the same source is said again.
        host.Time.Advance(TimeSpan.FromMinutes(2));
        await Bearer(host, secret, "2001:db8:1:2::30").GetAsync("api/v1/devices");
        Assert.Equal(3, host.Logs.Lines.Count(line => line.Level == Microsoft.Extensions.Logging.LogLevel.Warning
            && line.Message.StartsWith("An access token from 2001:db8:1:", StringComparison.Ordinal)));

        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        StoredAudit[] refused = [.. rows.Where(row => row.Action == AuditActions.AccessRefused && row.Description.Contains("GET api/v1/devices.", StringComparison.Ordinal))];
        Assert.Equal([2, 1, 1], refused.Select(row => row.Count).Order().Reverse());
    }

    [Fact]
    public async Task RevokedTokenRefused()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        (string id, string secret) = await CreateAsync(host);
        (_, string other) = await CreateAsync(host, "Second");
        HttpClient keypad = Bearer(host, secret);
        Assert.Equal(HttpStatusCode.OK, (await keypad.GetAsync(Modes)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"{Tokens}/{id}")).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await keypad.GetAsync(Modes)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await keypad.PutAsJsonAsync(Active, new { mode = "away", hold = "schedule" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Bearer(host, other, "192.0.2.32").GetAsync(Modes)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.DeleteAsync($"{Tokens}/{id}")).StatusCode);
        Assert.Equal("home", host.Services.GetRequiredService<Bullseye.Control.Host.HomeAway.ModeClock>().Current.Mode);
    }

    [Fact]
    public async Task A_token_revoked_on_its_requests_way_to_the_route_is_refused_there()
    {
        string? revoke = null;
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https: false, app =>
            app.Use(async (context, next) =>
            {
                // After the key was checked and before the route decides.
                if (context.Token() is { } token && token.Id == revoke)
                {
                    app.Services.GetRequiredService<AccessTokens>().Revoke(token.Id);
                }

                await next(context);
            }));
        await AuditHooksTests.StartAuditAsync(host);
        await UsersApiTests.SignInAdminAsync(host);
        (string id, string key) = await MakeAsync(host, "Door keypad", TokenRights.SeeMode);
        HttpClient keypad = Bearer(host, key);

        // Its last use is written now, so the next request has none to write.
        Assert.Equal(HttpStatusCode.OK, (await keypad.GetAsync(Modes)).StatusCode);
        revoke = id;
        Assert.Equal(HttpStatusCode.Unauthorized, (await keypad.GetAsync(Modes)).StatusCode);

        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Equal(
            "Door keypad was refused GET api/v1/modes/: it was revoked or has expired.",
            Assert.Single(rows, row => row.Action == AuditActions.AccessRefused).Description);
    }

    [Fact]
    public async Task SecretShownOnce()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        await UsersApiTests.SignInAdminAsync(host);
        (HttpStatusCode status, JsonElement made) = await UsersApiTests.ReadAsync(await host.Client.PostAsJsonAsync(Tokens, new { name = "Door keypad" }));
        Assert.Equal(HttpStatusCode.Created, status);
        string secret = made.GetProperty("secret").GetString()!;

        // The form of an access token's key.
        Assert.Equal(53, secret.Length);
        Assert.Matches("^bse_[A-Za-z0-9_-]{43}[0-9a-f]{6}$", secret);
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

        await Bearer(host, secret).PutAsJsonAsync(Active, new { mode = "away", hold = "schedule" });
        await Bearer(host, secret + "x", "192.0.2.33").GetAsync(Modes);
        (_, JsonElement list) = await UsersApiTests.ReadAsync(await host.Client.GetAsync(Tokens));
        string listed = list.GetRawText();
        JsonElement item = list.GetProperty("items")[0];
        Assert.Equal("Door keypad", item.GetProperty("name").GetString());
        Assert.False(item.TryGetProperty("secret", out _));
        Assert.False(item.TryGetProperty("hash", out _));

        // The database keeps the hash, never the secret.
        string stored = host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT group_concat(id || name || hash || created_by || created || ifnull(last_used, ''), '|') FROM access_tokens;";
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
        Assert.Contains(rows, row => row.Action == AuditActions.SettingsChanged && row.Description == "admin made the access token Door keypad.");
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
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PostAsJsonAsync(Tokens, new { name = "door keypad" })).StatusCode);
    }

    [Fact]
    public async Task AnAdminDemotedWhileTheyMakeATokenIsRefusedAndGetsNone()
    {
        // Ada loses her admin rights after her request was let in and before its token is written.
        string? demoted = null;
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https: false, app => app.Use(async (context, next) =>
        {
            if (demoted is not null && HttpMethods.IsPost(context.Request.Method))
            {
                context.RequestServices.GetRequiredService<AccountStore>().UpdateUser(demoted, new UserChange(Role: Role.Viewer));
            }

            await next(context);
        }));
        await UsersApiTests.SignInAdminAsync(host);
        JsonElement ada = await UsersApiTests.CreateAsync(host.Client, new { name = "Ada", level = "full", password = "a-long-enough-password" });
        HttpClient adaClient = host.NewBrowser(IPAddress.Parse("192.0.2.46"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(adaClient, "Ada");
        demoted = ada.GetProperty("user").GetProperty("id").GetString()!;

        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(await adaClient.PostAsJsonAsync(Tokens, new { name = "Gantry tablet" }));

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal(Problems.Forbidden, problem.GetProperty("type").GetString());
        Assert.Equal(0, Count(host, "SELECT count(*) FROM access_tokens;"));
    }

    [Fact]
    public async Task FailedTokensAreThrottledPerSource()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        HttpClient guesser = Bearer(host, "not-the-secret", "192.0.2.35");

        for (int attempt = 0; attempt < SignInThrottle.PairFailuresBeforeDelay; attempt++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await guesser.GetAsync(Modes)).StatusCode);
        }

        using HttpResponseMessage waiting = await guesser.GetAsync(Modes);
        Assert.Equal(HttpStatusCode.TooManyRequests, waiting.StatusCode);
        Assert.NotNull(waiting.Headers.RetryAfter);

        host.Time.Advance(SignInThrottle.FirstDelay);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guesser.GetAsync(Modes)).StatusCode);
    }

    [Fact]
    public async Task AValidTokenWorksWhileItsSourceIsThrottled()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        (_, string secret) = await CreateAsync(host);
        HttpClient guesser = Bearer(host, "not-the-secret", "192.0.2.35");
        for (int attempt = 0; attempt <= SignInThrottle.PairFailuresBeforeDelay; attempt++)
        {
            await guesser.GetAsync(Modes);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await guesser.GetAsync(Modes)).StatusCode);

        // Someone who shares the automation's source cannot keep the switch blocked: the right token is checked first.
        HttpClient keypad = Bearer(host, secret, "192.0.2.35");
        Assert.Equal(HttpStatusCode.OK, (await keypad.GetAsync(Modes)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await keypad.PutAsJsonAsync(Active, new { mode = "away", hold = "indefinite" })).StatusCode);
        Assert.Equal("away", host.Services.GetRequiredService<Bullseye.Control.Host.HomeAway.ModeClock>().Current.Mode);
    }

    [Fact]
    public async Task TokenFailuresLeaveSignInAlone()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        HttpClient guesser = Bearer(host, "not-the-secret", "192.0.2.39");

        // More failures than a source may have at sign-in before it waits, each let in after the last wait.
        for (int attempt = 0; attempt < SignInThrottle.AddressFailuresBeforeDelay + 5; attempt++)
        {
            host.Time.Advance(SignInThrottle.MaxDelay);
            Assert.Equal(HttpStatusCode.Unauthorized, (await guesser.GetAsync(Modes)).StatusCode);
        }

        // The owner signs in from that source at once, after the last failure.

        HttpClient owner = host.NewBrowser(IPAddress.Parse("192.0.2.39"));
        await UsersApiTests.SignInAdminAsync(host, owner);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("api/v1/session")).StatusCode);
    }

    [Fact]
    public async Task TokensOfADeletedAdminAreRevokedAndKept()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        await UsersApiTests.SignInAdminAsync(host);
        (_, string mine) = await CreateAsync(host);
        JsonElement ada = await UsersApiTests.CreateAsync(host.Client, new { name = "Ada", level = "full", password = "a-long-enough-password" });
        HttpClient adaClient = host.NewBrowser(IPAddress.Parse("192.0.2.40"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(adaClient, "Ada");
        (HttpStatusCode made, JsonElement body) = await UsersApiTests.ReadAsync(await adaClient.PostAsJsonAsync(Tokens, new { name = "Gantry tablet" }));
        Assert.Equal(HttpStatusCode.Created, made);
        string adas = body.GetProperty("secret").GetString()!;
        Assert.Equal("Ada", body.GetProperty("token").GetProperty("createdBy").GetString());

        (_, JsonElement before) = await UsersApiTests.ReadAsync(await host.Client.GetAsync(Tokens));
        Assert.Equal(
            [("Door keypad", "admin"), ("Gantry tablet", "Ada")],
            before.GetProperty("items").EnumerateArray().Select(item => (item.GetProperty("name").GetString(), item.GetProperty("createdBy").GetString())).Order());
        Assert.Equal(HttpStatusCode.OK, (await Bearer(host, adas, "192.0.2.41").GetAsync(Modes)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"api/v1/users/{ada.GetProperty("user").GetProperty("id").GetString()}")).StatusCode);

        // Her token stops at once; the admin's own goes on.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Bearer(host, adas, "192.0.2.41").GetAsync(Modes)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Bearer(host, mine, "192.0.2.42").GetAsync(Modes)).StatusCode);
        (_, JsonElement after) = await UsersApiTests.ReadAsync(await host.Client.GetAsync(Tokens));
        Assert.Equal(["Door keypad"], after.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()));

        // The row stays, marked revoked, for the audit; its name may be used again.
        Assert.Equal(1, Count(host, "SELECT count(*) FROM access_tokens WHERE name = 'Gantry tablet' AND revoked IS NOT NULL;"));
        Assert.Equal(HttpStatusCode.Created, (await host.Client.PostAsJsonAsync(Tokens, new { name = "Gantry tablet" })).StatusCode);

        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Contains(rows, row => row.Action == AuditActions.SettingsChanged && row.Description == "Deleting Ada revoked the access token Gantry tablet.");
    }

    [Fact]
    public async Task TokensOfAnAdminWhoLosesAdminRightsAreRevoked()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        await UsersApiTests.SignInAdminAsync(host);
        JsonElement ada = await UsersApiTests.CreateAsync(host.Client, new { name = "Ada", level = "full", password = "a-long-enough-password" });
        string adaId = ada.GetProperty("user").GetProperty("id").GetString()!;
        HttpClient adaClient = host.NewBrowser(IPAddress.Parse("192.0.2.43"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(adaClient, "Ada");
        (_, JsonElement body) = await UsersApiTests.ReadAsync(await adaClient.PostAsJsonAsync(Tokens, new { name = "Gantry tablet" }));
        string adas = body.GetProperty("secret").GetString()!;

        // A change that keeps her an admin keeps her token.
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PatchAsJsonAsync($"api/v1/users/{adaId}", new { name = "Ada L" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Bearer(host, adas, "192.0.2.44").GetAsync(Modes)).StatusCode);

        // View only: no admin any more, and her token stops at once; the row stays, revoked.
        (HttpStatusCode changed, _) = await UsersApiTests.ReadAsync(await host.Client.PatchAsJsonAsync(
            $"api/v1/users/{adaId}",
            new { level = "viewOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() } }));
        Assert.Equal(HttpStatusCode.OK, changed);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Bearer(host, adas, "192.0.2.44").GetAsync(Modes)).StatusCode);
        Assert.Equal(1, Count(host, "SELECT count(*) FROM access_tokens WHERE name = 'Gantry tablet' AND revoked IS NOT NULL;"));

        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Contains(rows, row => row.Action == AuditActions.SettingsChanged && row.Description == "Ada L is no longer an admin, so the access token Gantry tablet was revoked.");
    }

    [Fact]
    public async Task ARefusedDeleteRevokesNothing()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        (_, string mine) = await CreateAsync(host);
        string me = (await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/users"))).Body.GetProperty("items")[0].GetProperty("id").GetString()!;

        // The last admin cannot be deleted, and their tokens are not revoked by the try.
        Assert.NotEqual(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"api/v1/users/{me}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Bearer(host, mine, "192.0.2.45").GetAsync(Modes)).StatusCode);
        Assert.Equal(0, Count(host, "SELECT count(*) FROM access_tokens WHERE revoked IS NOT NULL;"));
    }

    [Fact]
    public async Task ARevokedTokenIsKeptAsRevoked()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        (string id, _) = await CreateAsync(host);
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"{Tokens}/{id}")).StatusCode);

        Assert.Equal(1, Count(host, "SELECT count(*) FROM access_tokens WHERE revoked IS NOT NULL;"));
        (_, JsonElement list) = await UsersApiTests.ReadAsync(await host.Client.GetAsync(Tokens));
        Assert.Equal(0, list.GetProperty("items").GetArrayLength());
    }

    private static long Count(ControlHostFixture host, string sql) =>
        host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            return (long)command.ExecuteScalar()!;
        });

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

    /// <summary>A token of the admin's with these rights, made in the store: no route makes one yet.</summary>
    private static async Task<(string Id, string Key)> MakeAsync(ControlHostFixture host, string name, TokenRights rights)
    {
        string me = (await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/users"))).Body.GetProperty("items")[0].GetProperty("id").GetString()!;
        (AccessToken token, string key) = host.Services.GetRequiredService<AccessTokens>().Create(name, rights, null, null, me, "admin", out _)!.Value;
        return (token.Id, key);
    }

    [Fact]
    public async Task ATokenWithoutTheModeRightsGetsNothing()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        await UsersApiTests.SignInAdminAsync(host);
        (_, string reads) = await MakeAsync(host, "Reader", TokenRights.Read | TokenRights.Images | TokenRights.Names);
        (string brokenId, string broken) = await MakeAsync(host, "Broken", TokenRights.SeeMode | TokenRights.SwitchMode);

        // Switching without seeing is no set of rights: it allows nothing.
        host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"UPDATE access_tokens SET rights = 16 WHERE id = '{brokenId}';";
            return command.ExecuteNonQuery();
        });

        foreach (string key in new[] { reads, broken })
        {
            // An admin's session beside the token does not help it, and being refused is not counted as guessing.
            HttpClient client = host.NewBrowser(IPAddress.Parse("192.0.2.50"));
            await UsersApiTests.SignInAdminAsync(host, client);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
            for (int attempt = 0; attempt <= SignInThrottle.PairFailuresBeforeDelay; attempt++)
            {
                using HttpResponseMessage read = await client.GetAsync(Modes);
                Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
                Assert.DoesNotContain("home", await read.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }

            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(Active, new { mode = "away", hold = "indefinite" })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync(Active)).StatusCode);
        }

        Assert.Equal("home", host.Services.GetRequiredService<Bullseye.Control.Host.HomeAway.ModeClock>().Current.Mode);
        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Contains(rows, row => row.Action == AuditActions.AccessRefused && row.Description == "Reader was refused PUT api/v1/modes/active: it lacks the right switch_mode.");
    }

    [Fact]
    public async Task ATokenThatOnlySeesTheModeCannotSwitchIt()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        (_, string key) = await MakeAsync(host, "Wall panel", TokenRights.SeeMode);
        HttpClient panel = Bearer(host, key);

        Assert.Equal(HttpStatusCode.OK, (await panel.GetAsync(Modes)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await panel.PutAsJsonAsync(Active, new { mode = "away", hold = "indefinite" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await panel.DeleteAsync(Active)).StatusCode);
        Assert.Equal("home", host.Services.GetRequiredService<Bullseye.Control.Host.HomeAway.ModeClock>().Current.Mode);
    }

    [Fact]
    public async Task OnlyTokensOfTheModeAloneAreListedAndRevokedHere()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        await CreateAsync(host);
        (string seesId, _) = await MakeAsync(host, "Wall panel", TokenRights.SeeMode);
        (string wideId, _) = await MakeAsync(host, "Everything", TokenRightRules.All);

        AccessToken made = host.Services.GetRequiredService<AccessTokens>().List().Single(token => token.Name == "Door keypad");
        Assert.Equal(TokenRights.SeeMode | TokenRights.SwitchMode, made.Rights);
        Assert.Null(made.Cameras);
        Assert.Null(made.Expires);

        (_, JsonElement list) = await UsersApiTests.ReadAsync(await host.Client.GetAsync(Tokens));
        Assert.Equal(["Door keypad", "Wall panel"], list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()).Order());

        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.DeleteAsync($"{Tokens}/{wideId}")).StatusCode);
        Assert.True(host.Services.GetRequiredService<AccessTokens>().IsLive(wideId));
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"{Tokens}/{seesId}")).StatusCode);

        // A name is one token's, listed here or not.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PostAsJsonAsync(Tokens, new { name = "everything" })).StatusCode);
    }

    private static void Execute(ControlHostFixture host, string sql) =>
        host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            return command.ExecuteNonQuery();
        });

    private static DateTimeOffset? LastUsed(ControlHostFixture host, string id) =>
        host.Services.GetRequiredService<AccessTokens>().List().Single(token => token.Id == id).LastUsed;

    [Fact]
    public async Task A_token_without_the_mode_rights_is_told_which_it_lacks()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        (_, string sees) = await MakeAsync(host, "Wall panel", TokenRights.SeeMode);
        (_, string reads) = await MakeAsync(host, "Reader", TokenRights.Read);

        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(
            await Bearer(host, sees).PutAsJsonAsync(Active, new { mode = "away", hold = "indefinite" }));
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal(Problems.TokenRightMissing, problem.GetProperty("type").GetString());
        Assert.Equal("switch_mode", problem.GetProperty("right").GetString());
        Assert.Contains("switch_mode", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);

        (status, problem) = await UsersApiTests.ReadAsync(await Bearer(host, reads).GetAsync(Modes));
        Assert.Equal((HttpStatusCode.Forbidden, "see_mode"), (status, problem.GetProperty("right").GetString()));
    }

    [Fact]
    public async Task A_token_is_not_told_who_switched_the_mode()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        (_, string secret) = await CreateAsync(host);
        HttpClient keypad = Bearer(host, secret);

        (_, JsonElement user) = await UsersApiTests.ReadAsync(await host.Client.PutAsJsonAsync(Active, new { mode = "away", hold = "indefinite" }));
        Assert.Equal("admin", user.GetProperty("manual").GetProperty("by").GetProperty("name").GetString());

        (_, JsonElement read) = await UsersApiTests.ReadAsync(await keypad.GetAsync(Modes));
        (_, JsonElement switched) = await UsersApiTests.ReadAsync(await keypad.PutAsJsonAsync(Active, new { mode = "away", hold = "indefinite" }));

        // The rest of the switch is there, as before.
        Assert.All([read, switched], answer =>
        {
            Assert.Equal("away", answer.GetProperty("manual").GetProperty("mode").GetString());
            Assert.Equal(JsonValueKind.Null, answer.GetProperty("manual").GetProperty("by").ValueKind);
        });
    }

    [Fact]
    public async Task A_moved_mode_token_reads_and_switches_as_before()
    {
        const string Old = "AbCdEfGhIjKlMnOpQrStUvWxYz0123456789-_aBcDe";
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        string admin = host.Services.GetRequiredService<AccountStore>().ListUsers()[0].Id;
        Execute(host, $"""
            INSERT INTO access_tokens (id, name, hash, rights, created_by, created_by_name, created)
            VALUES ('t-old', 'Door keypad', '{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Old)))}', 24, '{admin}', 'admin', '2026-11-24T08:00:00.0000000+00:00');
            """);
        HttpClient keypad = Bearer(host, Old);

        (HttpStatusCode read, JsonElement before) = await UsersApiTests.ReadAsync(await keypad.GetAsync(Modes));
        (HttpStatusCode switched, JsonElement after) = await UsersApiTests.ReadAsync(await keypad.PutAsJsonAsync(Active, new { mode = "away", hold = "indefinite" }));
        (HttpStatusCode back, JsonElement scheduled) = await UsersApiTests.ReadAsync(await keypad.DeleteAsync(Active));

        Assert.Equal((HttpStatusCode.OK, "home"), (read, before.GetProperty("active").GetProperty("mode").GetString()));
        Assert.Equal((HttpStatusCode.OK, "away"), (switched, after.GetProperty("active").GetProperty("mode").GetString()));
        Assert.Equal((HttpStatusCode.OK, "home"), (back, scheduled.GetProperty("active").GetProperty("mode").GetString()));
        Assert.Equal(["active", "manual", "modes", "nextChange", "schedule"], after.EnumerateObject().Select(member => member.Name).Order(StringComparer.Ordinal));
        Assert.NotNull(LastUsed(host, "t-old"));
    }

    [Fact]
    public async Task A_mistyped_key_reads_nothing_from_the_database()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        (_, string secret) = await CreateAsync(host);
        string mistyped = secret[..^1] + (secret[^1] == '0' ? '1' : '0');

        // Without the table, any look at it fails: a key that can be one shows that.
        Execute(host, "ALTER TABLE access_tokens RENAME TO elsewhere;");

        Assert.Equal(HttpStatusCode.Unauthorized, (await Bearer(host, mistyped).GetAsync(Modes)).StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, (await Bearer(host, secret).GetAsync(Modes)).StatusCode);
    }

    [Fact]
    public async Task An_expired_token_is_401()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        string admin = host.Services.GetRequiredService<AccountStore>().ListUsers()[0].Id;
        (AccessToken token, string key) = host.Services.GetRequiredService<AccessTokens>()
            .Create("Door keypad", TokenRights.SeeMode, null, host.Time.GetUtcNow().AddMinutes(5), admin, "admin", out _)!.Value;
        HttpClient keypad = Bearer(host, key);
        Assert.Equal(HttpStatusCode.OK, (await keypad.GetAsync(Modes)).StatusCode);
        DateTimeOffset? used = LastUsed(host, token.Id);

        host.Time.Advance(TimeSpan.FromMinutes(5));
        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(await keypad.GetAsync(Modes));

        Assert.Equal((HttpStatusCode.Unauthorized, Problems.TokenRefused), (status, problem.GetProperty("type").GetString()));
        Assert.Equal(used, LastUsed(host, token.Id));
    }

    [Fact]
    public async Task A_disabled_creators_token_is_refused_and_works_again_once_they_are_enabled()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        AccountStore accounts = host.Services.GetRequiredService<AccountStore>();
        UserRecord ada = accounts.CreateUser(new NewUser("Ada", null, Role.Admin, Permissions.All, CameraScope.All, CameraScope.All, "a-long-enough-password"));
        (AccessToken token, string key) = host.Services.GetRequiredService<AccessTokens>()
            .Create("Gantry tablet", TokenRights.SeeMode | TokenRights.SwitchMode, null, null, ada.Id, "Ada", out _)!.Value;
        HttpClient tablet = Bearer(host, key);

        accounts.UpdateUser(ada.Id, new UserChange(Disabled: true));

        // Refused more often than a guesser may be: it is no guess, so it is never told to wait.
        for (int attempt = 0; attempt <= SignInThrottle.PairFailuresBeforeDelay; attempt++)
        {
            (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(await tablet.GetAsync(Modes));
            Assert.Equal((HttpStatusCode.Unauthorized, Problems.TokenRefused), (status, problem.GetProperty("type").GetString()));
            Assert.Contains("administrator who made", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await tablet.PutAsJsonAsync(Active, new { mode = "away", hold = "indefinite" })).StatusCode);
        Assert.Equal("home", host.Services.GetRequiredService<Bullseye.Control.Host.HomeAway.ModeClock>().Current.Mode);
        Assert.Null(LastUsed(host, token.Id));

        accounts.UpdateUser(ada.Id, new UserChange(Disabled: false));
        Assert.Equal(HttpStatusCode.OK, (await tablet.GetAsync(Modes)).StatusCode);

        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Contains(rows, row => (row.Action, row.ActorKind, row.ActorId, row.Count) == (AuditActions.AccessRefused, "token", token.Id, SignInThrottle.PairFailuresBeforeDelay + 1));
    }

    [Theory]
    [InlineData("UPDATE users SET role = 'Editor';")]
    [InlineData("UPDATE access_tokens SET created_by = 'someone-gone';")]
    public async Task A_token_whose_creator_is_no_administrator_is_refused_though_nothing_revoked_it(string change)
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        (string id, string secret) = await CreateAsync(host);

        Execute(host, change);

        Assert.Equal(HttpStatusCode.Unauthorized, (await Bearer(host, secret).GetAsync(Modes)).StatusCode);
        Assert.Null(LastUsed(host, id));
    }

    [Fact]
    public async Task A_refused_request_does_not_mark_the_token_as_used()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        (string id, string key) = await MakeAsync(host, "Wall panel", TokenRights.SeeMode);
        HttpClient panel = Bearer(host, key);

        Assert.Equal(HttpStatusCode.Forbidden, (await panel.DeleteAsync(Active)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await panel.GetAsync("api/v1/devices")).StatusCode);
        Assert.Null(LastUsed(host, id));

        Assert.Equal(HttpStatusCode.OK, (await panel.GetAsync(Modes)).StatusCode);
        Assert.Equal(host.Time.GetUtcNow(), LastUsed(host, id));
    }

    [Fact]
    public async Task What_a_token_did_and_was_refused_is_found_by_its_id_alone()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        await UsersApiTests.SignInAdminAsync(host);
        (string id, string key) = await MakeAsync(host, "Door keypad", TokenRights.SeeMode | TokenRights.SwitchMode);
        (string otherId, string other) = await MakeAsync(host, "Wall panel", TokenRights.SeeMode);
        (string thirdId, string third) = await MakeAsync(host, "Hall panel", TokenRights.SeeMode);

        // All from one address, and an admin's session beside the first: neither makes one's lines another's.
        HttpClient keypad = host.NewBrowser(IPAddress.Parse("192.0.2.30"));
        await UsersApiTests.SignInAdminAsync(host, keypad);
        keypad.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        await keypad.PutAsJsonAsync(Active, new { mode = "away", hold = "indefinite" });
        await host.Client.PutAsJsonAsync(Active, new { mode = "home", hold = "indefinite" });
        foreach (string panel in new[] { other, third, other })
        {
            await Bearer(host, panel).DeleteAsync(Active);
        }

        await Bearer(host, "not-the-secret").GetAsync(Modes);
        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);

        Assert.Equal(["token|done|Door keypad|1"], await LinesAsync(id));
        Assert.Equal(["token|refused|Wall panel|2"], await LinesAsync(otherId));
        Assert.Equal(["token|refused|Hall panel|1"], await LinesAsync(thirdId));

        // What no token is known for is the system's.
        Assert.Contains(rows, row => row.ActorKind == "system" && row.ActorId is null && row.Description == "An access token that is not valid was refused.");

        async Task<string[]> LinesAsync(string actor)
        {
            (HttpStatusCode status, JsonElement page) = await UsersApiTests.ReadAsync(await host.Client.GetAsync($"api/v1/logs/audit?actor={actor}"));
            Assert.Equal(HttpStatusCode.OK, status);
            return [.. page.GetProperty("items").EnumerateArray().Select(row => string.Join(
                '|',
                row.GetProperty("actorKind").GetString(),
                row.GetProperty("outcome").GetString(),
                row.GetProperty("actorName").GetString(),
                row.GetProperty("count").GetInt32()))];
        }
    }

    [Fact]
    public async Task The_right_a_token_lacked_last_is_kept_for_its_row_until_it_is_revoked()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        (string id, string key) = await MakeAsync(host, "Reader", TokenRights.Read);
        RefusedRights refused = host.Services.GetRequiredService<RefusedRights>();
        HttpClient reader = Bearer(host, key);
        await reader.GetAsync("api/v1/devices");
        Assert.Null(refused.Of(id));

        await reader.GetAsync(Modes);
        host.Time.Advance(TimeSpan.FromMinutes(5));
        await reader.DeleteAsync(Active);
        Assert.Equal(new RefusedRight(TokenRights.SwitchMode, host.Time.GetUtcNow()), refused.Of(id));

        host.Services.GetRequiredService<AccessTokens>().Revoke(id);
        Assert.Null(refused.Of(id));
    }
}
