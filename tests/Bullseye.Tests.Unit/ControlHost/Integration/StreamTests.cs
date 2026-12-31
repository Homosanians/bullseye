using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Integration;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Bullseye.Tests.Unit.Media;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using static Bullseye.Tests.Unit.ControlHost.Integration.IntegrationWorld;

namespace Bullseye.Tests.Unit.ControlHost.Integration;

/// <summary>The stream of events: what was missed, then what happens, and how it ends.</summary>
public sealed class StreamTests
{
    private static readonly string[] Plain = ["type", "at", "cursor"];

    private static string[] Fields(JsonElement message) => [.. message.EnumerateObject().Select(property => property.Name)];

    [Fact]
    public async Task Without_a_cursor_the_stream_begins_now()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        world.Put(world.Event(1));
        long last = world.Events.Changes().Last;
        using ProgramStream stream = await ProgramStream.OpenAsync(world, world.Token(TokenRights.Read).Key);

        JsonElement hello = await stream.NextAsync("hello");
        JsonElement live = await stream.NextAsync("live");
        BoxEvent car = world.Tell(world.Event(2));
        JsonElement told = await stream.NextAsync("event");

        Assert.All([hello, live], message => Assert.Equal(Plain, Fields(message)));
        Assert.Equal((last, last), (hello.Change(world), live.Change(world)));
        Assert.Equal([.. Plain, "event"], Fields(told));
        Assert.Equal((car.Id, last + 1, world.Host.Time.GetUtcNow()), (told.EventId(), told.Change(world), told.GetProperty("at").GetDateTimeOffset()));
        Assert.Equal(
            (await OkAsync(world.Program(TokenRights.Read), $"events/{car.Id}")).GetRawText(),
            told.GetProperty("event").GetRawText());
    }

    [Fact]
    public async Task Backlog_is_marked_and_live_comes_once_after_it()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        long before = world.Events.Changes().Last;
        BoxEvent open = world.Put(world.Event(1) with { EndUtc = null });
        BoxEvent second = world.Put(world.Event(2));
        world.Put(world.Event(3, Two));
        world.Events.Update(open with { EndUtc = open.StartUtc.AddMinutes(1) });
        long last = world.Events.Changes().Last;
        using ProgramStream stream = await ProgramStream.OpenAsync(world, world.Token(TokenRights.Read, [One]).Key, world.CursorAt(before));

        List<JsonElement> missed = await stream.ToLiveAsync();
        BoxEvent now = world.Tell(world.Event(4));
        JsonElement told = await stream.NextAsync();

        // Each once, as it is now, in the order it last changed; the hello has the cursor that was sent, so a line cut there loses nothing.
        Assert.Equal(["hello", "event", "event", "live"], missed.Select(message => message.Type()));
        Assert.Equal((before, last), (missed[0].Change(world), missed[^1].Change(world)));
        Assert.Equal([second.Id, open.Id], missed.Skip(1).Take(2).Select(message => message.EventId()));
        Assert.All(missed.Skip(1).Take(2), message => Assert.Equal([.. Plain, "event", "replayed"], Fields(message)));
        Assert.All(missed.Skip(1).Take(2), message => Assert.True(message.Replayed()));
        Assert.Equal(("event", now.Id, false), (told.Type(), told.EventId(), told.Replayed()));
        await world.StreamsStandAsync();
        world.Host.Time.Advance(IntegrationStream.Heartbeat);
        await stream.NextAsync("heartbeat");
    }

    [Fact]
    public async Task An_event_the_server_opens_changes_and_ends_is_sent_each_time_at_once()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        OpenEvents events = world.Host.Services.GetRequiredService<OpenEvents>();
        using ProgramStream stream = await ProgramStream.OpenAsync(world, world.Token(TokenRights.Read).Key);
        await stream.ToLiveAsync();
        BoxEvent like = world.Event(-5);

        // The clock stands still, so each comes because it was told, not because the journal was looked at again.
        BoxEvent opened = events.Ensure(like.Source, like.Kind, One, "1", like.Severity, "Seen", like.StartUtc);
        JsonElement first = await stream.NextAsync("event");
        events.Mark(like.Source, like.Kind, One, "1", new Dictionary<string, string> { [CameraEventData.Confidence] = "0.8" });
        JsonElement second = await stream.NextAsync("event");
        events.Close(like.Source, like.Kind, One, "1", like.StartUtc.AddMinutes(1));
        JsonElement third = await stream.NextAsync("event");

        Assert.All([first, second, third], message => Assert.Equal((opened.Id, false), (message.EventId(), message.Replayed())));
        Assert.Equal(JsonValueKind.Null, first.GetProperty("event").GetProperty("confidence").ValueKind);
        Assert.Equal((0.8, JsonValueKind.Null), (second.GetProperty("event").GetProperty("confidence").GetDouble(), second.GetProperty("event").GetProperty("end").ValueKind));
        Assert.Equal(like.StartUtc.AddMinutes(1), third.GetProperty("event").GetProperty("end").GetDateTimeOffset());
    }

    [Fact]
    public async Task What_changes_while_the_backlog_is_sent_is_live()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        long before = world.Events.Changes().Last;
        foreach (int n in Enumerable.Range(0, 450))
        {
            world.Put(world.Event(n));
        }

        // The boundary of a stream that opened after 300 of them: the rest were still to come then.
        BlockingSocket socket = new();
        long boundary = before + 300;
        await using Served served = Serve(world, socket, before, boundary, TokenRights.Read);
        List<JsonElement> sent = [];
        while (sent.Count < 452)
        {
            sent.Add(await socket.SentAsync());
        }

        Assert.Equal("hello", sent[0].Type());
        Assert.All(sent.Skip(1).Take(300), message => Assert.True(message.Replayed()));
        Assert.Equal(("live", boundary), (sent[301].Type(), sent[301].Change(world)));
        Assert.All(sent.Skip(302), message => Assert.Equal(("event", false), (message.Type(), message.Replayed())));
        Assert.Equal(sent.Select(message => message.Change(world)).Order(), sent.Select(message => message.Change(world)));
    }

    [Fact]
    public async Task Cutting_the_line_at_random_moments_ends_with_the_journals_state()
    {
        const int Cuts = 200;
        var random = new Random(20_261_230);
        await using IntegrationWorld world = await StartAsync(modules: false);

        // The clock stands still, so every stream of the test is opened in one minute.
        world.Limit(requests: SettingLimits.MaxApiRequestsPerMinute);
        (_, string key) = world.Token(TokenRights.Read, [One]);
        string cursor = world.CursorAt(world.Events.Changes().Last);
        var live = new ConcurrentDictionary<string, bool>();
        using var allowed = new SemaphoreSlim(0);
        using var stop = new CancellationTokenSource();

        // Two writers, each with events of its own: they begin, change, end, are corrected quietly, and old ones are found, on both cameras.
        // Their seeds are drawn here, before either starts: what each writes, and where the line is cut, is the same in every run.
        int[] seeds = [random.Next(), random.Next()];
        Task[] writers = [.. seeds.Select((seed, writer) => Task.Run(() => WriteAsync(writer + 1, seed)))];
        var state = new Dictionary<string, string>();
        for (int cut = 0; cut < Cuts; cut++)
        {
            // The server may not have noticed the last cuts yet, and a token has only so many streams.
            await AtMostOpenAsync(world, StreamsPerToken - 1);
            using ProgramStream stream = await ProgramStream.OpenAsync(world, key, cursor);
            bool isLive = false;
            for (int left = random.Next(0, 12); left > 0; left--)
            {
                // Enough for a live change on the camera, so another message always comes.
                allowed.Release(8);
                Take(await stream.NextAsync(), ref isLive);
            }
        }

        await stop.CancelAsync();
        await Task.WhenAll(writers);
        using (ProgramStream last = await ProgramStream.OpenAsync(world, key, cursor))
        {
            bool isLive = false;
            foreach (JsonElement message in await last.ToLiveAsync())
            {
                Take(message, ref isLive);
            }
        }

        // What the journal holds, as the list tells it, page by page; what is only of the past never came.
        var journal = new Dictionary<string, string>();
        HttpClient program = world.Program(key);
        for (string? next = "events"; next is not null;)
        {
            JsonElement page = await OkAsync(program, next);
            foreach (JsonElement item in page.GetProperty("items").EnumerateArray().Where(item => live.ContainsKey(item.GetProperty("id").GetString()!)))
            {
                journal[item.GetProperty("id").GetString()!] = item.GetRawText();
            }

            next = page.GetProperty("more").GetBoolean() ? $"events?before={Ids(page)[^1]}" : null;
        }

        Assert.True(journal.Count > 100, $"Only {journal.Count} events were written.");
        Assert.Equal(journal.OrderBy(pair => pair.Key, StringComparer.Ordinal), state.OrderBy(pair => pair.Key, StringComparer.Ordinal));

        void Take(JsonElement message, ref bool isLive)
        {
            Assert.True(message.Change(world) >= world.ChangeIn(cursor), "A cursor went back.");
            cursor = message.Cursor();
            switch (message.Type())
            {
                case "live":
                    Assert.False(isLive, "A stream went live twice.");
                    isLive = true;
                    break;
                case "event":
                    Assert.Equal(!isLive, message.Replayed());
                    state[message.EventId()] = message.GetProperty("event").GetRawText();
                    break;
                default:
                    Assert.Equal("hello", message.Type());
                    break;
            }
        }

        async Task WriteAsync(int writer, int seed)
        {
            var mine = new Random(seed);
            var open = new List<BoxEvent>();
            for (int n = 0; ; n++)
            {
                try
                {
                    await allowed.WaitAsync(stop.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                BoxEvent fresh = world.Event((n * 2) + writer, mine.Next(2) == 0 ? One : Two) with { EndUtc = null };
                switch (n % 4)
                {
                    case 0:
                        // One of these in every four writes: what the reader above counts on.
                        fresh = fresh with { CameraId = One };
                        live[fresh.Id] = true;
                        open.Add(world.Tell(fresh));
                        break;
                    case 1:
                        world.Tell(fresh with { EndUtc = fresh.StartUtc.AddMinutes(1), Data = new Dictionary<string, string> { [FoundLater.Data] = FoundLater.Yes } }, past: true);
                        break;
                    case 2:
                        BoxEvent changed = open[mine.Next(open.Count)];
                        int at = open.IndexOf(changed);
                        open[at] = world.Tell(changed with { Data = new Dictionary<string, string> { [CameraEventData.Confidence] = $"0.{mine.Next(10, 99)}" } }, update: true);
                        break;
                    default:
                        int ends = mine.Next(open.Count);
                        world.Tell(open[ends] with { Message = "Said better" }, past: true, update: true);
                        world.Tell(open[ends] with { EndUtc = open[ends].StartUtc.AddMinutes(mine.Next(1, 50)) }, update: true);
                        if (open.Count > 1)
                        {
                            open.RemoveAt(ends);
                        }

                        break;
                }
            }
        }
    }

    [Fact]
    public async Task A_recheck_of_old_footage_sends_nothing()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        (_, string key) = world.Token(TokenRights.Read);
        string start = world.CursorAt(world.Events.Changes().Last);
        using ProgramStream stream = await ProgramStream.OpenAsync(world, key, start);
        await stream.ToLiveAsync();

        BoxEvent found = world.Tell(world.Event(1, data: [(FoundLater.Data, FoundLater.Yes)]), past: true);
        BoxEvent car = world.Tell(world.Event(2));

        Assert.Equal(car.Id, (await stream.NextAsync("event")).EventId());
        using ProgramStream again = await ProgramStream.OpenAsync(world, key, start);
        Assert.Equal([car.Id], (await again.ToLiveAsync()).Where(message => message.Type() == "event").Select(message => message.EventId()));

        // The list has it, for whoever wants the corrections too.
        Assert.Contains(found.Id, Ids(await OkAsync(world.Program(key), $"events?after={start}")));
    }

    [Fact]
    public async Task A_quiet_correction_sends_nothing_live_or_replayed()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        (_, string key) = world.Token(TokenRights.Read);
        BoxEvent old = world.Put(world.Event(1));
        string start = world.CursorAt(world.Events.Changes().Last);
        using ProgramStream stream = await ProgramStream.OpenAsync(world, key, start);
        await stream.ToLiveAsync();

        world.Tell(old with { EndUtc = old.StartUtc.AddMinutes(9) }, past: true, update: true);
        BoxEvent car = world.Tell(world.Event(2));

        Assert.Equal(car.Id, (await stream.NextAsync("event")).EventId());
        using ProgramStream again = await ProgramStream.OpenAsync(world, key, start);
        Assert.Equal([car.Id], (await again.ToLiveAsync()).Where(message => message.Type() == "event").Select(message => message.EventId()));
    }

    [Fact]
    public async Task Ten_thousand_missed_changes_come_in_pages()
    {
        const int Missed = 10_000;
        await using IntegrationWorld world = await StartAsync(modules: false);
        long before = world.Events.Changes().Last;
        BoxEvent[] events = [.. Enumerable.Range(0, Missed).Select(n => world.Event(n))];
        world.Host.Services.GetRequiredService<LogDatabase>().Write((connection, transaction) => events.Sum(e => world.Events.InsertIn(connection, transaction, e)));
        using ProgramStream stream = await ProgramStream.OpenAsync(world, world.Token(TokenRights.Read).Key, world.CursorAt(before));

        List<JsonElement> messages = await stream.ToLiveAsync();

        Assert.Equal(events.Select(e => e.Id), messages.Skip(1).SkipLast(1).Select(message => message.EventId()));
        Assert.All(messages.Skip(1).SkipLast(1), message => Assert.True(message.Replayed()));
        Assert.Equal(before + Missed, messages[^1].Change(world));
    }

    [Fact]
    public async Task A_page_is_read_only_when_the_one_before_it_was_taken()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        long before = world.Events.Changes().Last;
        BoxEvent[] events = [.. Enumerable.Range(0, IntegrationStream.PageSize + 1).Select(n => world.Put(world.Event(n)))];
        var socket = new BlockingSocket(sends: IntegrationStream.PageSize);
        await using Served served = Serve(world, socket, before, world.Events.Changes().Last, TokenRights.Read);
        for (int n = 0; n < IntegrationStream.PageSize; n++)
        {
            await socket.SentAsync();
        }

        // The hello and all but one of the first page went out, and the next waits. What changes now is found as it is when its page is read.
        await socket.WaitingAsync();
        world.Put(events[^1] with { EndUtc = null });
        socket.Allow(1_000);
        for (int n = 0; n < 2; n++)
        {
            await socket.SentAsync();
        }

        JsonElement last = await socket.SentAsync();
        Assert.Equal((events[^1].Id, JsonValueKind.Null), (last.EventId(), last.GetProperty("event").GetProperty("end").ValueKind));
    }

    [Fact]
    public async Task A_heartbeats_cursor_moves_past_other_cameras_events()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        using ProgramStream stream = await ProgramStream.OpenAsync(world, world.Token(TokenRights.Read, [One]).Key);
        JsonElement live = (await stream.ToLiveAsync())[^1];
        world.Tell(world.Event(1, Two));
        world.Tell(world.Event(2, Two));

        await world.StreamsStandAsync();
        world.Host.Time.Advance(IntegrationStream.Heartbeat);
        JsonElement beat = await stream.NextAsync("heartbeat");

        Assert.Equal(Plain, Fields(beat));
        Assert.Equal((live.Change(world) + 2, world.Events.Changes().Last), (beat.Change(world), beat.Change(world)));

        // On the word of the clock alone, too: a change nobody told of is found at the next beat, before it.
        BoxEvent untold = world.Put(world.Event(3));
        await world.StreamsStandAsync();
        world.Host.Time.Advance(IntegrationStream.Heartbeat);
        Assert.Equal(untold.Id, (await stream.NextAsync("event")).EventId());
    }

    [Theory]
    [InlineData("revoked")]
    [InlineData("replaced")]
    [InlineData("demoted")]
    [InlineData("deleted")]
    public async Task Revoking_closes_the_stream_within_5_seconds_and_says_why(string how)
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        AccountStore accounts = world.Host.Services.GetRequiredService<AccountStore>();
        UserRecord maker = accounts.CreateUser(new NewUser("Bea", null, Role.Admin, Permissions.All, CameraScope.All, CameraScope.All, "a-long-enough-password"));
        (AccessToken token, string key) = world.Token(TokenRights.Read, by: maker.Id);
        using ProgramStream stream = await ProgramStream.OpenAsync(world, key);
        await stream.ToLiveAsync();

        switch (how)
        {
            case "revoked":
                world.Tokens.Revoke(token.Id);
                break;
            case "replaced":
                world.Tokens.Replace(token.Id, token.Name, TokenRights.Read, null, null, stopNow: true, world.Admin.Id, "Ann", out _);
                break;
            case "demoted":
                accounts.UpdateUser(maker.Id, new UserChange(Role: Role.Viewer));
                break;
            default:
                accounts.DeleteUser(maker.Id);
                break;
        }

        // The clock did not move: the token's end is told, not found.
        Assert.Equal((4401, "revoked"), await stream.ClosedAsync());
        await Assert.ThrowsAnyAsync<Exception>(() => ProgramStream.OpenAsync(world, key));
    }

    [Fact]
    public async Task A_token_that_expires_closes_its_stream_within_5_seconds_and_one_given_more_time_goes_on()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        (_, string endsKey) = world.Token(TokenRights.Read, expires: world.Start.AddSeconds(40));
        (AccessToken longer, string longerKey) = world.Token(TokenRights.Read, expires: world.Start.AddSeconds(40));
        using ProgramStream ends = await ProgramStream.OpenAsync(world, endsKey);
        using ProgramStream goesOn = await ProgramStream.OpenAsync(world, longerKey);
        await ends.ToLiveAsync();
        await goesOn.ToLiveAsync();
        world.Tokens.Extend(longer.Id, world.Start.AddDays(1));

        // In steps, so that the clock never moves on while a heartbeat is on its way: both live at the first, one after the end they had in common.
        await world.StreamsStandAsync();
        world.Host.Time.Advance(IntegrationStream.Heartbeat);
        await ends.NextAsync("heartbeat");
        await goesOn.NextAsync("heartbeat");

        await world.StreamsStandAsync();
        world.Host.Time.Advance(TimeSpan.FromSeconds(10) + TokenWatch.Interval);
        Assert.Equal((4401, "expired"), await ends.ClosedAsync());

        await world.StreamsStandAsync();
        world.Host.Time.Advance(IntegrationStream.Heartbeat);
        await goesOn.NextAsync("heartbeat");
    }

    [Fact]
    public async Task An_event_that_comes_as_the_token_expires_is_not_sent()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        (_, string key) = world.Token(TokenRights.Read, expires: world.Start.AddSeconds(7));
        using ProgramStream stream = await ProgramStream.OpenAsync(world, key);
        await stream.ToLiveAsync();

        // Between two looks of the watch: the pass that would send the event asks the store itself.
        world.Host.Time.Advance(TimeSpan.FromSeconds(8));
        world.Tell(world.Event(1));

        Assert.Equal((4401, "expired"), await stream.ClosedAsync());
        Assert.DoesNotContain(stream.Received, message => message.Contains("\"event\":", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_disabled_makers_stream_is_closed_at_the_next_look()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        AccountStore accounts = world.Host.Services.GetRequiredService<AccountStore>();
        UserRecord maker = accounts.CreateUser(new NewUser("Bea", null, Role.Admin, Permissions.All, CameraScope.All, CameraScope.All, "a-long-enough-password"));
        using ProgramStream stream = await ProgramStream.OpenAsync(world, world.Token(TokenRights.Read, by: maker.Id).Key);
        await stream.ToLiveAsync();

        accounts.UpdateUser(maker.Id, new UserChange(Disabled: true));
        world.Host.Time.Advance(TokenWatch.Interval);

        Assert.Equal((4401, "revoked"), await stream.ClosedAsync());
    }

    [Fact]
    public async Task A_camera_deleted_from_an_open_streams_token_sends_nothing_more()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        using ProgramStream stream = await ProgramStream.OpenAsync(world, world.Token(TokenRights.Read, [One, Two]).Key);
        await stream.ToLiveAsync();
        BoxEvent both = world.Tell(world.Event(1, Two));
        Assert.Equal(both.Id, (await stream.NextAsync("event")).EventId());

        world.Host.Services.GetRequiredService<CameraStore>().Delete(Two);
        world.Tell(world.Event(2, Two));
        BoxEvent left = world.Tell(world.Event(3));

        Assert.Equal(left.Id, (await stream.NextAsync("event")).EventId());
    }

    [Fact]
    public async Task A_fifth_stream_of_a_token_is_429()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        (_, string key) = world.Token(TokenRights.Read);
        List<ProgramStream> open = [];
        for (int n = 0; n < StreamsPerToken; n++)
        {
            open.Add(await ProgramStream.OpenAsync(world, key));
            await open[^1].ToLiveAsync();
        }

        Assert.Equal(4, open.Count);
        (HttpStatusCode status, string? retryAfter, string body) = await ProgramStream.RefusedAsync(world, key);
        Assert.Equal((HttpStatusCode.TooManyRequests, true), (status, int.TryParse(retryAfter, out int seconds) && seconds > 0));
        Assert.Contains(Problems.TooManyStreams, body, StringComparison.Ordinal);

        // Another token has its own four, and one that is closed makes room.
        using ProgramStream other = await ProgramStream.OpenAsync(world, world.Token(TokenRights.Read).Key);
        await other.ToLiveAsync();
        await open[0].CloseAsync();
        await AtMostOpenAsync(world, StreamsPerToken);
        using ProgramStream fifth = await ProgramStream.OpenAsync(world, key);
        await fifth.ToLiveAsync();
        open.ForEach(stream => stream.Dispose());
    }

    [Fact]
    public async Task A_cursor_that_is_no_place_in_the_journal_opens_no_stream_and_takes_no_place()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        world.Put(world.Event(1));
        long last = world.Events.Changes().Last;
        (_, string key) = world.Token(TokenRights.Read);

        foreach (string bad in new[] { world.CursorAt(1, "another"), world.CursorAt(last + 1), "nonsense", string.Empty })
        {
            (HttpStatusCode status, _, string body) = await ProgramStream.RefusedAsync(world, key, bad);
            using JsonDocument problem = JsonDocument.Parse(body);
            Assert.Equal((bad, HttpStatusCode.Gone, Problems.CursorGone), (bad, status, problem.RootElement.GetProperty("type").GetString()));
            Assert.Equal(last, world.ChangeIn(CursorOf(problem.RootElement)));
        }

        Assert.Equal(0, world.Host.Services.GetRequiredService<ProgramStreams>().Open);
        (HttpStatusCode plain, _) = await GetAsync(world.Program(key), "events/stream");
        Assert.Equal(HttpStatusCode.BadRequest, plain);
    }

    [Fact]
    public async Task A_program_that_reads_nothing_for_10_seconds_is_closed_as_too_slow()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        long before = world.Events.Changes().Last;
        var socket = new BlockingSocket(sends: 1);
        // A clock for the stream alone: the other services of the host start and end timers on theirs whenever they come to it.
        var clock = new ManualTimeProvider(world.Host.Time.GetUtcNow());
        await using Served served = Serve(world, socket, before, before, TokenRights.Read, streamTime: clock);
        await socket.SentAsync();
        await socket.WaitingAsync();
        await clock.UntilAsync(time => time.ActiveTimers == 1);

        clock.Advance(IntegrationStream.SendWithin - TimeSpan.FromMilliseconds(1));
        Assert.Null(socket.CloseCode);
        clock.Advance(TimeSpan.FromMilliseconds(1));

        // It takes the message after all, in the moment it is given before the line is cut, and is told why it is closed.
        socket.Allow(1);
        Assert.Equal((4002, "too slow"), await socket.ClosedAsync());
    }

    [Fact]
    public async Task A_line_found_dead_ends_the_stream_before_there_is_anything_to_send()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        long last = world.Events.Changes().Last;
        var socket = new BlockingSocket();
        await using Served served = Serve(world, socket, last, last, TokenRights.Read);
        await socket.SentAsync();
        await socket.SentAsync();

        socket.Die();

        // Nothing was to send and the clock stood still: its place is free at once.
        await served.Serving.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task A_line_that_dies_as_the_stream_is_closed_is_no_error()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        long last = world.Events.Changes().Last;
        var socket = new BlockingSocket { DiesInClose = true };
        await using Served served = Serve(world, socket, last, last, TokenRights.Read);
        await socket.SentAsync();
        await socket.SentAsync();

        world.Tokens.Revoke(served.TokenId);

        await served.Serving.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task A_close_that_finds_no_room_on_the_way_is_given_up_after_its_moment()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        long last = world.Events.Changes().Last;
        var socket = new BlockingSocket { HoldsTheClose = true };
        await using Served served = Serve(world, socket, last, last, TokenRights.Read);
        await socket.SentAsync();
        await socket.SentAsync();
        world.Tokens.Revoke(served.TokenId);
        await socket.ClosingAsync();
        try
        {
            while (await world.Host.Time.NextDelayAsync() != TimeSpan.FromSeconds(2))
            {
            }

            world.Host.Time.Advance(TimeSpan.FromSeconds(1.9));
            Assert.Equal((WebSocketState.Open, false), (socket.State, served.Serving.IsCompleted));

            // No other wait comes after its moment: the line is given up, and nothing is still to come from it.
            world.Host.Time.Advance(TimeSpan.FromSeconds(0.1));
            await served.Serving.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(WebSocketState.Aborted, socket.State);
        }
        finally
        {
            socket.Die();
        }
    }

    [Fact]
    public async Task A_stalled_program_is_let_go_within_5_seconds_of_its_tokens_end()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        long last = world.Events.Changes().Last;
        ManualTimeProvider time = world.Host.Time;
        var socket = new BlockingSocket(sends: 1);
        await using Served served = Serve(world, socket, last, last, TokenRights.Read, expires: world.Start.AddTicks(1));
        await socket.WaitingAsync();
        while (await time.NextDelayAsync() != IntegrationStream.SendWithin)
        {
        }

        // It ends just after a look, so the next one finds it, and the message that is stuck is given its moment on top.
        time.Advance(TimeSpan.FromSeconds(3));
        Assert.True(served.Watch.Ended.IsCancellationRequested, "The end of the token was not found.");
        while (await time.NextDelayAsync() != TimeSpan.FromSeconds(2))
        {
        }

        time.Advance(TimeSpan.FromSeconds(2));
        await served.Serving.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(WebSocketState.Aborted, socket.State);
    }

    [Fact]
    public async Task A_stream_that_cannot_read_the_journal_is_closed_and_the_program_may_come_again()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        using ProgramStream stream = await ProgramStream.OpenAsync(world, world.Token(TokenRights.Read).Key);
        await stream.ToLiveAsync();
        world.Host.Services.GetRequiredService<LogDatabase>().Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "ALTER TABLE event_changes RENAME TO event_changes_away;";
            return command.ExecuteNonQuery();
        });

        await world.StreamsStandAsync();
        world.Host.Time.Advance(IntegrationStream.Heartbeat);

        Assert.Equal((1011, "internal error"), await stream.ClosedAsync());
        Assert.Contains(world.Host.Logs.Lines, line => line.Message.Contains(nameof(SqliteException), StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_watch_tells_the_end_of_its_token_once_and_nothing_after_it_is_let_go()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        AccountStore accounts = world.Host.Services.GetRequiredService<AccountStore>();
        (AccessToken token, _) = world.Token(TokenRights.Read, [One, Two]);
        using var watch = new TokenWatch(world.Tokens, accounts, token.Id, world.Host.Time);
        Assert.Equal((true, true), (Reads(watch.Look(), One), Reads(watch.Look(), Two)));

        world.Host.Services.GetRequiredService<CameraStore>().Delete(Two);
        Assert.Equal((true, false), (Reads(watch.Look(), One), Reads(watch.Look(), Two)));
        Assert.Equal((false, null), (watch.Ended.IsCancellationRequested, watch.Reason));

        var gone = new TokenWatch(world.Tokens, accounts, token.Id, world.Host.Time);
        CancellationToken let = gone.Ended;
        gone.Dispose();
        world.Tokens.Revoke(token.Id);
        Assert.Null(watch.Look());
        Assert.Equal((true, "revoked"), (watch.Ended.IsCancellationRequested, watch.Reason));
        Assert.False(let.IsCancellationRequested);

        static bool Reads(Principal? who, string camera) => AccessControl.Decide(who, AccessAction.ViewEvents, camera).Allowed;
    }

    /// <summary>How many streams a token may have open while nobody has set it.</summary>
    private static int StreamsPerToken => BuiltInDefaults.Settings.ApiStreamsPerToken;

    /// <summary>Waits until the server has let go of the streams that were closed or cut.</summary>
    private static async Task AtMostOpenAsync(IntegrationWorld world, int open)
    {
        ProgramStreams places = world.Host.Services.GetRequiredService<ProgramStreams>();
        for (long begun = Environment.TickCount64; places.Open > open; await Task.Yield())
        {
            Assert.True(Environment.TickCount64 - begun < 30_000, "A stream that is over kept its place.");
        }
    }

    /// <summary>A stream served to a socket of the test's own.</summary>
    internal sealed record Served(Task Serving, TokenWatch Watch, string TokenId, CancellationTokenSource Aborted) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Aborted.CancelAsync();
            await Serving.WaitAsync(TimeSpan.FromSeconds(30));
            Watch.Dispose();
            Aborted.Dispose();
        }
    }

    /// <param name="cameras">The token's cameras; null for all of them.</param>
    /// <param name="watchTime">The clock of the watch over the token, when it is not the world's.</param>
    /// <param name="streamTime">The clock of the stream, when it is not the world's.</param>
    /// <param name="threadFree">Called when the stream first gives back the thread it was begun on.</param>
    /// <param name="aborted">Cancelled when the line is gone; the test can always end it by <see cref="Served.Aborted"/>.</param>
    internal static Served Serve(IntegrationWorld world, WebSocket socket, long from, long boundary, TokenRights rights, DateTimeOffset? expires = null,
        IReadOnlyList<string>? cameras = null, TimeProvider? watchTime = null, TimeProvider? streamTime = null, Action? threadFree = null, CancellationToken aborted = default, CancellationToken stopping = default)
    {
        string token = world.Token(rights, cameras, expires).Token.Id;
        var watch = new TokenWatch(world.Tokens, world.Host.Services.GetRequiredService<AccountStore>(), token, watchTime ?? world.Host.Time);
        var gone = CancellationTokenSource.CreateLinkedTokenSource(aborted);
        Task serving = Task.Run(() =>
        {
            IntegrationStream stream = streamTime is null
                ? world.Host.Services.GetRequiredService<IntegrationStream>()
                : ActivatorUtilities.CreateInstance<IntegrationStream>(world.Host.Services, streamTime);
            Task served = stream
                .ServeAsync(socket, watch, new EventCursor(world.Events.Changes().Journal, from), boundary, gone.Token, stopping);
            threadFree?.Invoke();
            return served;
        });
        return new Served(serving, watch, token, gone);
    }
}
