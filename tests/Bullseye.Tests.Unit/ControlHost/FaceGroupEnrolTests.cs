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
    /// Two made-up people a face between them is alike to: person 1 (three faces), the face between (nearly person 2's, below the agreement
    /// bar to person 1's best face, over the match threshold to person 1's third face), and person 2 (three faces). Single link chained them
    /// into one group; average link keeps person 1 apart from the face between and person 2. Its tracks by person.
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

    /// <summary>The id of the one group shown with <paramref name="count"/> sightings.</summary>
    private static async Task<string> GroupOfAsync(ControlHostFixture host, int count) =>
        Assert.Single(Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups)), group => group.GetProperty("count").GetInt32() == count)
            .GetProperty("id").GetString()!;

    private static string[] SampleTracks(ControlHostFixture host, string identityId) =>
        [.. host.Services.GetRequiredService<FaceSampleStore>().Samples(identityId).Select(sample => sample.SourceObjectId).OfType<string>()];

    [Theory]
    [InlineData(0.25, 120, null)]
    [InlineData(0.9, 70, 60)]
    public async Task A_linked_group_with_no_face_fit_to_enrol_is_refused_on_its_field_before_anyone_is_asked(double quality, int size, int? minSize)
    {
        // The web's sequence: Name this person (no resolve), then Add to Person C. A group of blurry faces, or faces under 80 px on a
        // camera whose faces.min_size is lower, can never be enrolled: it is not shown, and asked by its id all the same it is refused on
        // "id" at once, never asked about first.
        await using ControlHostFixture host = await StartAsync(minSize);
        string personC = await PersonCAsync(host);
        string[] faces = [.. new[] { Track(host, "gate", FaceOf(1, 0.9), quality: quality, size: size), Track(host, "gate", FaceOf(1, 0.95), quality: quality, size: size) }
            .Select(track => Assert.Single(host.Services.GetRequiredService<EnrichmentStore>().ForObject(track, "faces")).Id)];
        Assert.Empty(Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups)));
        // Known by its best face: of equal quality, the lower id.
        string group = faces.Min(StringComparer.Ordinal)!;

        JsonElement asked = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/name", new { name = "Person D", listIds = Array.Empty<string>() }),
            HttpStatusCode.UnprocessableEntity);
        JsonElement added = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/name",
            new { name = "Person D", listIds = Array.Empty<string>(), resolve = "addToExisting", identityId = personC }), HttpStatusCode.UnprocessableEntity);
        JsonElement chosen = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/samples", new { identityId = personC }),
            HttpStatusCode.UnprocessableEntity);

        Assert.Equal("id", FieldOf(asked));
        Assert.Equal("id", FieldOf(added));
        Assert.Equal("id", FieldOf(chosen));
        Assert.Equal(5, SampleTracks(host, personC).Length);
        Assert.Single(host.Services.GetRequiredService<IdentityStore>().List("faces", "person"));
    }

    [Fact]
    public async Task Two_people_a_face_between_once_chained_are_two_groups_and_naming_one_enrols_only_its_faces()
    {
        // Single link chained person 2 onto person 1 through a face alike to both. Average link keeps them two groups: naming person 1's
        // enrols their three faces and leaves nothing out; person 2's three and the face between are a group of their own.
        await using ControlHostFixture host = await StartAsync();
        (string[] one, string between, string[] two) = MixedGroup(host);
        Assert.Equal(2, Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups)).Length);

        JsonElement named = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{await GroupOfAsync(host, 3)}/name",
            new { name = "Person F", listIds = Array.Empty<string>() }), HttpStatusCode.Created);

        string person = named.GetProperty("id").GetString()!;
        Assert.Equal(one.Order(StringComparer.Ordinal), SampleTracks(host, person).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(between, SampleTracks(host, person));
        Assert.Equal(3, named.GetProperty("enrolled").GetInt32());
        Assert.Equal(0, named.GetProperty("leftOut").GetInt32());
        JsonElement left = Assert.Single(Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups)));
        Assert.Equal(4, left.GetProperty("count").GetInt32());
        Assert.DoesNotContain(two, track => SampleTracks(host, person).Contains(track));
    }

    [Fact]
    public async Task Adding_the_group_to_the_person_it_looks_like_enrols_its_faces_and_never_the_other_person_s()
    {
        // The web's sequence on a group linked to Person G (enrolled from one of person 2's faces): Name this person asks first, then Add
        // to Person G enrols person 2's faces and the face between. Never person 1's faces into Person G: they are a group of their own.
        await using ControlHostFixture host = await StartAsync();
        string personG = (await Json(await host.Client.PostAsJsonAsync(People, new { name = "Person G", sightingId = Track(host, "gate", FaceOf(2, 0.02), quality: 0.9) }),
            HttpStatusCode.Created)).GetProperty("id").GetString()!;
        (string[] one, _, string[] two) = MixedGroup(host, twoQuality: 0.7);
        string group = await GroupOfAsync(host, 4);

        using (HttpResponseMessage asked = await host.Client.PostAsJsonAsync($"{Groups}/{group}/name", new { name = "Person H", listIds = Array.Empty<string>() }))
        {
            Assert.Equal(HttpStatusCode.Conflict, asked.StatusCode);
        }

        JsonElement added = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/name",
            new { name = "Person H", listIds = Array.Empty<string>(), resolve = "addToExisting", identityId = personG }), HttpStatusCode.OK);

        Assert.Equal(personG, added.GetProperty("id").GetString());
        // Person 2's three and the face between (nearly person 2's: 0.95 to them).
        Assert.Equal(4, added.GetProperty("enrolled").GetInt32());
        Assert.Equal(0, added.GetProperty("leftOut").GetInt32());
        Assert.All(two, track => Assert.Contains(track, SampleTracks(host, personG)));
        Assert.DoesNotContain(SampleTracks(host, personG), track => one.Contains(track));
    }

    [Fact]
    public async Task Add_to_person_enrols_the_faces_alike_to_the_person_chosen_and_refuses_a_group_unlike_them()
    {
        // Add to person (the samples endpoint) follows the same rule as naming: the faces most like the person chosen, and those agreeing
        // with them. Person 1's group is nothing like Person G: refused at once, never asked about anyone first.
        await using ControlHostFixture host = await StartAsync();
        string personG = (await Json(await host.Client.PostAsJsonAsync(People, new { name = "Person G", sightingId = Track(host, "gate", FaceOf(2, 0.02), quality: 0.9) }),
            HttpStatusCode.Created)).GetProperty("id").GetString()!;
        (string[] one, _, string[] two) = MixedGroup(host, twoQuality: 0.7);
        string theirs = await GroupOfAsync(host, 4);
        string others = await GroupOfAsync(host, 3);

        JsonElement refused = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{others}/samples", new { identityId = personG }),
            HttpStatusCode.UnprocessableEntity);
        JsonElement added = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{theirs}/samples", new { identityId = personG }), HttpStatusCode.OK);

        Assert.Equal("id", FieldOf(refused));
        // Person 2's three and the face between (nearly person 2's: 0.95 to them).
        Assert.Equal(4, added.GetProperty("enrolled").GetInt32());
        Assert.Equal(0, added.GetProperty("leftOut").GetInt32());
        Assert.All(two, track => Assert.Contains(track, SampleTracks(host, personG)));
        Assert.DoesNotContain(SampleTracks(host, personG), track => one.Contains(track));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_faces_left_out_of_a_naming_are_never_added_to_that_person_afterwards(bool chosen)
    {
        // PR 532 reviews: name person 1's group Person F; person 2's group looks like Person F through the face between (0.41 to a
        // sample), so adding it to them would add a face. Add to Person F, from the naming dialog or Add to person, never makes person 2's
        // faces Person F's samples: they score under the match threshold to Person F. The face between, alike enough to both, is added
        // (only a person's eye tells; the next faces PR shows each face with a checkbox).
        await using ControlHostFixture host = await StartAsync();
        (string[] one, string between, string[] two) = MixedGroup(host);
        string personF = (await Json(await host.Client.PostAsJsonAsync($"{Groups}/{await GroupOfAsync(host, 3)}/name",
            new { name = "Person F", listIds = Array.Empty<string>() }), HttpStatusCode.Created)).GetProperty("id").GetString()!;
        string leftover = await OnlyGroupAsync(host);
        // The group says whom it looks like, so its card can say so (no status line after the naming).
        JsonElement shown = Assert.Single(Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups)));
        Assert.Equal(personF, shown.GetProperty("linkedPerson").GetProperty("id").GetString());

        JsonElement added = chosen
            ? await Json(await host.Client.PostAsJsonAsync($"{Groups}/{leftover}/samples", new { identityId = personF }), HttpStatusCode.OK)
            : await Json(await host.Client.PostAsJsonAsync($"{Groups}/{leftover}/name",
                new { name = "Person H", listIds = Array.Empty<string>(), resolve = "addToExisting", identityId = personF }), HttpStatusCode.OK);

        Assert.Equal(1, added.GetProperty("enrolled").GetInt32());
        Assert.Equal(3, added.GetProperty("leftOut").GetInt32());
        Assert.Equal(one.Append(between).Order(StringComparer.Ordinal), SampleTracks(host, personF).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(SampleTracks(host, personF), track => two.Contains(track));
    }

    [Fact]
    public async Task Add_to_the_person_it_looks_like_needs_the_person_confirmed()
    {
        // PR 532 review: addToExisting names the person the manager confirmed; without it the answer is refused on identityId.
        await using ControlHostFixture host = await StartAsync();
        await PersonCAsync(host);
        Track(host, "gate", FaceOf(1, 0.9), quality: 0.9);
        string group = await OnlyGroupAsync(host);

        JsonElement refused = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/name",
            new { name = "Person D", listIds = Array.Empty<string>(), resolve = "addToExisting" }), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("identityId", FieldOf(refused));
    }

    [Fact]
    public async Task A_person_whose_samples_are_all_of_another_model_is_refused_never_added_as_if_new()
    {
        // PR 532 review: a gallery that cannot be compared with the group's faces says so, never falling back to naming's rule.
        await using ControlHostFixture host = await StartAsync();
        Identity person = host.Services.GetRequiredService<IdentityStore>().Create("faces", "person", "Person K", "admin");
        Assert.NotNull(host.Services.GetRequiredService<FaceSampleStore>().Add(person.Id, "faces_gallery/" + person.Id + "/2026-11-24/s1.jpg", "upload", null,
            0.9, "other-model", "1", FaceOf(1), "admin"));
        Track(host, "gate", FaceOf(1, 0.02), quality: 0.9);
        Track(host, "gate", FaceOf(1, 0.05), quality: 0.85);
        string group = await OnlyGroupAsync(host);

        JsonElement refused = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/samples", new { identityId = person.Id }),
            HttpStatusCode.UnprocessableEntity);

        Assert.Equal("id", FieldOf(refused));
        Assert.Contains("model", refused.GetProperty("errors")[0].GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Single(host.Services.GetRequiredService<FaceSampleStore>().Samples(person.Id));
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

    [Fact]
    public async Task A_group_looks_like_a_person_only_when_its_faces_could_be_added_to_them()
    {
        // A junk group showed "Looks like" someone, and Identify then offered two adds that both answered 422. A track
        // of person 1 was named Person E by an old match, but Person E's sample is person 3: no face of the group agrees with it.
        await using ControlHostFixture host = await StartAsync();
        string personE = (await Json(await host.Client.PostAsJsonAsync(People,
            new { name = "Person E", sightingId = Track(host, "gate", FaceOf(3), quality: 0.9) }), HttpStatusCode.Created)).GetProperty("id").GetString()!;
        string personF = (await Json(await host.Client.PostAsJsonAsync(People,
            new { name = "Person F", sightingId = Track(host, "gate", FaceOf(5), quality: 0.9) }), HttpStatusCode.Created)).GetProperty("id").GetString()!;
        string named = Track(host, "gate", FaceOf(1, 0.1), quality: 0.9);
        host.Services.GetRequiredService<FaceSightingStore>().SetNamed(named, personE,
            [Assert.Single(host.Services.GetRequiredService<EnrichmentStore>().ForObject(named, "faces")).Id]);
        Track(host, "gate", FaceOf(1), quality: 0.9);
        Track(host, "gate", FaceOf(1, 0.05), quality: 0.85);

        JsonElement shown = Assert.Single(Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups)));

        // It looks like no one, so naming it asks about no one, and adding it to someone it does not agree with is refused at once.
        Assert.True(!shown.TryGetProperty("linkedPerson", out JsonElement linked) || linked.ValueKind == JsonValueKind.Null);
        string group = shown.GetProperty("id").GetString()!;
        JsonElement refused = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/samples", new { identityId = personF }),
            HttpStatusCode.UnprocessableEntity);
        Assert.Equal("id", FieldOf(refused));
        Assert.Single(SampleTracks(host, personE));
        Assert.Single(SampleTracks(host, personF));
    }

    [Fact]
    public async Task A_group_that_looks_like_a_person_can_be_added_to_them()
    {
        await using ControlHostFixture host = await StartAsync();
        string personC = await PersonCAsync(host);
        Track(host, "gate", FaceOf(1, 0.12), quality: 0.9);
        Track(host, "gate", FaceOf(1, 0.14), quality: 0.85);

        JsonElement shown = Assert.Single(Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups)));
        Assert.Equal(personC, shown.GetProperty("linkedPerson").GetProperty("id").GetString());

        JsonElement added = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{shown.GetProperty("id").GetString()}/samples",
            new { identityId = personC }), HttpStatusCode.OK);
        Assert.True(added.GetProperty("enrolled").GetInt32() > 0);
    }
}
