using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// On a real host: Search's Person and Unknown faces, asked as the filter conditions <c>identity_match</c> and <c>unknown_face</c>
///, a face's claim read by its track for a result, and "Add to list" on any face. Every one goes through
/// <see cref="FaceReaders"/>: the faces feature, and the recordings of the face's camera. Faces are synthetic: placeholder JPEG bytes and
/// made-up unit vectors; no real face or name.
/// </summary>
public sealed class FaceSearchTests
{
    private const string Search = "api/v1/search/events";
    private const string Sightings = "api/v1/faces/sightings";
    private const string People = "api/v1/faces/identities";
    private const string Lists = "api/v1/faces/lists";

    private static async Task<ControlHostFixture> StartAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddSingleton(FacesApiTests.FacesAvailable()));
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { FaceRecognition = true });
        await host.SignInAsync();
        return host;
    }

    private static async Task<HttpClient> UserAsync(ControlHostFixture host, ScopedUser user, byte octet)
    {
        HttpClient client = host.NewBrowser(IPAddress.Parse($"192.0.2.{octet}"));
        await user.SignInAsync(host, client);
        return client;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        using (response)
        {
            Assert.Equal(expected, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
    }

    private static async Task<string> PersonAsync(ControlHostFixture host, string name, string sightingId) =>
        (await Json(await host.Client.PostAsJsonAsync(People, new { name, sightingId }), HttpStatusCode.Created)).GetProperty("id").GetString()!;

    private static async Task<string> ListAsync(ControlHostFixture host, string name) =>
        (await Json(await host.Client.PostAsJsonAsync(Lists, new { name }), HttpStatusCode.Created)).GetProperty("id").GetString()!;

    /// <summary>A face that names no one, as the ingest writes it.</summary>
    private static Dictionary<string, string> Unknown(string? suggested = null)
    {
        var data = new Dictionary<string, string> { [UnknownFaceCondition.DataKey] = "true" };
        if (suggested is not null)
        {
            data[FaceIngest.SuggestionData] = JsonSerializer.Serialize(new { identityId = suggested, name = "Person A", confidence = 0.6, method = "face" });
        }

        return data;
    }

    private static string EventOf(string track) => EnrichmentIngest.EventIdOf("faces", track);

    private static async Task<string[]> Found(HttpClient client, string query)
    {
        JsonElement page = await client.GetFromJsonAsync<JsonElement>($"{Search}?{query}");
        return [.. page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("event").GetProperty("id").GetString()!)];
    }

    private static Task<HttpResponseMessage> AddToList(HttpClient client, string sighting, object body) =>
        client.PostAsJsonAsync($"{Sightings}/{sighting}/lists", body);

    // ---------- Search ----------

    [Fact]
    public async Task The_person_filter_finds_the_faces_that_named_them_never_a_suggestion_or_another_person()
    {
        await using ControlHostFixture host = await StartAsync();
        string a = await PersonAsync(host, "Person A", FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1), ago: TimeSpan.FromHours(2)));
        string b = await PersonAsync(host, "Person B", FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(2), ago: TimeSpan.FromHours(2)));
        string namedA = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1, 0.1), ago: TimeSpan.FromMinutes(30));
        string namedB = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(2, 0.1), ago: TimeSpan.FromMinutes(20));
        string suggested = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1, 0.3), ago: TimeSpan.FromMinutes(10));
        string unknown = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(5), ago: TimeSpan.FromMinutes(5));
        FaceSightingsApiTests.FaceEvent(host, namedA, FaceSightingsApiTests.Named(a));
        FaceSightingsApiTests.FaceEvent(host, namedB, FaceSightingsApiTests.Named(b));
        FaceSightingsApiTests.FaceEvent(host, suggested, Unknown(a));
        FaceSightingsApiTests.FaceEvent(host, unknown, Unknown());

        Assert.Equal([EventOf(namedA)], await Found(host.Client, $"person={a}"));
        Assert.Equal([EventOf(namedB), EventOf(namedA)], await Found(host.Client, $"person={a}&person={b}"));
        Assert.Equal([EventOf(unknown), EventOf(suggested)], await Found(host.Client, "unknownFaces=true"));
        // Both asked: a person or an unknown face, never both at once (which no face can be).
        Assert.Equal([EventOf(unknown), EventOf(suggested), EventOf(namedB)], await Found(host.Client, $"person={b}&unknownFaces=true"));
    }

    [Fact]
    public async Task The_person_filter_finds_nothing_without_the_faces_feature_and_never_tells_a_person_the_asker_is_not_shown()
    {
        await using ControlHostFixture host = await StartAsync();
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("yard", new SettingsLayer { FaceRecognition = true });
        string yardPerson = await PersonAsync(host, "Person B", FaceSightingsApiTests.Track(host, "yard", FaceSightingsApiTests.FaceOf(2)));
        string gatePerson = await PersonAsync(host, "Person A", FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1)));

        // She views a module that names known things, not the one this person is of: the same nothing as a made-up id finds. A face of no one is of
        // the faces module alone, and someone who views no module that names anything is refused, whatever they asked.
        HttpClient eve = await UserAsync(host, ScopedUser.ViewOnly("eve", "gate", "yard"), 101);
        JsonElement hers = await Json(await eve.GetAsync($"{Search}?person={gatePerson}"), HttpStatusCode.OK);
        Assert.Equal((await Json(await eve.GetAsync($"{Search}?person=no-such-person"), HttpStatusCode.OK)).ToString(), hers.ToString());
        Assert.Empty(hers.GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await eve.GetAsync($"{Search}?unknownFaces=true")).StatusCode);
        HttpClient none = await UserAsync(host, ScopedUser.ViewOnly("none", "gate", "yard") with
        {
            Features = new Dictionary<string, FeatureLevel> { ["faces"] = FeatureLevel.None, ["plates"] = FeatureLevel.None },
        }, 100);
        Assert.Equal(HttpStatusCode.Forbidden, (await none.GetAsync($"{Search}?person={gatePerson}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await none.GetAsync($"{Search}?person=no-such-person")).StatusCode);

        // A person whose only picture is from a camera the asker may not watch finds nothing, as a made-up id does: the same answer.
        HttpClient gina = await UserAsync(host, ScopedUser.ViewOnly("gina", "gate") with { Features = FaceAccessTests.Views }, 102);
        using HttpResponseMessage hidden = await gina.GetAsync($"{Search}?person={yardPerson}");
        using HttpResponseMessage madeUp = await gina.GetAsync($"{Search}?person=no-such-person");
        Assert.Equal(HttpStatusCode.OK, hidden.StatusCode);
        Assert.Equal(HttpStatusCode.OK, madeUp.StatusCode);
        Assert.Equal(0, (await hidden.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").GetArrayLength());
        Assert.Equal(0, (await madeUp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.OK, (await gina.GetAsync($"{Search}?person={gatePerson}")).StatusCode);
    }

    [Fact]
    public async Task While_its_module_is_off_a_hidden_person_still_answers_as_a_made_up_id()
    {
        await using ControlHostFixture host = await StartAsync();
        SettingsStore settings = host.Services.GetRequiredService<SettingsStore>();
        settings.SaveCamera("yard", new SettingsLayer { FaceRecognition = true });
        string yardPerson = await PersonAsync(host, "Person B", FaceSightingsApiTests.Track(host, "yard", FaceSightingsApiTests.FaceOf(2)));
        settings.SaveCamera("yard", new SettingsLayer { FaceRecognition = false, Plates = true });
        settings.SaveCamera("gate", new SettingsLayer { FaceRecognition = false, Plates = true });
        HttpClient gina = await UserAsync(host, ScopedUser.ViewOnly("gina", "gate") with { Features = FaceAccessTests.Views }, 102);

        JsonElement madeUp = await Json(await gina.GetAsync($"{Search}?person=no-such-person"), HttpStatusCode.OK);
        JsonElement hidden = await Json(await gina.GetAsync($"{Search}?person={yardPerson}"), HttpStatusCode.OK);

        Assert.Equal(madeUp.ToString(), hidden.ToString());
        // Who is shown the person is told that the module is off.
        await Json(await host.Client.GetAsync($"{Search}?person={yardPerson}"), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_search_by_a_face_list_finds_its_matches_only_on_cameras_whose_recordings_the_asker_may_watch()
    {
        await using ControlHostFixture host = await StartAsync();
        string staff = await ListAsync(host, "Staff");
        string track = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1), ago: TimeSpan.FromMinutes(5));
        FaceSightingsApiTests.FaceEvent(host, track, new Dictionary<string, string> { [ListMatchCondition.DataKey] = JsonSerializer.Serialize(new[] { staff }) });
        HttpClient watches = await UserAsync(host, ScopedUser.ViewOnly("watches", "gate") with { Features = FaceAccessTests.Views }, 103);
        HttpClient live = await UserAsync(host, ScopedUser.LiveOnly("live", "gate") with { Features = FaceAccessTests.Views }, 104);

        Assert.Equal([EventOf(track)], await Found(host.Client, $"list={staff}"));
        Assert.Equal([EventOf(track)], await Found(watches, $"list={staff}"));
        Assert.Empty(await Found(live, $"list={staff}"));

        // A list that is deleted is still in someone's address: it finds no more than it did.
        HttpClient liveOfBoth = await UserAsync(host, ScopedUser.LiveOnly("both", "gate") with
        {
            Features = new Dictionary<string, FeatureLevel> { ["faces"] = FeatureLevel.View, ["plates"] = FeatureLevel.View },
        }, 105);
        Assert.True(host.Services.GetRequiredService<ListStore>().Delete(staff));
        Assert.Equal([EventOf(track)], await Found(host.Client, $"list={staff}"));
        Assert.Empty(await Found(liveOfBoth, $"list={staff}"));
    }

    [Fact]
    public async Task Person_and_unknown_faces_while_face_recognition_is_off_are_refused_as_the_module_off()
    {
        await using ControlHostFixture host = await StartAsync();
        string a = await PersonAsync(host, "Person A", FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1)));
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { FaceRecognition = false });

        foreach (string query in new[] { $"person={a}", "unknownFaces=true" })
        {
            JsonElement problem = await Json(await host.Client.GetAsync($"{Search}?{query}"), HttpStatusCode.Conflict);
            Assert.Equal("urn:bullseye:problem:module-off", problem.GetProperty("type").GetString());
            Assert.Equal("faces", problem.GetProperty("module").GetString());
        }
    }

    [Fact]
    public async Task A_search_that_still_asks_a_deleted_person_finds_the_others_and_never_fails()
    {
        // The Events address keeps its people (a bookmark, Back): one deleted since must not turn the whole search into an error.
        await using ControlHostFixture host = await StartAsync();
        string a = await PersonAsync(host, "Person A", FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1), ago: TimeSpan.FromHours(2)));
        string b = await PersonAsync(host, "Person B", FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(2), ago: TimeSpan.FromHours(2)));
        string namedA = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1, 0.1), ago: TimeSpan.FromMinutes(30));
        FaceSightingsApiTests.FaceEvent(host, namedA, FaceSightingsApiTests.Named(a));

        using HttpResponseMessage deleted = await host.Client.DeleteAsync($"{People}/{b}?confirm={b}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        Assert.Equal([EventOf(namedA)], await Found(host.Client, $"person={a}&person={b}"));
        Assert.Empty(await Found(host.Client, $"person={b}"));
    }

    [Fact]
    public async Task A_person_named_on_a_face_of_a_camera_the_asker_may_watch_is_shown_to_them()
    {
        // A person named on a face is visible to anyone who may read that face's camera, as the face's claim is. Person B
        // was enrolled from the yard only; once a gate face names them, Gina (gate only) may ask for them, and finds the gate's faces only.
        await using ControlHostFixture host = await StartAsync();
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("yard", new SettingsLayer { FaceRecognition = true });
        string yardPerson = await PersonAsync(host, "Person B", FaceSightingsApiTests.Track(host, "yard", FaceSightingsApiTests.FaceOf(2), ago: TimeSpan.FromHours(2)));
        HttpClient gina = await UserAsync(host, ScopedUser.ViewOnly("gina", "gate") with { Features = FaceAccessTests.Views }, 109);
        Assert.Empty(await Found(gina, $"person={yardPerson}"));

        string onYard = FaceSightingsApiTests.Track(host, "yard", FaceSightingsApiTests.FaceOf(2, 0.1), ago: TimeSpan.FromMinutes(30));
        FaceSightingsApiTests.FaceEvent(host, onYard, FaceSightingsApiTests.Named(yardPerson));
        // Named on a camera Gina may not watch: still no one to her, so nothing is found.
        Assert.Empty(await Found(gina, $"person={yardPerson}"));

        string onGate = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(2, 0.1), ago: TimeSpan.FromMinutes(20));
        FaceSightingsApiTests.FaceEvent(host, onGate, FaceSightingsApiTests.Named(yardPerson));
        Assert.Equal([EventOf(onGate)], await Found(gina, $"person={yardPerson}"));
    }

    [Fact]
    public async Task Faces_are_found_only_on_cameras_whose_recordings_the_asker_may_watch()
    {
        await using ControlHostFixture host = await StartAsync();
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("yard", new SettingsLayer { FaceRecognition = true });
        string person = await PersonAsync(host, "Person A", FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1), ago: TimeSpan.FromHours(2)));
        string onGate = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1, 0.1), ago: TimeSpan.FromMinutes(30));
        string onYard = FaceSightingsApiTests.Track(host, "yard", FaceSightingsApiTests.FaceOf(1, 0.1), ago: TimeSpan.FromMinutes(20));
        string unknownOnGate = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(5), ago: TimeSpan.FromMinutes(10));
        FaceSightingsApiTests.FaceEvent(host, onGate, FaceSightingsApiTests.Named(person));
        FaceSightingsApiTests.FaceEvent(host, onYard, FaceSightingsApiTests.Named(person));
        FaceSightingsApiTests.FaceEvent(host, unknownOnGate, Unknown());

        HttpClient gina = await UserAsync(host, ScopedUser.ViewOnly("gina", "gate") with { Features = FaceAccessTests.Views }, 103);
        Assert.Equal([EventOf(onGate)], await Found(gina, $"person={person}"));

        // Live only sees the gate's events but not its recordings: no face of it, named or not.
        HttpClient lou = await UserAsync(host, ScopedUser.LiveOnly("lou", "gate", "yard") with { Features = FaceAccessTests.Views }, 104);
        Assert.Empty(await Found(lou, "unknownFaces=true"));
    }

    [Fact]
    public async Task A_result_s_claim_is_read_by_its_track_only_on_cameras_the_reader_may_watch()
    {
        await using ControlHostFixture host = await StartAsync();
        string person = await PersonAsync(host, "Person A", FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1), ago: TimeSpan.FromHours(2)));
        string onGate = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1, 0.1), ago: TimeSpan.FromMinutes(30));
        string onYard = FaceSightingsApiTests.Track(host, "yard", FaceSightingsApiTests.FaceOf(1, 0.1), ago: TimeSpan.FromMinutes(20));
        string other = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(5), ago: TimeSpan.FromMinutes(10));
        FaceSightingsApiTests.FaceEvent(host, onGate, FaceSightingsApiTests.Named(person));
        FaceSightingsApiTests.FaceEvent(host, onYard, FaceSightingsApiTests.Named(person));
        FaceSightingsApiTests.FaceEvent(host, other, Unknown());

        JsonElement page = await host.Client.GetFromJsonAsync<JsonElement>($"{Sightings}?object={onGate}&object={onYard}");
        Assert.Equal([onYard, onGate], page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("objectId").GetString()));
        Assert.Equal(JsonValueKind.Null, page.GetProperty("next").ValueKind);

        HttpClient gina = await UserAsync(host, ScopedUser.ViewOnly("gina", "gate") with { Features = FaceAccessTests.Views }, 105);
        JsonElement mine = await gina.GetFromJsonAsync<JsonElement>($"{Sightings}?object={onGate}&object={onYard}");
        JsonElement only = Assert.Single(mine.GetProperty("items").EnumerateArray());
        Assert.Equal("Person A", only.GetProperty("identity").GetProperty("name").GetString());
        Assert.Equal("likely", only.GetProperty("word").GetString());

        string many = string.Join('&', Enumerable.Range(0, FaceSightings.PageSize + 1).Select(n => $"object=o{n}"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.GetAsync($"{Sightings}?{many}")).StatusCode);
    }

    // ---------- Saved filters (face conditions everywhere) ----------

    private const string Filters = "api/v1/filters";

    private static object FilterOf(string name, string visibility, params object[] all) =>
        new { name, visibility, conditions = new { version = 1, all } };

    private static object PersonIs(params string[] identities) => new { kind = "identity_match", identities };

    private static readonly object UnknownFace = new { kind = "unknown_face" };

    private static readonly string[] GateOnly = ["gate"];

    private static async Task<string> FilterAsync(HttpClient client, object filter) =>
        (await Json(await client.PostAsJsonAsync(Filters, filter), HttpStatusCode.Created)).GetProperty("id").GetString()!;

    private static async Task<int> PreviewCount(HttpClient client, string filter) =>
        (await Json(await client.GetAsync($"{Filters}/{filter}/preview"), HttpStatusCode.OK)).GetProperty("count").GetInt32();

    /// <summary>Person A, named on a gate face and on a yard face, and an unknown face on each camera; faces on both cameras.</summary>
    private static async Task<(string Person, string NamedGate, string NamedYard, string UnknownGate, string UnknownYard)> FacesOnBothAsync(ControlHostFixture host)
    {
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("yard", new SettingsLayer { FaceRecognition = true });
        string person = await PersonAsync(host, "Person A", FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1), ago: TimeSpan.FromHours(2)));
        string namedGate = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1, 0.1), ago: TimeSpan.FromMinutes(40));
        string namedYard = FaceSightingsApiTests.Track(host, "yard", FaceSightingsApiTests.FaceOf(1, 0.1), ago: TimeSpan.FromMinutes(30));
        string unknownGate = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(5), ago: TimeSpan.FromMinutes(20));
        string unknownYard = FaceSightingsApiTests.Track(host, "yard", FaceSightingsApiTests.FaceOf(6), ago: TimeSpan.FromMinutes(10));
        FaceSightingsApiTests.FaceEvent(host, namedGate, FaceSightingsApiTests.Named(person));
        FaceSightingsApiTests.FaceEvent(host, namedYard, FaceSightingsApiTests.Named(person));
        FaceSightingsApiTests.FaceEvent(host, unknownGate, Unknown());
        FaceSightingsApiTests.FaceEvent(host, unknownYard, Unknown());
        return (person, namedGate, namedYard, unknownGate, unknownYard);
    }

    [Fact]
    public async Task A_saved_filter_of_a_deleted_person_keeps_their_id_and_finds_nothing()
    {
        // PR 486 review: the condition is kept (taking it out could widen the filter to anyone); the id it holds matches no face.
        await using ControlHostFixture host = await StartAsync();
        (string person, _, _, _, _) = await FacesOnBothAsync(host);
        string filter = await FilterAsync(host.Client, FilterOf("Person A", "private", PersonIs(person)));
        Assert.Equal(2, (await Found(host.Client, $"filter={filter}")).Length);

        using HttpResponseMessage deleted = await host.Client.DeleteAsync($"{People}/{person}?confirm={person}");

        Assert.Equal(System.Net.HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty(await Found(host.Client, $"filter={filter}"));
        Assert.Equal(0, await PreviewCount(host.Client, filter));
        Assert.Contains(person, (await host.Client.GetStringAsync($"{Filters}/{filter}")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_saved_filter_holds_a_person_and_an_unknown_face_and_finds_faces_only_on_cameras_its_reader_may_watch()
    {
        await using ControlHostFixture host = await StartAsync();
        (string person, string namedGate, string namedYard, string unknownGate, _) = await FacesOnBothAsync(host);

        string admins = await FilterAsync(host.Client, FilterOf("Person A", "private", PersonIs(person)));
        Assert.Equal([EventOf(namedYard), EventOf(namedGate)], await Found(host.Client, $"filter={admins}"));
        Assert.Equal(2, await PreviewCount(host.Client, admins));

        // Gina watches the gate only: her own filter of the same person, and an unknown face, finds the gate's faces alone.
        HttpClient gina = await UserAsync(host, ScopedUser.ViewOnly("gina", "gate") with { Features = FaceAccessTests.Views }, 110);
        string hers = await FilterAsync(gina, FilterOf("Faces", "private", new { kind = "any_of", groups = new[] { new[] { PersonIs(person) }, new[] { UnknownFace } } }));
        Assert.Equal([EventOf(unknownGate), EventOf(namedGate)], await Found(gina, $"filter={hers}"));
        Assert.Equal(2, await PreviewCount(gina, hers));
    }

    [Fact]
    public async Task A_public_face_filter_finds_no_face_for_a_reader_without_the_faces_feature_or_the_recordings_and_never_errors()
    {
        await using ControlHostFixture host = await StartAsync();
        (string person, _, _, _, _) = await FacesOnBothAsync(host);
        string shared = await FilterAsync(host.Client, FilterOf("Faces", "public", new { kind = "any_of", groups = new[] { new[] { PersonIs(person) }, new[] { UnknownFace } } }));

        // Eve sees every camera's recordings but has no faces feature; Lou has the feature but sees the cameras live only.
        HttpClient eve = await UserAsync(host, ScopedUser.ViewOnly("eve", "gate", "yard"), 111);
        HttpClient lou = await UserAsync(host, ScopedUser.LiveOnly("lou", "gate", "yard") with { Features = FaceAccessTests.Views }, 112);
        foreach (HttpClient reader in new[] { eve, lou })
        {
            Assert.Empty(await Found(reader, $"filter={shared}"));
            Assert.Equal(0, await PreviewCount(reader, shared));
            using HttpResponseMessage feed = await reader.GetAsync($"api/v1/feed?filter={shared}");
            Assert.Equal(HttpStatusCode.OK, feed.StatusCode);
        }
    }

    [Fact]
    public async Task A_draft_s_preview_and_a_change_read_a_person_inside_an_any_of_and_one_the_writer_is_not_shown_is_cut_from_it_and_refused_by_a_save()
    {
        await using ControlHostFixture host = await StartAsync();
        (string person, _, _, _, _) = await FacesOnBothAsync(host);
        string other = await PersonAsync(host, "Person B", FaceSightingsApiTests.Track(host, "yard", FaceSightingsApiTests.FaceOf(2), ago: TimeSpan.FromHours(3)));
        HttpClient gina = await UserAsync(host, ScopedUser.ViewOnly("gina", "gate") with { Features = FaceAccessTests.Views }, 113);
        object nested = new { kind = "any_of", groups = new[] { new[] { PersonIs(person) }, new[] { new { kind = "mode", include = new[] { "away" }, leaveOut = Array.Empty<string>() } as object } } };

        // The draft's preview: the person inside an any_of, read on the gate only.
        JsonElement draft = await Json(await gina.PostAsJsonAsync($"{Filters}/preview", new { conditions = new { version = 1, all = new[] { nested } } }), HttpStatusCode.OK);
        Assert.Equal(1, draft.GetProperty("count").GetInt32());

        string id = await FilterAsync(gina, FilterOf("Faces", "private", UnknownFace));
        Assert.Equal(HttpStatusCode.OK, (await gina.PutAsJsonAsync($"{Filters}/{id}", FilterOf("Faces", "private", nested))).StatusCode);
        Assert.Equal(1, await PreviewCount(gina, id));

        // Person B is named on no face Gina may watch, and none of their pictures is hers: answered as a made-up id on save.
        object hidden = new { kind = "any_of", groups = new[] { new[] { PersonIs(other) }, new[] { UnknownFace } } };
        using HttpResponseMessage refused = await gina.PutAsJsonAsync($"{Filters}/{id}", FilterOf("Faces", "private", hidden));
        using HttpResponseMessage madeUp = await gina.PostAsJsonAsync(Filters, FilterOf("Faces", "private", PersonIs("no-such-person")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, madeUp.StatusCode);
        Assert.Equal((await madeUp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").ToString(),
            (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").ToString());
        // A draft is read as the saved filter would be: the rest of it, and nothing of Person B.
        JsonElement rest = await Json(await gina.PostAsJsonAsync($"{Filters}/preview", new { conditions = new { version = 1, all = new[] { hidden } } }), HttpStatusCode.OK);
        JsonElement unknownOnly = await Json(await gina.PostAsJsonAsync($"{Filters}/preview", new { conditions = new { version = 1, all = new[] { UnknownFace } } }), HttpStatusCode.OK);
        Assert.Equal(1, unknownOnly.GetProperty("count").GetInt32());
        Assert.Equal(unknownOnly.ToString(), rest.ToString());

        // A rename keeps the stored person, asked of no one again.
        Assert.Equal(HttpStatusCode.OK, (await gina.PutAsJsonAsync($"{Filters}/{id}", new { name = "Renamed" })).StatusCode);
    }

    [Fact]
    public async Task A_saved_face_filter_whose_owner_lost_the_faces_feature_keeps_working_and_finds_no_face()
    {
        await using ControlHostFixture host = await StartAsync();
        (string person, _, _, _, _) = await FacesOnBothAsync(host);
        HttpClient gina = host.NewBrowser(IPAddress.Parse("192.0.2.114"));
        string user = await (ScopedUser.ViewOnly("gina", "gate") with { Features = FaceAccessTests.Views }).SignInAsync(host, gina);
        string id = await FilterAsync(gina, FilterOf("Faces", "private", new { kind = "any_of", groups = new[] { new[] { PersonIs(person) }, new[] { UnknownFace } } }));
        Assert.Equal(2, await PreviewCount(gina, id));

        // A change of access ends her sessions: she signs in again.
        host.Services.GetRequiredService<AccountStore>().UpdateUser(user, new UserChange(Features: new Dictionary<string, FeatureLevel?> { ["faces"] = FeatureLevel.None }));
        gina = host.NewBrowser(IPAddress.Parse("192.0.2.115"));
        (await gina.PostAsJsonAsync("api/v1/session", new { username = "gina", password = "another-long-enough-password" })).EnsureSuccessStatusCode();

        Assert.Equal(0, await PreviewCount(gina, id));
        Assert.Empty(await Found(gina, $"filter={id}"));
        Assert.Equal(HttpStatusCode.OK, (await gina.GetAsync($"{Filters}/{id}")).StatusCode);
    }

    [Fact]
    public async Task A_rule_on_a_filter_holding_a_face_condition_is_refused_with_its_reason()
    {
        // Rules act for everyone and read the detection track, not the face: until they read faces per viewer, a filter that holds a person or
        // an unknown face takes no urgency, keep-footage or follow rule, and a filter with a rule takes no face condition.
        await using ControlHostFixture host = await StartAsync();
        (string person, _, _, _, _) = await FacesOnBothAsync(host);
        string faces = await FilterAsync(host.Client, FilterOf("Faces", "public", new { kind = "any_of", groups = new[] { new[] { PersonIs(person) }, new[] { UnknownFace } } }));

        foreach (object rule in new object[] { new { kind = "keep_footage" }, new { kind = "urgency", @params = new { level = "critical" } } })
        {
            using HttpResponseMessage refused = await host.Client.PostAsJsonAsync($"{Filters}/{faces}/rules", rule);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            Assert.Contains("face", await refused.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        }

        Assert.Empty((await Json(await host.Client.GetAsync($"{Filters}/{faces}/rules"), HttpStatusCode.OK)).EnumerateArray());

        string plain = await FilterAsync(host.Client, FilterOf("Gate", "public", new { kind = "camera", include = GateOnly, leaveOut = Array.Empty<string>() }));
        Assert.Equal(HttpStatusCode.Created, (await host.Client.PostAsJsonAsync($"{Filters}/{plain}/rules", new { kind = "keep_footage" })).StatusCode);
        using HttpResponseMessage withFace = await host.Client.PutAsJsonAsync($"{Filters}/{plain}", FilterOf("Gate", "public", PersonIs(person)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, withFace.StatusCode);
        Assert.Contains("face", await withFace.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_face_filter_s_follow_rule_is_refused_on_the_camera_s_route_too()
    {
        await using ControlHostFixture host = await StartAsync();
        (string person, _, _, _, _) = await FacesOnBothAsync(host);
        string faces = await FilterAsync(host.Client, FilterOf("Faces", "public", PersonIs(person)));

        using HttpResponseMessage refused = await host.Client.PutAsJsonAsync("api/v1/devices/gate/ptz/follow/rule", new { filterId = faces });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("face", await refused.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_rule_kept_on_a_face_filter_may_only_be_turned_off_or_deleted()
    {
        // A rule from before face filters refused them: it may go off and go, never come back on or change.
        await using ControlHostFixture host = await StartAsync();
        (string person, _, _, _, _) = await FacesOnBothAsync(host);
        string id = await FilterAsync(host.Client, FilterOf("Gate", "public", new { kind = "camera", include = GateOnly, leaveOut = Array.Empty<string>() }));
        string rule = (await Json(await host.Client.PostAsJsonAsync($"{Filters}/{id}/rules", new { kind = "urgency", @params = new { level = "important" } }),
            HttpStatusCode.Created)).GetProperty("id").GetString()!;
        FilterStore filters = host.Services.GetRequiredService<FilterStore>();
        (Filter? changed, _) = filters.Change(id, "Gate", new FilterConditions([new IdentityMatchCondition([person])]), FilterVisibility.Public);
        Assert.NotNull(changed);

        foreach (object change in new object[] { new { on = true }, new { @params = new { level = "critical" } } })
        {
            using HttpResponseMessage refused = await host.Client.PutAsJsonAsync($"{Filters}/{id}/rules/{rule}", change);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            Assert.Contains("face", await refused.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(HttpStatusCode.OK, (await host.Client.PutAsJsonAsync($"{Filters}/{id}/rules/{rule}", new { on = false })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PutAsJsonAsync($"{Filters}/{id}/rules/{rule}", new { on = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"{Filters}/{id}/rules/{rule}")).StatusCode);
    }

    /// <summary>What a stopped delete of Person X leaves: no person, no picture, and faces still naming X on the gate and the yard.</summary>
    private static async Task<(string Person, string OnYard)> HalfDeletedAsync(ControlHostFixture host)
    {
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("yard", new SettingsLayer { FaceRecognition = true });
        string x = await PersonAsync(host, "Person X", FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(7), ago: TimeSpan.FromHours(2)));
        string onGate = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(7, 0.1), ago: TimeSpan.FromMinutes(30));
        string onYard = FaceSightingsApiTests.Track(host, "yard", FaceSightingsApiTests.FaceOf(7, 0.1), ago: TimeSpan.FromMinutes(20));
        FaceSightingsApiTests.FaceEvent(host, onGate, FaceSightingsApiTests.Named(x));
        FaceSightingsApiTests.FaceEvent(host, onYard, FaceSightingsApiTests.Named(x));
        host.Services.GetRequiredService<FaceSampleStore>().DeleteIdentity(x);
        host.Services.GetRequiredService<IdentityStore>().Delete(x);
        Assert.Null(host.Services.GetRequiredService<IdentityStore>().Get(x));
        return (x, onYard);
    }

    [Fact]
    public async Task What_a_stopped_delete_left_is_not_deleted_by_a_manager_of_some_cameras()
    {
        // The faces naming X on the gate do not make X "shown" once X is no person: only someone who sees every camera finishes the delete.
        await using ControlHostFixture host = await StartAsync();
        (string x, string onYard) = await HalfDeletedAsync(host);
        HttpClient max = await UserAsync(host, ScopedUser.ViewOnly("max", "gate") with { Features = FaceAccessTests.Manages }, 120);

        Assert.Equal(HttpStatusCode.NotFound, (await max.DeleteAsync($"{People}/{x}?confirm={x}")).StatusCode);
        Assert.NotEmpty(host.Services.GetRequiredService<EnrichmentStore>().ForObject(onYard, "faces"));

        string staff = await ListAsync(host, "Staff");
        Assert.Equal(HttpStatusCode.NotFound, (await max.DeleteAsync($"{Lists}/{staff}/members/{x}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await max.GetAsync($"{People}/{x}")).StatusCode);
    }

    [Fact]
    public async Task The_people_list_shows_a_person_named_on_a_readable_camera_once_and_not_one_named_elsewhere()
    {
        await using ControlHostFixture host = await StartAsync();
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("yard", new SettingsLayer { FaceRecognition = true });
        string a = await PersonAsync(host, "Person A", FaceSightingsApiTests.Track(host, "yard", FaceSightingsApiTests.FaceOf(1), ago: TimeSpan.FromHours(2)));
        string b = await PersonAsync(host, "Person B", FaceSightingsApiTests.Track(host, "yard", FaceSightingsApiTests.FaceOf(2), ago: TimeSpan.FromHours(2)));
        foreach (int n in Enumerable.Range(0, 3))
        {
            string onGate = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1, 0.1 + (n * 0.01)), ago: TimeSpan.FromMinutes(30 - n));
            FaceSightingsApiTests.FaceEvent(host, onGate, FaceSightingsApiTests.Named(a));
        }

        string onYard = FaceSightingsApiTests.Track(host, "yard", FaceSightingsApiTests.FaceOf(2, 0.1), ago: TimeSpan.FromMinutes(5));
        FaceSightingsApiTests.FaceEvent(host, onYard, FaceSightingsApiTests.Named(b));
        HttpClient gina = await UserAsync(host, ScopedUser.ViewOnly("gina", "gate") with { Features = FaceAccessTests.Views }, 119);

        JsonElement people = await Json(await gina.GetAsync(People), HttpStatusCode.OK);
        Assert.Equal(["Person A"], people.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()));
        Assert.Equal(HttpStatusCode.OK, (await gina.GetAsync($"{People}/{a}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await gina.GetAsync($"{People}/{b}")).StatusCode);
    }

    // ---------- Add to list ----------

    [Fact]
    public async Task Adding_an_unknown_face_to_a_list_enrols_a_new_person_with_its_camera_audited_once()
    {
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        string staff = await ListAsync(host, "Staff");
        string face = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(3));
        FaceSightingsApiTests.FaceEvent(host, face, Unknown());

        JsonElement made = await Json(await AddToList(host.Client, face, new { name = "Person C", listIds = new[] { staff } }), HttpStatusCode.Created);
        string id = made.GetProperty("id").GetString()!;
        Assert.Equal(["Staff"], made.GetProperty("lists").EnumerateArray().Select(list => list.GetProperty("name").GetString()));
        FaceSample sample = Assert.Single(host.Services.GetRequiredService<FaceSampleStore>().Samples(id));
        Assert.Equal(face, sample.SourceObjectId);
        Assert.Equal("gate", sample.CameraId);

        // The same request again (a double submit) is the same person, with nothing added or audited twice.
        JsonElement again = await Json(await AddToList(host.Client, face, new { name = "Person C", listIds = new[] { staff } }), HttpStatusCode.Created);
        Assert.Equal(id, again.GetProperty("id").GetString());
        Assert.Single(host.Services.GetRequiredService<IdentityStore>().List("faces", "person"));
        Assert.Single(host.Services.GetRequiredService<FaceSampleStore>().Samples(id));

        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Single(audit, entry => entry.Action == "identity_changed" && entry.Target == AuditTargets.Identity(id));
        Assert.Single(audit, entry => entry.Action == "list_changed" && entry.Target == AuditTargets.Identity(id) && entry.Description.Contains($"put {AuditTargets.Placeholder} on the list Staff", StringComparison.Ordinal));
        Assert.DoesNotContain("Person C", host.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_face_named_as_someone_asks_first_then_adds_to_them_or_makes_a_new_person()
    {
        await using ControlHostFixture host = await StartAsync();
        string staff = await ListAsync(host, "Staff");
        string person = await PersonAsync(host, "Person A", FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1), ago: TimeSpan.FromHours(2)));
        string named = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1, 0.1));
        FaceSightingsApiTests.FaceEvent(host, named, FaceSightingsApiTests.Named(person));

        // Never merged silently: 409 naming the person, and nothing changed.
        JsonElement asked = await Json(await AddToList(host.Client, named, new { name = "Someone", listIds = new[] { staff } }), HttpStatusCode.Conflict);
        Assert.Equal(person, asked.GetProperty("linkedPerson").GetProperty("id").GetString());
        Assert.Equal("Person A", asked.GetProperty("linkedPerson").GetProperty("name").GetString());
        Assert.Single(host.Services.GetRequiredService<FaceSampleStore>().Samples(person));

        JsonElement added = await Json(await AddToList(host.Client, named, new { listIds = new[] { staff }, resolve = "addToExisting", identityId = person }), HttpStatusCode.OK);
        Assert.Equal(person, added.GetProperty("id").GetString());
        Assert.Equal(["Staff"], added.GetProperty("lists").EnumerateArray().Select(list => list.GetProperty("name").GetString()));
        Assert.Equal(2, host.Services.GetRequiredService<FaceSampleStore>().Samples(person).Count);

        // Asked again, the face is already theirs: the same person, no third sample.
        await Json(await AddToList(host.Client, named, new { listIds = new[] { staff }, resolve = "addToExisting", identityId = person }), HttpStatusCode.OK);
        Assert.Equal(2, host.Services.GetRequiredService<FaceSampleStore>().Samples(person).Count);

        string other = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1, 0.2));
        FaceSightingsApiTests.FaceEvent(host, other, FaceSightingsApiTests.Named(person));
        JsonElement made = await Json(await AddToList(host.Client, other, new { name = "Person D", listIds = new[] { staff }, resolve = "newPerson" }),
            HttpStatusCode.Created);
        Assert.NotEqual(person, made.GetProperty("id").GetString());
        Assert.Equal("Person D", made.GetProperty("name").GetString());
    }

    [Fact]
    public async Task Adding_to_a_list_needs_manage_and_the_face_s_camera_and_a_small_face_only_links()
    {
        await using ControlHostFixture host = await StartAsync();
        string staff = await ListAsync(host, "Staff");
        string yard = FaceSightingsApiTests.Track(host, "yard", FaceSightingsApiTests.FaceOf(3));
        string gate = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(4));
        FaceSightingsApiTests.FaceEvent(host, yard, Unknown());
        FaceSightingsApiTests.FaceEvent(host, gate, Unknown());
        object body = new { name = "Person C", listIds = new[] { staff } };

        HttpClient vic = await UserAsync(host, ScopedUser.ViewOnly("vic", "gate", "yard") with { Features = FaceAccessTests.Views }, 106);
        Assert.Equal(HttpStatusCode.Forbidden, (await AddToList(vic, gate, body)).StatusCode);

        HttpClient max = await UserAsync(host, ScopedUser.ViewOnly("max", "gate") with { Features = FaceAccessTests.Manages }, 107);
        Assert.Equal(HttpStatusCode.NotFound, (await AddToList(max, yard, body)).StatusCode);
        Assert.Empty(host.Services.GetRequiredService<IdentityStore>().List("faces", "person"));

        // A face too small to name only links a track: never enrolled, and no one is left behind.
        string small = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(6), small: true);
        FaceSightingsApiTests.FaceEvent(host, small, Unknown());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await AddToList(host.Client, small, body)).StatusCode);
        Assert.Empty(host.Services.GetRequiredService<IdentityStore>().List("faces", "person"));

        Assert.Equal(HttpStatusCode.Created, (await AddToList(max, gate, body)).StatusCode);
    }

    [Fact]
    public async Task A_face_named_as_someone_enrolled_on_another_camera_still_asks_a_manager_of_its_own_camera_first()
    {
        // The person a face names is shown to whoever may read the face. Person A's pictures are from the yard only; Max
        // manages the gate's faces, so a gate face naming A asks him first, as it asks an admin.
        await using ControlHostFixture host = await StartAsync();
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("yard", new SettingsLayer { FaceRecognition = true });
        string staff = await ListAsync(host, "Staff");
        string person = await PersonAsync(host, "Person A", FaceSightingsApiTests.Track(host, "yard", FaceSightingsApiTests.FaceOf(1), ago: TimeSpan.FromHours(2)));
        string named = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1, 0.1));
        FaceSightingsApiTests.FaceEvent(host, named, FaceSightingsApiTests.Named(person));
        HttpClient max = await UserAsync(host, ScopedUser.ViewOnly("max", "gate") with { Features = FaceAccessTests.Manages }, 116);

        JsonElement asked = await Json(await AddToList(max, named, new { name = "Someone", listIds = new[] { staff } }), HttpStatusCode.Conflict);
        Assert.Equal(person, asked.GetProperty("linkedPerson").GetProperty("id").GetString());
        Assert.Single(host.Services.GetRequiredService<IdentityStore>().List("faces", "person"));

        JsonElement added = await Json(await AddToList(max, named, new { listIds = new[] { staff }, resolve = "addToExisting", identityId = person }), HttpStatusCode.OK);
        Assert.Equal(person, added.GetProperty("id").GetString());
    }

    [Fact]
    public async Task A_face_linked_to_someone_the_manager_may_not_see_never_names_them()
    {
        // The face is already a sample of Person A, kept from before samples knew their camera: such a picture is shown only to a user who
        // sees every camera. Max (gate only) is never told of A: no 409, no name, and addToExisting finds no one to add to.
        await using ControlHostFixture host = await StartAsync();
        string staff = await ListAsync(host, "Staff");
        string face = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1));
        FaceSightingsApiTests.FaceEvent(host, face, Unknown());
        Identity person = host.Services.GetRequiredService<IdentityStore>().Create("faces", "person", "Person A", "admin");
        Assert.NotNull(host.Services.GetRequiredService<FaceSampleStore>().Add(person.Id, "faces_gallery/" + person.Id + "/2026-11-24/s1.jpg", "sighting", face, 0.9,
            "arcface", "1", FaceSightingsApiTests.FaceOf(1), "admin"));
        HttpClient max = await UserAsync(host, ScopedUser.ViewOnly("max", "gate") with { Features = FaceAccessTests.Manages }, 117);

        using HttpResponseMessage linked = await AddToList(max, face, new { listIds = new[] { staff }, resolve = "addToExisting", identityId = person.Id });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, linked.StatusCode);
        Assert.DoesNotContain("Person A", await linked.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        string other = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(4));
        FaceSightingsApiTests.FaceEvent(host, other, Unknown());
        using HttpResponseMessage unlinked = await AddToList(max, other, new { listIds = new[] { staff }, resolve = "addToExisting", identityId = person.Id });
        Assert.Equal((await unlinked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").ToString(),
            (await linked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").ToString());

        using HttpResponseMessage made = await AddToList(max, face, new { name = "Someone", listIds = new[] { staff } });
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        Assert.DoesNotContain("Person A", await made.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // An admin sees every camera, so the same face asks them first.
        string third = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1, 0.2));
        FaceSightingsApiTests.FaceEvent(host, third, Unknown());
        Assert.NotNull(host.Services.GetRequiredService<FaceSampleStore>().Add(person.Id, "faces_gallery/" + person.Id + "/2026-11-24/s2.jpg", "sighting", third, 0.9,
            "arcface", "1", FaceSightingsApiTests.FaceOf(1, 0.2), "admin"));
        Assert.Equal(HttpStatusCode.Conflict, (await AddToList(host.Client, third, new { name = "Someone", listIds = new[] { staff } })).StatusCode);
    }

    [Fact]
    public async Task The_same_add_to_list_by_a_second_manager_is_their_own_request_with_its_own_answer_and_audit()
    {
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        string staff = await ListAsync(host, "Staff");
        string face = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(3));
        FaceSightingsApiTests.FaceEvent(host, face, Unknown());
        HttpClient max = await UserAsync(host, ScopedUser.ViewOnly("max", "gate") with { Features = FaceAccessTests.Manages }, 118);
        object body = new { name = "Person C", listIds = new[] { staff } };

        string id = (await Json(await AddToList(host.Client, face, body), HttpStatusCode.Created)).GetProperty("id").GetString()!;

        // Max asks the same: not the admin's answer replayed, but his own, which finds the face is now Person C's and asks first.
        JsonElement his = await Json(await AddToList(max, face, body), HttpStatusCode.Conflict);
        Assert.Equal(id, his.GetProperty("linkedPerson").GetProperty("id").GetString());

        JsonElement made = await Json(await AddToList(max, face, new { name = "Person D", listIds = new[] { staff }, resolve = "newPerson" }), HttpStatusCode.Created);
        Assert.NotEqual(id, made.GetProperty("id").GetString());
        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Single(audit, entry => entry.Action == "identity_changed" && entry.Target == AuditTargets.Identity(made.GetProperty("id").GetString()!) && entry.Description.Contains($"max enrolled {AuditTargets.Placeholder}", StringComparison.Ordinal));
    }
}
