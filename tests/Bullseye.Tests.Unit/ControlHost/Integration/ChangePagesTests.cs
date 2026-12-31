using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Integration;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Microsoft.Extensions.DependencyInjection;
using static Bullseye.Tests.Unit.ControlHost.Integration.IntegrationWorld;

namespace Bullseye.Tests.Unit.ControlHost.Integration;

/// <summary>How a program reads on through what changed, page by page, and what the pages say of the cameras it may not see.</summary>
public sealed class ChangePagesTests
{
    /// <summary>More than the server reads of the store at once.</summary>
    private const int Run = 450;

    private static bool More(JsonElement page) => page.GetProperty("more").GetBoolean();

    /// <summary>Many events in one write: one of each camera named, in that order.</summary>
    private static BoxEvent[] PutAll(IntegrationWorld world, params IEnumerable<string> cameras)
    {
        BoxEvent[] events = [.. cameras.Select((camera, n) => world.Event(n, camera))];
        world.Host.Services.GetRequiredService<LogDatabase>().Write((connection, transaction) => events.Sum(e => world.Events.InsertIn(connection, transaction, e)));
        return events;
    }

    private static IEnumerable<string> Many(string camera, int count) => Enumerable.Repeat(camera, count);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(100)]
    public async Task The_pages_give_each_of_the_tokens_events_once_and_do_not_tell_how_much_the_other_cameras_saw(int limit)
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        HttpClient program = world.Program(TokenRights.Read, One);
        string cursor = CursorOf(await OkAsync(program, "events"));
        string[] mine = [.. PutAll(world, [.. Many(Two, Run), One, One, Two, One, .. Many(Two, Run), One, One, .. Many(Two, Run)]).Where(e => e.CameraId == One).Select(e => e.Id)];

        var read = new List<string>();
        int pages = 0;
        for (bool more = true; more; pages++)
        {
            JsonElement page = await OkAsync(program, $"events?limit={limit}&after={cursor}");
            Assert.True(world.ChangeIn(CursorOf(page)) > world.ChangeIn(cursor), "The page did not move the cursor.");
            Assert.NotEmpty(Ids(page));
            (cursor, more) = (CursorOf(page), More(page));
            read.AddRange(Ids(page));
        }

        Assert.Equal(mine, read);
        Assert.Equal((mine.Length + limit - 1) / limit, pages);
        Assert.Equal(world.Events.Changes().Last, world.ChangeIn(cursor));

        // Nothing changed since, and then only at the other camera: both read alike, and the cursor is good for the next.
        foreach (int others in new[] { 0, 3 })
        {
            PutAll(world, Many(Two, others));
            JsonElement quiet = await OkAsync(program, $"events?limit={limit}&after={cursor}");
            Assert.Equal((0, false), (Ids(quiet).Length, More(quiet)));

            // Nor does the word say it: each is sealed anew.
            Assert.NotEqual(cursor, CursorOf(quiet));
            cursor = CursorOf(quiet);
        }
    }

    [Fact]
    public async Task There_is_more_only_when_the_filters_let_another_event_through()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        string beginning = world.CursorAt(world.Events.Changes().Last);
        PutAll(world, Many(One, Run));
        BoxEvent first = world.Put(world.Event(1000, kind: CameraEventKinds.Person));
        PutAll(world, Many(One, Run));
        BoxEvent second = world.Put(world.Event(1001, kind: CameraEventKinds.Person));
        PutAll(world, Many(One, Run));
        HttpClient program = world.Program(TokenRights.Read);

        JsonElement one = await OkAsync(program, $"events?kind=person&limit=1&after={beginning}");
        JsonElement two = await OkAsync(program, $"events?kind=person&limit=1&after={CursorOf(one)}");

        Assert.Equal((first.Id, true), (Assert.Single(Ids(one)), More(one)));
        Assert.Equal((second.Id, false), (Assert.Single(Ids(two)), More(two)));
    }

    [Fact]
    public async Task For_one_answer_ten_thousand_changes_are_read_at_most_and_the_next_goes_on_from_there()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        HttpClient program = world.Program(TokenRights.Read, One);
        long before = world.Events.Changes().Last;
        BoxEvent[] all = PutAll(world, [One, .. Many(Two, IntegrationApi.MostRead + 5), One, .. Many(Two, IntegrationApi.MostRead)]);
        string[] mine = [.. all.Where(e => e.CameraId == One).Select(e => e.Id)];

        // With one found and room or none for another, and with none found.
        foreach (int limit in new[] { 2, 1 })
        {
            JsonElement found = await OkAsync(program, $"events?limit={limit}&after={world.CursorAt(before)}");
            Assert.Equal((mine[0], true, before + IntegrationApi.MostRead), (Assert.Single(Ids(found)), More(found), world.ChangeIn(CursorOf(found))));
        }

        JsonElement none = await OkAsync(program, $"events?after={world.CursorAt(before + 1)}");
        Assert.Equal((0, true, before + 1 + IntegrationApi.MostRead), (Ids(none).Length, More(none), world.ChangeIn(CursorOf(none))));

        JsonElement next = await OkAsync(program, $"events?after={CursorOf(none)}");
        Assert.Equal((mine[1], true), (Assert.Single(Ids(next)), More(next)));

        // As many as may be read, and the journal ends with them: there is no more, and that is known.
        JsonElement end = await OkAsync(program, $"events?after={world.CursorAt(before + all.Length - IntegrationApi.MostRead)}");
        Assert.Equal((0, false, before + all.Length), (Ids(end).Length, More(end), world.ChangeIn(CursorOf(end))));
    }

    [Fact]
    public async Task What_changes_between_two_pages_is_told_by_a_later_one()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        HttpClient program = world.Program(TokenRights.Read, One);
        string cursor = world.CursorAt(world.Events.Changes().Last);
        BoxEvent[] all = PutAll(world, [One, Two, One, One]);

        JsonElement first = await OkAsync(program, $"events?limit=1&after={cursor}");
        Assert.Equal((all[0].Id, true), (Assert.Single(Ids(first)), More(first)));

        // One that was told already, one that is still to come, and one that is new.
        world.Events.Update(all[0] with { EndUtc = all[0].EndUtc!.Value.AddMinutes(1) });
        world.Events.Update(all[2] with { EndUtc = all[2].EndUtc!.Value.AddMinutes(1) });
        BoxEvent added = world.Put(world.Event(10));
        JsonElement rest = await OkAsync(program, $"events?after={CursorOf(first)}");
        Assert.Equal([all[3].Id, all[0].Id, all[2].Id, added.Id], Ids(rest));
        Assert.False(More(rest));

        // And after the last page, where the cursor stands at the journal's end.
        world.Put(world.Event(11, Two));
        BoxEvent later = world.Put(world.Event(12));
        Assert.Equal([later.Id], Ids(await OkAsync(program, $"events?after={CursorOf(rest)}")));
    }

    [Fact]
    public async Task An_event_that_changes_while_a_page_is_read_is_in_it_once_and_again_in_the_next()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        long before = world.Events.Changes().Last;
        BoxEvent[] all = PutAll(world, Many(One, Run));
        long last = world.Events.Changes().Last;
        Principal who = TokenGate.PrincipalOf(world.Token(TokenRights.Read).Token, world.Host.Services.GetRequiredService<AccountStore>())!;
        EventTeller teller = world.Host.Services.GetRequiredService<EventSubjects>().Now();

        (IReadOnlyList<IntegrationEvent> told, long read, bool more) = IntegrationApi.ReadChanges(world.Events, before, last, Run + 10, e =>
        {
            if (e.Id == all[0].Id)
            {
                world.Events.Update(e with { EndUtc = e.EndUtc!.Value.AddMinutes(1) });
            }

            return teller.Tell(who, e);
        }, CancellationToken.None);

        Assert.Equal(all.Select(e => e.Id), told.Select(e => e.Id));
        Assert.Equal((last, false), (read, more));
        Assert.Equal(all[0].Id, Assert.Single(world.Events.ChangedAfter(read, 10, live: false).Items).Event.Id);
    }
}
