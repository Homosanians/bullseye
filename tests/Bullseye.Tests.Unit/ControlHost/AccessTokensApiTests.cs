using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The administrators' routes for access tokens: each is made with its rights, its cameras and its end, is listed without its key, is given
/// another end, revoked, or replaced. Whatever is refused names its field, and every change is in the audit log without the key.
/// </summary>
public sealed class AccessTokensApiTests
{
    private const string Tokens = "api/v1/access-tokens";
    private const string Modes = "api/v1/modes";

    private static readonly string[] Reads = ["read"];
    private static readonly string[] SeesMode = ["see_mode"];
    private static readonly string[] Gate = ["gate"];

    private static object Body(string? name = "Dashboard", string[]? rights = null, string[]? cameras = null, int? expiresInDays = null) =>
        new { name, rights = rights ?? SeesMode, cameras, expiresInDays };

    private static object Instead(string oldStops, string name = "Dashboard", string[]? rights = null, int? expiresInDays = null) =>
        new { name, rights = rights ?? SeesMode, cameras = (string[]?)null, expiresInDays, oldStops };

    private static async Task<ControlHostFixture> StartAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        await UsersApiTests.SignInAdminAsync(host);
        return host;
    }

    private static async Task<(string Id, string Key)> MakeAsync(ControlHostFixture host, object body)
    {
        (HttpStatusCode status, JsonElement made) = await UsersApiTests.ReadAsync(await host.Client.PostAsJsonAsync(Tokens, body));
        Assert.Equal(HttpStatusCode.Created, status);
        return (IdOf(made), made.GetProperty("key").GetString()!);
    }

    private static string IdOf(JsonElement made) => made.GetProperty("token").GetProperty("id").GetString()!;

    private static async Task<JsonElement[]> ListAsync(ControlHostFixture host)
    {
        (HttpStatusCode status, JsonElement list) = await UsersApiTests.ReadAsync(await host.Client.GetAsync(Tokens));
        Assert.Equal(HttpStatusCode.OK, status);
        return [.. list.GetProperty("items").EnumerateArray()];
    }

    private static async Task<JsonElement> RowAsync(ControlHostFixture host, string id) =>
        Assert.Single(await ListAsync(host), row => row.GetProperty("id").GetString() == id);

    private static HttpClient Program(ControlHostFixture host, string key, string address = "192.0.2.30")
    {
        HttpClient client = host.NewBrowser(IPAddress.Parse(address));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return client;
    }

    private static async Task<string[]> DescriptionsAsync(ControlHostFixture host) =>
        [.. (await AuditHooksTests.FlushAuditAsync(host)).Where(row => row.Action == AuditActions.SettingsChanged).Select(row => row.Description)];

    [Fact]
    public async Task A_token_is_made_listed_given_another_end_and_revoked()
    {
        await using ControlHostFixture host = await StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        DateTimeOffset now = host.Time.GetUtcNow();

        (HttpStatusCode status, JsonElement made) = await UsersApiTests.ReadAsync(
            await host.Client.PostAsJsonAsync(Tokens, Body("  Dashboard ", ["read", "images"], Gate, 30)));

        Assert.Equal(HttpStatusCode.Created, status);
        JsonElement token = made.GetProperty("token");
        string id = IdOf(made);
        Assert.Equal("Dashboard", token.GetProperty("name").GetString());
        Assert.Equal(["read", "images"], token.GetProperty("rights").EnumerateArray().Select(right => right.GetString()));
        Assert.Equal(Gate, token.GetProperty("cameras").EnumerateArray().Select(camera => camera.GetString()));
        Assert.Equal("admin", token.GetProperty("createdBy").GetString());
        Assert.Equal(now, token.GetProperty("created").GetDateTimeOffset());
        Assert.Equal(now.AddDays(30), token.GetProperty("expires").GetDateTimeOffset());
        foreach (string none in new[] { "lastUsed", "refused", "replacedBy" })
        {
            Assert.Equal(JsonValueKind.Null, token.GetProperty(none).ValueKind);
        }

        Assert.Equal(token.GetRawText(), Assert.Single(await ListAsync(host)).GetRawText());

        // Counted from the moment it is asked, not from the end it had.
        host.Time.Advance(TimeSpan.FromMinutes(1));
        (status, JsonElement extended) = await UsersApiTests.ReadAsync(await host.Client.PutAsJsonAsync($"{Tokens}/{id}/expiry", new { expiresInDays = 365 }));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(now.AddMinutes(1).AddDays(365), extended.GetProperty("expires").GetDateTimeOffset());
        (_, extended) = await UsersApiTests.ReadAsync(await host.Client.PutAsJsonAsync($"{Tokens}/{id}/expiry", new { expiresInDays = (int?)null }));
        Assert.Equal(JsonValueKind.Null, extended.GetProperty("expires").ValueKind);

        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"{Tokens}/{id}")).StatusCode);
        Assert.Empty(await ListAsync(host));
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.DeleteAsync($"{Tokens}/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.DeleteAsync($"{Tokens}/no-such-token")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.PutAsJsonAsync($"{Tokens}/{id}/expiry", new { expiresInDays = 30 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.PostAsJsonAsync($"{Tokens}/{id}/replacement", Instead("now"))).StatusCode);

        Assert.Equal(
            [
                "admin made the access token Dashboard: read events, see pictures and recordings, on 1 camera, for 30 days.",
                "admin changed when the access token Dashboard stops: in 365 days.",
                "admin changed when the access token Dashboard stops: never.",
                "admin revoked the access token Dashboard.",
            ],
            await DescriptionsAsync(host));
    }

    [Fact]
    public async Task Only_administrators_manage_access_tokens()
    {
        await using ControlHostFixture host = await StartAsync();
        (string id, _) = await MakeAsync(host, Body());
        await UsersApiTests.CreateAsync(host.Client, new { name = "Fran", level = "viewOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() }, password = "a-long-enough-password" });
        HttpClient fran = host.NewBrowser(IPAddress.Parse("192.0.2.34"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(fran, "Fran");
        HttpClient nobody = host.NewBrowser(IPAddress.Parse("192.0.2.35"));

        foreach ((HttpClient client, HttpStatusCode refusal) in new[] { (fran, HttpStatusCode.Forbidden), (nobody, HttpStatusCode.Unauthorized) })
        {
            Assert.Equal(refusal, (await client.GetAsync(Tokens)).StatusCode);
            Assert.Equal(refusal, (await client.GetAsync($"{Tokens}/openapi.json")).StatusCode);
            Assert.Equal(refusal, (await client.PostAsJsonAsync(Tokens, Body("Mine"))).StatusCode);
            Assert.Equal(refusal, (await client.PutAsJsonAsync($"{Tokens}/{id}/expiry", new { expiresInDays = 30 })).StatusCode);
            Assert.Equal(refusal, (await client.PostAsJsonAsync($"{Tokens}/{id}/replacement", Instead("now"))).StatusCode);
            Assert.Equal(refusal, (await client.DeleteAsync($"{Tokens}/{id}")).StatusCode);
        }

        Assert.Equal(id, Assert.Single(await ListAsync(host)).GetProperty("id").GetString());
    }

    [Fact]
    public async Task The_key_is_in_the_answer_that_made_the_token_and_nowhere_else()
    {
        await using ControlHostFixture host = await StartAsync();
        using HttpResponseMessage first = await host.Client.PostAsJsonAsync(Tokens, Body());
        (_, JsonElement made) = await UsersApiTests.ReadAsync(first);
        using HttpResponseMessage second = await host.Client.PostAsJsonAsync($"{Tokens}/{IdOf(made)}/replacement", Instead("in24Hours"));
        (HttpStatusCode status, JsonElement replaced) = await UsersApiTests.ReadAsync(second);
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.True(first.Headers.CacheControl!.NoStore);
        Assert.True(second.Headers.CacheControl!.NoStore);

        string answers = string.Join('\n', (await ListAsync(host)).Select(row => row.GetRawText()))
            + await (await host.Client.PutAsJsonAsync($"{Tokens}/{IdOf(replaced)}/expiry", new { expiresInDays = 30 })).Content.ReadAsStringAsync();
        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        string everything = string.Join('\n', [answers, host.Logs.Text, .. rows.Select(row => string.Join('|', row.Description, row.Target, row.ActorName, row.ActorId))]);
        foreach (JsonElement answer in new[] { made, replaced })
        {
            string key = answer.GetProperty("key").GetString()!;
            Assert.Equal(TokenKey.Length, key.Length);
            Assert.DoesNotContain(key, everything, StringComparison.Ordinal);
            Assert.DoesNotContain(Convert.ToHexStringLower(TokenKey.Hash(key)), everything, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static TheoryData<string, string> Refused => new()
    {
        { "name", """{"name":"  ","rights":["read"],"cameras":null,"expiresInDays":null}""" },
        { "name", """{"rights":["read"],"cameras":null,"expiresInDays":null}""" },
        { "name", """{"name":"a\u0007b","rights":["read"],"cameras":null,"expiresInDays":null}""" },
        { "name", """{"name":"aaaaaaaaaabbbbbbbbbbccccccccccddddddddddeeeeeeeeeeffffffffffg","rights":["read"],"cameras":null,"expiresInDays":null}""" },
        { "name", """{"name":"TAKEN","rights":["read"],"cameras":null,"expiresInDays":null}""" },
        { "rights", """{"name":"New","rights":["images"],"cameras":null,"expiresInDays":null}""" },
        { "rights", """{"name":"New","rights":["read","switch_mode"],"cameras":null,"expiresInDays":null}""" },
        { "rights", """{"name":"New","rights":["read","fly"],"cameras":null,"expiresInDays":null}""" },
        { "rights", """{"name":"New","rights":["read",null],"cameras":null,"expiresInDays":null}""" },
        { "rights", """{"name":"New","rights":[],"cameras":null,"expiresInDays":null}""" },
        { "rights", """{"name":"New","cameras":null,"expiresInDays":null}""" },
        { "cameras", """{"name":"New","rights":["read"],"cameras":["gate","yard"],"expiresInDays":null}""" },
        { "cameras", """{"name":"New","rights":["read"],"cameras":[null],"expiresInDays":null}""" },
        { "cameras", """{"name":"New","rights":["read"],"cameras":[],"expiresInDays":null}""" },
        { "expiresInDays", """{"name":"New","rights":["read"],"cameras":null,"expiresInDays":7}""" },
        { "expiresInDays", """{"name":"New","rights":["read"],"cameras":null,"expiresInDays":0}""" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task What_makes_no_token_names_its_field(string field, string body)
    {
        await using ControlHostFixture host = await StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        await MakeAsync(host, Body("Taken"));
        (string old, _) = await MakeAsync(host, Body("Old"));

        foreach ((string route, string sent) in new[] { (Tokens, body), ($"{Tokens}/{old}/replacement", body[..^1] + ",\"oldStops\":\"now\"}") })
        {
            (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(await host.Client.PostAsync(route, new StringContent(sent, Encoding.UTF8, "application/json")));
            Assert.Equal((route, HttpStatusCode.UnprocessableEntity), (route, status));
            Assert.Equal([field], problem.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("path").GetString()));
        }

        Assert.Equal(["Old", "Taken"], (await ListAsync(host)).Select(row => row.GetProperty("name").GetString()).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("access-tokens", """{"name":"New","rights":["read"],"expiresInDays":30}""")]
    [InlineData("access-tokens", """{"name":"New","rights":["read"],"cameras":null}""")]
    [InlineData("access-tokens", """{"name":"New","rights":["read"],"cameras":null,"expiresInDays":30,"admin":true}""")]
    [InlineData("access-tokens/{id}/replacement", """{"name":"New","rights":["read"],"expiresInDays":30,"oldStops":"now"}""")]
    [InlineData("access-tokens/{id}/replacement", """{"name":"New","rights":["read"],"cameras":null,"oldStops":"now"}""")]
    [InlineData("access-tokens/{id}/expiry", """{"expiresInDays":30,"rights":["read"]}""")]
    [InlineData("access-tokens/{id}/expiry", "{}")]
    public async Task What_is_left_out_is_never_taken_for_all_cameras_or_no_end_and_rights_never_change(string route, string body)
    {
        await using ControlHostFixture host = await StartAsync();
        (string id, _) = await MakeAsync(host, Body(expiresInDays: 365));
        string before = (await RowAsync(host, id)).GetRawText();
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        string address = "api/v1/" + route.Replace("{id}", id, StringComparison.Ordinal);

        using HttpResponseMessage answer = route.EndsWith("expiry", StringComparison.Ordinal)
            ? await host.Client.PutAsync(address, content)
            : await host.Client.PostAsync(address, content);

        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        Assert.Equal(before, Assert.Single(await ListAsync(host)).GetRawText());
    }

    [Fact]
    public async Task Another_number_of_days_or_an_unknown_word_changes_nothing()
    {
        await using ControlHostFixture host = await StartAsync();
        (string id, _) = await MakeAsync(host, Body(expiresInDays: 365));
        string before = (await RowAsync(host, id)).GetRawText();

        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(await host.Client.PutAsJsonAsync($"{Tokens}/{id}/expiry", new { expiresInDays = 7 }));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "expiresInDays"), (status, problem.GetProperty("errors")[0].GetProperty("path").GetString()));
        foreach (string? word in new[] { "later", null })
        {
            (status, problem) = await UsersApiTests.ReadAsync(await host.Client.PostAsJsonAsync($"{Tokens}/{id}/replacement", Instead(word!)));
            Assert.Equal((HttpStatusCode.UnprocessableEntity, "oldStops"), (status, problem.GetProperty("errors")[0].GetProperty("path").GetString()));
        }

        Assert.Equal(before, Assert.Single(await ListAsync(host)).GetRawText());
    }

    [Fact]
    public async Task A_token_of_the_mode_alone_has_no_cameras_of_its_own()
    {
        await using ControlHostFixture host = await StartAsync();
        MediaLinkTests.AddCamera(host, "gate");

        foreach ((string name, string[] cameras) in new[] { ("One", Array.Empty<string>()), ("Two", Gate) })
        {
            (string id, _) = await MakeAsync(host, Body(name, ["see_mode", "switch_mode"], cameras));
            Assert.Equal(JsonValueKind.Null, (await RowAsync(host, id)).GetProperty("cameras").ValueKind);
        }

        // One that reads keeps null as all cameras, later ones too.
        (string all, _) = await MakeAsync(host, Body("Three", Reads));
        Assert.Equal(JsonValueKind.Null, (await RowAsync(host, all)).GetProperty("cameras").ValueKind);
    }

    [Fact]
    public async Task A_replaced_token_works_beside_the_new_one_and_both_are_audited()
    {
        await using ControlHostFixture host = await StartAsync();
        (string oldId, string oldKey) = await MakeAsync(host, Body());

        (HttpStatusCode status, JsonElement made) = await UsersApiTests.ReadAsync(
            await host.Client.PostAsJsonAsync($"{Tokens}/{oldId}/replacement", Instead("in24Hours", rights: ["see_mode", "switch_mode"], expiresInDays: 365)));

        Assert.Equal(HttpStatusCode.Created, status);
        string newId = IdOf(made);
        string newKey = made.GetProperty("key").GetString()!;
        JsonElement old = await RowAsync(host, oldId);
        Assert.Equal(("Dashboard (old)", newId), (old.GetProperty("name").GetString(), old.GetProperty("replacedBy").GetString()));
        Assert.Equal(host.Time.GetUtcNow().AddHours(24), old.GetProperty("expires").GetDateTimeOffset());
        Assert.Equal("Dashboard", (await RowAsync(host, newId)).GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.OK, (await Program(host, oldKey).GetAsync(Modes)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Program(host, newKey, "192.0.2.31").GetAsync(Modes)).StatusCode);

        // And once more, stopping at once.
        (status, JsonElement last) = await UsersApiTests.ReadAsync(await host.Client.PostAsJsonAsync($"{Tokens}/{newId}/replacement", Instead("now")));
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Program(host, newKey, "192.0.2.32").GetAsync(Modes)).StatusCode);

        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Equal(
            [
                (oldId, "admin replaced the access token Dashboard. The old one stops in 24 hours at the latest."),
                (newId, "admin replaced the access token Dashboard. The old one was stopped at once."),
            ],
            rows.Where(row => row.Description.Contains("replaced", StringComparison.Ordinal)).Select(row => (row.Target!, row.Description)));
        Assert.Equal([oldId, newId, IdOf(last)], rows.Where(row => row.Description.StartsWith("admin made the access token Dashboard:", StringComparison.Ordinal)).Select(row => row.Target!));
    }

    [Fact]
    public async Task An_administrator_demoted_on_the_way_makes_and_replaces_nothing()
    {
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
        (string id, string key) = await MakeAsync(host, Body());
        JsonElement ada = await UsersApiTests.CreateAsync(host.Client, new { name = "Ada", level = "full", password = "a-long-enough-password" });
        HttpClient hers = host.NewBrowser(IPAddress.Parse("192.0.2.36"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(hers, "Ada");
        demoted = ada.GetProperty("user").GetProperty("id").GetString()!;

        // She was let in as an administrator, and is none by the time it is written.
        (HttpStatusCode status, _) = await UsersApiTests.ReadAsync(await hers.PostAsJsonAsync($"{Tokens}/{id}/replacement", Instead("now")));

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal(HttpStatusCode.OK, (await Program(host, key).GetAsync(Modes)).StatusCode);
        Assert.Single(host.Services.GetRequiredService<AccessTokens>().List());
    }

    [Fact]
    public async Task A_refused_right_is_on_the_tokens_row()
    {
        await using ControlHostFixture host = await StartAsync();
        (string id, string key) = await MakeAsync(host, Body());
        (string other, _) = await MakeAsync(host, Body("Other"));

        Assert.Equal(HttpStatusCode.Forbidden, (await Program(host, key).PutAsJsonAsync("api/v1/modes/active", new { mode = "away" })).StatusCode);

        JsonElement refused = (await RowAsync(host, id)).GetProperty("refused");
        Assert.Equal(("switch_mode", host.Time.GetUtcNow()), (refused.GetProperty("right").GetString(), refused.GetProperty("at").GetDateTimeOffset()));
        Assert.Equal(JsonValueKind.Null, (await RowAsync(host, other)).GetProperty("refused").ValueKind);
    }

    [Fact]
    public async Task A_token_says_who_made_it_and_whether_they_are_an_active_administrator()
    {
        await using ControlHostFixture host = await StartAsync();
        JsonElement ada = await UsersApiTests.CreateAsync(host.Client, new { name = "Ada", level = "full", password = "a-long-enough-password" });
        string adaId = ada.GetProperty("user").GetProperty("id").GetString()!;
        AccessTokens store = host.Services.GetRequiredService<AccessTokens>();
        (AccessToken token, string key) = store.Create("Dashboard", TokenRights.SeeMode, null, null, adaId, "Ada", out _)!.Value;
        JsonElement row = await RowAsync(host, token.Id);
        Assert.Equal((adaId, true), (row.GetProperty("createdById").GetString(), row.GetProperty("makerActive").GetBoolean()));

        await host.Client.PatchAsJsonAsync($"api/v1/users/{adaId}", new { disabled = true });
        Assert.Equal(HttpStatusCode.Unauthorized, (await Program(host, key).GetAsync(Modes)).StatusCode);
        Assert.False((await RowAsync(host, token.Id)).GetProperty("makerActive").GetBoolean());

        // Another administrator gives it more time: it is refused all the same, and the answer says so.
        (_, JsonElement extended) = await UsersApiTests.ReadAsync(await host.Client.PutAsJsonAsync($"{Tokens}/{token.Id}/expiry", new { expiresInDays = 30 }));
        Assert.False(extended.GetProperty("makerActive").GetBoolean());

        await host.Client.PatchAsJsonAsync($"api/v1/users/{adaId}", new { disabled = false });
        Assert.Equal(HttpStatusCode.OK, (await Program(host, key).GetAsync(Modes)).StatusCode);
        Assert.True((await RowAsync(host, token.Id)).GetProperty("makerActive").GetBoolean());
    }

    [Fact]
    public async Task What_a_token_was_refused_for_is_said_in_words_in_the_audit_log()
    {
        await using ControlHostFixture host = await StartAsync();
        (_, string key) = await MakeAsync(host, Body());
        await Program(host, key).PutAsJsonAsync("api/v1/modes/active", new { mode = "away" });

        Assert.Contains(await AuditHooksTests.FlushAuditAsync(host), row => row.Description == "Dashboard was refused PUT api/v1/modes/active: it may not switch the mode.");
    }

    [Fact]
    public async Task The_audit_log_of_a_token_has_what_was_done_to_it_also_once_it_is_revoked()
    {
        await using ControlHostFixture host = await StartAsync();
        (string id, string key) = await MakeAsync(host, Body());
        await MakeAsync(host, Body("Other"));
        await Program(host, key).GetAsync("api/v1/devices");
        await host.Client.PutAsJsonAsync($"{Tokens}/{id}/expiry", new { expiresInDays = 30 });
        await host.Client.DeleteAsync($"{Tokens}/{id}");
        await AuditHooksTests.FlushAuditAsync(host);

        (_, JsonElement page) = await UsersApiTests.ReadAsync(await host.Client.GetAsync($"api/v1/logs/audit?actor={id}"));
        Assert.Equal(
            [
                "user|admin revoked the access token Dashboard.",
                "user|admin changed when the access token Dashboard stops: in 30 days.",
                "user|admin made the access token Dashboard: see the mode, with no end.",
            ],
            page.GetProperty("items").EnumerateArray().Select(row => $"{row.GetProperty("actorKind").GetString()}|{row.GetProperty("description").GetString()}"));
    }

    /// <summary>A token that ends with the administrator who made it ends in its own Activity too, each of them by itself.</summary>
    [Theory]
    [InlineData(true, "Deleting Ada revoked the access token {0}.")]
    [InlineData(false, "Ada is no longer an admin, so the access token {0} was revoked.")]
    public async Task The_audit_log_of_a_token_has_its_end_when_its_maker_is_deleted_or_lowered(bool deleted, string said)
    {
        await using ControlHostFixture host = await StartAsync();
        JsonElement ada = await UsersApiTests.CreateAsync(host.Client, new { name = "Ada", level = "full", password = "a-long-enough-password" });
        string user = $"api/v1/users/{ada.GetProperty("user").GetProperty("id").GetString()}";
        HttpClient hers = host.NewBrowser(IPAddress.Parse("192.0.2.45"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(hers, "Ada");
        var made = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string name in new[] { "Dashboard", "Gantry tablet" })
        {
            (HttpStatusCode status, JsonElement body) = await UsersApiTests.ReadAsync(await hers.PostAsJsonAsync(Tokens, Body(name)));
            Assert.Equal(HttpStatusCode.Created, status);
            made[name] = body.GetProperty("token").GetProperty("id").GetString()!;
        }

        object viewOnly = new { level = "viewOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() } };
        using HttpResponseMessage ended = deleted ? await host.Client.DeleteAsync(user) : await host.Client.PatchAsJsonAsync(user, viewOnly);
        Assert.True(ended.IsSuccessStatusCode);
        await AuditHooksTests.FlushAuditAsync(host);

        foreach ((string name, string id) in made)
        {
            (_, JsonElement page) = await UsersApiTests.ReadAsync(await host.Client.GetAsync($"api/v1/logs/audit?actor={id}"));
            Assert.Equal(
                [string.Format(System.Globalization.CultureInfo.InvariantCulture, said, name), $"Ada made the access token {name}: see the mode, with no end."],
                page.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("description").GetString()));
        }
    }

    [Fact]
    public async Task The_audit_log_of_a_user_has_not_what_was_done_to_them()
    {
        await using ControlHostFixture host = await StartAsync();
        JsonElement ada = await UsersApiTests.CreateAsync(host.Client, new { name = "Ada", level = "full", password = "a-long-enough-password" });
        string adaId = ada.GetProperty("user").GetProperty("id").GetString()!;
        await host.Client.PatchAsJsonAsync($"api/v1/users/{adaId}", new { email = "ada@example.com" });
        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Contains(rows, row => row.Target == "Ada");

        foreach (string who in new[] { adaId, "Ada" })
        {
            (_, JsonElement page) = await UsersApiTests.ReadAsync(await host.Client.GetAsync($"api/v1/logs/audit?actor={who}"));
            Assert.Empty(page.GetProperty("items").EnumerateArray());
        }
    }

    [Fact]
    public async Task The_audit_log_filtered_by_a_tokens_id_has_no_other_tokens_lines()
    {
        await using ControlHostFixture host = await StartAsync();
        (string id, string key) = await MakeAsync(host, Body(rights: ["see_mode", "switch_mode"]));
        (_, string otherKey) = await MakeAsync(host, Body("Other", ["see_mode", "switch_mode"]));
        await Program(host, key).PutAsJsonAsync("api/v1/modes/active", new { mode = "away" });
        await Program(host, key).GetAsync("api/v1/devices");
        await Program(host, otherKey, "192.0.2.31").PutAsJsonAsync("api/v1/modes/active", new { mode = "home" });
        await AuditHooksTests.FlushAuditAsync(host);

        (_, JsonElement page) = await UsersApiTests.ReadAsync(await host.Client.GetAsync($"api/v1/logs/audit?actor={id}"));

        Assert.Equal([("token", "Dashboard"), ("user", "admin")], page.GetProperty("items").EnumerateArray().Select(row => (row.GetProperty("actorKind").GetString()!, row.GetProperty("actorName").GetString()!)));
    }

    [Fact]
    public async Task The_lines_of_a_token_can_be_narrowed_to_its_switches_of_the_mode()
    {
        await using ControlHostFixture host = await StartAsync();
        (string id, string key) = await MakeAsync(host, Body(rights: ["see_mode", "switch_mode"]));
        await Program(host, key).PutAsJsonAsync("api/v1/modes/active", new { mode = "away" });
        await Program(host, key).GetAsync("api/v1/devices");
        await AuditHooksTests.FlushAuditAsync(host);

        (HttpStatusCode status, JsonElement page) = await UsersApiTests.ReadAsync(await host.Client.GetAsync($"api/v1/logs/audit?actor={id}&action=switched_mode"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["switched_mode"], page.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("action").GetString()));
    }

    [Fact]
    public async Task A_listener_that_fails_costs_neither_the_new_key_nor_a_line_of_the_audit_log()
    {
        await using ControlHostFixture host = await StartAsync();
        AccessTokens tokens = host.Services.GetRequiredService<AccessTokens>();
        tokens.Ended += () => throw new InvalidOperationException("A stream would not close.");
        tokens.EndMoved += () => throw new InvalidOperationException("A look could not be asked for.");
        (string id, _) = await MakeAsync(host, Body());

        var made = new List<string>();
        foreach (string oldStops in new[] { "in24Hours", "now" })
        {
            (HttpStatusCode status, JsonElement answer) = await UsersApiTests.ReadAsync(await host.Client.PostAsJsonAsync($"{Tokens}/{id}/replacement", Instead(oldStops)));
            Assert.Equal(HttpStatusCode.Created, status);
            Assert.Equal(HttpStatusCode.OK, (await Program(host, answer.GetProperty("key").GetString()!).GetAsync(Modes)).StatusCode);
            made.Add(id = IdOf(answer));
        }

        Assert.Equal(HttpStatusCode.OK, (await host.Client.PutAsJsonAsync($"{Tokens}/{id}/expiry", new { expiresInDays = 30 })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"{Tokens}/{id}")).StatusCode);

        string[] lines = await DescriptionsAsync(host);
        Assert.Equal(2, lines.Count(line => line.StartsWith("admin replaced the access token Dashboard.", StringComparison.Ordinal)));
        Assert.Equal(3, lines.Count(line => line.StartsWith("admin made the access token Dashboard:", StringComparison.Ordinal)));
        Assert.Single(lines, "admin changed when the access token Dashboard stops: in 30 days.");
        Assert.Single(lines, "admin revoked the access token Dashboard.");
    }

    [Theory]
    [InlineData("make")]
    [InlineData("replace")]
    public async Task A_camera_deleted_on_the_way_names_its_field_and_makes_no_token(string how)
    {
        // The store reads its clock after the route has looked at the cameras and before anything is written.
        Action? onTheWay = null;
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddSingleton(provider =>
            new AccessTokens(provider.GetRequiredService<ControlDatabase>(), new TellingClock(provider.GetRequiredService<TimeProvider>(), () => onTheWay?.Invoke()))));
        await UsersApiTests.SignInAdminAsync(host);
        MediaLinkTests.AddCamera(host, "gate");
        (string id, _) = await MakeAsync(host, Body("First"));
        int deleted = 0;
        onTheWay = () =>
        {
            onTheWay = null;
            host.Services.GetRequiredService<CameraStore>().Delete("gate");
            deleted++;
        };

        HttpResponseMessage answer = how == "make"
            ? await host.Client.PostAsJsonAsync(Tokens, Body(rights: Reads, cameras: Gate))
            : await host.Client.PostAsJsonAsync($"{Tokens}/{id}/replacement", new { name = "Dashboard", rights = Reads, cameras = Gate, expiresInDays = (int?)null, oldStops = "now" });
        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(answer);

        Assert.Equal(1, deleted);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        JsonElement error = Assert.Single(problem.GetProperty("errors").EnumerateArray());
        Assert.Equal(("cameras", "One of these cameras does not exist."), (error.GetProperty("path").GetString(), error.GetProperty("message").GetString()));
        Assert.Equal(id, Assert.Single(await ListAsync(host)).GetProperty("id").GetString());
    }

    private sealed class TellingClock(TimeProvider inner, Action read) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            read();
            return inner.GetUtcNow();
        }
    }
}
