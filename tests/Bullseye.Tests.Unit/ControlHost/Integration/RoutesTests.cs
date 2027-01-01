using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Contracts.Media;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Integration;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using static Bullseye.Tests.Unit.ControlHost.Integration.IntegrationWorld;

namespace Bullseye.Tests.Unit.ControlHost.Integration;

/// <summary>Who the integration routes let in, and what they never tell.</summary>
public sealed class RoutesTests
{
    /// <summary>Every route for programs with the right it needs. A route is added here with its right, or the test fails.</summary>
    internal static readonly (string Route, TokenRights Needs)[] Routes =
    [
        ("GET api/integration/v1/me", TokenRights.None),
        ("GET api/integration/v1/cameras", TokenRights.Read),
        ("GET api/integration/v1/events", TokenRights.Read),
        ("GET api/integration/v1/events/{id}", TokenRights.Read),
        ("GET api/integration/v1/events/stream", TokenRights.Read),
        ("CONNECT api/integration/v1/events/stream", TokenRights.Read),
        ("GET api/integration/v1/events/{id}/image", TokenRights.Images),
        ("GET api/integration/v1/cameras/{id}/image", TokenRights.Images),
        ("GET api/integration/v1/mode", TokenRights.SeeMode),
        ("PUT api/integration/v1/mode", TokenRights.SwitchMode),
        ("DELETE api/integration/v1/mode", TokenRights.SwitchMode),
    ];

    /// <summary>The routes for every program. Those for modules alone are beside them (<see cref="Modules.ModuleAddressesTests"/>).</summary>
    private static RouteEndpoint[] Mapped(ControlHostFixture host) =>
        [.. RouteRequests.ApiRoutes(host).Where(route => RouteRequests.PathOf(route).StartsWith(Root + "/", StringComparison.Ordinal))];

    [Fact]
    public async Task Every_route_names_its_right()
    {
        await using IntegrationWorld world = await StartAsync();

        (string, TokenRights)[] mapped =
        [
            .. Mapped(world.Host).Select(route =>
            {
                TokenGate.TokenRouteMetadata? stated = route.Metadata.GetMetadata<TokenGate.TokenRouteMetadata>();
                Assert.True(stated is not null, $"{RouteRequests.KeyOf(route)} does not say what a token needs for it");
                return (RouteRequests.KeyOf(route), stated.Action is { } action ? TokenRightRules.NeededFor(action) : TokenRights.None);
            }),
        ];

        Assert.Equal(Routes.Order(), mapped.Order());
    }

    /// <summary>As many rights as a token can have without this one.</summary>
    private static TokenRights AllBut(TokenRights right) => right switch
    {
        TokenRights.Read => TokenRights.SeeMode | TokenRights.SwitchMode,
        TokenRights.SeeMode => TokenRights.Read | TokenRights.Images | TokenRights.Names,
        TokenRights.None => TokenRights.SeeMode,
        _ => TokenRightRules.All & ~right,
    };

    [Fact]
    public async Task A_token_without_the_right_is_told_which_one_it_lacks_and_one_with_any_right_may_ask_about_itself()
    {
        await using IntegrationWorld world = await StartAsync();
        Assert.NotEmpty(Mapped(world.Host));

        foreach (RouteEndpoint route in Mapped(world.Host).Where(route => RouteRequests.MethodOf(route) != "CONNECT"))
        {
            string key = RouteRequests.KeyOf(route);
            TokenRights needs = Routes.Single(each => each.Route == key).Needs;
            using HttpResponseMessage response = await world.Program(AllBut(needs)).SendAsync(RouteRequests.RequestFor(route, One));
            if (needs == TokenRights.None)
            {
                Assert.Equal((key, HttpStatusCode.OK), (key, response.StatusCode));
                continue;
            }

            (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(response);
            Assert.Equal((key, HttpStatusCode.Forbidden), (key, status));
            Assert.Equal(Problems.TokenRightMissing, problem.GetProperty("type").GetString());
            Assert.Equal(TokenRightRules.WireName(needs), problem.GetProperty("right").GetString());
        }
    }

    [Fact]
    public async Task A_session_opens_none_of_them()
    {
        await using IntegrationWorld world = await StartAsync();
        var clients = new List<(string Who, HttpClient Client)> { ("nobody", world.Host.NewBrowser(IPAddress.Parse("192.0.2.39"))) };
        int octet = 40;
        foreach (ScopedUser user in ScopedUser.Presets())
        {
            HttpClient client = world.Host.NewBrowser(IPAddress.Parse($"192.0.2.{octet++}"));
            await user.SignInAsync(world.Host, client);
            clients.Add((user.Name, client));
        }

        // Those for modules alone too.
        RouteEndpoint[] routes = [.. RouteRequests.ApiRoutes(world.Host).Where(route => RouteRequests.PathOf(route).StartsWith("api/integration/", StringComparison.Ordinal))];
        Assert.True(routes.Length > Mapped(world.Host).Length);
        foreach ((string who, HttpClient client) in clients)
        {
            foreach (RouteEndpoint route in routes.Where(route => RouteRequests.MethodOf(route) != "CONNECT"))
            {
                (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(await client.SendAsync(RouteRequests.RequestFor(route, One)));
                Assert.Equal((who, RouteRequests.KeyOf(route), HttpStatusCode.Unauthorized), (who, RouteRequests.KeyOf(route), status));
                Assert.Equal(Problems.TokenRefused, problem.GetProperty("type").GetString());
            }
        }
    }

    [Fact]
    public async Task A_token_opens_nothing_outside_them_and_the_mode()
    {
        await using IntegrationWorld world = await StartAsync();
        HttpClient program = world.Program(TokenRightRules.All);
        string[] open = [.. Routes.Select(each => each.Route), "GET api/v1/modes", "PUT api/v1/modes/active", "DELETE api/v1/modes/active"];

        var let = new List<string>();
        foreach (RouteEndpoint route in RouteRequests.ApiRoutes(world.Host).Where(route => RouteRequests.MethodOf(route) != "CONNECT"))
        {
            using HttpResponseMessage response = await program.SendAsync(RouteRequests.RequestFor(route, One));
            if (response.StatusCode != HttpStatusCode.Unauthorized)
            {
                let.Add(RouteRequests.KeyOf(route).TrimEnd('/'));
            }
        }

        Assert.Equal(open.Where(route => !route.StartsWith("CONNECT", StringComparison.Ordinal)).Order(StringComparer.Ordinal), let.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Another_sites_page_is_given_no_CORS_header()
    {
        await using IntegrationWorld world = await StartAsync();
        HttpClient program = world.Program(TokenRightRules.All);

        foreach (string path in new[] { "me", "cameras", "events" })
        {
            using var asked = new HttpRequestMessage(HttpMethod.Get, $"{Root}/{path}");
            asked.Headers.Add("Origin", "https://page.example");
            using HttpResponseMessage answer = await program.SendAsync(asked);
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            Assert.DoesNotContain(answer.Headers, header => header.Key.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase));

            using var preflight = new HttpRequestMessage(HttpMethod.Options, $"{Root}/{path}");
            preflight.Headers.Add("Origin", "https://page.example");
            preflight.Headers.Add("Access-Control-Request-Method", "GET");
            preflight.Headers.Add("Access-Control-Request-Headers", "authorization");
            using HttpResponseMessage refused = await world.Host.NewBrowser().SendAsync(preflight);
            Assert.False(refused.IsSuccessStatusCode);
            Assert.DoesNotContain(refused.Headers, header => header.Key.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task A_token_reads_what_it_may_do_and_not_whose_it_is()
    {
        await using IntegrationWorld world = await StartAsync();
        DateTimeOffset end = world.Start.AddDays(30);
        (AccessToken narrow, string narrowKey) = world.Token(TokenRights.Read | TokenRights.Names, [Two, One], end);
        (AccessToken wide, string wideKey) = world.Token(TokenRights.Read);
        (_, string modeKey) = world.Token(TokenRights.SeeMode);

        JsonElement me = await OkAsync(world.Program(narrowKey), "me");
        Assert.Equal(["name", "rights", "allCameras", "cameras", "expires", "version"], me.EnumerateObject().Select(property => property.Name));
        Assert.Equal(narrow.Name, me.GetProperty("name").GetString());
        Assert.Equal(["read", "names"], me.GetProperty("rights").EnumerateArray().Select(right => right.GetString()));
        Assert.False(me.GetProperty("allCameras").GetBoolean());
        Assert.Equal([One, Two], me.GetProperty("cameras").EnumerateArray().Select(camera => camera.GetString()));
        Assert.Equal(end, me.GetProperty("expires").GetDateTimeOffset());
        Assert.Equal("v1", me.GetProperty("version").GetString());

        me = await OkAsync(world.Program(wideKey), "me");
        Assert.Equal((wide.Name, true, JsonValueKind.Null, JsonValueKind.Null), (me.GetProperty("name").GetString(), me.GetProperty("allCameras").GetBoolean(), me.GetProperty("cameras").ValueKind, me.GetProperty("expires").ValueKind));
        Assert.DoesNotContain(world.Admin.Id, me.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("Ann", me.GetRawText(), StringComparison.Ordinal);

        // A token of the mode alone has no cameras to choose, and may read none.
        me = await OkAsync(world.Program(modeKey), "me");
        Assert.Equal((false, "[]"), (me.GetProperty("allCameras").GetBoolean(), me.GetProperty("cameras").GetRawText()));
    }

    /// <summary>What the recorder says of a camera's main stream.</summary>
    private static StreamStatus Stream(string camera, StreamStatusState state, long written) => new() { CameraId = camera, Role = StreamRole.Main, State = state, FramesWritten = written };

    [Fact]
    public async Task A_camera_says_whether_it_sends_and_whether_it_is_recorded()
    {
        await using IntegrationWorld world = await StartAsync();
        world.AddCamera("cam-3", "Camera 3");
        HttpClient program = world.Program(TokenRights.Read);
        async Task<(string?, string?, bool, bool)[]> ListedAsync()
        {
            JsonElement answer = await OkAsync(program, "cameras");
            return [.. answer.GetProperty("items").EnumerateArray().Select(camera =>
            {
                Assert.Equal(["id", "name", "online", "recording"], camera.EnumerateObject().Select(property => property.Name));
                return (camera.GetProperty("id").GetString(), camera.GetProperty("name").GetString(), camera.GetProperty("online").GetBoolean(), camera.GetProperty("recording").GetBoolean());
            }).OrderBy(camera => camera.Item1, StringComparer.Ordinal)];
        }

        // The recorder has said nothing of them yet.
        Assert.Equal([(One, "Camera 1", false, false), (Two, "Camera 2", false, false), ("cam-3", "Camera 3", false, false)], await ListedAsync());

        // The first writes frames, the second sends and writes none, the third does not answer.
        foreach (long written in new[] { 100, 200 })
        {
            world.Host.Media.Status = new StatusReply
            {
                Streams = { Stream(One, StreamStatusState.Receiving, written), Stream(Two, StreamStatusState.Receiving, 0), Stream("cam-3", StreamStatusState.Connecting, 0) },
            };
            await world.Host.SyncAsync();
        }

        Assert.Equal([(One, "Camera 1", true, true), (Two, "Camera 2", true, false), ("cam-3", "Camera 3", false, false)], await ListedAsync());

        // A recorder that does not answer records nothing that anyone knows of.
        world.Host.Media.Down = true;
        await world.Host.SyncAsync();
        Assert.All(await ListedAsync(), camera => Assert.Equal((false, false), (camera.Item3, camera.Item4)));
    }

    /// <summary>All that came: the status, every header and the body.</summary>
    private static async Task<string> WholeAsync(HttpResponseMessage response) =>
        $"{(int)response.StatusCode} {string.Join(' ', response.Headers.Concat(response.Content.Headers).Select(header => $"{header.Key}: {string.Join(',', header.Value)}"))} {await response.Content.ReadAsStringAsync()}";

    /// <summary>
    /// What every route answers a program, the refusals among it: what was asked, and all that came. Of the stream it is every message from the
    /// first event kept, one that comes live and one that is refused.
    /// </summary>
    private static async Task<List<(string Asked, string Body)>> EverythingAsync(IntegrationWorld world, string key, IEnumerable<string> eventIds, string beginning)
    {
        HttpClient program = world.Program(key);
        string[] paths =
        [
            "me", "cameras", "events", $"events?after={beginning}", "events?after=nonsense", "events?limit=0", $"events?camera={One}", $"events?camera={Two}", "events?camera=cam-9",
            "events?kind=face", "events?kind=plate", "events/no-such-event", "mode", .. eventIds.Select(id => $"events/{id}"),
            "events/no-such-event/image", .. eventIds.Select(id => $"events/{id}/image"),
            $"cameras/{One}/image", $"cameras/{One}/image?at=2026-10-01T08:00:00Z", $"cameras/{One}/image?at=yesterday", $"cameras/{Two}/image", "cameras/cam-9/image",
        ];
        var answers = new List<(string, string)>();
        foreach (string path in paths)
        {
            using HttpResponseMessage response = await program.GetAsync($"{Root}/{path}");
            answers.Add((path, await WholeAsync(response)));
        }

        answers.Add(("a switch", await WholeAsync(await program.PutAsJsonAsync($"{Root}/mode", new { mode = "away" }))));
        answers.Add(("a switch to nothing", await WholeAsync(await program.PutAsJsonAsync($"{Root}/mode", new { mode = "holiday" }))));
        answers.Add(("back to the schedule", await WholeAsync(await program.DeleteAsync($"{Root}/mode"))));

        using ProgramStream stream = await ProgramStream.OpenAsync(world, key, beginning);
        await stream.ToLiveAsync();
        world.Tell(world.Event(50, Two));
        world.Tell(world.Plate(51, Two));
        BoxEvent last = world.Tell(world.Event(52));
        while ((await stream.NextAsync("event")).EventId() != last.Id)
        {
        }

        await world.StreamsStandAsync();
        world.Host.Time.Advance(IntegrationStream.Heartbeat);
        await stream.NextAsync("heartbeat");
        answers.AddRange(stream.Received.Select(message => ("the stream", message)));
        answers.Add(("the stream with a bad cursor", (await ProgramStream.RefusedAsync(world, key, "nonsense")).Body));
        return answers;
    }

    [Fact]
    public async Task An_admins_token_limited_to_one_camera_sees_nothing_more_than_that_camera()
    {
        await using IntegrationWorld world = await StartWithPicturesAsync();
        string beginning = world.CursorAt(0);
        OpenEvents open = world.Host.Services.GetRequiredService<OpenEvents>();
        BoxEvent mine = world.Put(world.Event(1));
        BoxEvent[] others =
        [
            world.Put(world.Event(2, Two)),
            world.Put(world.NamedFace(3, Two)),
            world.Put(world.Plate(4, Two)),

            // The troubles the health report is made of: the server's own, everyone's of them, and the other camera's.
            open.Ensure(EventSources.System, SystemEventKinds.StorageProblem, null, "disk", EventSeverity.Error, Words),
            open.Ensure(EventSources.System, SystemEventKinds.RecorderUnreachable, null, "recorder", EventSeverity.Error, Words),
            open.Ensure(EventSources.System, SystemEventKinds.ModeChanged, null, "mode", EventSeverity.Info, Words),
            open.Ensure(EventSources.System, SystemEventKinds.CameraOffline, Two, "camera", EventSeverity.Error, Words),
        ];
        await world.Host.SignInAsync();
        string health = await world.Host.Client.GetStringAsync("api/v1/health");
        Assert.Contains(Two, health, StringComparison.Ordinal);

        List<(string Asked, string Body)> answers = await EverythingAsync(world, world.Token(TokenRightRules.All, [One]).Key, [mine.Id, .. others.Select(e => e.Id)], beginning);

        Assert.Contains(answers, answer => answer.Asked == "events" && answer.Body.Contains(mine.Id, StringComparison.Ordinal));
        Assert.Contains(answers, answer => answer.Asked == "the stream" && answer.Body.Contains(mine.Id, StringComparison.Ordinal));
        Assert.Contains(answers, answer => answer.Asked == $"events/{mine.Id}/image" && answer.Body.StartsWith("200 ", StringComparison.Ordinal));
        foreach ((string asked, string body) in answers)
        {
            foreach (string hidden in (string[])[Two, "Camera 2", PersonName, PlateText, "storage_problem", "recorder_unreachable", "mode_changed", "camera_offline", .. others.Select(e => e.Id)])
            {
                Assert.False(body.Contains(hidden, StringComparison.Ordinal), $"{asked} holds {hidden}: {body}");
            }
        }
    }

    [Fact]
    public async Task A_request_without_a_token_is_counted_under_a_reason_the_counter_names()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        Meter meter = world.Host.Services.GetRequiredService<Meter>();
        using var measured = new MeterReadings(meter);
        string? described = null;
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, _) =>
            {
                if (ReferenceEquals(instrument.Meter, meter) && instrument.Name == "bullseye.control.api.refusals")
                {
                    described = instrument.Description;
                }
            },
        };
        listener.Start();

        using HttpResponseMessage refused = await world.Host.Client.GetAsync($"{Root}/me");

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal(1, measured.Sum("bullseye.control.api.refusals", "reason", "token_required"));
        Assert.Contains(" token_required,", described, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camera_out_of_scope_answers_as_one_that_does_not_exist()
    {
        await using IntegrationWorld world = await StartAsync();
        string beginning = world.CursorAt(0);
        BoxEvent hidden = world.Put(world.Event(1, Two));
        (_, string key) = world.Token(TokenRights.Read, [One]);
        HttpClient program = world.Program(key);
        string noCamera = await RawAsync(program, "events?camera=cam-9");
        Assert.StartsWith("404 ", noCamera, StringComparison.Ordinal);
        Assert.Equal(noCamera, await RawAsync(program, $"events?camera={Two}"));
        Assert.Equal(noCamera, await RawAsync(program, "events?camera=" + Uri.EscapeDataString("Not a camera id!")));

        string cursor = CursorOf(await OkAsync(program, "events"));
        Assert.Equal(noCamera, await RawAsync(program, $"events?after={cursor}&camera={Two}"));

        string noEvent = await RawAsync(program, "events/" + IdAt(world.Start.AddMinutes(1), 999));
        Assert.StartsWith("404 ", noEvent, StringComparison.Ordinal);
        Assert.Equal(noEvent, await RawAsync(program, $"events/{hidden.Id}"));

        // The stream says nothing of it, no more than of an event that is not there.
        using ProgramStream stream = await ProgramStream.OpenAsync(world, key, beginning);
        Assert.Equal(["hello", "live"], (await stream.ToLiveAsync()).Select(message => message.Type()));
        world.Tell(world.Event(2, Two));
        BoxEvent own = world.Tell(world.Event(3));
        Assert.Equal(own.Id, (await stream.NextAsync("event")).EventId());

        // The log knows the difference the answer keeps to itself.
        Assert.Contains(world.Host.Logs.Lines, line => line.Message.Contains("the camera is not one of its own", StringComparison.Ordinal));

        Assert.Equal([own.Id], Ids(await OkAsync(program, "events")));
        Assert.Equal([One], (await OkAsync(program, "cameras")).GetProperty("items").EnumerateArray().Select(camera => camera.GetProperty("id").GetString()));
    }

    [Fact]
    public async Task No_answer_holds_what_a_token_must_never_see()
    {
        await using IntegrationWorld world = await StartWithPicturesAsync();
        string beginning = world.CursorAt(0);
        string[] ids =
        [
            world.Put(world.Event(1, data: [("rule", "A rule of the camera"), ("topic", "tns1:Topic/Made/Up")])).Id,
            world.Put(world.NamedFace(2)).Id,
            world.Put(world.UnknownFace(3)).Id,
            world.Put(world.Plate(4)).Id,
        ];
        string[] never = [Address, Login, MadeUpPassword, Serial, Words, "A rule of the camera", "tns1:Topic", world.Admin.Id, "object-of-the-plate"];

        List<(string Asked, string Body)> named = await EverythingAsync(world, world.Token(TokenRightRules.All).Key, ids, beginning);
        List<(string Asked, string Body)> unnamed = await EverythingAsync(world, world.Token(TokenRightRules.All & ~TokenRights.Names).Key, ids, beginning);

        // Every event has a picture, so its headers are looked at too.
        Assert.All(ids, id => Assert.Contains(named, answer => answer.Asked == $"events/{id}/image" && answer.Body.StartsWith("200 ", StringComparison.Ordinal)));

        // The right tells them, so what is looked for below would be found.
        foreach (string asked in new[] { "events", $"events?after={beginning}", "the stream" })
        {
            Assert.Contains(named, answer => answer.Asked == asked && answer.Body.Contains(PersonName, StringComparison.Ordinal));
            Assert.Contains(named, answer => answer.Asked == asked && answer.Body.Contains(PlateText, StringComparison.Ordinal));
        }

        foreach ((string asked, string body) in named.Concat(unnamed))
        {
            Assert.All(never, value => Assert.False(body.Contains(value, StringComparison.OrdinalIgnoreCase), $"{asked} holds {value}: {body}"));
        }

        foreach ((string asked, string body) in unnamed)
        {
            Assert.All([PersonName, PlateText], value => Assert.False(body.Contains(value, StringComparison.OrdinalIgnoreCase), $"{asked} holds {value}: {body}"));
        }

        // Nor is any of it written down.
        Assert.DoesNotContain(PersonName, world.Host.Logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(PlateText, world.Host.Logs.Text, StringComparison.Ordinal);
    }
}
