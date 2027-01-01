using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules.Added;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Modules.Added;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Bullseye.Tests.Unit.ControlHost.Integration;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using static Bullseye.Tests.Unit.ControlHost.Modules.ModuleWorld;

namespace Bullseye.Tests.Unit.ControlHost.Modules;

/// <summary>What an added module sends of itself, and what it is told of where it stands.</summary>
public sealed class ModuleAddressesTests
{
    private const int Most = 64 * 1024;

    [Fact]
    public async Task A_manifest_is_answered_with_where_the_module_stands()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = world.Added();
        Assert.Equal(("waiting", "not_allowed_yet"), Standing(await StateAsync(program)));

        (HttpStatusCode status, JsonElement answer) = await SendAsync(program, Text("\"read\", \"send_events\""));

        Assert.Equal((HttpStatusCode.OK, ("asking", "not_allowed_yet")), (status, Standing(answer)));
        Assert.Equal((0, 2, 0), (Strings(answer, "rights").Length, Strings(answer, "askedRights").Length, answer.GetProperty("problems").GetArrayLength()));
        Assert.Equal(answer.GetRawText(), (await StateAsync(program)).GetRawText());

        world.Allow(number);
        JsonElement allowed = await StateAsync(program);
        Assert.Equal(("not_connected", null), Standing(allowed));
        Assert.Equal(["read", "send_events"], Strings(allowed, "rights"));
        Assert.Empty(Strings(allowed, "askedRights"));
        Assert.Equal(0, allowed.GetProperty("openEvents").GetArrayLength());
    }

    [Fact]
    public async Task A_manifest_with_a_mistake_answers_the_fields_and_the_screen_sees_the_same()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = world.Added();
        string source = ModuleSource.Of(number);

        (HttpStatusCode status, JsonElement problem) = await SendAsync(program, Text(kind: "Door Open", version: "one"));

        Assert.Equal((HttpStatusCode.BadRequest, Problems.Validation), (status, problem.GetProperty("type").GetString()));
        string[] paths = Paths(problem, "errors");
        Assert.Equal(["events[0].kind", "version"], paths.Order(StringComparer.Ordinal));
        Assert.Equal(paths, world.Modules.Look(source)!.Mistakes.Select(mistake => mistake.Path));
        JsonElement state = await StateAsync(program);
        Assert.Equal("broken", Standing(state).Status);
        Assert.Equal(Mistakes(problem, "errors"), Mistakes(state, "problems"));
        Assert.All(state.GetProperty("problems").EnumerateArray(), mistake => Assert.Equal(["path", "message"], mistake.EnumerateObject().Select(field => field.Name)));
        Assert.Null(world.Find(number).Asked);

        // What cannot be read at all is a mistake too, in the whole text.
        Assert.Equal(["$"], Paths((await SendAsync(program, "{ \"schema\": 1")).Body, "errors"));

        // The next good one takes them away.
        await SendAsync(program, Text());
        Assert.Empty(world.Modules.Look(source)!.Mistakes);
        Assert.Equal("asking", Standing(await StateAsync(program)).Status);

        static (string?, string?)[] Mistakes(JsonElement holder, string property) =>
            [.. holder.GetProperty(property).EnumerateArray().Select(each => (each.GetProperty("path").GetString(), each.GetProperty("message").GetString()))];
    }

    [Fact]
    public async Task A_module_at_work_goes_on_as_it_was_when_its_next_manifest_has_a_mistake()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = await world.AllowedAsync();

        await SendAsync(program, Text(version: "one"));

        JsonElement state = await StateAsync(program);
        Assert.Equal(("broken", null), Standing(state));
        Assert.Equal(["send_events"], Strings(state, "rights"));
        Assert.True(world.Modules.IsOn(ModuleSource.Of(number)));
    }

    [Fact]
    public async Task A_manifest_over_64_KB_is_refused_before_it_is_read_whole()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = world.Added();
        const int Size = 4 * 1024 * 1024;

        // With its length said, and without, as a program that writes as it goes sends it.
        var declared = new CountedBlanks(Size);
        using var known = new StreamContent(declared);
        known.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        known.Headers.ContentLength = Size;
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await SendAsync(program, known)).Status);
        var chunked = new CountedBlanks(Size);
        using var unknown = new StreamContent(chunked);
        unknown.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await SendAsync(program, unknown)).Status);
        Assert.InRange(chunked.Taken, 1, Size / 4);
        Assert.InRange(declared.Taken, 0, Size / 4);

        // One byte more than the most is too much, and the most is not.
        byte[] text = Encoding.UTF8.GetBytes(Text().PadRight(Most + 1));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await SendAsync(program, Json(text))).Status);
        Assert.Null(world.Find(number).Asked);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(program, Json(text[..Most]))).Status);
    }

    [Fact]
    public async Task A_body_that_is_not_JSON_by_its_type_is_refused_with_415()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await SendAsync(world.Added().Program, new StringContent(Text()))).Status);
    }

    [Fact]
    public async Task Another_modules_manifest_is_refused_and_says_what_to_do()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = await world.AllowedAsync();

        (HttpStatusCode status, JsonElement problem) = await SendAsync(program, Text(id: "window_contact"));

        Assert.Equal((HttpStatusCode.Conflict, Problems.Validation), (status, problem.GetProperty("type").GetString()));
        Assert.Contains("Add it as another module", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal(["id"], Paths(problem, "errors"));
        Assert.Equal("door_contact", world.Find(number).Manifest!.Id);

        // Whoever looks at the screen learns why nothing came of it.
        Assert.Equal(["id"], Paths(await StateAsync(program), "problems"));
    }

    [Fact]
    public async Task The_same_manifest_over_and_over_writes_nothing_and_wakes_nobody()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = await world.AllowedAsync();
        int stored = 0, listed = 0;
        world.Store.Changed += () => stored++;
        world.Modules.Changed += _ => listed++;
        AddedModule before = world.Find(number);

        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(program, Text())).Status);
        }

        Assert.Equal((0, 0), (stored, listed));
        Assert.Same(before, world.Find(number));

        // Nor does the same mistake: it is told once, and once when it is gone.
        for (int i = 0; i < 5; i++)
        {
            await SendAsync(program, Text(version: "one"));
        }

        Assert.Equal((0, 1), (stored, listed));
        await SendAsync(program, Text());
        await SendAsync(program, Text());
        Assert.Equal((0, 2), (stored, listed));
    }

    [Theory]
    [InlineData("before Allow", "asking", "not_allowed_yet")]
    [InlineData("off", "off", "module_off")]
    [InlineData("developer mode off", "developer_mode_off", "developer_mode_off")]
    public async Task State_is_answered_before_Allow_when_off_and_with_developer_mode_off(string what, string status, string reason)
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = world.Added();
        await SendAsync(program, Text());
        if (what != "before Allow")
        {
            world.Allow(number);
            world.Modules.SetOn(number, what != "off");
            world.Store.SetDeveloperMode(what != "developer mode off");
        }

        Assert.Equal((status, reason), Standing(await StateAsync(program)));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(program, Text(version: "0.2.0"))).Status);
    }

    [Fact]
    public async Task What_a_person_gave_refused_and_has_still_to_answer_is_told_apart()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = await world.AllowedAsync();

        (_, JsonElement asking) = await SendAsync(program, Text("\"send_events\", \"read\""));
        Assert.Equal(("asking_more", null), Standing(asking));
        Assert.Equal(("send_events", "read", ""), Rights(asking));

        world.Modules.NotNow(number, world.Find(number).Revision);
        JsonElement refused = await StateAsync(program);
        Assert.Equal(("not_connected", null), Standing(refused));
        Assert.Equal(("send_events", "", "read"), Rights(refused));

        static (string, string, string) Rights(JsonElement state) =>
            (string.Join(',', Strings(state, "rights")), string.Join(',', Strings(state, "askedRights")), string.Join(',', Strings(state, "refusedRights")));
    }

    [Fact]
    public async Task Cameras_are_told_only_after_Allow_and_by_number_and_name_alone()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = world.Added();
        await SendAsync(program, Text("\"send_events\", \"read\", \"images\", \"names\""));
        world.Modules.SetCameras(number, [IntegrationWorld.One]);
        Assert.Equal(0, (await StateAsync(program)).GetProperty("cameras").GetArrayLength());

        world.Allow(number, [IntegrationWorld.One]);
        JsonElement state = await StateAsync(program);

        JsonElement camera = Assert.Single(state.GetProperty("cameras").EnumerateArray());
        Assert.Equal(["id", "name"], camera.EnumerateObject().Select(field => field.Name));
        Assert.Equal((IntegrationWorld.One, "Camera 1"), (camera.GetProperty("id").GetString(), camera.GetProperty("name").GetString()));
        foreach (string secret in new[] { IntegrationWorld.Address, IntegrationWorld.Login, IntegrationWorld.MadeUpPassword, IntegrationWorld.Serial, IntegrationWorld.Two, "Camera 2" })
        {
            Assert.DoesNotContain(secret, state.GetRawText(), StringComparison.Ordinal);
        }

        world.Modules.SetCameras(number, null);
        Assert.Equal(2, (await StateAsync(program)).GetProperty("cameras").GetArrayLength());
    }

    [Fact]
    public async Task Cameras_are_told_without_the_right_to_read()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (_, HttpClient program) = await world.AllowedAsync(Text(), IntegrationWorld.Two);

        JsonElement state = await StateAsync(program);

        Assert.Equal(["send_events"], Strings(state, "rights"));
        Assert.Equal("Camera 2", Assert.Single(state.GetProperty("cameras").EnumerateArray()).GetProperty("name").GetString());
    }

    [Fact]
    public async Task A_module_is_told_nothing_of_another_one_nor_of_people()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long first, _) = await world.AllowedAsync(Text(name: "Window contact", id: "window_contact"));
        (long second, HttpClient program) = await world.AllowedAsync();

        string state = (await StateAsync(program)).GetRawText();

        foreach (string other in new[] { "Window contact", "window_contact", $"{first}", $"{second}", world.World.Admin.Name, world.World.Admin.Id })
        {
            Assert.DoesNotContain(other, state, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_key_before_Allow_sends_and_reads_nothing_but_the_manifest_the_state_and_the_channel()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (_, HttpClient program) = world.Added();
        await SendAsync(program, Text("\"send_events\", \"read\", \"images\", \"names\", \"see_mode\", \"switch_mode\""));
        var answered = new List<string>();
        RouteEndpoint[] routes =
        [
            .. RouteRequests.ApiRoutes(world.World.Host).Where(route => RouteRequests.PathOf(route).StartsWith("api/integration/", StringComparison.Ordinal) && RouteRequests.MethodOf(route) != "CONNECT"),
        ];

        foreach (RouteEndpoint route in routes)
        {
            using HttpResponseMessage response = await program.SendAsync(RouteRequests.RequestFor(route, IntegrationWorld.One));
            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                (_, JsonElement problem) = await UsersApiTests.ReadAsync(response);
                Assert.Equal((RouteRequests.KeyOf(route), "not_allowed_yet"), (RouteRequests.KeyOf(route), problem.GetProperty("reason").GetString()));
            }
            else
            {
                answered.Add(RouteRequests.KeyOf(route));
            }
        }

        Assert.Equal([$"GET {Channel}", $"GET {State}", $"PUT {Manifest}"], answered.Order(StringComparer.Ordinal));
        Assert.True(routes.Length > answered.Count);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("wrong")]
    [InlineData("former")]
    [InlineData("removed")]
    [InlineData("maker disabled")]
    public async Task A_key_that_is_no_good_is_answered_as_at_v1(string what)
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        AccountStore accounts = world.World.Host.Services.GetRequiredService<AccountStore>();
        UserRecord bea = accounts.CreateUser(new NewUser("Bea", null, Role.Admin, Permissions.All, CameraScope.All, CameraScope.All, "a-long-enough-password"));
        (AddedModule module, string key) = world.Store.Add(bea);
        switch (what)
        {
            case "former":
                world.Store.NewKey(module.Number, bea);
                break;
            case "removed":
                world.Store.Change(module.Number, each => each with { Stage = ModuleStage.Removing });
                break;
            case "maker disabled":
                accounts.UpdateUser(bea.Id, new UserChange(Disabled: true));
                break;
        }

        HttpClient Client(int last) => what == "none" ? world.World.Host.NewBrowser(IPAddress.Parse($"192.0.2.{last}")) : WithKey(world.World.Host.NewBrowser(IPAddress.Parse($"192.0.2.{last}")), what == "wrong" ? TokenKey.New() : key);

        // From an address each, so that no guess is kept waiting for the one before.
        string v1 = await RawAsync(Client(31), HttpMethod.Get, IntegrationWorld.Root + "/me");
        string state = await RawAsync(Client(32), HttpMethod.Get, State);
        string manifest = await RawAsync(Client(33), HttpMethod.Put, Manifest);

        Assert.StartsWith("401 ", v1, StringComparison.Ordinal);
        Assert.Equal(state, manifest);
        if (what == "none")
        {
            // Nobody is known, so the answer can only say whose the address is.
            Assert.Contains("This address is for modules.", state, StringComparison.Ordinal);
            return;
        }

        Assert.Equal(v1, state);

        static HttpClient WithKey(HttpClient client, string key)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
            return client;
        }
    }

    [Fact]
    public async Task An_access_token_opens_none_of_these_addresses()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        HttpClient token = world.World.Program(TokenRightRules.All);

        Assert.StartsWith("401 ", await RawAsync(token, HttpMethod.Get, State), StringComparison.Ordinal);
        Assert.StartsWith("401 ", await RawAsync(token, HttpMethod.Put, Manifest), StringComparison.Ordinal);
        Assert.StartsWith("200 ", await RawAsync(token, HttpMethod.Get, IntegrationWorld.Root + "/me"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task These_addresses_and_v1_take_from_one_budget()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        world.World.Limit(requests: 10);
        (_, HttpClient program) = await world.AllowedAsync(Text("\"read\""));
        Assert.Equal(10, (await StateAsync(program)).GetProperty("limits").GetProperty("requestsPerMinute").GetInt32());
        for (int i = 2; i < 10; i++)
        {
            await IntegrationWorld.OkAsync(program, "me");
        }

        using HttpResponseMessage state = await program.GetAsync(State);
        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(state);

        Assert.Equal((HttpStatusCode.TooManyRequests, "over_limit"), (status, problem.GetProperty("reason").GetString()));
        Assert.NotNull(state.Headers.RetryAfter);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await SendAsync(program, Text())).Status);
        await StateAsync((await world.AllowedAsync()).Program);
    }

    [Fact]
    public async Task Too_many_changes_of_the_manifest_are_told_when_to_come_again()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = world.Added();
        for (int i = 0; i < 10; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(program, Text(version: $"0.1.{i}"))).Status);
        }

        using HttpResponseMessage response = await program.PutAsync(Manifest, Json(Encoding.UTF8.GetBytes(Text(version: "0.2.0"))));
        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(response);

        Assert.Equal((HttpStatusCode.TooManyRequests, "over_limit"), (status, problem.GetProperty("reason").GetString()));
        Assert.Equal(TimeSpan.FromMinutes(1), response.Headers.RetryAfter!.Delta);
        Assert.Contains("10", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal("0.1.9", world.Find(number).Asked!.Version);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(program, Text(version: "0.1.9"))).Status);
    }

    [Fact]
    public async Task Refused_bodies_of_a_module_are_one_line_a_minute_in_the_log()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        HttpClient program = world.Added().Program, other = world.Added().Program;

        for (int i = 0; i < 5; i++)
        {
            await SendAsync(program, new StringContent("{}"));
        }

        await SendAsync(other, new StringContent("{}"));
        Assert.Equal(["LeftOut=0", "LeftOut=0"], LeftOut());

        // One of another kind is told beside it, and the next of this one says how many were left out.
        await SendAsync(program, Json(new byte[Most + 1]));
        world.World.Host.Time.Advance(TimeSpan.FromMinutes(1));
        await SendAsync(program, new StringContent("{}"));
        Assert.Equal(["LeftOut=0", "LeftOut=0", "LeftOut=0", "LeftOut=4"], LeftOut());

        string[] LeftOut() => [.. world.World.Host.Logs.Lines.Where(line => line.Message.Contains("request body", StringComparison.Ordinal)).Select(line => line.Values.Single(value => value.StartsWith("LeftOut=", StringComparison.Ordinal)))];
    }

    /// <summary>As many blanks as it is told, which counts how many were taken.</summary>
    private sealed class CountedBlanks(long size) : Stream
    {
        public long Taken { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int taken = (int)Math.Min(count, size - Taken);
            buffer.AsSpan(offset, taken).Fill((byte)' ');
            Taken += taken;
            return taken;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
