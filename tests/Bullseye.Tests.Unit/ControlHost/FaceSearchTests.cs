using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// 1h Task 13 on a real host: Search's Person and Unknown faces, asked as the filter conditions <c>identity_match</c> and <c>unknown_face</c>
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
    public async Task The_person_filter_needs_the_faces_feature_and_never_tells_a_person_the_asker_is_not_shown()
    {
        await using ControlHostFixture host = await StartAsync();
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("yard", new SettingsLayer { FaceRecognition = true });
        string yardPerson = await PersonAsync(host, "Person B", FaceSightingsApiTests.Track(host, "yard", FaceSightingsApiTests.FaceOf(2)));
        string gatePerson = await PersonAsync(host, "Person A", FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1)));

        HttpClient eve = await UserAsync(host, ScopedUser.ViewOnly("eve", "gate", "yard"), 101);
        Assert.Equal(HttpStatusCode.Forbidden, (await eve.GetAsync($"{Search}?person={gatePerson}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await eve.GetAsync($"{Search}?unknownFaces=true")).StatusCode);

        // A person whose only picture is from a camera the asker may not watch is answered as no such person, as a made-up id is.
        HttpClient gina = await UserAsync(host, ScopedUser.ViewOnly("gina", "gate") with { Features = FaceAccessTests.Views }, 102);
        using HttpResponseMessage hidden = await gina.GetAsync($"{Search}?person={yardPerson}");
        using HttpResponseMessage madeUp = await gina.GetAsync($"{Search}?person=no-such-person");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, hidden.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, madeUp.StatusCode);
        Assert.Equal((await madeUp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").ToString(),
            (await hidden.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").ToString());
        Assert.Equal(HttpStatusCode.OK, (await gina.GetAsync($"{Search}?person={gatePerson}")).StatusCode);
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

    [Fact]
    public async Task A_saved_filter_cannot_hold_a_person_or_an_unknown_face_yet()
    {
        // Search narrows its own ask to the cameras whose faces the asker reads; a saved filter is read by the feed, Search's filter= and
        // notices with no such scope, so a Live only user could reach faces of a camera whose recordings they may not watch. Until the
        // filter's readers scope faces, the two kinds are Search's only: refused on save and in a draft's preview.
        await using ControlHostFixture host = await StartAsync();
        string person = await PersonAsync(host, "Person A", FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1)));
        HttpClient lou = await UserAsync(host, ScopedUser.LiveOnly("lou", "gate") with { Features = FaceAccessTests.Views }, 108);

        foreach (object condition in new object[] { new { kind = "unknown_face" }, new { kind = "identity_match", identities = new[] { person } } })
        {
            object filter = new { name = "Faces", visibility = "private", conditions = new { version = 1, all = new[] { condition } } };
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lou.PostAsJsonAsync("api/v1/filters", filter)).StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PostAsJsonAsync("api/v1/filters", filter)).StatusCode);
        }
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
        Assert.Single(audit, entry => entry.Action == "identity_changed" && entry.Description.Contains("\"Person C\"", StringComparison.Ordinal));
        Assert.Single(audit, entry => entry.Action == "list_changed" && entry.Description.Contains("put \"Person C\" on the list Staff", StringComparison.Ordinal));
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

        JsonElement added = await Json(await AddToList(host.Client, named, new { listIds = new[] { staff }, resolve = "addToExisting" }), HttpStatusCode.OK);
        Assert.Equal(person, added.GetProperty("id").GetString());
        Assert.Equal(["Staff"], added.GetProperty("lists").EnumerateArray().Select(list => list.GetProperty("name").GetString()));
        Assert.Equal(2, host.Services.GetRequiredService<FaceSampleStore>().Samples(person).Count);

        // Asked again, the face is already theirs: the same person, no third sample.
        await Json(await AddToList(host.Client, named, new { listIds = new[] { staff }, resolve = "addToExisting" }), HttpStatusCode.OK);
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
}
