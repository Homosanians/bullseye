using System.Net;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Integration;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.DependencyInjection;
using static Bullseye.Tests.Unit.ControlHost.Integration.IntegrationWorld;

namespace Bullseye.Tests.Unit.ControlHost.Integration;

/// <summary>How many reads of the event log programs have at once.</summary>
public sealed class ProgramReadsTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30);

    private static ProgramReads Reads(IntegrationWorld world) => world.Host.Services.GetRequiredService<ProgramReads>();

    /// <summary>Takes every turn there is, as reads that go on for long would.</summary>
    private static async Task<IDisposable[]> TakeAllAsync(IntegrationWorld world) =>
        [.. (await Task.WhenAll(Enumerable.Range(0, ProgramReads.AtOnce).Select(_ => Reads(world).EnterAsync(CancellationToken.None)))).Select(turn => Assert.IsAssignableFrom<IDisposable>(turn))];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_read_that_finds_every_turn_taken_waits_and_is_answered_when_one_is_over(bool changes)
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        string path = changes ? "events?after=" + Uri.EscapeDataString(world.CursorAt(0)) : "events";
        world.Put(world.Event(1));
        HttpClient program = world.Program(TokenRights.Read);
        IDisposable[] taken = await TakeAllAsync(world);

        Task<HttpResponseMessage> asked = program.GetAsync($"{Root}/{path}");
        await ClockRig.UntilAsync(() => Reads(world).Waiting == 1);
        Assert.False(asked.IsCompleted);

        taken[0].Dispose();
        (HttpStatusCode status, JsonElement page) = await UsersApiTests.ReadAsync(await asked.WaitAsync(Soon));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Single(Ids(page));

        // It has given its turn back: with the other still taken, the next one does not wait.
        Assert.Single(Ids(await OkAsync(program, path).WaitAsync(Soon)));
        taken[1].Dispose();
    }

    [Fact]
    public async Task A_read_whose_turn_does_not_come_in_time_is_429_and_says_when_to_ask_again()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        HttpClient program = world.Program(TokenRights.Read);
        IDisposable[] taken = await TakeAllAsync(world);
        int timers = world.Host.Time.ActiveTimers;
        Task<HttpResponseMessage> asked = program.GetAsync($"{Root}/events");
        await ClockRig.UntilAsync(() => Reads(world).Waiting == 1);

        world.Host.Time.Advance(ProgramReads.Patience - TimeSpan.FromMilliseconds(1));
        Assert.Equal(1, Reads(world).Waiting);
        world.Host.Time.Advance(TimeSpan.FromMilliseconds(1));

        using HttpResponseMessage refused = await asked.WaitAsync(Soon);
        Assert.Equal("5", refused.Headers.TryGetValues("Retry-After", out IEnumerable<string>? seconds) ? seconds.Single() : null);
        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(refused);
        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Equal(Problems.TooManyRequests, problem.GetProperty("type").GetString());
        Assert.True(world.Host.Time.ActiveTimers <= timers, "A wait that is over left its timer.");

        Array.ForEach(taken, turn => turn.Dispose());
        await OkAsync(program, "events").WaitAsync(Soon);
    }

    [Fact]
    public async Task A_program_that_hangs_up_leaves_the_line_and_takes_no_turn()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        HttpClient program = world.Program(TokenRights.Read);
        IDisposable[] taken = await TakeAllAsync(world);
        using var hangUp = new CancellationTokenSource();
        Task<HttpResponseMessage> asked = program.GetAsync($"{Root}/events", hangUp.Token);
        await ClockRig.UntilAsync(() => Reads(world).Waiting == 1);

        await hangUp.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);
        await ClockRig.UntilAsync(() => Reads(world).Waiting == 0);

        // Every turn is there again, so none went to the one that is gone.
        Array.ForEach(taken, turn => turn.Dispose());
        Array.ForEach(await TakeAllAsync(world).WaitAsync(Soon), turn => turn.Dispose());
    }

    [Fact]
    public async Task A_program_that_hangs_up_while_it_is_read_for_is_not_read_for_any_longer()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        for (int n = 1; n <= 450; n++)
        {
            world.Put(world.Event(n));
        }

        using var hangUp = new CancellationTokenSource();
        int looked = 0;
        Assert.ThrowsAny<OperationCanceledException>(() => IntegrationApi.ReadChanges(world.Events, 0, world.Events.Changes().Last, 100, _ =>
        {
            looked++;
            hangUp.Cancel();
            return null;
        }, hangUp.Token));

        Assert.InRange(looked, 1, 200);
    }

    [Fact]
    public async Task A_person_a_stream_and_every_other_request_do_not_stand_in_that_line()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        await world.Host.SignInAsync();
        string id = world.Put(world.Event(1)).Id;
        string key = world.Token(TokenRights.Read).Key;
        HttpClient program = world.Program(key);
        IDisposable[] taken = await TakeAllAsync(world);
        Task<HttpResponseMessage> waits = program.GetAsync($"{Root}/events");
        await ClockRig.UntilAsync(() => Reads(world).Waiting == 1);

        using HttpResponseMessage inTheApp = await world.Host.Client.GetAsync("api/v1/events").WaitAsync(Soon);
        Assert.Equal(HttpStatusCode.OK, inTheApp.StatusCode);
        await OkAsync(program, "events/" + id).WaitAsync(Soon);
        await OkAsync(program, "cameras").WaitAsync(Soon);

        using ProgramStream stream = await ProgramStream.OpenAsync(world, key, world.CursorAt(0));
        Assert.Contains(await stream.ToLiveAsync(), message => message.GetProperty("type").GetString() == "event");
        Assert.Equal(world.Tell(world.Event(2)).Id, (await stream.NextAsync("event")).EventId());

        // What is refused in words needs no turn for that.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await GetAsync(program, "events?limit=0").WaitAsync(Soon)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(program, "events?camera=cam-9").WaitAsync(Soon)).Status);
        Assert.False(waits.IsCompleted);

        Array.ForEach(taken, turn => turn.Dispose());
        Assert.Equal(HttpStatusCode.OK, (await waits.WaitAsync(Soon)).StatusCode);
    }
}
