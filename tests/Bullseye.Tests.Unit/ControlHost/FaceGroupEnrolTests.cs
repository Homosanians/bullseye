using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using static Bullseye.Tests.Unit.ControlHost.FaceSightingsApiTests;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Add to a person failed with a bare 422 on a group that looked like someone, and naming a group enrolled another
/// person's faces (3 of 5 samples), which then named that other person in Recent sightings. A group's faces are enrolled only when they
/// agree with each other (at the match threshold plus <c>faces.high_margin</c>), the rest stay unknown and are counted; a group with no
/// face fit to enrol is refused on its field before anyone is asked about a link. Made-up people and synthetic unit vectors only.
/// </summary>
public sealed class FaceGroupEnrolTests
{
    private const string Groups = "api/v1/faces/unknown-groups";
    private const string People = "api/v1/faces/identities";

    private static async Task<ControlHostFixture> StartAsync(int? minSize = null)
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddSingleton(FacesApiTests.FacesAvailable()));
        MediaLinkTests.AddCamera(host, "gate");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { FaceRecognition = true, FaceMinSize = minSize });
        await host.SignInAsync();
        return host;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        using (response)
        {
            Assert.Equal(expected, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
    }

    private static JsonElement[] Items(JsonElement page) => [.. page.GetProperty("items").EnumerateArray()];

    private static string FieldOf(JsonElement problem) => Assert.Single(problem.GetProperty("errors").EnumerateArray()).GetProperty("path").GetString()!;

    private static async Task<string> OnlyGroupAsync(ControlHostFixture host) =>
        Assert.Single(Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups))).GetProperty("id").GetString()!;

    /// <summary>Person C named from five sharp faces of person 1, so a later group near them is linked to Person C.</summary>
    private static async Task<string> PersonCAsync(ControlHostFixture host)
    {
        foreach (int n in Enumerable.Range(0, 5))
        {
            Track(host, "gate", FaceOf(1, n * 0.02), quality: 0.9);
        }

        return (await Json(await host.Client.PostAsJsonAsync($"{Groups}/{await OnlyGroupAsync(host)}/name", new { name = "Person C", listIds = Array.Empty<string>() }),
            HttpStatusCode.Created)).GetProperty("id").GetString()!;
    }

    /// <summary>
    /// One unknown group chained by single link across two made-up people: person 1 (three faces, the best of the group), a face between
    /// them alike to both (nearly person 2's, below the agreement bar to person 1's best face), and person 2 (three faces). Its tracks by person.
    /// </summary>
    private static (string[] One, string Between, string[] Two) MixedGroup(ControlHostFixture host, double twoQuality = 0.8)
    {
        string[] one = [Track(host, "gate", FaceOf(1, 0), quality: 0.95), Track(host, "gate", FaceOf(1, 0.05), quality: 0.9),
            Track(host, "gate", FaceOf(1, 0.1), quality: 0.85)];
        string between = Track(host, "gate", FaceOf(1, 1.25), quality: 0.5);
        string[] two = [Track(host, "gate", FaceOf(2, 0), quality: twoQuality), Track(host, "gate", FaceOf(2, 0.05), quality: twoQuality - 0.05),
            Track(host, "gate", FaceOf(2, 0.1), quality: twoQuality - 0.1)];
        return (one, between, two);
    }

    private static string[] SampleTracks(ControlHostFixture host, string identityId) =>
        [.. host.Services.GetRequiredService<FaceSampleStore>().Samples(identityId).Select(sample => sample.SourceObjectId).OfType<string>()];

    [Theory]
    [InlineData(0.25, 120, null)]
    [InlineData(0.9, 70, 60)]
    public async Task A_linked_group_with_no_face_fit_to_enrol_is_refused_on_its_field_before_anyone_is_asked(double quality, int size, int? minSize)
    {
        // The web's sequence: Name this person (no resolve), then Add to Person C. A group of blurry faces, or faces under 80 px on a
        // camera whose faces.min_size is lower, is shown but can never be enrolled: it is refused on "id" at once, never asked about first.
        await using ControlHostFixture host = await StartAsync(minSize);
        string personC = await PersonCAsync(host);
        Track(host, "gate", FaceOf(1, 0.9), quality: quality, size: size);
        Track(host, "gate", FaceOf(1, 0.95), quality: quality, size: size);
        string group = await OnlyGroupAsync(host);

        JsonElement asked = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/name", new { name = "Person D", listIds = Array.Empty<string>() }),
            HttpStatusCode.UnprocessableEntity);
        JsonElement added = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/name",
            new { name = "Person D", listIds = Array.Empty<string>(), resolve = "addToExisting" }), HttpStatusCode.UnprocessableEntity);
        JsonElement chosen = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/samples", new { identityId = personC }),
            HttpStatusCode.UnprocessableEntity);

        Assert.Equal("id", FieldOf(asked));
        Assert.Equal("id", FieldOf(added));
        Assert.Equal("id", FieldOf(chosen));
        Assert.Equal(5, SampleTracks(host, personC).Length);
        Assert.Single(host.Services.GetRequiredService<IdentityStore>().List("faces", "person"));
    }

    [Fact]
    public async Task Naming_a_mixed_group_enrols_only_the_faces_that_agree_and_says_how_many_were_left_out()
    {
        // Single link chains person 2 onto person 1 through a face alike to both. Naming the group enrols person 1's faces only: person 2's
        // faces and the face between stay unknown, and the answer says four were left out.
        await using ControlHostFixture host = await StartAsync();
        (string[] one, string between, string[] two) = MixedGroup(host);
        string group = await OnlyGroupAsync(host);

        JsonElement named = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/name", new { name = "Person F", listIds = Array.Empty<string>() }),
            HttpStatusCode.Created);

        string person = named.GetProperty("id").GetString()!;
        Assert.Equal(one.Order(StringComparer.Ordinal), SampleTracks(host, person).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(between, SampleTracks(host, person));
        Assert.Equal(3, named.GetProperty("enrolled").GetInt32());
        Assert.Equal(4, named.GetProperty("leftOut").GetInt32());

        // The faces left out stay unknown: they are not decided again with the group, so the face between (0.41 to a sample, over the
        // match threshold) is not named Person F. Person 2's three and the face between are a group of their own.
        JsonElement left = Assert.Single(Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups)));
        Assert.Equal(4, left.GetProperty("count").GetInt32());
        Assert.DoesNotContain(two, track => SampleTracks(host, person).Contains(track));
    }

    [Fact]
    public async Task Adding_a_mixed_group_to_the_person_it_looks_like_enrols_only_the_faces_that_agree_with_them()
    {
        // The web's sequence on a group linked to Person G (enrolled from one of person 2's faces): Name this person asks first, then Add
        // to Person G enrols person 2's faces only, though person 1's are the group's best. Never person 1's faces into Person G.
        await using ControlHostFixture host = await StartAsync();
        string personG = (await Json(await host.Client.PostAsJsonAsync(People, new { name = "Person G", sightingId = Track(host, "gate", FaceOf(2, 0.02), quality: 0.9) }),
            HttpStatusCode.Created)).GetProperty("id").GetString()!;
        (string[] one, _, string[] two) = MixedGroup(host, twoQuality: 0.7);
        string group = await OnlyGroupAsync(host);

        using (HttpResponseMessage asked = await host.Client.PostAsJsonAsync($"{Groups}/{group}/name", new { name = "Person H", listIds = Array.Empty<string>() }))
        {
            Assert.Equal(HttpStatusCode.Conflict, asked.StatusCode);
        }

        JsonElement added = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/name",
            new { name = "Person H", listIds = Array.Empty<string>(), resolve = "addToExisting" }), HttpStatusCode.OK);

        Assert.Equal(personG, added.GetProperty("id").GetString());
        // Person 2's three and the face between (nearly person 2's: 0.95 to them); person 1's three are left out.
        Assert.Equal(4, added.GetProperty("enrolled").GetInt32());
        Assert.Equal(3, added.GetProperty("leftOut").GetInt32());
        Assert.All(two, track => Assert.Contains(track, SampleTracks(host, personG)));
        Assert.DoesNotContain(SampleTracks(host, personG), track => one.Contains(track));
    }

    [Fact]
    public async Task Add_to_person_on_a_mixed_group_enrols_only_the_faces_that_agree_with_the_person_chosen()
    {
        // Add to person (the samples endpoint) follows the same rule as naming: the faces most like the person chosen, and those agreeing
        // with them; the rest stay unknown and are counted.
        await using ControlHostFixture host = await StartAsync();
        string personG = (await Json(await host.Client.PostAsJsonAsync(People, new { name = "Person G", sightingId = Track(host, "gate", FaceOf(2, 0.02), quality: 0.9) }),
            HttpStatusCode.Created)).GetProperty("id").GetString()!;
        (string[] one, _, string[] two) = MixedGroup(host, twoQuality: 0.7);
        string group = await OnlyGroupAsync(host);

        JsonElement added = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/samples", new { identityId = personG }), HttpStatusCode.OK);

        // Person 2's three and the face between (nearly person 2's: 0.95 to them); person 1's three are left out.
        Assert.Equal(4, added.GetProperty("enrolled").GetInt32());
        Assert.Equal(3, added.GetProperty("leftOut").GetInt32());
        Assert.All(two, track => Assert.Contains(track, SampleTracks(host, personG)));
        Assert.DoesNotContain(SampleTracks(host, personG), track => one.Contains(track));
    }

    [Fact]
    public async Task The_faces_left_out_of_a_naming_are_never_added_to_that_person_afterwards()
    {
        // PR 532 review: name the mixed group Person F (person 1's faces); the four left out come back as a group that looks like Person F
        // through the face between (0.41 to a sample). Add to Person F, from the naming dialog or Add to person, must not make person 2's
        // faces, or the face between that is theirs, Person F's samples: refused on "id", nothing added.
        await using ControlHostFixture host = await StartAsync();
        (string[] one, _, _) = MixedGroup(host);
        string personF = (await Json(await host.Client.PostAsJsonAsync($"{Groups}/{await OnlyGroupAsync(host)}/name",
            new { name = "Person F", listIds = Array.Empty<string>() }), HttpStatusCode.Created)).GetProperty("id").GetString()!;
        string leftover = await OnlyGroupAsync(host);
        // The group says whom it looks like, so its card can say so (no status line after the naming).
        JsonElement shown = Assert.Single(Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups)));
        Assert.Equal(personF, shown.GetProperty("linkedPerson").GetProperty("id").GetString());

        JsonElement asked = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{leftover}/name", new { name = "Person H", listIds = Array.Empty<string>() }),
            HttpStatusCode.Conflict);
        Assert.Equal(personF, asked.GetProperty("linkedPerson").GetProperty("id").GetString());
        JsonElement named = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{leftover}/name",
            new { name = "Person H", listIds = Array.Empty<string>(), resolve = "addToExisting", identityId = personF }), HttpStatusCode.UnprocessableEntity);
        JsonElement chosen = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{leftover}/samples", new { identityId = personF }),
            HttpStatusCode.UnprocessableEntity);

        Assert.Equal("id", FieldOf(named));
        Assert.Equal("id", FieldOf(chosen));
        Assert.Equal(one.Order(StringComparer.Ordinal), SampleTracks(host, personF).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_group_whose_link_moved_to_someone_else_asks_again_and_never_adds_to_them()
    {
        // PR 532 review: the manager was asked about Person C and pressed Add to Person C; meanwhile a newer face of Person B links the
        // group to Person B. The request names Person C, so Bullseye asks again about Person B, never adding the faces to them silently.
        await using ControlHostFixture host = await StartAsync();
        string personC = await PersonCAsync(host);
        Track(host, "gate", FaceOf(1, 0.9), quality: 0.9);
        Track(host, "gate", FaceOf(1, 0.95), quality: 0.85);
        string group = await OnlyGroupAsync(host);
        JsonElement first = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/name", new { name = "Person D", listIds = Array.Empty<string>() }),
            HttpStatusCode.Conflict);
        Assert.Equal(personC, first.GetProperty("linkedPerson").GetProperty("id").GetString());

        string personB = (await Json(await host.Client.PostAsJsonAsync(People,
            new { name = "Person B", sightingId = Track(host, "gate", FaceOf(1, 1.6), quality: 0.9, ago: TimeSpan.FromMinutes(1)) }),
            HttpStatusCode.Created)).GetProperty("id").GetString()!;
        JsonElement again = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/name",
            new { name = "Person D", listIds = Array.Empty<string>(), resolve = "addToExisting", identityId = personC }), HttpStatusCode.Conflict);

        Assert.Equal(personB, again.GetProperty("linkedPerson").GetProperty("id").GetString());
        Assert.Single(SampleTracks(host, personB));
        Assert.Equal(5, SampleTracks(host, personC).Length);
    }
}
