using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Modules.Added;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Integration;
using Bullseye.Control.Host.Modules.Added;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Bullseye.Tests.Unit.ControlHost.Integration;
using Bullseye.Tests.Unit.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using static Bullseye.Tests.Unit.ControlHost.Integration.IntegrationWorld;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// An added module at the door: its key says who it is, its record what it may do now, and a refusal says which of the two it was. What the
/// routes for programs answer a token is pinned in <see cref="RoutesTests"/> and its neighbours.
/// </summary>
public sealed class ModuleGateKeyTests
{
    private const TokenRights Everything = ModuleRightRules.All;
    private const string AlwaysOpen = "api/integration/preview/always", ForSending = "api/integration/preview/sending", Probe = Root + "/probe", Decides = "api/integration/preview/decides/", DecidesSettings = "api/integration/preview/settings";

    /// <summary>A world with two routes for modules alone, and one that says whether a session is seen.</summary>
    private static Task<IntegrationWorld> WorldAsync(bool pictures = false) => pictures
        ? StartWithPicturesAsync()
        : StartAsync(modules: false, routes: app =>
        {
            app.MapGet(AlwaysOpen, (HttpContext context) => context.Program()!.Id).ForModules(null, always: true);
            app.MapPost(ForSending, (HttpContext context) => context.Program()!.Id).ForModules(AccessAction.SendEvents);
            app.MapGet(Decides + "{id}", (string id, HttpContext context) => TokenGate.Refusal(context, AccessAction.ViewEvents, id) ?? Results.Ok()).ForModules(null, always: true);
            app.MapGet(DecidesSettings, (HttpContext context) => TokenGate.Refusal(context, AccessAction.ChangeSystemSettings, null) ?? Results.Ok()).ForModules(null, always: true);
            app.MapGet(Probe, (HttpContext context) => (SessionMiddleware.SessionToken(context) is null) + "|" + (context.SignedInUser() is null)).RequireToken(null);
        });

    private static AddedModuleStore Store(IntegrationWorld world) => world.Host.Services.GetRequiredService<AddedModuleStore>();

    /// <summary>A module a person allowed, with developer mode on.</summary>
    private static (AddedModule Module, string Key) Allowed(IntegrationWorld world, TokenRights rights, IReadOnlyList<string>? cameras = null, UserRecord? by = null)
    {
        AddedModuleStore store = Store(world);
        store.SetDeveloperMode(true);
        (AddedModule made, string key) = store.Add(by ?? world.Admin);
        return (store.Change(made.Number, module => module with { Allowed = true, Rights = rights, Cameras = cameras, Manifest = AddedModuleStoreTests.Manifest() })!, key);
    }

    private static UserRecord Bea(IntegrationWorld world) => world.Host.Services.GetRequiredService<AccountStore>()
        .CreateUser(new NewUser("Bea", null, Role.Admin, Permissions.All, CameraScope.All, CameraScope.All, "a-long-enough-password"));

    private static async Task AssertRefusedAsync(HttpResponseMessage response, string reason, string what)
    {
        using (response)
        {
            (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(response);
            Assert.Equal((what, HttpStatusCode.Forbidden, Problems.ModuleRefused, reason), (what, status, problem.GetProperty("type").GetString()!, problem.GetProperty("reason").GetString()!));
            Assert.False(string.IsNullOrEmpty(problem.GetProperty("detail").GetString()));
        }
    }

    private static RouteEndpoint[] ForPrograms(IntegrationWorld world) =>
    [
        .. RouteRequests.ApiRoutes(world.Host).Where(route => route.Metadata.GetMetadata<TokenGate.TokenRouteMetadata>() is not null && RouteRequests.MethodOf(route) != "CONNECT"),
    ];

    /// <summary>Every route for programs, and the one for sending, refuse the key for the one reason.</summary>
    private static async Task AssertShutAsync(IntegrationWorld world, string key, string reason)
    {
        HttpClient program = world.Program(key);
        RouteEndpoint[] routes = ForPrograms(world);
        Assert.True(routes.Length >= RoutesTests.Routes.Length - 1);
        foreach (RouteEndpoint route in routes)
        {
            await AssertRefusedAsync(await program.SendAsync(RouteRequests.RequestFor(route, One)), reason, RouteRequests.KeyOf(route));
        }

        await AssertRefusedAsync(await program.PostAsync(ForSending, null), reason, ForSending);

        // What a module needs to find out why it is shut out answers all the same.
        using HttpResponseMessage always = await program.GetAsync(AlwaysOpen);
        Assert.Equal(HttpStatusCode.OK, always.StatusCode);
    }

    private static void Run(IntegrationWorld world, string sql)
    {
        using SqliteConnection connection = world.Host.Services.GetRequiredService<ControlDatabase>().Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public async Task A_key_before_Allow_reads_nothing_at_any_v1_address()
    {
        await using IntegrationWorld world = await WorldAsync();
        (AddedModule module, string key) = Allowed(world, Everything);

        // All it would need is there but for the one word of a person.
        Store(world).Change(module.Number, each => each with { Allowed = false });

        await AssertShutAsync(world, key, "not_allowed_yet");
    }

    [Fact]
    public async Task A_module_that_is_off_is_told_so()
    {
        await using IntegrationWorld world = await WorldAsync();
        (AddedModule module, string key) = Allowed(world, Everything);
        await OkAsync(world.Program(key), "me");

        Store(world).Change(module.Number, each => each with { On = false });
        await AssertShutAsync(world, key, "module_off");

        Store(world).Change(module.Number, each => each with { On = true });
        await OkAsync(world.Program(key), "events");
    }

    [Fact]
    public async Task Developer_mode_off_stops_it_on_the_next_request()
    {
        await using IntegrationWorld world = await WorldAsync();
        (_, string key) = Allowed(world, Everything);
        await OkAsync(world.Program(key), "events");

        Store(world).SetDeveloperMode(false);
        await AssertShutAsync(world, key, "developer_mode_off");

        Store(world).SetDeveloperMode(true);
        await OkAsync(world.Program(key), "events");
    }

    [Theory]
    [InlineData("removing")]
    [InlineData("remains")]
    public async Task The_key_of_a_module_that_is_going_is_no_key_any_more(string stage)
    {
        await using IntegrationWorld world = await WorldAsync();
        (_, string key) = Allowed(world, Everything);

        // The store takes the key away with the stage. The gate asks for the stage by itself.
        Run(world, $"UPDATE added_modules SET stage = '{stage}';");

        foreach (string path in new[] { Root + "/me", AlwaysOpen })
        {
            using HttpResponseMessage response = await world.Program(key).GetAsync(path);
            Assert.Equal((path, HttpStatusCode.Unauthorized), (path, response.StatusCode));
        }
    }

    [Fact]
    public async Task A_right_taken_away_acts_on_the_next_request()
    {
        await using IntegrationWorld world = await WorldAsync();
        (AddedModule module, string key) = Allowed(world, Everything);
        HttpClient program = world.Program(key);
        await OkAsync(program, "events");
        await OkAsync(program, "mode");
        using (HttpResponseMessage sent = await program.PostAsync(ForSending, null))
        {
            Assert.Equal((HttpStatusCode.OK, module.Source), (sent.StatusCode, await sent.Content.ReadAsStringAsync()));
        }

        Store(world).Change(module.Number, each => each with { Rights = TokenRights.SeeMode });

        await AssertRefusedAsync(await program.GetAsync($"{Root}/events"), "right_missing", "events");
        await AssertRefusedAsync(await program.PutAsJsonAsync($"{Root}/mode", new { mode = "away" }), "right_missing", "switching");
        await AssertRefusedAsync(await program.PostAsync(ForSending, null), "right_missing", "sending");
        await OkAsync(program, "mode");
    }

    [Theory]
    [InlineData("off", "module_off")]
    [InlineData("no longer allowed", "not_allowed_yet")]
    [InlineData("developer mode", "developer_mode_off")]
    public async Task What_a_route_decides_by_itself_is_closed_to_a_module_that_may_do_nothing_now(string what, string reason)
    {
        await using IntegrationWorld world = await WorldAsync();
        (AddedModule module, string key) = Allowed(world, Everything);
        HttpClient program = world.Program(key);
        using (HttpResponseMessage before = await program.GetAsync(Decides + One))
        {
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        }

        Store(world).SetDeveloperMode(what != "developer mode");
        Store(world).Change(module.Number, each => each with { On = what != "off", Allowed = what != "no longer allowed" });

        // It has the right and the camera, and the route's own filter asks nothing: only the decision is left to refuse it.
        await AssertRefusedAsync(await program.GetAsync(Decides + One), reason, Decides);
    }

    [Fact]
    public async Task What_no_module_may_do_is_refused_plainly_wherever_it_is_asked()
    {
        await using IntegrationWorld world = await WorldAsync();

        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(await world.Program(Allowed(world, Everything).Key).GetAsync(DecidesSettings));

        // No right of a module opens it, so none is named as missing.
        Assert.Equal((HttpStatusCode.Forbidden, Problems.Forbidden), (status, problem.GetProperty("type").GetString()));
        Assert.False(problem.TryGetProperty("right", out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_module_without_the_right_to_read_is_told_its_cameras_all_the_same(bool all)
    {
        await using IntegrationWorld world = await WorldAsync();

        JsonElement me = await OkAsync(world.Program(Allowed(world, TokenRights.SendEvents, all ? null : [One]).Key), "me");

        Assert.Equal(all, me.GetProperty("allCameras").GetBoolean());
        Assert.Equal(all ? [] : [One], me.GetProperty("cameras") is { ValueKind: JsonValueKind.Array } cameras ? cameras.EnumerateArray().Select(camera => camera.GetString()) : []);

        // A token without it has none, as before.
        JsonElement token = await OkAsync(world.Program(TokenRights.SeeMode), "me");
        Assert.Equal((false, 0), (token.GetProperty("allCameras").GetBoolean(), token.GetProperty("cameras").GetArrayLength()));
    }

    [Theory]
    [InlineData("events", "read")]
    [InlineData("mode", "see_mode")]
    [InlineData("sending", "send_events")]
    public async Task A_right_it_was_not_given_is_named_in_a_field_as_a_token_is_told(string what, string right)
    {
        await using IntegrationWorld world = await WorldAsync();
        HttpClient program = world.Program(Allowed(world, TokenRights.None).Key);

        using HttpResponseMessage response = what == "sending" ? await program.PostAsync(ForSending, null) : await program.GetAsync($"{Root}/{what}");

        (_, JsonElement problem) = await UsersApiTests.ReadAsync(response);
        Assert.Equal("right_missing", problem.GetProperty("reason").GetString());
        Assert.True(problem.TryGetProperty("right", out JsonElement named), "the answer names no right");
        Assert.Equal(right, named.GetString());
    }

    [Fact]
    public async Task An_allowed_module_reads_v1_by_its_rights_and_cameras()
    {
        await using IntegrationWorld world = await WorldAsync(pictures: true);
        BoxEvent mine = world.Put(world.Event(1));
        BoxEvent other = world.Put(world.Event(2, Two));
        BoxEvent face = world.Put(world.NamedFace(3));
        (_, string key) = Allowed(world, TokenRights.Read | TokenRights.SendEvents, [One]);
        HttpClient program = world.Program(key);

        JsonElement me = await OkAsync(program, "me");
        Assert.Equal("Door contact", me.GetProperty("name").GetString());
        Assert.Equal(["read", "send_events"], me.GetProperty("rights").EnumerateArray().Select(right => right.GetString()));
        Assert.Equal((false, JsonValueKind.Null), (me.GetProperty("allCameras").GetBoolean(), me.GetProperty("expires").ValueKind));
        Assert.Equal([One], me.GetProperty("cameras").EnumerateArray().Select(camera => camera.GetString()));
        Assert.Equal([One], Ids(await OkAsync(program, "cameras")));
        JsonElement events = await OkAsync(program, "events");
        Assert.Equal([face.Id, mine.Id], Ids(events));
        Assert.DoesNotContain(PersonName, events.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(program, $"events/{other.Id}")).Status);
        await AssertRefusedAsync(await program.GetAsync($"{Root}/events/{mine.Id}/image"), "right_missing", "a picture");

        // With more rights and every camera.
        (_, string more) = Allowed(world, Everything);
        HttpClient all = world.Program(more);
        Assert.Equal([One, Two], Ids(await OkAsync(all, "cameras")).Order());
        Assert.Equal(3, Ids(await OkAsync(all, "events")).Length);
        Assert.Contains(PersonName, (await OkAsync(all, "events")).GetRawText(), StringComparison.Ordinal);
        Assert.True((await OkAsync(all, "me")).GetProperty("allCameras").GetBoolean());
        using HttpResponseMessage picture = await all.GetAsync($"{Root}/events/{mine.Id}/image");
        Assert.Equal(HttpStatusCode.OK, picture.StatusCode);
    }

    [Fact]
    public async Task What_is_about_the_whole_server_is_told_to_no_module()
    {
        // The app tells these three to everyone signed in, without asking for a right.
        await using IntegrationWorld world = await WorldAsync();
        (_, string key) = Allowed(world, Everything);
        HttpClient program = world.Program(key);
        string beginning = world.CursorAt(world.Events.Changes().Last);
        using ProgramStream stream = await ProgramStream.OpenAsync(world, key);
        await stream.ToLiveAsync();

        BoxEvent[] hidden =
        [
            .. new[] { SystemEventKinds.RecorderUnreachable, SystemEventKinds.BullseyeOffline, SystemEventKinds.ModeChanged }
                .Select((kind, i) => world.Tell(world.Event(i + 1, camera: null, kind, EventSources.System))),
        ];
        BoxEvent seen = world.Tell(world.Event(9));

        Assert.Equal([seen.Id], Ids(await OkAsync(program, "events")));
        Assert.Equal([seen.Id], Ids(await OkAsync(program, $"events?after={beginning}")));
        Assert.Equal(seen.Id, (await stream.NextAsync("event")).EventId());
        foreach (BoxEvent each in hidden)
        {
            Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(program, $"events/{each.Id}")).Status);
        }
    }

    [Fact]
    public async Task A_camera_it_was_not_given_answers_word_for_word_as_one_that_does_not_exist()
    {
        await using IntegrationWorld world = await WorldAsync(pictures: true);
        BoxEvent hidden = world.Put(world.Event(1, Two));
        (_, string key) = Allowed(world, Everything, [One]);
        HttpClient program = world.Program(key);
        string nothing = IdAt(world.Start, 999);

        foreach ((string there, string nowhere) in new[]
        {
            ($"events?camera={Two}", "events?camera=cam-9"),
            ($"cameras/{Two}/image", "cameras/cam-9/image"),
            ($"events/{hidden.Id}", $"events/{nothing}"),
            ($"events/{hidden.Id}/image", $"events/{nothing}/image"),
        })
        {
            string answer = await RawAsync(program, there);
            Assert.StartsWith("404 ", answer, StringComparison.Ordinal);
            Assert.Equal(await RawAsync(program, nowhere), answer);
        }
    }

    [Fact]
    public async Task A_module_key_opens_no_browser_route()
    {
        await using IntegrationWorld world = await WorldAsync();
        (_, string key) = Allowed(world, Everything);
        HttpClient program = world.Program(key);
        RouteEndpoint[] routes =
        [
            .. RouteRequests.ApiRoutes(world.Host).Where(route => RouteRequests.MethodOf(route) != "CONNECT"
                && !RouteRequests.PathOf(route).StartsWith("api/integration/", StringComparison.Ordinal)),
        ];

        Assert.Contains(routes, route => RouteRequests.KeyOf(route).TrimEnd('/') == "GET api/v1/modes");
        foreach (RouteEndpoint route in routes)
        {
            using HttpResponseMessage response = await program.SendAsync(RouteRequests.RequestFor(route, One));
            Assert.Equal((RouteRequests.KeyOf(route), HttpStatusCode.Unauthorized), (RouteRequests.KeyOf(route), response.StatusCode));
        }

        // None of it was a guess at a key: whoever sends a wrong one from there is not kept waiting for it.
        await OkAsync(program, "me");
        HttpClient guess = world.Program(TokenKey.New());
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(guess, "me")).Status);
    }

    [Fact]
    public async Task A_token_opens_no_route_of_modules()
    {
        await using IntegrationWorld world = await WorldAsync();
        HttpClient token = world.Program(TokenRightRules.All);
        HttpClient person = world.Host.NewBrowser(IPAddress.Parse("192.0.2.39"));
        HttpClient nobody = world.Host.NewBrowser(IPAddress.Parse("192.0.2.40"));
        await SignInAsync(person);

        foreach ((string who, HttpClient client) in new[] { ("a token", token), ("a person", person), ("nobody", nobody), ("a wrong key", world.Program(TokenKey.New())) })
        {
            using HttpResponseMessage always = await client.GetAsync(AlwaysOpen);
            using HttpResponseMessage sending = await client.PostAsync(ForSending, null);
            Assert.Equal((who, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized), (who, always.StatusCode, sending.StatusCode));
        }

        await OkAsync(token, "me");
    }

    [Fact]
    public void A_route_for_what_no_module_may_do_cannot_be_made()
    {
        WebApplication app = WebApplication.CreateBuilder().Build();
        Assert.Throws<ArgumentException>(() => app.MapGet("x", () => "x").ForModules(AccessAction.ChangeSystemSettings));
    }

    [Fact]
    public async Task A_disabled_maker_suspends_the_key_and_an_enabled_one_revives_it()
    {
        await using IntegrationWorld world = await WorldAsync();
        AccountStore accounts = world.Host.Services.GetRequiredService<AccountStore>();
        UserRecord bea = Bea(world);
        (AddedModule module, string key) = Allowed(world, Everything, by: bea);
        HttpClient program = world.Program(key);

        accounts.UpdateUser(bea.Id, new UserChange(Disabled: true));
        foreach (string path in new[] { Root + "/me", Root + "/events", AlwaysOpen })
        {
            using HttpResponseMessage response = await program.GetAsync(path);
            Assert.Equal((path, HttpStatusCode.Unauthorized), (path, response.StatusCode));
        }

        // It was presented and let in nowhere, so it is unused.
        AddedModule listed = Store(world).List().Single(each => each.Number == module.Number);
        Assert.Equal((null, null), (listed.Key.FirstUsed, listed.LastSeen));

        accounts.UpdateUser(bea.Id, new UserChange(Disabled: false));
        await OkAsync(program, "me");
        Assert.Equal(world.Start, Store(world).List().Single(each => each.Number == module.Number).Key.FirstUsed);
    }

    [Fact]
    public async Task A_key_that_waits_for_Allow_is_a_used_one_and_has_not_gone_astray()
    {
        await using IntegrationWorld world = await WorldAsync();
        (_, string key) = Store(world).Add(world.Admin);
        Store(world).SetDeveloperMode(true);
        using (HttpResponseMessage first = await world.Program(key).GetAsync(AlwaysOpen))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        Assert.Equal(world.Start, Assert.Single(Store(world).List()).Key.FirstUsed);
    }

    [Fact]
    public async Task A_module_has_a_budget_of_its_own()
    {
        await using IntegrationWorld world = await WorldAsync();
        world.Limit(requests: 10);
        HttpClient token = world.Program(TokenRights.Read);
        (_, string one) = Allowed(world, Everything);
        (_, string two) = Allowed(world, Everything);
        HttpClient module = world.Program(one);
        for (int i = 0; i < 10; i++)
        {
            await OkAsync(token, "me");
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await GetAsync(token, "me")).Status);
        for (int i = 0; i < 10; i++)
        {
            await OkAsync(module, "me");
        }

        using HttpResponseMessage response = await module.GetAsync($"{Root}/me");
        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(response);
        Assert.Equal((HttpStatusCode.TooManyRequests, Problems.ModuleRefused, "over_limit"), (status, problem.GetProperty("type").GetString(), problem.GetProperty("reason").GetString()));
        Assert.InRange(response.Headers.RetryAfter!.Delta!.Value, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(60));
        await OkAsync(world.Program(two), "me");
    }

    [Fact]
    public async Task A_module_has_as_many_streams_as_a_token_and_is_told_when_it_is_one_too_many()
    {
        await using IntegrationWorld world = await WorldAsync();
        world.Limit(streams: 1);
        (_, string key) = Allowed(world, Everything);
        using ProgramStream tokens = await ProgramStream.OpenAsync(world, world.Token(TokenRights.Read).Key);
        using ProgramStream first = await ProgramStream.OpenAsync(world, key);
        await first.ToLiveAsync();

        (HttpStatusCode status, string? retry, string body) = await ProgramStream.RefusedAsync(world, key);

        Assert.Equal((HttpStatusCode.TooManyRequests, "over_limit"), (status, JsonDocument.Parse(body).RootElement.GetProperty("reason").GetString()));
        Assert.NotNull(retry);
    }

    [Theory]
    [InlineData("off", "module_off")]
    [InlineData("developer mode", "developer_mode_off")]
    [InlineData("no longer allowed", "not_allowed_yet")]
    [InlineData("no right to read", "right_missing")]
    [InlineData("another key", "revoked")]
    [InlineData("removed", "revoked")]
    [InlineData("maker disabled", "revoked")]
    [InlineData("maker deleted", "revoked")]
    public async Task An_open_v1_stream_ends_when_the_module_is_switched_off_or_its_key_replaced(string what, string reason)
    {
        await using IntegrationWorld world = await WorldAsync();
        AccountStore accounts = world.Host.Services.GetRequiredService<AccountStore>();
        UserRecord bea = Bea(world);
        (AddedModule module, string key) = Allowed(world, Everything, by: bea);
        (_, string otherKey) = Allowed(world, Everything);
        using ProgramStream stream = await ProgramStream.OpenAsync(world, key);
        using ProgramStream token = await ProgramStream.OpenAsync(world, world.Token(TokenRights.Read).Key);
        await stream.ToLiveAsync();
        await token.ToLiveAsync();

        AddedModuleStore store = Store(world);
        Action end = what switch
        {
            "off" => () => store.Change(module.Number, each => each with { On = false }),
            "developer mode" => () => store.SetDeveloperMode(false),
            "no longer allowed" => () => store.Change(module.Number, each => each with { Allowed = false }),
            "no right to read" => () => store.Change(module.Number, each => each with { Rights = TokenRights.SendEvents }),
            "another key" => () => store.NewKey(module.Number, bea),
            "removed" => () => store.Change(module.Number, each => each with { Stage = ModuleStage.Removing }),
            "maker disabled" => () => accounts.UpdateUser(bea.Id, new UserChange(Disabled: true)),
            _ => () => accounts.DeleteUser(bea.Id),
        };
        end();
        world.Host.Time.Advance(TokenWatch.Interval);

        // 4401 says that the key is no good, and a program gives up on it. What a person can switch back closes with a code of its own.
        Assert.Equal((reason == "revoked" ? 4401 : 4403, reason), await stream.ClosedAsync());
        world.Tell(world.Event(1));
        await token.NextAsync("event");
        if (what != "developer mode")
        {
            await OkAsync(world.Program(otherKey), "events");
        }
    }

    [Fact]
    public async Task A_camera_taken_from_a_module_sends_nothing_more_in_its_open_stream()
    {
        await using IntegrationWorld world = await WorldAsync();
        (AddedModule module, string key) = Allowed(world, Everything, [One, Two]);
        using ProgramStream stream = await ProgramStream.OpenAsync(world, key);
        await stream.ToLiveAsync();

        Store(world).Change(module.Number, each => each with { Cameras = [One] });
        world.Tell(world.Event(1, Two));
        BoxEvent seen = world.Tell(world.Event(2));

        Assert.Equal(seen.Id, (await stream.NextAsync("event")).EventId());
    }

    [Fact]
    public async Task The_audit_names_the_module()
    {
        await using IntegrationWorld world = await WorldAsync(pictures: true);
        await AuditHooksTests.StartAuditAsync(world.Host);
        BoxEvent seen = world.Put(world.Event(1));
        (AddedModule module, string key) = Allowed(world, TokenRights.Read | TokenRights.Images | TokenRights.SeeMode | TokenRights.SwitchMode, [One]);
        HttpClient program = world.Program(key);
        using (HttpResponseMessage picture = await program.GetAsync($"{Root}/events/{seen.Id}/image"))
        {
            Assert.Equal(HttpStatusCode.OK, picture.StatusCode);
        }

        await GetAsync(program, $"cameras/{Two}/image");
        using (HttpResponseMessage switched = await program.PutAsJsonAsync($"{Root}/mode", new { mode = "away", hold = "indefinite" }))
        {
            Assert.Equal(HttpStatusCode.OK, switched.StatusCode);
        }

        Store(world).Change(module.Number, each => each with { On = false });
        await GetAsync(program, "me");
        HttpClient person = world.Host.NewBrowser(IPAddress.Parse("192.0.2.39"));
        await SignInAsync(person);

        // Who switched is told to people, and kept over a restart.
        (_, JsonElement modes) = await UsersApiTests.ReadAsync(await person.GetAsync("api/v1/modes"));
        JsonElement by = modes.GetProperty("manual").GetProperty("by");
        Assert.Equal(("module", module.Source, "Door contact"), (by.GetProperty("kind").GetString(), by.GetProperty("id").GetString(), by.GetProperty("name").GetString()));

        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(world.Host);
        StoredAudit[] its = [.. rows.Where(row => row.ActorKind == "module")];
        Assert.Equal([AuditActions.PlaybackViewed, AuditActions.AccessRefused, AuditActions.SwitchedMode, AuditActions.AccessRefused], its.Select(row => row.Action));
        Assert.All(its, row => Assert.Equal((module.Source, "Door contact"), (row.ActorId, row.ActorName)));
        Assert.DoesNotContain(rows, row => row.ToString().Contains(key, StringComparison.Ordinal));
        Assert.DoesNotContain(key, world.Host.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_session_beside_a_modules_key_is_left_out()
    {
        await using IntegrationWorld world = await WorldAsync();
        (_, string key) = Allowed(world, Everything);
        HttpClient both = world.Host.NewBrowser(IPAddress.Parse("192.0.2.39"));
        await SignInAsync(both);
        both.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);

        Assert.Equal("True|True", await both.GetStringAsync(Probe));
    }

    [Fact]
    public async Task While_the_logs_are_refused_a_module_is_not_told_why()
    {
        using var directory = new TempDirectory();
        LogDatabaseGateTests.SeedNewer(Path.Combine(directory.Path, LogDatabase.FileName));
        await using WebApplication app = ControlApp.Build(ControlHostFixture.OptionsFor(directory.Path, withAdmin: true), ControlHostFixture.UseTestServerWithoutNetwork, TextWriter.Null);
        await app.StartAsync();
        AddedModuleStore store = app.Services.GetRequiredService<AddedModuleStore>();
        store.SetDeveloperMode(true);
        (AddedModule module, string key) = store.Add(app.Services.GetRequiredService<AccountStore>().ListUsers()[0]);
        store.Change(module.Number, each => each with { Allowed = true, Rights = Everything, Cameras = null });
        using HttpClient program = app.GetTestClient();
        program.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);

        (HttpStatusCode status, JsonElement problem) = await GetAsync(program, "events");

        Assert.Equal((HttpStatusCode.ServiceUnavailable, Problems.LogsOff), (status, problem.GetProperty("type").GetString()));
        Assert.Equal("System, Health says why.", problem.GetProperty("detail").GetString());
    }

    private static async Task SignInAsync(HttpClient browser)
    {
        using HttpResponseMessage signedIn = await browser.PostAsJsonAsync("api/v1/session", new { username = ControlHostFixture.AdminUser, password = ControlHostFixture.AdminPassword });
        signedIn.EnsureSuccessStatusCode();
    }
}
