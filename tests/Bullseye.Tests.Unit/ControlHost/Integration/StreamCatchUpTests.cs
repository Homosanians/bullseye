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

    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_catch_up_that_sends_nothing_reads_no_further_page_once_the_program_hangs_up_or_the_server_stops(bool stops)
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        (long before, long last) = Miss(world, Two);
        using var over = new CancellationTokenSource();
        var looks = new Looks(world.Host.Time, look =>
        {
            if (look == 3)
            {
                over.Cancel();
            }
        });
        var socket = new BlockingSocket();
        await using Served served = Serve(world, socket, before, last, TokenRights.Read, cameras: [One], watchTime: looks,
            aborted: stops ? default : over.Token, stopping: stops ? over.Token : default);

        await served.Serving.WaitAsync(Soon);

        Assert.Equal(3, looks.Count);
        Assert.Equal(stops ? 1001 : null, socket.CloseCode);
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
