using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The faces access feature: view people, or manage lists and people. Named people, their pictures and a face's
/// picture are read with the faces feature at view and, for a face, its camera's recordings; lists, enrolment, verdicts, calibration and
/// deletion need manage. Admins have both; other users neither until given. Faces are synthetic; no real face or name.
/// </summary>
public sealed class FaceAccessTests
{
    private const string Lists = "api/v1/faces/lists";
    private const string People = "api/v1/faces/identities";
    private const string Calibration = "api/v1/faces/calibration";
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    /// <summary>The faces feature at view.</summary>
    internal static readonly IReadOnlyDictionary<string, FeatureLevel> Views = new Dictionary<string, FeatureLevel> { ["faces"] = FeatureLevel.View };

    /// <summary>The faces feature at manage.</summary>
    internal static readonly IReadOnlyDictionary<string, FeatureLevel> Manages = new Dictionary<string, FeatureLevel> { ["faces"] = FeatureLevel.Manage };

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

    private static string CropOf(ControlHostFixture host, string sighting) =>
        $"api/v1/faces/reads/{Assert.Single(host.Services.GetRequiredService<EnrichmentStore>().ForObject(sighting, "faces")).Id}/crop";

    private static async Task<string> MadeAsync(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        }
    }

    [Fact]
    public async Task Faces_view_on_one_camera_reads_that_cameras_faces_and_none_of_another()
    {
        await using ControlHostFixture host = await StartAsync();
        string gate = FacesApiTests.Sighting(host, "gate", new FacesApiTests.Face(120, 0.8, Seed: 4));
        string yard = FacesApiTests.Sighting(host, "yard", new FacesApiTests.Face(120, 0.8, Seed: 5));
        string person = await MadeAsync(await host.Client.PostAsJsonAsync(People, new { name = "Person A", sightingId = gate }));
        HttpClient vic = await UserAsync(host, ScopedUser.ViewOnly("vic", "gate") with { Features = Views }, 81);

        Assert.Equal(HttpStatusCode.OK, (await vic.GetAsync(CropOf(host, gate))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await vic.GetAsync(CropOf(host, yard))).StatusCode);
        // The people are the module's: the feature decides them, and their pictures from a camera the user sees.
        JsonElement people = await vic.GetFromJsonAsync<JsonElement>(People);
        Assert.Equal(person, Assert.Single(people.GetProperty("items").EnumerateArray()).GetProperty("id").GetString());
        Assert.Equal(HttpStatusCode.OK, (await vic.GetAsync(Lists)).StatusCode);
    }

    [Fact]
    public async Task A_user_who_sees_every_camera_without_faces_access_gets_nothing()
    {
        // A change on purpose: seeing every camera no longer shows the faces; the faces feature does.
        await using ControlHostFixture host = await StartAsync();
        string sighting = FacesApiTests.Sighting(host, "gate", new FacesApiTests.Face(120, 0.8, Seed: 4));
        string person = await MadeAsync(await host.Client.PostAsJsonAsync(People, new { name = "Person A", sightingId = sighting }));
        string sample = host.Services.GetRequiredService<FaceSampleStore>().Samples(person)[0].Id;
        HttpClient eve = await UserAsync(host, ScopedUser.ViewOnly("eve", "gate", "yard"), 82);

        foreach (string url in new[] { People, $"{People}/{person}", $"{People}/{person}/samples/{sample}/crop", Lists, CropOf(host, sighting) })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await eve.GetAsync(url)).StatusCode);
        }
    }

    [Fact]
    public async Task Faces_view_without_manage_changes_nothing()
    {
        await using ControlHostFixture host = await StartAsync();
        string sighting = FacesApiTests.Sighting(host, "gate", new FacesApiTests.Face(120, 0.8, Seed: 4));
        string other = FacesApiTests.Sighting(host, "gate", new FacesApiTests.Face(120, 0.8, Seed: 6));
        string staff = await MadeAsync(await host.Client.PostAsJsonAsync(Lists, new { name = "Staff" }));
        string person = await MadeAsync(await host.Client.PostAsJsonAsync(People, new { name = "Person A", sightingId = sighting }));
        string sample = host.Services.GetRequiredService<FaceSampleStore>().Samples(person)[0].Id;
        using (HttpResponseMessage added = await host.Client.PostAsJsonAsync($"{Lists}/{staff}/members", new { identityId = person }))
        {
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        }

        HttpClient vic = await UserAsync(host, ScopedUser.ViewOnly("vic", "gate", "yard") with { Features = Views }, 83);
        string verdict = $"api/v1/faces/sightings/{GlobalIds.New(DateTimeOffset.UtcNow, Random)}/verdict";
        HttpResponseMessage[] refused =
        [
            await vic.PostAsJsonAsync(Lists, new { name = "Mine" }),
            await vic.PutAsJsonAsync($"{Lists}/{staff}", new { name = "Others" }),
            await vic.PutAsJsonAsync($"{Lists}/{staff}/cooldown", new { seconds = 60 }),
            await vic.PostAsJsonAsync($"{Lists}/{staff}/members", new { identityId = person }),
            await vic.DeleteAsync($"{Lists}/{staff}/members/{person}"),
            await vic.DeleteAsync($"{Lists}/{staff}"),
            await vic.PostAsJsonAsync(People, new { name = "Person B", sightingId = other }),
            await vic.PutAsJsonAsync($"{People}/{person}", new { name = "Person C" }),
            await vic.PostAsJsonAsync($"{People}/{person}/samples", new { sightingId = other }),
            await vic.DeleteAsync($"{People}/{person}/samples/{sample}"),
            await vic.DeleteAsync($"{People}/{person}?confirm={person}"),
            await vic.PostAsJsonAsync(verdict, new { verdict = "right" }),
            await vic.GetAsync(Calibration),
            await vic.PostAsync($"{Calibration}/accept", null),
        ];

        foreach (HttpResponseMessage response in refused)
        {
            using (response)
            {
                Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{response.RequestMessage!.Method} {response.RequestMessage.RequestUri} -> {(int)response.StatusCode}");
            }
        }

        // View still reads the people and the lists, and nothing was changed.
        Assert.Equal("Person A", (await vic.GetFromJsonAsync<JsonElement>($"{People}/{person}")).GetProperty("name").GetString());
        Assert.Single((await vic.GetFromJsonAsync<JsonElement>(Lists)).GetProperty("items").EnumerateArray());
        Assert.Single(host.Services.GetRequiredService<FaceSampleStore>().All());
    }

    [Fact]
    public async Task Faces_manage_changes_lists_and_people_but_enrols_only_faces_it_may_see()
    {
        await using ControlHostFixture host = await StartAsync();
        string gate = FacesApiTests.Sighting(host, "gate", new FacesApiTests.Face(120, 0.8, Seed: 4));
        string yard = FacesApiTests.Sighting(host, "yard", new FacesApiTests.Face(120, 0.8, Seed: 5));
        HttpClient max = await UserAsync(host, ScopedUser.ViewOnly("max", "gate") with { Features = Manages }, 84);

        string staff = await MadeAsync(await max.PostAsJsonAsync(Lists, new { name = "Staff" }));
        string person = await MadeAsync(await max.PostAsJsonAsync(People, new { name = "Person A", sightingId = gate }));
        using (HttpResponseMessage added = await max.PostAsJsonAsync($"{Lists}/{staff}/members", new { identityId = person }))
        {
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await max.GetAsync(Calibration)).StatusCode);
        // A face from a camera they may not see is not theirs to enrol: as if it were not there.
        using HttpResponseMessage fromYard = await max.PostAsJsonAsync(People, new { name = "Person B", sightingId = yard });
        using HttpResponseMessage sampleFromYard = await max.PostAsJsonAsync($"{People}/{person}/samples", new { sightingId = yard });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, fromYard.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, sampleFromYard.StatusCode);
        Assert.Single(host.Services.GetRequiredService<FaceSampleStore>().All());
    }

    [Fact]
    public async Task An_admin_keeps_every_faces_route()
    {
        await using ControlHostFixture host = await StartAsync();
        string yard = FacesApiTests.Sighting(host, "yard", new FacesApiTests.Face(120, 0.8, Seed: 5));

        string staff = await MadeAsync(await host.Client.PostAsJsonAsync(Lists, new { name = "Staff" }));
        string person = await MadeAsync(await host.Client.PostAsJsonAsync(People, new { name = "Person A", sightingId = yard }));
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync(CropOf(host, yard))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync($"{People}/{person}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync($"{Lists}/{staff}/members")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync(Calibration)).StatusCode);
    }

    [Fact]
    public async Task Every_faces_route_is_gated_by_the_faces_feature_and_every_change_by_manage()
    {
        // The guard: a faces route registered without FaceReaders' read or manage gate fails here.
        await using ControlHostFixture host = await StartAsync();
        RouteEndpoint[] routes = [.. RouteRequests.ApiRoutes(host).Where(route => RouteRequests.PathOf(route).StartsWith("api/v1/faces/", StringComparison.Ordinal))];
        Assert.NotEmpty(routes);

        foreach (RouteEndpoint route in routes)
        {
            string key = RouteRequests.KeyOf(route);
            Access.FeatureMetadata? feature = route.Metadata.GetMetadata<Access.FeatureMetadata>();
            Assert.True(feature?.Feature.Id == "faces", $"{key} is not gated by the faces feature");
            if (RouteRequests.MethodOf(route) != "GET" || key.EndsWith("/calibration", StringComparison.Ordinal))
            {
                Assert.True(feature!.Level == FeatureLevel.Manage, $"{key} changes faces without manage");
            }
        }
    }

    /// <summary>Deletes a track's object row, as retention does; its faces' samples stay with their person.</summary>
    private static void DropTrack(ControlHostFixture host, string objectId) =>
        host.Services.GetRequiredService<LogDatabase>().Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM objects WHERE id = $id;";
            command.Parameters.AddWithValue("$id", objectId);
            return command.ExecuteNonQuery();
        });

    /// <summary>A person with one uploaded sample: a picture of no known camera.</summary>
    private static string Uploaded(ControlHostFixture host, string name)
    {
        Identity person = host.Services.GetRequiredService<IdentityStore>().Create("faces", "person", name, "admin");
        string crop = host.Services.GetRequiredService<EnrichmentCropStore>().Write("faces_gallery", person.Id, DateTimeOffset.UtcNow, "u1", [0xFF, 0xD8, 9, 0xFF, 0xD9]);
        Assert.NotNull(host.Services.GetRequiredService<FaceSampleStore>().Add(person.Id, crop, "upload", null, 0.8, "arcface", "1", [.. Enumerable.Range(0, 8).Select(n => (float)n)], "admin"));
        return person.Id;
    }

    [Fact]
    public async Task A_sample_picture_follows_its_camera_after_its_track_is_gone()
    {
        // PR 463 review: a gallery picture from camera B is never shown to a viewer of camera A, even once retention took its track.
        await using ControlHostFixture host = await StartAsync();
        string yard = FacesApiTests.Sighting(host, "yard", new FacesApiTests.Face(120, 0.8, Seed: 5));
        string person = await MadeAsync(await host.Client.PostAsJsonAsync(People, new { name = "Person A", sightingId = yard }));
        string url = $"{People}/{person}/samples/{host.Services.GetRequiredService<FaceSampleStore>().Samples(person)[0].Id}/crop";
        DropTrack(host, yard);
        HttpClient gate = await UserAsync(host, ScopedUser.ViewOnly("gina", "gate") with { Features = Views }, 85);
        HttpClient yards = await UserAsync(host, ScopedUser.ViewOnly("yuri", "yard") with { Features = Views }, 86);

        Assert.Equal(HttpStatusCode.NotFound, (await gate.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await yards.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task A_sample_of_no_known_camera_is_shown_only_to_who_sees_every_camera()
    {
        await using ControlHostFixture host = await StartAsync();
        string person = Uploaded(host, "Person A");
        string url = $"{People}/{person}/samples/{host.Services.GetRequiredService<FaceSampleStore>().Samples(person)[0].Id}/crop";
        HttpClient gate = await UserAsync(host, ScopedUser.ViewOnly("gina", "gate") with { Features = Views }, 87);
        HttpClient every = await UserAsync(host, ScopedUser.ViewOnly("eve", "gate", "yard") with { Features = Views }, 88);

        Assert.Equal(HttpStatusCode.NotFound, (await gate.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await every.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task A_viewer_is_shown_only_the_people_with_a_picture_from_a_camera_they_see()
    {
        await using ControlHostFixture host = await StartAsync();
        string gateSighting = FacesApiTests.Sighting(host, "gate", new FacesApiTests.Face(120, 0.8, Seed: 4));
        string yardSighting = FacesApiTests.Sighting(host, "yard", new FacesApiTests.Face(120, 0.8, Seed: 5));
        string a = await MadeAsync(await host.Client.PostAsJsonAsync(People, new { name = "Person A", sightingId = gateSighting }));
        string b = await MadeAsync(await host.Client.PostAsJsonAsync(People, new { name = "Person B", sightingId = yardSighting }));
        string c = Uploaded(host, "Person C");
        string staff = await MadeAsync(await host.Client.PostAsJsonAsync(Lists, new { name = "Staff" }));
        foreach (string person in new[] { a, b, c })
        {
            using HttpResponseMessage added = await host.Client.PostAsJsonAsync($"{Lists}/{staff}/members", new { identityId = person });
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        }

        HttpClient gate = await UserAsync(host, ScopedUser.ViewOnly("gina", "gate") with { Features = Views }, 89);
        HttpClient every = await UserAsync(host, ScopedUser.ViewOnly("eve", "gate", "yard") with { Features = Views }, 90);
        static async Task<string[]> Ids(HttpClient client, string url) =>
            [.. (await client.GetFromJsonAsync<JsonElement>(url)).GetProperty("items").EnumerateArray()
                .Select(item => (item.TryGetProperty("identityId", out JsonElement id) ? id : item.GetProperty("id")).GetString()!).Order(StringComparer.Ordinal)];

        Assert.Equal([a], await Ids(gate, People));
        Assert.Equal([a], await Ids(gate, $"{Lists}/{staff}/members"));
        Assert.Equal(HttpStatusCode.NotFound, (await gate.GetAsync($"{People}/{b}")).StatusCode);
        Assert.Equal(new[] { a, b, c }.Order(StringComparer.Ordinal), await Ids(every, People));
        Assert.Equal(new[] { a, b, c }.Order(StringComparer.Ordinal), await Ids(host.Client, $"{Lists}/{staff}/members"));
    }

    [Fact]
    public async Task A_demoted_admin_loses_faces_manage_and_view()
    {
        await using ControlHostFixture host = await StartAsync();
        AccountStore accounts = host.Services.GetRequiredService<AccountStore>();
        UserRecord ada = accounts.CreateUser(new NewUser("ada", null, Role.Admin, Permissions.All, CameraScope.All, CameraScope.All, "a-long-enough-password"));
        FaceReaders readers = new(Assert.Single(host.Services.GetRequiredService<ModuleRegistry>().All, module => module.Id == "faces"));
        Assert.True(readers.MayManage(new Principal(ada.ToAccessUser())));

        UserRecord demoted = accounts.UpdateUser(ada.Id, new UserChange(Role: Role.Viewer, Permissions: PermissionRules.DefaultFor(Role.Viewer)));

        Assert.False(readers.MayManage(new Principal(demoted.ToAccessUser())));
        Assert.False(readers.MayRead(new Principal(demoted.ToAccessUser())));
    }

    [Fact]
    public async Task A_lists_member_count_counts_only_the_people_the_user_is_shown()
    {
        // PR 463 review: a list's count does not tell a viewer how many people they may not see are on it.
        await using ControlHostFixture host = await StartAsync();
        string a = await MadeAsync(await host.Client.PostAsJsonAsync(People,
            new { name = "Person A", sightingId = FacesApiTests.Sighting(host, "gate", new FacesApiTests.Face(120, 0.8, Seed: 4)) }));
        string b = await MadeAsync(await host.Client.PostAsJsonAsync(People,
            new { name = "Person B", sightingId = FacesApiTests.Sighting(host, "yard", new FacesApiTests.Face(120, 0.8, Seed: 5)) }));
        string c = Uploaded(host, "Person C");
        string staff = await MadeAsync(await host.Client.PostAsJsonAsync(Lists, new { name = "Staff" }));
        foreach (string person in new[] { a, b, c })
        {
            using HttpResponseMessage added = await host.Client.PostAsJsonAsync($"{Lists}/{staff}/members", new { identityId = person });
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        }

        HttpClient gate = await UserAsync(host, ScopedUser.ViewOnly("gina", "gate") with { Features = Views }, 91);
        HttpClient max = await UserAsync(host, ScopedUser.ViewOnly("max", "gate") with { Features = Manages }, 92);
        static async Task<int> Count(HttpClient client) =>
            Assert.Single((await client.GetFromJsonAsync<JsonElement>(Lists)).GetProperty("items").EnumerateArray()).GetProperty("memberCount").GetInt32();
        using HttpResponseMessage renamed = await max.PutAsJsonAsync($"{Lists}/{staff}", new { name = "Team" });

        Assert.Equal(1, await Count(gate));
        Assert.Equal(1, (await renamed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("memberCount").GetInt32());
        Assert.Equal(3, await Count(host.Client));
    }

    [Fact]
    public async Task A_manager_cannot_rename_or_list_a_person_they_are_not_shown_and_is_answered_as_for_no_such_person()
    {
        // PR 463 review: a manage route answered with the name of a person the manager may not see.
        await using ControlHostFixture host = await StartAsync();
        string b = await MadeAsync(await host.Client.PostAsJsonAsync(People,
            new { name = "Person B", sightingId = FacesApiTests.Sighting(host, "yard", new FacesApiTests.Face(120, 0.8, Seed: 5)) }));
        string staff = await MadeAsync(await host.Client.PostAsJsonAsync(Lists, new { name = "Staff" }));
        HttpClient max = await UserAsync(host, ScopedUser.ViewOnly("max", "gate") with { Features = Manages }, 93);

        using HttpResponseMessage rename = await max.PutAsJsonAsync($"{People}/{b}", new { name = "Renamed" });
        using HttpResponseMessage renameNobody = await max.PutAsJsonAsync($"{People}/nobody", new { name = "Renamed" });
        using HttpResponseMessage add = await max.PostAsJsonAsync($"{Lists}/{staff}/members", new { identityId = b });
        using HttpResponseMessage addNobody = await max.PostAsJsonAsync($"{Lists}/{staff}/members", new { identityId = "nobody" });

        Assert.Equal(HttpStatusCode.NotFound, rename.StatusCode);
        Assert.Equal(await ProblemAsync(renameNobody), await ProblemAsync(rename));
        Assert.Equal(addNobody.StatusCode, add.StatusCode);
        Assert.Equal(await ProblemAsync(addNobody), await ProblemAsync(add));
        Assert.DoesNotContain("Person B", await rename.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.DoesNotContain("Person B", await add.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal("Person B", host.Services.GetRequiredService<IdentityStore>().Get(b)!.Name);
        Assert.Empty(host.Services.GetRequiredService<ListStore>().Members(staff));
    }

    [Fact]
    public async Task A_manager_cannot_add_a_sample_to_delete_or_take_off_a_list_a_person_they_are_not_shown_and_is_answered_as_for_no_such_person()
    {
        // PR 464 review: every manage route on a person checks that the manager is shown them, as renaming does.
        await using ControlHostFixture host = await StartAsync();
        string b = await MadeAsync(await host.Client.PostAsJsonAsync(People,
            new { name = "Person B", sightingId = FacesApiTests.Sighting(host, "yard", new FacesApiTests.Face(120, 0.8, Seed: 5)) }));
        string staff = await MadeAsync(await host.Client.PostAsJsonAsync(Lists, new { name = "Staff" }));
        using (HttpResponseMessage added = await host.Client.PostAsJsonAsync($"{Lists}/{staff}/members", new { identityId = b }))
        {
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        }

        string gate = FacesApiTests.Sighting(host, "gate", new FacesApiTests.Face(120, 0.8, Seed: 4));
        HttpClient max = await UserAsync(host, ScopedUser.ViewOnly("max", "gate") with { Features = Manages }, 94);

        using HttpResponseMessage sample = await max.PostAsJsonAsync($"{People}/{b}/samples", new { sightingId = gate });
        using HttpResponseMessage sampleNobody = await max.PostAsJsonAsync($"{People}/nobody/samples", new { sightingId = gate });
        using HttpResponseMessage takenOff = await max.DeleteAsync($"{Lists}/{staff}/members/{b}");
        using HttpResponseMessage takenOffNobody = await max.DeleteAsync($"{Lists}/{staff}/members/nobody");
        using HttpResponseMessage deleted = await max.DeleteAsync($"{People}/{b}?confirm={b}");
        using HttpResponseMessage deletedNobody = await max.DeleteAsync($"{People}/nobody?confirm=nobody");

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound), (sample.StatusCode, deleted.StatusCode, takenOff.StatusCode));
        Assert.Equal(await ProblemAsync(sampleNobody), await ProblemAsync(sample));
        Assert.Equal(await ProblemAsync(deletedNobody), await ProblemAsync(deleted));
        Assert.Equal(await ProblemAsync(takenOffNobody), await ProblemAsync(takenOff));
        Assert.Single(host.Services.GetRequiredService<FaceSampleStore>().Samples(b));
        Assert.Equal("Person B", host.Services.GetRequiredService<IdentityStore>().Get(b)!.Name);
        Assert.Single(host.Services.GetRequiredService<ListStore>().Members(staff));
    }

    [Fact]
    public async Task A_manager_cannot_remove_a_sample_of_a_person_or_camera_they_are_not_shown_and_is_answered_as_for_no_such_sample()
    {
        // A delete that checked only that the person exists would tell a hidden person or sample apart from none by 204 against 404.
        await using ControlHostFixture host = await StartAsync();
        FaceSampleStore store = host.Services.GetRequiredService<FaceSampleStore>();
        string hidden = await MadeAsync(await host.Client.PostAsJsonAsync(People,
            new { name = "Person B", sightingId = FacesApiTests.Sighting(host, "yard", new FacesApiTests.Face(120, 0.8, Seed: 5)) }));
        string shown = await MadeAsync(await host.Client.PostAsJsonAsync(People,
            new { name = "Person A", sightingId = FacesApiTests.Sighting(host, "gate", new FacesApiTests.Face(120, 0.8, Seed: 4)) }));
        using (HttpResponseMessage added = await host.Client.PostAsJsonAsync($"{People}/{shown}/samples",
            new { sightingId = FacesApiTests.Sighting(host, "yard", new FacesApiTests.Face(130, 0.9, Seed: 6)) }))
        {
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        }

        string hiddenSample = store.Samples(hidden).Single().Id;
        string yardSample = store.Samples(shown).Single(sample => sample.CameraId == "yard").Id;
        string gateSample = store.Samples(shown).Single(sample => sample.CameraId == "gate").Id;
        HttpClient max = await UserAsync(host, ScopedUser.ViewOnly("max", "gate") with { Features = Manages }, 96);

        using HttpResponseMessage ofHidden = await max.DeleteAsync($"{People}/{hidden}/samples/{hiddenSample}");
        using HttpResponseMessage ofYard = await max.DeleteAsync($"{People}/{shown}/samples/{yardSample}");
        using HttpResponseMessage ofNobody = await max.DeleteAsync($"{People}/nobody/samples/{hiddenSample}");
        using HttpResponseMessage noSuchSample = await max.DeleteAsync($"{People}/{shown}/samples/no-such-sample");

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (ofHidden.StatusCode, ofYard.StatusCode));
        Assert.Equal(await ProblemAsync(ofNobody), await ProblemAsync(ofHidden));
        Assert.Equal(await ProblemAsync(noSuchSample), await ProblemAsync(ofYard));
        Assert.Single(store.Samples(hidden));
        Assert.Equal(2, store.Samples(shown).Count);

        // The sample on his own camera is his to remove.
        using HttpResponseMessage ofGate = await max.DeleteAsync($"{People}/{shown}/samples/{gateSample}");
        Assert.Equal(HttpStatusCode.NoContent, ofGate.StatusCode);
        Assert.Equal(yardSample, store.Samples(shown).Single().Id);
    }

    [Fact]
    public async Task A_manager_who_cannot_watch_every_camera_of_a_persons_data_cannot_delete_them()
    {
        // Deleting a person takes their faces on every camera they were seen on, so it needs manage and every one of those
        // cameras. Max manages faces on the gate only: he is shown the person (their gate picture) but is refused, before anything goes.
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        string a = await MadeAsync(await host.Client.PostAsJsonAsync(People,
            new { name = "Person A", sightingId = FacesApiTests.Sighting(host, "gate", new FacesApiTests.Face(120, 0.8, Seed: 4)) }));
        using (HttpResponseMessage added = await host.Client.PostAsJsonAsync($"{People}/{a}/samples",
            new { sightingId = FacesApiTests.Sighting(host, "yard", new FacesApiTests.Face(130, 0.9, Seed: 6)) }))
        {
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        }

        HttpClient max = await UserAsync(host, ScopedUser.ViewOnly("max", "gate") with { Features = Manages }, 95);
        Assert.Equal(HttpStatusCode.OK, (await max.GetAsync($"{People}/{a}")).StatusCode);

        using HttpResponseMessage refused = await max.DeleteAsync($"{People}/{a}?confirm={a}");

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(2, host.Services.GetRequiredService<FaceSampleStore>().Samples(a).Count);
        Assert.NotNull(host.Services.GetRequiredService<IdentityStore>().Get(a));
        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        Assert.DoesNotContain(audit, entry => entry.Action is "identity_delete_started" or "identity_deleted");

        using HttpResponseMessage deleted = await host.Client.DeleteAsync($"{People}/{a}?confirm={a}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    [Fact]
    public async Task A_person_with_an_uploaded_sample_is_deleted_only_by_a_manager_of_every_camera()
    {
        // PR 486 review: max manages faces on the gate, the camera of the person's only sighting, but not the yard: the upload has no
        // camera, so it needs every camera.
        await using ControlHostFixture host = await StartAsync();
        string a = await MadeAsync(await host.Client.PostAsJsonAsync(People,
            new { name = "Person A", sightingId = FacesApiTests.Sighting(host, "gate", new FacesApiTests.Face(120, 0.8, Seed: 4)) }));
        string crop = host.Services.GetRequiredService<EnrichmentCropStore>().Write("faces_gallery", a, DateTimeOffset.UtcNow, "u2", [0xFF, 0xD8, 7, 0xFF, 0xD9]);
        Assert.NotNull(host.Services.GetRequiredService<FaceSampleStore>().Add(a, crop, "upload", null, 0.7, "arcface", "1",
            [.. Enumerable.Range(0, 8).Select(n => (float)(n + 1))], "admin"));
        HttpClient max = await UserAsync(host, ScopedUser.ViewOnly("max", "gate") with { Features = Manages }, 96);

        using HttpResponseMessage refused = await max.DeleteAsync($"{People}/{a}?confirm={a}");

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(2, host.Services.GetRequiredService<FaceSampleStore>().Samples(a).Count);
        HttpClient all = await UserAsync(host, ScopedUser.ViewOnly("vic", "gate", "yard") with { Features = Manages }, 97);
        using HttpResponseMessage deleted = await all.DeleteAsync($"{People}/{a}?confirm={a}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    /// <summary>Person A from a gate sighting, and person B from a gate sighting with a second sample from <paramref name="second"/>.</summary>
    private static async Task<(string A, string B)> TwoPeopleAsync(ControlHostFixture host, string second)
    {
        string a = await MadeAsync(await host.Client.PostAsJsonAsync(People,
            new { name = "Person A", sightingId = FacesApiTests.Sighting(host, "gate", new FacesApiTests.Face(120, 0.8, Seed: 4)) }));
        string b = await MadeAsync(await host.Client.PostAsJsonAsync(People,
            new { name = "Person B", sightingId = FacesApiTests.Sighting(host, "gate", new FacesApiTests.Face(125, 0.8, Seed: 5)) }));
        if (second == "upload")
        {
            string crop = host.Services.GetRequiredService<EnrichmentCropStore>().Write("faces_gallery", b, DateTimeOffset.UtcNow, "u2", [0xFF, 0xD8, 7, 0xFF, 0xD9]);
            Assert.NotNull(host.Services.GetRequiredService<FaceSampleStore>().Add(b, crop, "upload", null, 0.7, "arcface", "1",
                [.. Enumerable.Range(0, 8).Select(n => (float)(n + 1))], "admin"));
        }
        else
        {
            using HttpResponseMessage added = await host.Client.PostAsJsonAsync($"{People}/{b}/samples",
                new { sightingId = FacesApiTests.Sighting(host, second, new FacesApiTests.Face(130, 0.9, Seed: 6)) });
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        }

        return (a, b);
    }

    [Theory]
    [InlineData("yard")]
    [InlineData("upload")]
    public async Task A_manager_who_cannot_watch_every_camera_of_either_persons_data_cannot_merge_them(string second)
    {
        // A merge moves B's faces on every camera B was seen on, so, like a delete, it needs manage and every camera of either
        // person's data (an upload: every camera). Max manages faces on the gate only: he is shown both, and is refused before anything changes.
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        (string a, string b) = await TwoPeopleAsync(host, second);
        HttpClient max = await UserAsync(host, ScopedUser.ViewOnly("max", "gate") with { Features = Manages }, 98);
        Assert.Equal(HttpStatusCode.OK, (await max.GetAsync($"{People}/{b}")).StatusCode);

        using HttpResponseMessage refused = await max.PostAsJsonAsync($"{People}/{a}/merge", new { from = b, confirm = "Person B" });

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(2, host.Services.GetRequiredService<FaceSampleStore>().Samples(b).Count);
        Assert.Single(host.Services.GetRequiredService<FaceSampleStore>().Samples(a));
        Assert.NotNull(host.Services.GetRequiredService<IdentityStore>().Get(b));
        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        Assert.DoesNotContain(audit, entry => entry.Action == "identity_merged");

        HttpClient vic = await UserAsync(host, ScopedUser.ViewOnly("vic", "gate", "yard") with { Features = Manages }, 99);
        using HttpResponseMessage merged = await vic.PostAsJsonAsync($"{People}/{a}/merge", new { from = b, confirm = "Person B" });
        Assert.Equal(HttpStatusCode.OK, merged.StatusCode);
    }

    [Fact]
    public async Task A_manager_of_some_cameras_finishes_a_merge_cut_short_at_its_last_step_by_merging_again()
    {
        // B keeps their pictures until the merge's last write, so a manager who is shown B only through them (max, the gate)
        // still finds B after a stop and can run the merge again.
        await using ControlHostFixture host = await StartAsync();
        (string a, string b) = await TwoPeopleAsync(host, "gate");
        HttpClient max = await UserAsync(host, ScopedUser.ViewOnly("max", "gate") with { Features = Manages }, 101);
        ControlDatabase control = host.Services.GetRequiredService<ControlDatabase>();
        void Run(string sql) => control.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            return command.ExecuteNonQuery();
        });

        Run("CREATE TRIGGER injected BEFORE DELETE ON identities BEGIN SELECT RAISE(ABORT, 'injected'); END;");
        try
        {
            using HttpResponseMessage cut = await max.PostAsJsonAsync($"{People}/{a}/merge", new { from = b, confirm = "Person B" });
            Assert.Equal(HttpStatusCode.InternalServerError, cut.StatusCode);
        }
        catch (SqliteException)
        {
            // The test host may hand the failure to the caller as it is.
        }

        Run("DROP TRIGGER injected;");
        Assert.Equal(HttpStatusCode.OK, (await max.GetAsync($"{People}/{b}")).StatusCode);

        using HttpResponseMessage merged = await max.PostAsJsonAsync($"{People}/{a}/merge", new { from = b, confirm = "Person B" });

        Assert.Equal(HttpStatusCode.OK, merged.StatusCode);
        Assert.Null(host.Services.GetRequiredService<IdentityStore>().Get(b));
        Assert.Equal(3, host.Services.GetRequiredService<FaceSampleStore>().Samples(a).Count);
    }

    [Theory]
    [InlineData("logs", "BEFORE UPDATE ON events")]
    [InlineData("logs", "BEFORE UPDATE ON enrichments")]
    [InlineData("control", "BEFORE DELETE ON identities")]
    public async Task A_manager_of_some_cameras_finishes_a_cut_short_merge_of_a_person_shown_only_through_a_face(string database, string when)
    {
        // PR 511 review: B has no sample and is shown to max (the gate) only by a gate face that named them. Wherever the merge stops (at
        // the events, at the faces, at the last write), max can run it again: the events are rewritten before the faces, and a B left with
        // nothing on any camera is merged by whoever is shown A and may merge.
        await using ControlHostFixture host = await StartAsync();
        string a = await MadeAsync(await host.Client.PostAsJsonAsync(People,
            new { name = "Person A", sightingId = FacesApiTests.Sighting(host, "gate", new FacesApiTests.Face(120, 0.8, Seed: 4)) }));
        string b = await MadeAsync(await host.Client.PostAsJsonAsync(People, new { name = "Person B" }));
        string sighting = FacesApiTests.Sighting(host, "gate", new FacesApiTests.Face(125, 0.8, Seed: 5));
        string face = Assert.Single(host.Services.GetRequiredService<EnrichmentStore>().ForObject(sighting, "faces")).Id;
        host.Services.GetRequiredService<FaceSightingStore>().SetNamed(sighting, b, [face]);
        (string source, string kind) = host.Services.GetRequiredService<ModuleRegistry>().Find("faces")!.Tier2!.EventParts;
        string eventId = Bullseye.Control.Host.Tier2.EnrichmentIngest.EventIdOf("faces", sighting);
        host.Services.GetRequiredService<EventStore>().Insert(new Bullseye.Control.Domain.Events.BoxEvent(eventId, source, kind, "gate",
            Bullseye.Control.Domain.Events.EventSeverity.Info, DateTimeOffset.UtcNow.AddMinutes(-10), DateTimeOffset.UtcNow.AddMinutes(-9), "Face",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["objectId"] = sighting,
                [FaceIngest.IdentityData] = b,
                [FaceIngest.NameData] = "Person B",
                [FaceIngest.WordData] = "likely",
                ["lists"] = "[]",
            }));
        HttpClient max = await UserAsync(host, ScopedUser.ViewOnly("max", "gate") with { Features = Manages }, 102);
        Assert.Equal(HttpStatusCode.OK, (await max.GetAsync($"{People}/{b}")).StatusCode);
        void Run(string sql)
        {
            if (database == "control")
            {
                host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
                {
                    using SqliteCommand command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = sql;
                    return command.ExecuteNonQuery();
                });
                return;
            }

            using SqliteConnection logs = host.Services.GetRequiredService<LogDatabase>().Connect();
            using SqliteCommand run = logs.CreateCommand();
            run.CommandText = sql;
            run.ExecuteNonQuery();
        }

        Run($"CREATE TRIGGER injected {when} BEGIN SELECT RAISE(ABORT, 'injected'); END;");
        try
        {
            using HttpResponseMessage cut = await max.PostAsJsonAsync($"{People}/{a}/merge", new { from = b, confirm = "Person B" });
            Assert.Equal(HttpStatusCode.InternalServerError, cut.StatusCode);
        }
        catch (SqliteException)
        {
            // The test host may hand the failure to the caller as it is.
        }

        Run("DROP TRIGGER injected;");
        Assert.NotNull(host.Services.GetRequiredService<IdentityStore>().Get(b));

        using HttpResponseMessage merged = await max.PostAsJsonAsync($"{People}/{a}/merge", new { from = b, confirm = "Person B" });

        Assert.Equal(HttpStatusCode.OK, merged.StatusCode);
        Assert.Null(host.Services.GetRequiredService<IdentityStore>().Get(b));
        Assert.Equal(a, host.Services.GetRequiredService<EventStore>().Find(eventId)!.Data[FaceIngest.IdentityData]);
    }

    [Theory]
    [InlineData("from")]
    [InlineData("into")]
    public async Task A_merge_with_an_id_that_is_not_canonical_is_answered_as_no_such_person_and_touches_no_file(string which)
    {
        // PR 511 re-review: an upper-cased id is no person, and on a disk that ignores case it would name B's real folder; it is refused
        // before any lookup or sweep, so B's crops and samples all stay.
        await using ControlHostFixture host = await StartAsync();
        (string a, string b) = await TwoPeopleAsync(host, "yard");
        FaceSampleStore samples = host.Services.GetRequiredService<FaceSampleStore>();
        EnrichmentCropStore crops = host.Services.GetRequiredService<EnrichmentCropStore>();
        string[] files = [.. samples.Samples(b).Concat(samples.Samples(a)).Select(sample => crops.PathOf(sample.CropRef)!)];

        using HttpResponseMessage refused = which == "from"
            ? await host.Client.PostAsJsonAsync($"{People}/{a}/merge", new { from = b.ToUpperInvariant(), confirm = "Person B" })
            : await host.Client.PostAsJsonAsync($"{People}/{b.ToUpperInvariant()}/merge", new { from = a, confirm = "Person A" });

        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.All(files, file => Assert.True(File.Exists(file), file));
        Assert.Equal(2, samples.Samples(b).Count);
        Assert.Single(samples.Samples(a));
    }

    [Fact]
    public async Task A_merge_is_confirmed_with_the_merged_persons_name_audited_once_and_idempotent()
    {
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        (string a, string b) = await TwoPeopleAsync(host, "yard");
        HttpClient viewer = await UserAsync(host, ScopedUser.ViewOnly("val", "gate", "yard") with { Features = Views }, 100);

        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync($"{People}/{a}/merge", new { from = b, confirm = "Person B" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PostAsJsonAsync($"{People}/{a}/merge", new { from = b, confirm = b })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PostAsJsonAsync($"{People}/{a}/merge", new { from = a, confirm = "Person A" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PostAsJsonAsync($"{People}/{a}/merge", new { confirm = "Person B" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.PostAsJsonAsync($"{People}/{a}/merge", new { from = "nobody", confirm = "Person B" })).StatusCode);
        Assert.Equal(2, host.Services.GetRequiredService<FaceSampleStore>().Samples(b).Count);

        using HttpResponseMessage merged = await host.Client.PostAsJsonAsync($"{People}/{a}/merge", new { from = b, confirm = "Person B" });

        Assert.Equal(HttpStatusCode.OK, merged.StatusCode);
        JsonElement person = await merged.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((a, "Person A", 3), (person.GetProperty("id").GetString(), person.GetProperty("name").GetString(), person.GetProperty("samples").GetArrayLength()));
        Assert.Null(host.Services.GetRequiredService<IdentityStore>().Get(b));
        using HttpResponseMessage again = await host.Client.PostAsJsonAsync($"{People}/{a}/merge", new { from = b, confirm = "Person B" });
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        StoredAudit row = Assert.Single(audit, entry => entry.Action == "identity_merged");
        Assert.Equal($"identity:{a}", row.Target);
        Assert.DoesNotContain("Person B", row.Description, StringComparison.Ordinal);
    }

    /// <summary>A problem's body less its trace id, which differs per request.</summary>
    private static async Task<string> ProblemAsync(HttpResponseMessage response)
    {
        System.Text.Json.Nodes.JsonObject problem = (await response.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>())!;
        problem.Remove("traceId");
        return problem.ToJsonString();
    }
}
