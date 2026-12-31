using System.Collections.Concurrent;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Integration;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using static Bullseye.Tests.Unit.ControlHost.Integration.IntegrationWorld;
using static Bullseye.Tests.Unit.ControlHost.Integration.StreamTests;

namespace Bullseye.Tests.Unit.ControlHost.Integration;

/// <summary>What a stream costs the server while it reads what its program missed, above all when the program may see none of it.</summary>
public sealed class StreamCatchUpTests
{
    private const int Pages = 10;

    /// <summary>
    /// How a stream comes to its end: the line is gone, the server stops, the token is revoked, or its maker is disabled. Of the last nobody is
    /// told: the next look at the token finds it.
    /// </summary>
    private const string HangsUp = "hangs up", Stops = "stops", Revoked = "revoked", MakerDisabled = "maker disabled";

    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(HangsUp, null)]
    [InlineData(Stops, 1001)]
    [InlineData(Revoked, 4401)]
    [InlineData(MakerDisabled, 4401)]
    public async Task A_catch_up_that_sends_nothing_reads_no_further_page_once_its_program_its_token_or_the_server_is_gone(string how, int? code)
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        (long before, long last) = Miss(world, Two);
        AccountStore accounts = world.Host.Services.GetRequiredService<AccountStore>();
        string maker = world.Admin.Id;
        accounts.CreateUser(new NewUser("Bea", null, Role.Admin, Permissions.All, CameraScope.All, CameraScope.All, "a-long-enough-password"));
        using var over = new CancellationTokenSource();
        using CancellationTokenRegistration disabling = how == MakerDisabled ? over.Token.Register(() => accounts.UpdateUser(maker, new UserChange(Disabled: true))) : default;
        using var ready = new ManualResetEventSlim();
        var looks = new Looks(world.Host.Time, look =>
        {
            if (look == 3)
            {
                ready.Wait(Soon);
                over.Cancel();
            }
        });
        var socket = new BlockingSocket();
        await using Served served = Serve(world, socket, before, last, TokenRights.Read, cameras: [One], watchTime: looks,
            aborted: how == HangsUp ? over.Token : default, stopping: how == Stops ? over.Token : default);
        using CancellationTokenRegistration revoking = how == Revoked ? over.Token.Register(() => world.Tokens.Revoke(served.TokenId)) : default;
        ready.Set();

        await served.Serving.WaitAsync(Soon);

        Assert.Equal(3, looks.Count);
        Assert.Equal(code, socket.CloseCode);
        Assert.Equal("hello", (await socket.SentAsync()).Type());
    }

    [Fact]
    public async Task A_catch_up_that_sends_nothing_gives_its_thread_back_between_pages()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        (long before, long last) = Miss(world, Two);
        using var free = new ManualResetEventSlim();
        bool given = false;
        var looks = new Looks(world.Host.Time, look =>
        {
            if (look == 2)
            {
                given = free.Wait(TimeSpan.FromSeconds(10));
            }
        });
        var socket = new BlockingSocket();
        await using Served served = Serve(world, socket, before, last, TokenRights.Read, cameras: [One], watchTime: looks, threadFree: free.Set);

        await ToLiveAsync(socket);

        Assert.True(given, "The second page was read before the thread that read the first was given back.");
    }

    [Fact]
    public async Task Two_catch_ups_are_never_read_at_the_same_moment_and_the_one_that_waits_is_next()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        (long before, long last) = Miss(world, Two);
        using var go = new ManualResetEventSlim();
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new ConcurrentQueue<string>();
        var firstLooks = new Looks(world.Host.Time, look =>
        {
            order.Enqueue("first");
            if (look == 1)
            {
                reading.SetResult();
                go.Wait(Soon);
            }
        });
        var secondLooks = new Looks(world.Host.Time, _ => order.Enqueue("second"));
        BlockingSocket first = new(), second = new();
        await using Served one = Serve(world, first, before, last, TokenRights.Read, cameras: [One], watchTime: firstLooks);
        await reading.Task.WaitAsync(Soon);

        // The first is in the middle of a page.
        await using Served two = Serve(world, second, before, last, TokenRights.Read, cameras: [One], watchTime: secondLooks);
        await ClockRig.UntilAsync(() => Reads(world).WaitingToCatchUp == 1 || secondLooks.Count > 0);
        int meanwhile = secondLooks.Count;
        go.Set();
        Assert.Equal(0, meanwhile);

        Assert.Equal(["hello", "live"], (await ToLiveAsync(first)).Select(message => message.Type()));
        Assert.Equal(["hello", "live"], (await ToLiveAsync(second)).Select(message => message.Type()));
        Assert.Equal(["first", "second"], order.Take(2));
        Assert.Equal((Pages, Pages), (firstLooks.Count, secondLooks.Count));
    }

    [Fact]
    public async Task A_catch_up_waits_for_its_turn_as_long_as_it_takes_and_is_not_refused()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        (long before, long last) = Miss(world, One);
        IDisposable turn = await Reads(world).EnterCatchUpAsync(CancellationToken.None);
        var socket = new BlockingSocket();
        await using Served served = Serve(world, socket, before, last, TokenRights.Read);
        await WaitsAsync(world, socket);

        world.Host.Time.Advance(ProgramReads.Patience * 2);
        Assert.Equal((1, false), (Reads(world).WaitingToCatchUp, served.Serving.IsCompleted));
        turn.Dispose();

        Assert.Equal((Pages * IntegrationStream.PageSize) + 1, (await ToLiveAsync(socket)).Count);
    }

    [Theory]
    [InlineData(HangsUp, null)]
    [InlineData(Stops, 1001)]
    [InlineData(Revoked, 4401)]
    public async Task A_catch_up_that_waits_leaves_the_line_when_its_program_its_token_or_the_server_is_gone(string how, int? code)
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        (long before, long last) = Miss(world, Two);
        using IDisposable turn = await Reads(world).EnterCatchUpAsync(CancellationToken.None);
        using var over = new CancellationTokenSource();
        var socket = new BlockingSocket();
        await using Served served = Serve(world, socket, before, last, TokenRights.Read, cameras: [One],
            aborted: how == HangsUp ? over.Token : default, stopping: how == Stops ? over.Token : default);
        using CancellationTokenRegistration revoking = how == Revoked ? over.Token.Register(() => world.Tokens.Revoke(served.TokenId)) : default;
        await WaitsAsync(world, socket);

        await over.CancelAsync();

        await served.Serving.WaitAsync(Soon);
        Assert.Equal(0, Reads(world).WaitingToCatchUp);
        Assert.Equal(code, socket.CloseCode);
    }

    [Fact]
    public async Task A_stream_whose_program_missed_nothing_is_live_without_a_turn()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        (_, long last) = Miss(world, One);
        using IDisposable turn = await Reads(world).EnterCatchUpAsync(CancellationToken.None);
        var socket = new BlockingSocket();
        await using Served served = Serve(world, socket, last, last, TokenRights.Read);

        Assert.Equal("hello", (await socket.SentAsync()).Type());
        await ClockRig.UntilAsync(() => Reads(world).WaitingToCatchUp == 1 || socket.Unread > 0);
        Assert.Equal(0, Reads(world).WaitingToCatchUp);
        Assert.Equal("live", (await socket.SentAsync()).Type());
    }

    [Fact]
    public async Task A_program_that_takes_its_missed_events_slowly_does_not_hold_up_another()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        (long before, long last) = Miss(world, One);
        var slow = new BlockingSocket(sends: 1);
        await using Served stuck = Serve(world, slow, before, last, TokenRights.Read);
        await slow.WaitingAsync();

        // The first event of its page waits to be taken, and the clock stands still, so it is not let go as too slow.
        var socket = new BlockingSocket();
        await using Served served = Serve(world, socket, before, last, TokenRights.Read);

        Assert.Equal((Pages * IntegrationStream.PageSize) + 2, (await ToLiveAsync(socket)).Count);
        Assert.False(stuck.Serving.IsCompleted);
    }

    [Fact]
    public async Task A_live_stream_and_a_list_do_not_wait_while_another_stream_catches_up()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        (long before, long last) = Miss(world, Two);
        var live = new BlockingSocket();
        await using Served now = Serve(world, live, last, last, TokenRights.Read);
        await ToLiveAsync(live);
        using var go = new ManualResetEventSlim();
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var looks = new Looks(world.Host.Time, look =>
        {
            if (look == 1)
            {
                reading.SetResult();
                go.Wait(Soon);
            }
        });
        var behind = new BlockingSocket();
        await using Served catchesUp = Serve(world, behind, before, last, TokenRights.Read, cameras: [One], watchTime: looks);
        await reading.Task.WaitAsync(Soon);

        BoxEvent car = world.Tell(world.Event(-5));
        Assert.Equal(car.Id, (await live.SentAsync()).EventId());
        Assert.NotEmpty(Ids(await OkAsync(world.Program(TokenRights.Read), "events").WaitAsync(Soon)));
        Assert.Equal(1, looks.Count);

        go.Set();
        await ToLiveAsync(behind);
    }

    private static ProgramReads Reads(IntegrationWorld world) => world.Host.Services.GetRequiredService<ProgramReads>();

    /// <summary>Waits until the stream has said hello and stands in the line; a stream that sends anything more did not wait.</summary>
    private static async Task WaitsAsync(IntegrationWorld world, BlockingSocket socket)
    {
        Assert.Equal("hello", (await socket.SentAsync()).Type());
        await ClockRig.UntilAsync(() => Reads(world).WaitingToCatchUp == 1 || socket.Unread > 0);
        Assert.Equal(0, socket.Unread);
    }

    /// <summary>Writes <see cref="Pages"/> pages of events of a camera; the journal's last number before them and after.</summary>
    private static (long Before, long Last) Miss(IntegrationWorld world, string camera)
    {
        long before = world.Events.Changes().Last;
        BoxEvent[] events = [.. Enumerable.Range(0, Pages * IntegrationStream.PageSize).Select(n => world.Event(n, camera))];
        world.Host.Services.GetRequiredService<LogDatabase>().Write((connection, transaction) => events.Sum(e => world.Events.InsertIn(connection, transaction, e)));
        return (before, world.Events.Changes().Last);
    }

    private static async Task<List<JsonElement>> ToLiveAsync(BlockingSocket socket)
    {
        List<JsonElement> sent = [];
        do
        {
            sent.Add(await socket.SentAsync());
        }
        while (sent[^1].Type() != "live");

        return sent;
    }

    /// <summary>
    /// The clock of one stream's watch. The watch asks it for the date each time it looks at the token, which it does once for each page just
    /// before the page is read: so a test counts the pages, and does something at one of them, without a message being sent.
    /// </summary>
    private sealed class Looks(TimeProvider time, Action<int> onLook) : TimeProvider
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public override long TimestampFrequency => time.TimestampFrequency;

        public override DateTimeOffset GetUtcNow()
        {
            onLook(Interlocked.Increment(ref _count));
            return time.GetUtcNow();
        }

        public override long GetTimestamp() => time.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => time.CreateTimer(callback, state, dueTime, period);
    }
}
