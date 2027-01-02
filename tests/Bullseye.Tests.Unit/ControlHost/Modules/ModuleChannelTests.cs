using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Reflection;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules.Added;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Integration;
using Bullseye.Control.Host.Modules.Added;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Bullseye.Tests.Unit.ControlHost.Integration;
using Bullseye.Tests.Unit.Media;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using static Bullseye.Tests.Unit.ControlHost.Modules.ModuleWorld;

namespace Bullseye.Tests.Unit.ControlHost.Modules;

/// <summary>The one socket a module keeps open to hear where it stands.</summary>
public sealed class ModuleChannelTests
{
    private static Task<ProgramStream> OpenAsync(ModuleWorld world, HttpClient program) => ProgramStream.OpenAtAsync(world.World, KeyOf(program), Channel);

    private static ModulePresence PresenceOf(ModuleWorld world) => world.World.Host.Services.GetRequiredService<ModulePresence>();

    private static async Task<JsonElement> StateOfAsync(Task<JsonElement> message)
    {
        JsonElement told = await message;
        Assert.Equal("state", told.Type());
        return told.GetProperty("state");
    }

    private static Task<JsonElement> NextStateAsync(ProgramStream channel) => StateOfAsync(channel.NextAsync());

    [Fact]
    public async Task The_state_comes_first_and_then_each_change()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = world.Added();
        using ProgramStream channel = await OpenAsync(world, program);
        Assert.Equal(("waiting", "not_allowed_yet"), Standing(await NextStateAsync(channel)));

        await SendAsync(program, Text());
        Assert.Equal(("asking", "not_allowed_yet"), Standing(await NextStateAsync(channel)));

        world.Allow(number, [IntegrationWorld.One]);
        JsonElement allowed = await NextStateAsync(channel);
        Assert.Equal(("connected", null), Standing(allowed));
        Assert.Equal(["Camera 1"], Cameras(allowed));
        Assert.Equal((await StateAsync(program)).GetRawText(), allowed.GetRawText());

        world.Modules.SetCameras(number, null);
        Assert.Equal(["Camera 1", "Camera 2"], Cameras(await NextStateAsync(channel)));

        // How many cameras there are changes the state, and not the module.
        world.World.AddCamera("cam-3", "Dune");
        Assert.Equal(3, Cameras(await NextStateAsync(channel)).Length);

        await SendAsync(program, Text("\"send_events\", \"read\""));
        Assert.Equal(["read"], Strings(await NextStateAsync(channel), "askedRights"));
        world.Allow(number);
        Assert.Equal(["read", "send_events"], Strings(await NextStateAsync(channel), "rights"));

        await SendAsync(program, Text("\"send_events\", \"read\"", version: "one"));
        Assert.Equal(["version"], Paths(await NextStateAsync(channel), "problems"));
        await SendAsync(program, Text("\"send_events\", \"read\""));
        Assert.Equal(("connected", null), Standing(await NextStateAsync(channel)));

        // No one tells of a new name. It is found with the next sign of life.
        world.World.Host.Services.GetRequiredService<CameraStore>().Rename(IntegrationWorld.Two, "Pantry");
        world.World.Host.Time.Advance(ModuleChannel.AliveEvery);
        Assert.Equal(["Camera 1", "Dune", "Pantry"], Cameras(await NextStateAsync(channel)));

        static string[] Cameras(JsonElement state) => [.. state.GetProperty("cameras").EnumerateArray().Select(camera => camera.GetProperty("name").GetString()!).Order(StringComparer.Ordinal)];
    }

    [Fact]
    public async Task The_channel_stays_open_through_off_and_developer_mode_off()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = await world.AllowedAsync();
        using ProgramStream channel = await OpenAsync(world, program);
        Assert.Equal(("connected", null), Standing(await NextStateAsync(channel)));

        world.Modules.SetOn(number, false);
        Assert.Equal(("off", "module_off"), Standing(await NextStateAsync(channel)));
        world.Store.SetDeveloperMode(false);
        Assert.Equal(("developer_mode_off", "developer_mode_off"), Standing(await NextStateAsync(channel)));

        // It may be opened then too, and the program goes on by itself once it may.
        using ProgramStream again = await OpenAsync(world, program);
        Assert.Equal("developer_mode_off", Standing(await NextStateAsync(again)).Status);
        world.Store.SetDeveloperMode(true);
        Assert.Equal("off", Standing(await NextStateAsync(again)).Status);
        world.Modules.SetOn(number, true);
        Assert.Equal(("connected", null), Standing(await NextStateAsync(again)));
    }

    [Fact]
    public async Task A_second_channel_closes_the_first_with_replaced()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = await world.AllowedAsync();
        (long other, HttpClient another) = await world.AllowedAsync(Text(name: "Window contact", id: "window_contact"));
        using ProgramStream first = await OpenAsync(world, program), beside = await OpenAsync(world, another);
        await NextStateAsync(first);
        await NextStateAsync(beside);

        using ProgramStream second = await OpenAsync(world, program);
        await NextStateAsync(second);

        Assert.Equal((4409, "replaced"), await first.ClosedAsync());
        await first.CloseAsync();
        Assert.True(PresenceOf(world).IsConnected(number));
        Assert.Equal("connected", Standing(await StateAsync(program)).Status);

        // The newer one goes on, and so does the other module's.
        world.Modules.SetOn(number, false);
        Assert.Equal("off", Standing(await NextStateAsync(second)).Status);
        world.Modules.SetOn(other, false);
        Assert.Equal("off", Standing(await NextStateAsync(beside)).Status);
    }

    [Fact]
    public void Only_the_newest_channel_marks_its_module_as_gone()
    {
        var presence = new ModulePresence(TimeProvider.System);
        Assert.Equal((false, null), (presence.IsConnected(1), presence.LastSeen(1)));

        IDisposable first = presence.Enter(1, out ChannelId one, out CancellationToken firstReplaced);
        IDisposable second = presence.Enter(1, out ChannelId two, out CancellationToken secondReplaced);
        Assert.NotEqual(one, two);
        Assert.True(SpinWait.SpinUntil(() => firstReplaced.IsCancellationRequested, TimeSpan.FromSeconds(30)));
        Assert.False(secondReplaced.IsCancellationRequested);

        first.Dispose();
        Assert.Equal((true, false), (presence.IsConnected(1), presence.IsConnected(2)));
        second.Dispose();
        first.Dispose();
        Assert.False(presence.IsConnected(1));
        Assert.NotNull(presence.LastSeen(1));
    }

    [Fact]
    public async Task A_program_that_hangs_up_is_told_as_not_connected()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = await world.AllowedAsync();
        using ProgramStream channel = await OpenAsync(world, program);
        await NextStateAsync(channel);

        await channel.CloseAsync();

        Assert.True(await Until(() => !PresenceOf(world).IsConnected(number)));
        Assert.Equal(("not_connected", null), Standing(await StateAsync(program)));
    }

    [Theory]
    [InlineData("new key", "key_ended")]
    [InlineData("maker demoted", "key_ended")]
    [InlineData("maker disabled", "key_ended")]
    [InlineData("being removed", "removed")]
    public async Task A_new_key_or_an_ended_one_closes_it(string what, string reason)
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        AccountStore accounts = world.World.Host.Services.GetRequiredService<AccountStore>();
        UserRecord bea = accounts.CreateUser(new NewUser("Bea", null, Role.Admin, Permissions.All, CameraScope.All, CameraScope.All, "a-long-enough-password"));
        (AddedModule module, string key) = world.Store.Add(bea);
        using ProgramStream channel = await ProgramStream.OpenAtAsync(world.World, key, Channel);
        await NextStateAsync(channel);

        switch (what)
        {
            case "new key":
                world.Store.NewKey(module.Number, bea);
                break;
            case "maker demoted":
                accounts.UpdateUser(bea.Id, new UserChange(Role: Role.Viewer));
                break;
            case "maker disabled":
                // No one tells of that one: it is found at the next look.
                accounts.UpdateUser(bea.Id, new UserChange(Disabled: true));
                world.World.Host.Time.Advance(TokenWatch.Interval);
                break;
            case "being removed":
                world.Store.Change(module.Number, each => each with { Stage = ModuleStage.Removing });
                break;
        }

        Assert.Equal((4401, reason), await channel.ClosedAsync());
    }

    [Fact]
    public async Task A_key_that_ended_while_the_channel_was_opened_is_told_nothing_more()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = await world.AllowedAsync();
        world.Store.NewKey(number, world.World.Admin);
        var socket = new BlockingSocket();

        await using Served served = Serve(world, number, program, socket);

        Assert.Equal((4401, "key_ended"), await socket.ClosedAsync());
        Assert.Equal(0, socket.Unread);
    }

    [Fact]
    public async Task The_channel_does_not_use_up_the_modules_streams()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        world.World.Limit(streams: 1);
        (long number, HttpClient program) = await world.AllowedAsync(Text("\"read\""));
        using ProgramStream channel = await OpenAsync(world, program);
        await NextStateAsync(channel);

        using ProgramStream events = await ProgramStream.OpenAsync(world.World, KeyOf(program));
        await events.ToLiveAsync();

        // Nor do the events keep the channel out, and what ends them leaves it open.
        using ProgramStream again = await OpenAsync(world, program);
        await NextStateAsync(again);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await ProgramStream.RefusedAsync(world.World, KeyOf(program))).Status);
        world.Modules.SetOn(number, false);
        Assert.Equal((4403, "module_off"), await events.ClosedAsync());
        Assert.Equal("off", Standing(await NextStateAsync(again)).Status);
    }

    [Fact]
    public async Task Opening_it_over_and_over_takes_from_the_budget_and_is_refused_as_at_v1()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        world.World.Limit(requests: 10);
        (long number, HttpClient program) = await world.AllowedAsync(Text("\"read\""));
        using ProgramStream first = await OpenAsync(world, program);
        ProgramStream last = first;
        for (int i = 2; i < 10; i++)
        {
            ProgramStream next = await OpenAsync(world, program);
            last.Dispose();
            last = next;
        }

        using ProgramStream open = last;
        await NextStateAsync(open);
        (HttpStatusCode status, string? wait, string problem) = await ProgramStream.RefusedAtAsync(world.World.Host.Server, KeyOf(program), Channel);
        (HttpStatusCode atV1, string? waitAtV1, string problemAtV1) = await ProgramStream.RefusedAsync(world.World, KeyOf(program));

        Assert.Equal((HttpStatusCode.TooManyRequests, atV1), (status, atV1));
        Assert.Equal((waitAtV1, Facts(problemAtV1)), (wait, Facts(problem)));
        Assert.Equal("over_limit", Facts(problem).Reason);
        Assert.NotNull(wait);

        // The one that is open stays: who is refused takes no one's place.
        world.Modules.SetOn(number, false);
        Assert.Equal("off", Standing(await NextStateAsync(open)).Status);

        static (string? Type, string? Reason, string? Detail) Facts(string problem)
        {
            using JsonDocument read = JsonDocument.Parse(problem);
            return (read.RootElement.GetProperty("type").GetString(), read.RootElement.GetProperty("reason").GetString(), read.RootElement.GetProperty("detail").GetString());
        }
    }

    [Fact]
    public async Task A_plain_request_for_it_is_told_that_it_is_a_socket()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();

        Assert.StartsWith("400 ", await RawAsync(world.Added().Program, HttpMethod.Get, Channel), StringComparison.Ordinal);
    }

    [Fact]
    public async Task It_says_it_is_alive_every_30_seconds()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = await world.AllowedAsync();
        var socket = new BlockingSocket();
        await using Served served = Serve(world, number, program, socket);
        await StateOfAsync(socket.SentAsync());

        // A state in between does not put it off.
        served.Clock.Advance(TimeSpan.FromSeconds(20));
        world.Modules.SetOn(number, false);
        await StateOfAsync(socket.SentAsync());
        for (int i = 0; i < 3; i++)
        {
            served.Clock.Advance(TimeSpan.FromSeconds(i == 0 ? 10 : 30) - TimeSpan.FromMilliseconds(1));
            Assert.Equal(0, socket.Unread);
            served.Clock.Advance(TimeSpan.FromMilliseconds(1));
            Assert.Equal("{\"type\":\"alive\"}", (await socket.SentAsync()).GetRawText());
        }
    }

    [Fact]
    public async Task A_client_that_does_not_read_does_not_hold_the_server()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = await world.AllowedAsync(Text(), IntegrationWorld.One);

        // Not even the first one is taken yet.
        var socket = new BlockingSocket(sends: 0);
        await using Served served = Serve(world, number, program, socket);
        await socket.WaitingAsync();

        world.Modules.SetOn(number, false);
        world.Modules.SetCameras(number, null);
        world.Modules.SetCameras(number, [IntegrationWorld.Two]);
        socket.Allow(10);

        // What changed since the first was written comes as the one newest state.
        Assert.Equal(("connected", "Camera 1"), Told(await StateOfAsync(socket.SentAsync())));
        Assert.Equal(("off", "Camera 2"), Told(await StateOfAsync(socket.SentAsync())));
        world.Modules.SetOn(number, true);
        Assert.Equal(("connected", "Camera 2"), Told(await StateOfAsync(socket.SentAsync())));
        Assert.Equal(0, socket.Unread);

        static (string, string?) Told(JsonElement state) => (Standing(state).Status, state.GetProperty("cameras").EnumerateArray().Single().GetProperty("name").GetString());
    }

    [Fact]
    public async Task Two_equal_states_are_not_sent_twice()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = await world.AllowedAsync();
        var socket = new BlockingSocket(sends: 0);
        await using Served served = Serve(world, number, program, socket);
        await socket.WaitingAsync();

        // Off and on again while the first waits; a new version alone is nothing the program is told.
        world.Modules.SetOn(number, false);
        world.Modules.SetOn(number, true);
        socket.Allow(10);
        Assert.Equal("connected", Standing(await StateOfAsync(socket.SentAsync())).Status);
        await SendAsync(program, Text(version: "0.2.0"));
        world.Modules.SetOn(number, false);

        Assert.Equal("off", Standing(await StateOfAsync(socket.SentAsync())).Status);
        Assert.Equal(0, socket.Unread);
    }

    [Fact]
    public async Task A_client_that_reads_nothing_for_10_seconds_is_closed_as_too_slow()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = await world.AllowedAsync();
        var socket = new BlockingSocket(sends: 0);
        await using Served served = Serve(world, number, program, socket);
        await socket.WaitingAsync();

        // The time it has to take the message, beside the one for the next sign of life.
        await served.Clock.UntilAsync(time => time.ActiveTimers == 2);

        served.Clock.Advance(ProgramLine.SendWithin);
        socket.Allow(1);

        Assert.Equal((4002, "too slow"), await socket.ClosedAsync());
    }

    [Fact]
    public async Task A_server_that_stops_says_so()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = await world.AllowedAsync();
        using var stopping = new CancellationTokenSource();
        var socket = new BlockingSocket();
        await using Served served = Serve(world, number, program, socket, stopping.Token);
        await StateOfAsync(socket.SentAsync());

        await stopping.CancelAsync();

        Assert.Equal((1001, "going away"), await socket.ClosedAsync());
    }

    [Fact]
    public async Task An_open_channel_keeps_when_the_module_was_last_seen_without_writing_it_each_time()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = await world.AllowedAsync();
        DateTimeOffset before = Stored()!.Value;
        int told = 0;
        world.Store.Changed += () => told++;
        var socket = new BlockingSocket();
        await using Served served = Serve(world, number, program, socket);
        await StateOfAsync(socket.SentAsync());

        for (int i = 0; i < 5; i++)
        {
            world.World.Host.Time.Advance(ModuleChannel.AliveEvery);
            served.Clock.Advance(ModuleChannel.AliveEvery);
            await socket.SentAsync();
        }

        DateTimeOffset now = world.World.Host.Time.GetUtcNow();
        Assert.Equal((now, before), (PresenceOf(world).LastSeen(number), Stored()));

        // Once it is over it is kept, for after a restart.
        await served.DisposeAsync();
        Assert.Equal(now, Stored());
        Assert.Equal(0, told);

        DateTimeOffset? Stored() => world.Store.List().Single(module => module.Number == number).LastSeen;
    }

    [Fact]
    public async Task Two_channels_opened_at_once_leave_one_of_them()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = await world.AllowedAsync();

        ProgramStream[] both = await Task.WhenAll(OpenAsync(world, program), OpenAsync(world, program));
        using ProgramStream one = both[0], two = both[1];
        Task<(int, string?)>[] closing = [one.ClosedAsync(), two.ClosedAsync()];
        Task<(int, string?)> first = await Task.WhenAny(closing).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal((4409, "replaced"), await first);
        await both[Array.IndexOf(closing, first)].CloseAsync();

        // The other one stays, and ends only with the module.
        Assert.True(PresenceOf(world).IsConnected(number));
        Task<(int, string?)> last = closing.Single(each => each != first);
        Assert.False(last.IsCompleted);
        world.Store.Change(number, each => each with { Stage = ModuleStage.Removing });
        Assert.Equal((4401, "removed"), await last);
    }

    [Fact]
    public async Task Of_many_that_enter_at_once_one_is_the_newest()
    {
        var presence = new ModulePresence(TimeProvider.System);
        const int Many = 16;
        using var together = new Barrier(Many);
        (IDisposable Place, ChannelId Channel, CancellationToken Replaced)[] entered = await Task.WhenAll(Enumerable.Range(0, Many).Select(_ => Task.Factory.StartNew(
            () =>
            {
                together.SignalAndWait(TimeSpan.FromSeconds(30));
                IDisposable place = presence.Enter(1, out ChannelId channel, out CancellationToken replaced);
                return (place, channel, replaced);
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default)));

        Assert.True(await Until(() => entered.Count(each => each.Replaced.IsCancellationRequested) == Many - 1));
        (IDisposable newest, ChannelId id, _) = entered.Single(each => !each.Replaced.IsCancellationRequested);
        Assert.Equal(entered.Max(each => each.Channel.Value), id.Value);
        foreach ((IDisposable place, _, _) in entered.Where(each => each.Place != newest))
        {
            place.Dispose();
        }

        Assert.True(presence.IsConnected(1));
        newest.Dispose();
        Assert.False(presence.IsConnected(1));
    }

    [Fact]
    public async Task A_key_that_ended_is_told_as_that_though_a_newer_channel_took_the_place()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = await world.AllowedAsync();
        var socket = new BlockingSocket(sends: 0);
        await using Served served = Serve(world, number, program, socket);
        await socket.WaitingAsync();

        // It stands in a message, so it does not look, and the program with the new key is there first.
        world.Store.NewKey(number, world.World.Admin);
        using IDisposable newer = PresenceOf(world).Enter(number, out _, out _);
        await served.ClosesAsync();
        socket.Allow(1);

        Assert.Equal((4401, "key_ended"), await socket.ClosedAsync());
    }

    [Fact]
    public async Task A_key_that_cannot_be_asked_after_leaves_the_answer_as_it_is()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = await world.AllowedAsync();
        var socket = new BlockingSocket(sends: 0);
        await using Served served = Serve(world, number, program, socket);
        await socket.WaitingAsync();
        ControlDatabase database = world.World.Host.Services.GetRequiredService<ControlDatabase>();

        Run("ALTER TABLE added_modules RENAME TO away;");
        try
        {
            using IDisposable newer = PresenceOf(world).Enter(number, out _, out _);
            await served.ClosesAsync();
            socket.Allow(1);

            Assert.Equal((4409, "replaced"), await socket.ClosedAsync());
        }
        finally
        {
            Run("ALTER TABLE away RENAME TO added_modules;");
        }

        void Run(string sql) => database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            return command.ExecuteNonQuery();
        });
    }

    [Theory]
    [InlineData("hung up")]
    [InlineData("replaced")]
    [InlineData("key ended")]
    public async Task Nothing_listens_any_more_once_a_channel_is_over(string how)
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        (long number, HttpClient program) = await world.AllowedAsync();
        (int, int) before = Listeners();
        var socket = new BlockingSocket();
        await using Served served = Serve(world, number, program, socket);
        await StateOfAsync(socket.SentAsync());
        Assert.Equal((before.Item1 + 1, before.Item2 + 1), Listeners());

        switch (how)
        {
            case "replaced":
                using (PresenceOf(world).Enter(number, out _, out _))
                {
                    await socket.ClosedAsync();
                }

                break;
            case "key ended":
                world.Store.NewKey(number, world.World.Admin);
                await socket.ClosedAsync();
                break;
        }

        await served.DisposeAsync();
        Assert.Equal((before, 0), (Listeners(), served.Clock.ActiveTimers));

        (int, int) Listeners() => (Count(world.Modules), Count(world.Store));

        // An event tells no one who listens to it, so its own field is read.
        static int Count(object of) =>
            ((Delegate?)of.GetType().GetField("Changed", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(of))?.GetInvocationList().Length ?? 0;
    }

    [Fact]
    public async Task Openings_are_one_line_a_minute_in_the_log()
    {
        await using ModuleWorld world = await ModuleWorld.StartAsync();
        HttpClient program = world.Added().Program;
        for (int i = 0; i < 4; i++)
        {
            using ProgramStream channel = await OpenAsync(world, program);
            await NextStateAsync(channel);
        }

        world.World.Host.Time.Advance(TimeSpan.FromMinutes(1));
        using ProgramStream last = await OpenAsync(world, program);
        await NextStateAsync(last);

        Assert.Equal(
            ["LeftOut=0", "LeftOut=3"],
            world.World.Host.Logs.Lines.Where(line => line.Message.Contains("opened its channel", StringComparison.Ordinal)).Select(line => line.Values.Single(value => value.StartsWith("LeftOut=", StringComparison.Ordinal))));
    }

    private static async Task<bool> Until(Func<bool> condition)
    {
        for (long begun = Environment.TickCount64; !condition(); await Task.Yield())
        {
            if (Environment.TickCount64 - begun > 30_000)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Serves a socket of the test's as the address does, on a clock of its own: the host's other services have timers on theirs.</summary>
    private static Served Serve(ModuleWorld world, long number, HttpClient program, WebSocket socket, CancellationToken stopping = default)
    {
        IServiceProvider services = world.World.Host.Services;
        var clock = new ManualTimeProvider(world.World.Host.Time.GetUtcNow());
        var watch = new ModuleWatch(world.Store, services.GetRequiredService<AccountStore>(), number, KeyOf(program), world.World.Host.Time);
        ModuleChannel channel = ActivatorUtilities.CreateInstance<ModuleChannel>(services, clock);
        var gone = new CancellationTokenSource();
        return new Served(Task.Run(() => channel.ServeAsync(socket, watch, gone.Token, stopping), CancellationToken.None), watch, gone, clock);
    }

    private sealed class Served(Task serving, ModuleWatch watch, CancellationTokenSource gone, ManualTimeProvider clock) : IAsyncDisposable
    {
        private bool _disposed;

        public ManualTimeProvider Clock { get; } = clock;

        /// <summary>Waits until the channel has ended and gives its last message the moment it has to be taken.</summary>
        public async Task ClosesAsync()
        {
            while (await Clock.NextDelayAsync() != TimeSpan.FromSeconds(2))
            {
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            await gone.CancelAsync();
            await serving.WaitAsync(TimeSpan.FromSeconds(30));
            watch.Dispose();
            gone.Dispose();
        }
    }
}

/// <summary>The channel over a real connection: only there does the server's socket ask whether the line still stands.</summary>
public sealed class ModuleChannelLineTests : IAsyncLifetime, IDisposable
{
    private const int Faster = 15;

    private readonly RealServer _server = new();

    public Task InitializeAsync() => _server.StartAsync(services =>
        services.AddKeyedSingleton(ModuleChannel.PingKey, new StreamPing(ModuleChannel.Ping.Interval / Faster, ModuleChannel.Ping.Timeout / Faster)));

    public async Task DisposeAsync() => await _server.DisposeAsync();

    public void Dispose() => _server.Dispose();

    [Fact]
    public async Task A_client_that_is_gone_without_a_goodbye_is_noticed()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), ModuleChannel.Ping.Timeout);
        IServiceProvider services = _server.App.Services;
        ModulePresence presence = services.GetRequiredService<ModulePresence>();
        AddedModuleStore store = services.GetRequiredService<AddedModuleStore>();
        UserRecord admin = services.GetRequiredService<AccountStore>().ListUsers()[0];
        (AddedModule here, string key) = store.Add(admin);
        (AddedModule gone, string silentKey) = store.Add(admin);
        using ClientWebSocket reads = await _server.OpenAsync(key, Channel), silent = await _server.OpenAsync(silentKey, Channel);
        byte[] buffer = new byte[16 * 1024];
        await reads.ReceiveAsync(buffer, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        await silent.ReceiveAsync(buffer, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal((true, true), (presence.IsConnected(here.Number), presence.IsConnected(gone.Number)));

        // A program answers a ping only while it reads, so one that stopped is to the server as one whose line was cut.
        Task<WebSocketReceiveResult> reading = reads.ReceiveAsync(buffer, CancellationToken.None);
        for (long begun = Environment.TickCount64; presence.IsConnected(gone.Number); await Task.Delay(50))
        {
            Assert.True(Environment.TickCount64 - begun < 60_000, "The silent program is still taken for connected.");
        }

        Assert.True(presence.IsConnected(here.Number));
        Assert.False(reading.IsCompleted);
    }
}

/// <summary>A real server on the real clock that stops while a channel is open.</summary>
public sealed class ModuleChannelStopTests : IAsyncLifetime, IDisposable
{
    private readonly RealServer _server = new();

    public Task InitializeAsync() => _server.StartAsync(services => services.AddSingleton(TimeProvider.System));

    public async Task DisposeAsync() => await _server.DisposeAsync();

    public void Dispose() => _server.Dispose();

    [Fact]
    public async Task A_program_that_never_answers_does_not_hold_up_the_servers_stop()
    {
        IServiceProvider services = _server.App.Services;
        (AddedModule module, string key) = services.GetRequiredService<AddedModuleStore>().Add(services.GetRequiredService<AccountStore>().ListUsers()[0]);
        using ClientWebSocket silent = await _server.OpenAsync(key, Channel);
        await silent.ReceiveAsync(new byte[16 * 1024], CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(services.GetRequiredService<ModulePresence>().IsConnected(module.Number));

        long begun = Stopwatch.GetTimestamp();
        await _server.App.StopAsync().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.InRange(Stopwatch.GetElapsedTime(begun), TimeSpan.Zero, ControlApp.ShutdownTimeout);

        // Ended by the channel itself, and not by the server that gave up on it.
        Assert.Contains(_server.Logs.Lines, line => line.Values.Contains("Code=1001") && line.Values.Contains("Source=" + module.Source));
    }
}
