using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Integration;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Bullseye.Tests.Unit.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using static Bullseye.Tests.Unit.ControlHost.Integration.IntegrationWorld;

namespace Bullseye.Tests.Unit.ControlHost.Integration;

/// <summary>What a program reads of the events: the page, what changed since, and one event.</summary>
public sealed class EventsTests
{
    private static readonly string[] Always = ["id", "cameraId", "source", "kind", "start", "end", "label", "confidence", "foundLater"];

    private static string[] Fields(JsonElement item) => [.. item.EnumerateObject().Select(property => property.Name)];

    /// <summary>The event as each route tells it: by id, in the list, and among the changes.</summary>
    private static async Task<JsonElement[]> EverywhereAsync(HttpClient program, string id, string beginning) =>
    [
        await OkAsync(program, $"events/{id}"),
        (await OkAsync(program, "events")).GetProperty("items").EnumerateArray().Single(item => item.GetProperty("id").GetString() == id),
        (await OkAsync(program, $"events?after={beginning}")).GetProperty("items").EnumerateArray().Single(item => item.GetProperty("id").GetString() == id),
    ];

    private static string Beginning(IntegrationWorld world) => new EventCursor(world.Events.Changes().Journal, 0).ToString();

    [Fact]
    public async Task An_event_is_told_with_its_own_facts_and_nothing_else()
    {
        await using IntegrationWorld world = await StartAsync();
        BoxEvent car = world.Put(world.Event(1));
        BoxEvent open = world.Put(world.Event(2, kind: CameraEventKinds.Motion, source: CameraEventSources.ProfileT) with { EndUtc = null });
        BoxEvent told = world.Put(world.Event(3, kind: CameraEventKinds.LineCross, source: CameraEventSources.ProfileT, data: [(CameraEventData.ObjectClass, "vehicle"), (CameraEventData.Confidence, "0.75")]));
        BoxEvent odd = world.Put(world.Event(4, kind: CameraEventKinds.LineCross, source: CameraEventSources.ProfileT, data: [(CameraEventData.Confidence, "75")]));
        BoxEvent cleared = world.Put(world.Event(5, kind: SystemEventKinds.CameraOffline, source: EventSources.System, data: [(HealthData.ClearedAt, $"{world.Start.AddMinutes(9).ToUnixTimeMilliseconds()}")]) with { EndUtc = null });
        HttpClient program = world.Program(TokenRights.Read);
        string beginning = Beginning(world);

        foreach (JsonElement item in await EverywhereAsync(program, car.Id, beginning))
        {
            Assert.Equal(Always, Fields(item));
            Assert.Equal((car.Id, One, "server_analytics", "vehicle"), (item.GetProperty("id").GetString(), item.GetProperty("cameraId").GetString(), item.GetProperty("source").GetString(), item.GetProperty("kind").GetString()));
            Assert.Equal((car.StartUtc, car.EndUtc), (item.GetProperty("start").GetDateTimeOffset(), item.GetProperty("end").GetDateTimeOffset()));
            Assert.Equal(("vehicle", JsonValueKind.Null, false), (item.GetProperty("label").GetString(), item.GetProperty("confidence").ValueKind, item.GetProperty("foundLater").GetBoolean()));
        }

        JsonElement going = await OkAsync(program, $"events/{open.Id}");
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (going.GetProperty("end").ValueKind, going.GetProperty("label").ValueKind));
        JsonElement classed = await OkAsync(program, $"events/{told.Id}");
        Assert.Equal(("vehicle", 0.75), (classed.GetProperty("label").GetString(), classed.GetProperty("confidence").GetDouble()));

        // A confidence outside 0 to 1 is no confidence.
        Assert.Equal(JsonValueKind.Null, (await OkAsync(program, $"events/{odd.Id}")).GetProperty("confidence").ValueKind);

        // A problem that cleared is over for a program as it is on the screen, though it may come back.
        Assert.Equal(world.Start.AddMinutes(9), (await OkAsync(program, $"events/{cleared.Id}")).GetProperty("end").GetDateTimeOffset());
    }

    [Fact]
    public async Task Without_the_right_every_face_and_plate_says_alike_that_something_is_withheld()
    {
        await using IntegrationWorld world = await StartAsync();
        BoxEvent[] people = [world.Put(world.NamedFace(1)), world.Put(world.UnknownFace(2)), world.Put(world.Plate(3))];
        BoxEvent car = world.Put(world.Event(4));
        HttpClient program = world.Program(TokenRightRules.All & ~TokenRights.Names);
        string beginning = Beginning(world);

        // Also while the module is off: that a name is known would show otherwise.
        foreach (bool on in new[] { true, false })
        {
            world.SwitchModules(on);
            foreach (BoxEvent e in people)
            {
                foreach (JsonElement item in await EverywhereAsync(program, e.Id, beginning))
                {
                    Assert.Equal([.. Always, "subjectWithheld"], Fields(item));
                    Assert.True(item.GetProperty("subjectWithheld").GetBoolean());

                    // A face has a confidence only once it is named, so it would tell that somebody was.
                    Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (item.GetProperty("confidence").ValueKind, item.GetProperty("label").ValueKind));
                }
            }

            Assert.All(await EverywhereAsync(program, car.Id, beginning), item => Assert.Equal(Always, Fields(item)));
        }
    }

    [Fact]
    public async Task With_the_right_a_face_gives_its_person_and_a_plate_its_text()
    {
        await using IntegrationWorld world = await StartAsync();
        BoxEvent named = world.Put(world.NamedFace(1));
        BoxEvent unknown = world.Put(world.UnknownFace(2));
        BoxEvent plate = world.Put(world.Plate(3));
        HttpClient program = world.Program(TokenRights.Read | TokenRights.Names);
        string beginning = Beginning(world);

        foreach ((BoxEvent e, string kind, string text, double confidence) in new[] { (named, "person", PersonName, 0.87), (plate, "plate", PlateText, 0.91) })
        {
            foreach (JsonElement item in await EverywhereAsync(program, e.Id, beginning))
            {
                Assert.Equal([.. Always, "subject"], Fields(item));
                Assert.Equal(["kind", "text"], Fields(item.GetProperty("subject")));
                Assert.Equal((kind, text), (item.GetProperty("subject").GetProperty("kind").GetString(), item.GetProperty("subject").GetProperty("text").GetString()));
                Assert.Equal(confidence, item.GetProperty("confidence").GetDouble());
            }
        }

        // Nobody was named, and a guess is not told as a name.
        Assert.All(await EverywhereAsync(program, unknown.Id, beginning), item => Assert.Equal(Always, Fields(item)));
    }

    [Fact]
    public async Task A_person_is_told_by_the_name_they_have_now_and_a_deleted_one_not_at_all()
    {
        await using IntegrationWorld world = await StartAsync();
        BoxEvent face = world.Put(world.NamedFace(1));
        string person = face.Data[FaceIngest.IdentityData];
        IdentityStore people = world.Host.Services.GetRequiredService<IdentityStore>();
        HttpClient program = world.Program(TokenRights.Read | TokenRights.Names);

        people.Rename(person, "Bea Example");
        JsonElement item = await OkAsync(program, $"events/{face.Id}");
        Assert.Equal("Bea Example", item.GetProperty("subject").GetProperty("text").GetString());

        people.Delete(person);
        item = await OkAsync(program, $"events/{face.Id}");
        Assert.Equal(Always, Fields(item));
        Assert.DoesNotContain("Example", item.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_module_that_is_off_gives_no_subject()
    {
        await using IntegrationWorld world = await StartAsync(modules: false);
        BoxEvent face = world.Put(world.NamedFace(1));
        BoxEvent plate = world.Put(world.Plate(2));
        HttpClient program = world.Program(TokenRightRules.All);
        string beginning = Beginning(world);

        foreach (BoxEvent e in new[] { face, plate })
        {
            Assert.All(await EverywhereAsync(program, e.Id, beginning), item => Assert.Equal(Always, Fields(item)));
        }

        world.SwitchModules(true);
        Assert.All(await EverywhereAsync(program, plate.Id, beginning), item => Assert.Equal([.. Always, "subject"], Fields(item)));
    }

    /// <summary>A module's subjects that count how often they are asked for one.</summary>
    private sealed class CountedSubjects : IEventSubjects
    {
        public int Asked { get; private set; }

        public UserFeature Feature { get; } = new("made-up", new FeatureDefaults(FeatureLevel.View, FeatureLevel.View));

        public bool Concerns(BoxEvent e) => e.Kind == "made-up";

        public EventSubject? Of(BoxEvent e)
        {
            Asked++;
            return new EventSubject("made-up", "A word");
        }
    }

    [Fact]
    public async Task A_module_is_asked_for_a_subject_only_while_it_is_on_and_the_token_may_be_told()
    {
        await using IntegrationWorld world = await StartAsync();
        var module = new CountedSubjects();
        bool on = false;
        var subjects = new EventSubjects([new RegisteredSubjects(module, () => on)]);
        BoxEvent e = world.Event(1, kind: "made-up");
        (string? Text, bool? Withheld) Told(TokenRights rights)
        {
            IntegrationEvent told = subjects.Now().Tell(new Principal(world.Admin.ToAccessUser(), world.Token(rights).Token.ToApiToken()), e)!;
            return (told.Subject?.Text, told.SubjectWithheld);
        }

        Assert.Equal((null, true), Told(TokenRights.Read));
        Assert.Equal((null, null), Told(TokenRights.Read | TokenRights.Names));
        on = true;
        Assert.Equal((null, true), Told(TokenRights.Read));
        Assert.Equal(0, module.Asked);
        Assert.Equal(("A word", null), Told(TokenRights.Read | TokenRights.Names));
        Assert.Equal(1, module.Asked);
    }

    [Fact]
    public async Task What_no_screen_shows_is_told_nowhere()
    {
        await using IntegrationWorld world = await StartAsync();
        BoxEvent shown = world.Put(world.Event(1));
        BoxEvent weak = world.Put(world.Event(2, data: [(WeakDetections.Data, WeakDetections.Yes)]));
        BoxEvent retired = world.Put(world.Event(3, kind: "appearance"));
        BoxEvent whole = world.Put(world.Event(4, camera: null, kind: SystemEventKinds.StorageProblem, source: EventSources.System));

        // Its data no longer says it was weak; it was all the same.
        world.Events.Update(weak with { Data = new Dictionary<string, string>() });
        HttpClient program = world.Program(TokenRightRules.All);

        Assert.Equal([shown.Id], Ids(await OkAsync(program, "events")));
        Assert.Equal([shown.Id], Ids(await OkAsync(program, $"events?after={Beginning(world)}")));
        string missing = await program.GetStringOfAsync("events/no-such-event");
        foreach (BoxEvent e in new[] { weak, retired, whole })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(program, $"events/{e.Id}")).Status);
            Assert.Equal(missing, await program.GetStringOfAsync($"events/{e.Id}"));
        }
    }

    [Fact]
    public async Task Paging_gives_each_event_once_newest_first()
    {
        await using IntegrationWorld world = await StartAsync();
        BoxEvent[] mine = [.. Enumerable.Range(0, 23).Select(n => world.Put(world.Event(n * 2)))];
        for (int n = 0; n < 23; n++)
        {
            world.Put(world.Event((n * 2) + 1, Two));
        }

        foreach (HttpClient program in new[] { world.Program(TokenRights.Read, One), world.Program(TokenRights.Read) })
        {
            var read = new List<string>();
            string next = $"events?limit=5&camera={One}";
            while (true)
            {
                JsonElement page = await OkAsync(program, next);
                Assert.Equal(["items", "cursor", "more", "oldest"], Fields(page));
                string[] ids = Ids(page);
                read.AddRange(ids);
                Assert.Equal(mine[0].StartUtc, page.GetProperty("oldest").GetDateTimeOffset());
                if (!page.GetProperty("more").GetBoolean())
                {
                    break;
                }

                Assert.Equal(5, ids.Length);
                next = $"events?limit=5&camera={One}&before={ids[^1]}";
            }

            Assert.Equal(mine.Select(e => e.Id).Reverse(), read);
        }

        // A page that is exactly full and the last says so.
        JsonElement full = await OkAsync(world.Program(TokenRights.Read, One), "events?limit=23");
        Assert.Equal((23, false), (Ids(full).Length, full.GetProperty("more").GetBoolean()));
    }

    [Fact]
    public async Task What_changed_is_read_in_pages_of_which_some_are_empty()
    {
        await using IntegrationWorld world = await StartAsync();
        HttpClient program = world.Program(TokenRights.Read, One);
        string start = CursorOf(await OkAsync(program, "events"));
        var mine = new List<string>();
        for (int n = 0; n < 40; n++)
        {
            // Long runs of the other camera's: pages in which the token sees nothing.
            bool other = n % 20 < 15;
            BoxEvent e = world.Put(world.Event(n, other ? Two : One));
            if (!other)
            {
                mine.Add(e.Id);
            }
        }

        var read = new List<string>();
        string cursor = start;
        int empty = 0;
        bool more = true;
        while (more)
        {
            JsonElement page = await OkAsync(program, $"events?limit=5&after={cursor}");
            Assert.NotEqual(cursor, CursorOf(page));
            (cursor, more) = (CursorOf(page), page.GetProperty("more").GetBoolean());
            read.AddRange(Ids(page));
            empty += Ids(page).Length == 0 ? 1 : 0;
        }

        Assert.Equal(mine, read);
        Assert.True(empty > 0, "No page was empty.");

        // Nothing changed since: an empty page has a cursor as well, and it is good for the next.
        JsonElement quiet = await OkAsync(program, $"events?after={cursor}");
        Assert.Equal((0, cursor, false), (Ids(quiet).Length, CursorOf(quiet), quiet.GetProperty("more").GetBoolean()));
    }

    [Fact]
    public async Task What_changed_after_the_list_was_read_is_told_after_its_cursor_and_corrections_of_the_past_with_it()
    {
        await using IntegrationWorld world = await StartAsync();
        BoxEvent car = world.Put(world.Event(1) with { EndUtc = null });
        world.Put(world.Event(2));
        HttpClient program = world.Program(TokenRights.Read);
        string cursor = CursorOf(await OkAsync(program, "events"));

        BoxEvent found = world.Put(world.Event(0, data: [(FoundLater.Data, FoundLater.Yes)]), past: true);
        world.Events.Update(car with { EndUtc = car.StartUtc.AddMinutes(3) });

        JsonElement[] changed = [.. (await OkAsync(program, $"events?after={cursor}")).GetProperty("items").EnumerateArray()];
        Assert.Equal([(found.Id, true), (car.Id, false)], changed.Select(item => (item.GetProperty("id").GetString()!, item.GetProperty("foundLater").GetBoolean())));
        Assert.Equal(car.StartUtc.AddMinutes(3), changed[1].GetProperty("end").GetDateTimeOffset());
    }

    [Fact]
    public async Task The_filters_choose_alike_in_the_list_and_among_the_changes()
    {
        await using IntegrationWorld world = await StartAsync();
        BoxEvent[] all = [world.Put(world.Event(1)), world.Put(world.Event(2, kind: CameraEventKinds.Person)), world.Put(world.Event(3, Two)), world.Put(world.Event(4))];
        HttpClient program = world.Program(TokenRights.Read);
        static string At(DateTimeOffset at) => Uri.EscapeDataString(at.UtcDateTime.ToString("O"));

        (string Filter, int[] Chosen)[] filters =
        [
            ("kind=person", [1]),
            ($"camera={Two}", [2]),
            ($"camera={One}&kind=vehicle", [0, 3]),
            ("kind=nothing-of-the-sort", []),

            // From the moment on, and up to it but not at it.
            ($"from={At(all[1].StartUtc)}", [1, 2, 3]),
            ($"to={At(all[2].StartUtc)}", [0, 1]),
            ($"from={At(all[1].StartUtc)}&to={At(all[3].StartUtc)}&camera={One}", [1]),
        ];
        foreach ((string filter, int[] chosen) in filters)
        {
            string[] expected = [.. chosen.Select(i => all[i].Id)];
            Assert.Equal(expected.Reverse(), Ids(await OkAsync(program, $"events?{filter}")));
            Assert.Equal(expected, Ids(await OkAsync(program, $"events?{filter}&after={Beginning(world)}")));
        }
    }

    [Theory]
    [InlineData("limit=0", "limit")]
    [InlineData("limit=101", "limit")]
    [InlineData("limit=ten", "limit")]
    [InlineData("from=yesterday", "from")]
    [InlineData("to=tomorrow", "to")]
    [InlineData("before=x&after=y", "before")]
    public async Task What_cannot_be_asked_is_refused_by_the_name_of_the_field(string query, string field)
    {
        await using IntegrationWorld world = await StartAsync(modules: false);

        (HttpStatusCode status, JsonElement problem) = await GetAsync(world.Program(TokenRights.Read), $"events?{query}");

        Assert.Equal((HttpStatusCode.UnprocessableEntity, Problems.Validation), (status, problem.GetProperty("type").GetString()));
        Assert.Equal(field, Assert.Single(problem.GetProperty("errors").EnumerateArray()).GetProperty("path").GetString());
    }

    [Fact]
    public async Task A_cursor_that_is_no_place_in_this_journal_is_gone_and_a_fresh_one_comes_with_the_answer()
    {
        await using IntegrationWorld world = await StartAsync();
        world.Put(world.Event(1));
        HttpClient program = world.Program(TokenRights.Read);
        (string journal, long last) = world.Events.Changes();
        string good = new EventCursor(journal, last).ToString();

        foreach (string bad in new[] { new EventCursor("another", 1).ToString(), new EventCursor(journal, last + 1).ToString(), good[..^1], "nonsense", string.Empty })
        {
            (HttpStatusCode status, JsonElement problem) = await GetAsync(program, $"events?after={bad}");
            Assert.Equal((bad, HttpStatusCode.Gone), (bad, status));
            Assert.Equal(Problems.CursorGone, problem.GetProperty("type").GetString());
            Assert.Equal(good, CursorOf(problem));
        }

        // The last number itself is a place in it.
        BoxEvent next = world.Put(world.Event(2));
        Assert.Equal([next.Id], Ids(await OkAsync(program, $"events?after={good}")));
    }

    [Fact]
    public async Task An_empty_page_has_a_cursor_and_names_the_oldest_event_the_token_may_see()
    {
        await using IntegrationWorld world = await StartAsync();
        HttpClient narrow = world.Program(TokenRights.Read, Two, One);
        HttpClient wide = world.Program(TokenRights.Read);
        JsonElement page = await OkAsync(narrow, "events");
        Assert.Equal((0, false, JsonValueKind.Null), (Ids(page).Length, page.GetProperty("more").GetBoolean(), page.GetProperty("oldest").ValueKind));
        Assert.NotNull(EventCursor.Read(CursorOf(page)));

        world.AddCamera("cam-3", "Camera 3");
        world.Put(world.Event(1, camera: null, kind: SystemEventKinds.StorageProblem, source: EventSources.System));
        world.Put(world.Event(2, "cam-3", data: [(WeakDetections.Data, WeakDetections.Yes)]));
        BoxEvent third = world.Put(world.Event(3, "cam-3"));
        BoxEvent second = world.Put(world.Event(4, Two));
        world.Put(world.Event(5));

        // An empty page of a filter names it as well: it is about what is kept, not about what was asked.
        Assert.Equal(second.StartUtc, (await OkAsync(narrow, "events?kind=none")).GetProperty("oldest").GetDateTimeOffset());
        Assert.Equal(third.StartUtc, (await OkAsync(wide, "events")).GetProperty("oldest").GetDateTimeOffset());
        Assert.Equal(third.StartUtc, (await OkAsync(wide, $"events?after={Beginning(world)}")).GetProperty("oldest").GetDateTimeOffset());
    }

    [Fact]
    public async Task A_token_whose_last_camera_was_deleted_sees_no_event_of_any()
    {
        await using IntegrationWorld world = await StartAsync();
        BoxEvent left = world.Put(world.Event(1));
        world.Put(world.Event(2, Two));
        HttpClient program = world.Program(TokenRights.Read, One);
        Assert.Equal([left.Id], Ids(await OkAsync(program, "events")));

        world.Host.Services.GetRequiredService<CameraStore>().Delete(One);

        JsonElement page = await OkAsync(program, "events");
        Assert.Equal((0, JsonValueKind.Null), (Ids(page).Length, page.GetProperty("oldest").ValueKind));
        Assert.Empty(Ids(await OkAsync(program, $"events?after={Beginning(world)}")));
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(program, $"events/{left.Id}")).Status);
        Assert.Empty((await OkAsync(program, "cameras")).GetProperty("items").EnumerateArray());
        Assert.Empty((await OkAsync(program, "me")).GetProperty("cameras").EnumerateArray());
    }

    [Fact]
    public async Task While_the_logs_are_refused_events_answer_503_and_the_rest_answers()
    {
        using var directory = new TempDirectory();
        LogDatabaseGateTests.SeedNewer(Path.Combine(directory.Path, LogDatabase.FileName));
        await using WebApplication app = ControlApp.Build(ControlHostFixture.OptionsFor(directory.Path, withAdmin: true), ControlHostFixture.UseTestServerWithoutNetwork, TextWriter.Null);
        await app.StartAsync();
        UserRecord admin = app.Services.GetRequiredService<AccountStore>().ListUsers()[0];
        (_, string key) = app.Services.GetRequiredService<AccessTokens>().Create("Program", TokenRightRules.All, null, null, admin.Id, admin.Name, out _)!.Value;
        using HttpClient program = app.GetTestClient();
        program.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);

        foreach (string path in new[] { "events", "events/x", $"events?after={new EventCursor("x", 1)}" })
        {
            (HttpStatusCode status, JsonElement problem) = await GetAsync(program, path);
            Assert.Equal((path, HttpStatusCode.ServiceUnavailable, Problems.LogsOff), (path, status, problem.GetProperty("type").GetString()));
        }

        await OkAsync(program, "me");
        await OkAsync(program, "cameras");
    }
}

internal static class RawAnswers
{
    /// <summary>The bytes of an answer, refused or not.</summary>
    public static async Task<string> GetStringOfAsync(this HttpClient program, string path)
    {
        using HttpResponseMessage response = await program.GetAsync($"{Root}/{path}");
        return await response.Content.ReadAsStringAsync();
    }
}
