using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Add to person (the faces docs' first gap): any face, or a group of unknown faces, added as samples of a person the manager chose, through
/// the samples API. Faces manage plus the face's camera; audited; idempotent; and a face that already names someone else asks first (409
/// <c>linkedPerson</c>), as Add to list does. Synthetic faces only: placeholder JPEG bytes and made-up unit vectors.
/// </summary>
public sealed class FaceAddSampleTests
{
    private const string People = "api/v1/faces/identities";
    private const string Groups = "api/v1/faces/unknown-groups";

    private static async Task<ControlHostFixture> StartAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddSingleton(FacesApiTests.FacesAvailable()));
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { FaceRecognition = true });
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

    private static async Task<string> PersonAsync(ControlHostFixture host, string name, string? sightingId = null) =>
        (await Json(await host.Client.PostAsJsonAsync(People, new { name, sightingId }), HttpStatusCode.Created)).GetProperty("id").GetString()!;

    private static async Task<HttpClient> UserAsync(ControlHostFixture host, ScopedUser user, byte octet)
    {
        HttpClient client = host.NewBrowser(IPAddress.Parse($"192.0.2.{octet}"));
        await user.SignInAsync(host, client);
        return client;
    }

    [Fact]
    public async Task A_face_added_to_a_chosen_person_is_their_sample_once_with_its_camera_and_audited_once()
    {
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        string person = await PersonAsync(host, "Person A");
        string track = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1));

        JsonElement added = await Json(await host.Client.PostAsJsonAsync($"{People}/{person}/samples", new { sightingId = track }), HttpStatusCode.Created);
        JsonElement again = await Json(await host.Client.PostAsJsonAsync($"{People}/{person}/samples", new { sightingId = track }), HttpStatusCode.OK);

        // The same face again answers with the sample it already is: nothing added, nothing audited twice.
        Assert.Equal(added.GetProperty("id").GetString(), again.GetProperty("id").GetString());
        FaceSample sample = Assert.Single(host.Services.GetRequiredService<FaceSampleStore>().Samples(person));
        Assert.Equal("gate", sample.CameraId);
        Assert.Equal("sighting", sample.Source);
        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Single(audit, entry => entry.Target == AuditTargets.Identity(person) && entry.Description.Contains("added a sample", StringComparison.Ordinal));
        Assert.DoesNotContain("Person A", host.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_face_that_names_someone_else_asks_first_and_is_added_to_the_chosen_person_only_when_told()
    {
        await using ControlHostFixture host = await StartAsync();
        string first = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1));
        string a = await PersonAsync(host, "Person A", first);
        string b = await PersonAsync(host, "Person B");
        string track = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1, 0.05));
        FaceSightingsApiTests.FaceEvent(host, track, FaceSightingsApiTests.Named(a));

        using HttpResponseMessage asked = await host.Client.PostAsJsonAsync($"{People}/{b}/samples", new { sightingId = track });
        // One of A's own samples is linked to A too.
        using HttpResponseMessage own = await host.Client.PostAsJsonAsync($"{People}/{b}/samples", new { sightingId = first });

        Assert.Equal(HttpStatusCode.Conflict, asked.StatusCode);
        JsonElement problem = await asked.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(a, problem.GetProperty("linkedPerson").GetProperty("id").GetString());
        Assert.Equal("Person A", problem.GetProperty("linkedPerson").GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.Conflict, own.StatusCode);
        Assert.Empty(host.Services.GetRequiredService<FaceSampleStore>().Samples(b));

        await Json(await host.Client.PostAsJsonAsync($"{People}/{b}/samples", new { sightingId = track, resolve = AddFaceSampleRequest.AddAnyway }), HttpStatusCode.Created);
        // The person the face names is the one chosen: no question.
        await Json(await host.Client.PostAsJsonAsync($"{People}/{a}/samples", new { sightingId = track }), HttpStatusCode.Created);
        using HttpResponseMessage wrong = await host.Client.PostAsJsonAsync($"{People}/{b}/samples", new { sightingId = first, resolve = "newPerson" });

        Assert.Equal(track, Assert.Single(host.Services.GetRequiredService<FaceSampleStore>().Samples(b)).SourceObjectId);
        Assert.Equal(2, host.Services.GetRequiredService<FaceSampleStore>().Samples(a).Count);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
    }

    [Fact]
    public async Task Adding_a_face_needs_faces_manage_its_camera_and_a_person_the_manager_is_shown()
    {
        await using ControlHostFixture host = await StartAsync();
        string person = await PersonAsync(host, "Person A", FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1)));
        string yard = FaceSightingsApiTests.Track(host, "yard", FaceSightingsApiTests.FaceOf(2));
        string gate = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(3));
        string hidden = await PersonAsync(host, "Person B", FaceSightingsApiTests.Track(host, "yard", FaceSightingsApiTests.FaceOf(4)));
        HttpClient vic = await UserAsync(host, ScopedUser.ViewOnly("vic", "gate", "yard") with { Features = FaceAccessTests.Views }, 71);
        HttpClient max = await UserAsync(host, ScopedUser.ViewOnly("max", "gate") with { Features = FaceAccessTests.Manages }, 72);

        using HttpResponseMessage viewer = await vic.PostAsJsonAsync($"{People}/{person}/samples", new { sightingId = gate });
        using HttpResponseMessage otherCamera = await max.PostAsJsonAsync($"{People}/{person}/samples", new { sightingId = yard });
        using HttpResponseMessage notShown = await max.PostAsJsonAsync($"{People}/{hidden}/samples", new { sightingId = gate });
        using HttpResponseMessage allowed = await max.PostAsJsonAsync($"{People}/{person}/samples", new { sightingId = gate });

        Assert.Equal(HttpStatusCode.Forbidden, viewer.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, otherCamera.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, notShown.StatusCode);
        Assert.Equal(HttpStatusCode.Created, allowed.StatusCode);
        Assert.Equal(2, host.Services.GetRequiredService<FaceSampleStore>().Samples(person).Count);
        Assert.Single(host.Services.GetRequiredService<FaceSampleStore>().Samples(hidden));
    }

    [Fact]
    public async Task A_group_added_to_a_chosen_person_gives_its_best_faces_once_and_is_audited_once()
    {
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        string person = await PersonAsync(host, "Person C");
        string[] tracks = [.. Enumerable.Range(0, 7).Select(n => FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1, n * 0.03), quality: 0.6 + (n * 0.05)))];
        string group = Assert.Single((await host.Client.GetFromJsonAsync<JsonElement>(Groups)).GetProperty("items").EnumerateArray()).GetProperty("id").GetString()!;

        JsonElement added = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/samples", new { identityId = person }), HttpStatusCode.OK);
        JsonElement again = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/samples", new { identityId = person }), HttpStatusCode.OK);

        Assert.Equal(person, added.GetProperty("id").GetString());
        Assert.Equal(person, again.GetProperty("id").GetString());
        IReadOnlyList<FaceSample> samples = host.Services.GetRequiredService<FaceSampleStore>().Samples(person);
        Assert.Equal(tracks[2..].Order(StringComparer.Ordinal), samples.Select(sample => sample.SourceObjectId!).Order(StringComparer.Ordinal));
        // Its faces name the person now, so the group is gone.
        Assert.Empty((await host.Client.GetFromJsonAsync<JsonElement>(Groups)).GetProperty("items").EnumerateArray());
        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Single(audit, entry => entry.Target == AuditTargets.Identity(person) && entry.Description.Contains("added", StringComparison.Ordinal)
            && entry.Description.Contains("group", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_group_linked_to_someone_else_asks_first_and_a_viewer_cannot_add_it()
    {
        await using ControlHostFixture host = await StartAsync();
        // As in FaceSightingsApiTests: five alike faces named Person C, and a chain off them whose far end is a group linked to C by the data.
        foreach (int n in Enumerable.Range(0, 5))
        {
            FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1, n * 0.02), quality: 0.9);
        }

        FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1, 0.9), quality: 0.4);
        string far = FaceSightingsApiTests.Track(host, "gate", FaceSightingsApiTests.FaceOf(1, 1.8), quality: 0.35);
        string first = Assert.Single((await host.Client.GetFromJsonAsync<JsonElement>(Groups)).GetProperty("items").EnumerateArray()).GetProperty("id").GetString()!;
        string c = (await Json(await host.Client.PostAsJsonAsync($"{Groups}/{first}/name", new { name = "Person C", listIds = Array.Empty<string>() }),
            HttpStatusCode.Created)).GetProperty("id").GetString()!;
        string b = await PersonAsync(host, "Person B");
        string group = Assert.Single((await host.Client.GetFromJsonAsync<JsonElement>(Groups)).GetProperty("items").EnumerateArray()).GetProperty("id").GetString()!;
        HttpClient vic = await UserAsync(host, ScopedUser.ViewOnly("vic", "gate", "yard") with { Features = FaceAccessTests.Views }, 73);

        using HttpResponseMessage viewer = await vic.PostAsJsonAsync($"{Groups}/{group}/samples", new { identityId = b });
        using HttpResponseMessage asked = await host.Client.PostAsJsonAsync($"{Groups}/{group}/samples", new { identityId = b });

        Assert.Equal(HttpStatusCode.Forbidden, viewer.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, asked.StatusCode);
        Assert.Equal(c, (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("linkedPerson").GetProperty("id").GetString());
        Assert.Empty(host.Services.GetRequiredService<FaceSampleStore>().Samples(b));

        await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/samples", new { identityId = b, resolve = AddFaceSampleRequest.AddAnyway }), HttpStatusCode.OK);
        Assert.Contains(host.Services.GetRequiredService<FaceSampleStore>().Samples(b), sample => sample.SourceObjectId == far);
    }
}
