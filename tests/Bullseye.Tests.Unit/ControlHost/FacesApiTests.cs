using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Faces;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// 1h Task 7: the faces module's people, lists and samples on a real host. The module is available in the shipped manifest;
/// these tests still run it from a copy with the flag forced off. Faces are synthetic: placeholder JPEG bytes and made-up vectors; no real face or
/// name.
/// </summary>
public sealed class FacesApiTests
{
    private const string Lists = "api/v1/faces/lists";
    private const string People = "api/v1/faces/identities";
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    /// <summary>The built-in modules with faces available, as it will ship once Tasks 8 and 11 land.</summary>
    internal static ModuleRegistry FacesAvailable() => FacesFlag(comingLater: false);

    /// <summary>The built-in modules with faces' coming-later flag forced to a value; true is a fixture, since the shipped manifest no longer sets it.</summary>
    private static ModuleRegistry FacesFlag(bool comingLater) => new(
        [.. ModuleRegistry.BuiltinTexts().Select(each =>
        {
            if (each.Name != "faces.json")
            {
                return each;
            }

            JsonObject manifest = JsonNode.Parse(each.Json)!.AsObject();
            manifest["comingLater"] = comingLater;
            return (each.Name, manifest.ToJsonString());
        })],
        ManifestSchema.Builtin());

    private static async Task<ControlHostFixture> StartAsync(bool on = true)
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddSingleton(FacesAvailable()));
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        if (on)
        {
            host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { FaceRecognition = true });
        }

        await host.SignInAsync();
        return host;
    }

    /// <summary>One face of a person track: its enrichment (value as the AI host writes it), its crop on the disk and its vector.</summary>
    internal sealed record Face(int SizePx, double Quality, bool Small = false, int Seed = 1);

    /// <summary>A person track on a camera with its faces; returns the track's id, which is the sighting's id.</summary>
    internal static string Sighting(ControlHostFixture host, string camera, params Face[] faces)
    {
        DateTimeOffset start = DateTimeOffset.UtcNow.AddMinutes(-10);
        string objectId = GlobalIds.New(start, Random);
        LogsHarness.PutObject(host.Services.GetRequiredService<LogDatabase>(), host.Services.GetRequiredService<ObjectStore>(),
            new ObjectRow(objectId, camera, AnalysisSources.ServerAnalytics, DetectorLabels.Person, null, start, start.AddSeconds(5), "event", 0.9, "t", null, null, start));
        var enrichments = host.Services.GetRequiredService<EnrichmentStore>();
        var vectors = host.Services.GetRequiredService<EmbeddingStore>();
        var crops = new FaceCropStore(host.Services.GetRequiredService<EnrichmentCropStore>(), "faces");
        foreach (Face face in faces)
        {
            string id = enrichments.NewId();
            string crop = crops.WriteSighting(camera, start, id, [0xFF, 0xD8, (byte)face.Seed, 0xFF, 0xD9]);
            var value = new JsonObject { ["quality"] = face.Quality, ["size_px"] = face.SizePx };
            if (face.Small)
            {
                value["small"] = true;
            }

            Assert.True(enrichments.Add(new Enrichment(id, objectId, "faces", "face", "recorded", "scrfd", "1", value.ToJsonString(), 0.1, null, crop, start, start)));
            Assert.True(vectors.Add(new Embedding(id, "object", objectId, "faces", "face", "arcface", "1", Vector(face.Seed), start)));
        }

        return objectId;
    }

    private static float[] Vector(int seed) => [.. Enumerable.Range(0, 8).Select(n => (float)Math.Sin(seed + (n * 0.7)))];

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        using (response)
        {
            Assert.Equal(expected, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
    }

    private static async Task<string> NewList(ControlHostFixture host, string name) =>
        (await Json(await host.Client.PostAsJsonAsync(Lists, new { name }), HttpStatusCode.Created)).GetProperty("id").GetString()!;

    private static async Task<JsonElement> Enrol(ControlHostFixture host, string name, string? sightingId = null) =>
        await Json(await host.Client.PostAsJsonAsync(People, new { name, sightingId }), HttpStatusCode.Created);

    [Fact]
    public async Task Add_to_list_on_a_sighting_enrols_and_is_audited()
    {
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        string staff = await NewList(host, "Staff");
        string sighting = Sighting(host, "gate", new Face(140, 0.62, Seed: 1), new Face(120, 0.81, Seed: 2), new Face(60, 0.95, Small: true, Seed: 3));

        JsonElement person = await Enrol(host, "Person A", sighting);
        string id = person.GetProperty("id").GetString()!;
        JsonElement member = await Json(await host.Client.PostAsJsonAsync($"{Lists}/{staff}/members", new { identityId = id }), HttpStatusCode.Created);

        // The best face of at least 80 px that passes quality is the sample: never the sharper face that is too small.
        JsonElement sample = Assert.Single(person.GetProperty("samples").EnumerateArray());
        Assert.Equal("sighting", sample.GetProperty("source").GetString());
        Assert.Equal(sighting, sample.GetProperty("sightingId").GetString());
        Assert.Equal(0.81, sample.GetProperty("quality").GetDouble(), 3);
        Assert.Equal(id, member.GetProperty("identityId").GetString());
        Assert.Equal(1, member.GetProperty("sampleCount").GetInt32());

        // The sample's crop is its own copy in the gallery, never the sighting's file, and it is served.
        FaceSample stored = Assert.Single(host.Services.GetRequiredService<FaceSampleStore>().Samples(id));
        Assert.StartsWith("faces_gallery/", stored.CropRef, StringComparison.Ordinal);
        using HttpResponseMessage crop = await host.Client.GetAsync(sample.GetProperty("cropUrl").GetString()!);
        Assert.Equal(HttpStatusCode.OK, crop.StatusCode);
        Assert.Equal("image/jpeg", crop.Content.Headers.ContentType?.MediaType);
        Assert.Equal([0xFF, 0xD8, 2, 0xFF, 0xD9], await crop.Content.ReadAsByteArrayAsync());

        JsonElement listed = Assert.Single((await host.Client.GetFromJsonAsync<JsonElement>(People)).GetProperty("items").EnumerateArray());
        Assert.Equal(["Staff"], listed.GetProperty("lists").EnumerateArray().Select(list => list.GetProperty("name").GetString()));

        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Contains(audit, entry => entry.Action == "identity_changed" && entry.Target == AuditTargets.Identity(id) && entry.Description.Contains($"enrolled {AuditTargets.Placeholder}", StringComparison.Ordinal));
        Assert.Contains(audit, entry => entry.Action == "list_changed" && entry.Target == AuditTargets.Identity(id) && entry.Description.Contains($"put {AuditTargets.Placeholder} on the list Staff", StringComparison.Ordinal));
        // Nor does any audit row: it refers to them.
        Assert.DoesNotContain(audit, entry => entry.Description.Contains("Person A", StringComparison.Ordinal));
        // No log line names the person.
        Assert.DoesNotContain("Person A", host.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sighting_with_no_face_of_80_px_that_passes_quality_enrols_nobody()
    {
        await using ControlHostFixture host = await StartAsync();
        // faces.min_size below the owner's floor: still no sample under 80 px.
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { FaceRecognition = true, FaceMinSize = 40 });
        string small = Sighting(host, "gate", new Face(79, 0.9, Seed: 1), new Face(200, 0.9, Small: true, Seed: 2));
        string blurred = Sighting(host, "gate", new Face(150, FaceEnrolment.LeastQuality - 0.05, Seed: 3));

        using HttpResponseMessage first = await host.Client.PostAsJsonAsync(People, new { name = "Person A", sightingId = small });
        using HttpResponseMessage second = await host.Client.PostAsJsonAsync(People, new { name = "Person A", sightingId = blurred });
        string person = (await Enrol(host, "Person B")).GetProperty("id").GetString()!;
        using HttpResponseMessage third = await host.Client.PostAsJsonAsync($"{People}/{person}/samples", new { sightingId = small });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, first.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, second.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, third.StatusCode);
        Assert.Contains("sightingId", await first.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        // Nobody was made for a refused enrolment, and the person enrolled without a sighting has no sample.
        Assert.Equal(["Person B"], (await host.Client.GetFromJsonAsync<JsonElement>(People)).GetProperty("items").EnumerateArray().Select(each => each.GetProperty("name").GetString()));
        Assert.Empty(host.Services.GetRequiredService<FaceSampleStore>().All());
    }

    [Fact]
    public async Task Removing_from_a_list_keeps_the_identity()
    {
        await using ControlHostFixture host = await StartAsync();
        string staff = await NewList(host, "Staff");
        string person = (await Enrol(host, "Person A", Sighting(host, "gate", new Face(120, 0.8)))).GetProperty("id").GetString()!;
        await Json(await host.Client.PostAsJsonAsync($"{Lists}/{staff}/members", new { identityId = person }), HttpStatusCode.Created);

        using HttpResponseMessage removed = await host.Client.DeleteAsync($"{Lists}/{staff}/members/{person}");
        using HttpResponseMessage again = await host.Client.DeleteAsync($"{Lists}/{staff}/members/{person}");

        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Empty((await host.Client.GetFromJsonAsync<JsonElement>($"{Lists}/{staff}/members")).GetProperty("items").EnumerateArray());
        JsonElement kept = await host.Client.GetFromJsonAsync<JsonElement>($"{People}/{person}");
        Assert.Equal("Person A", kept.GetProperty("name").GetString());
        Assert.Single(kept.GetProperty("samples").EnumerateArray());
    }

    [Fact]
    public async Task A_viewer_cannot_enrol_or_see_people()
    {
        await using ControlHostFixture host = await StartAsync();
        string sighting = Sighting(host, "gate", new Face(120, 0.8));
        string person = (await Enrol(host, "Person A", sighting)).GetProperty("id").GetString()!;
        string sample = host.Services.GetRequiredService<FaceSampleStore>().Samples(person)[0].Id;
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.71"));
        await ScopedUser.ViewOnly("vera", "gate").SignInAsync(host, viewer);

        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync(People, new { name = "Person B", sightingId = sighting })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync($"{People}/{person}/samples", new { sightingId = sighting })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.DeleteAsync($"{People}/{person}?confirm={person}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync(Lists, new { name = "Mine" })).StatusCode);
        // A viewer has no faces access until it is given, so sees no one.
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync(People)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync($"{People}/{person}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync($"{People}/{person}/samples/{sample}/crop")).StatusCode);
        Assert.Single(host.Services.GetRequiredService<FaceSampleStore>().All());
    }

    [Fact]
    public async Task An_identity_on_no_list_alerts_nobody()
    {
        await using ControlHostFixture host = await StartAsync();
        int filters = Rows(host, "filters");

        string person = (await Enrol(host, "Person A", Sighting(host, "gate", new Face(120, 0.8)))).GetProperty("id").GetString()!;

        // Enrolling makes no filter and puts the person on no list: only a list's own filter ever alerts for a face (Task 11).
        Assert.Equal(filters, Rows(host, "filters"));
        Assert.Equal(0, Rows(host, "list_members"));
        Assert.Empty((await host.Client.GetFromJsonAsync<JsonElement>($"{People}/{person}")).GetProperty("lists").EnumerateArray());
    }

    [Fact]
    public async Task A_list_is_born_with_its_filter_and_a_delete_keeps_its_people()
    {
        await using ControlHostFixture host = await StartAsync();
        JsonElement made = await Json(await host.Client.PostAsJsonAsync(Lists, new { name = "Staff" }), HttpStatusCode.Created);
        string staff = made.GetProperty("id").GetString()!;
        string person = (await Enrol(host, "Person A")).GetProperty("id").GetString()!;
        await Json(await host.Client.PostAsJsonAsync($"{Lists}/{staff}/members", new { identityId = person }), HttpStatusCode.Created);
        using HttpResponseMessage twin = await host.Client.PostAsJsonAsync(Lists, new { name = "Staff" });

        JsonElement renamed = await Json(await host.Client.PutAsJsonAsync($"{Lists}/{staff}", new { name = "Team" }), HttpStatusCode.OK);
        using HttpResponseMessage deleted = await host.Client.DeleteAsync($"{Lists}/{staff}");

        Assert.NotNull(made.GetProperty("ruleId").GetString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, twin.StatusCode);
        Assert.Equal("Team", renamed.GetProperty("name").GetString());
        Assert.Equal(1, renamed.GetProperty("memberCount").GetInt32());
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty((await host.Client.GetFromJsonAsync<JsonElement>(Lists)).GetProperty("items").EnumerateArray());
        Assert.Single((await host.Client.GetFromJsonAsync<JsonElement>(People)).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task A_plates_list_or_vehicle_is_not_reached_through_faces()
    {
        await using ControlHostFixture host = await StartAsync();
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("yard", new SettingsLayer { Plates = true });
        IdentityList plates = host.Services.GetRequiredService<ListStore>().Create("plates", "Banned")!;
        Identity car = host.Services.GetRequiredService<IdentityStore>().Create("plates", "plate", "Grey van", "admin");

        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.DeleteAsync($"{Lists}/{plates.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync($"{People}/{car.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.DeleteAsync($"{People}/{car.Id}?confirm={car.Id}")).StatusCode);
        Assert.NotNull(host.Services.GetRequiredService<ListStore>().Get(plates.Id));
        Assert.NotNull(host.Services.GetRequiredService<IdentityStore>().Get(car.Id));
    }

    [Fact]
    public async Task A_sample_is_removed_through_its_own_person_only()
    {
        await using ControlHostFixture host = await StartAsync();
        string a = (await Enrol(host, "Person A", Sighting(host, "gate", new Face(120, 0.8, Seed: 1)))).GetProperty("id").GetString()!;
        string b = (await Enrol(host, "Person B", Sighting(host, "gate", new Face(120, 0.8, Seed: 2)))).GetProperty("id").GetString()!;
        var samples = host.Services.GetRequiredService<FaceSampleStore>();
        string theirs = samples.Samples(b)[0].Id;
        string mine = samples.Samples(a)[0].Id;

        using HttpResponseMessage across = await host.Client.DeleteAsync($"{People}/{a}/samples/{theirs}");
        using HttpResponseMessage own = await host.Client.DeleteAsync($"{People}/{a}/samples/{mine}");
        using HttpResponseMessage again = await host.Client.DeleteAsync($"{People}/{a}/samples/{mine}");

        Assert.Equal(HttpStatusCode.NotFound, across.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, own.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Single(samples.Samples(b));
        Assert.Empty(samples.Samples(a));
    }

    [Fact]
    public async Task Deleting_a_person_asks_for_their_id_keeps_events_and_others_and_is_audited()
    {
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        string seen = Sighting(host, "gate", new Face(120, 0.8, Seed: 1));
        string a = (await Enrol(host, "Person A", seen)).GetProperty("id").GetString()!;
        string b = (await Enrol(host, "Person B", seen)).GetProperty("id").GetString()!;
        host.Services.GetRequiredService<FaceSightingStore>().SetNamed(seen, a, [.. host.Services.GetRequiredService<EnrichmentStore>().ForObject(seen).Select(face => face.Id)]);
        long events = LogRows(host, "events");

        using HttpResponseMessage unconfirmed = await host.Client.DeleteAsync($"{People}/{a}");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unconfirmed.StatusCode);
        Assert.NotNull(host.Services.GetRequiredService<IdentityStore>().Get(a));

        using HttpResponseMessage deleted = await host.Client.DeleteAsync($"{People}/{a}?confirm={a}");
        using HttpResponseMessage again = await host.Client.DeleteAsync($"{People}/{a}?confirm={a}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync($"{People}/{a}")).StatusCode);
        Assert.Empty(host.Services.GetRequiredService<EnrichmentStore>().ForObject(seen));
        Assert.Single(host.Services.GetRequiredService<FaceSampleStore>().Samples(b));
        Assert.NotNull(host.Services.GetRequiredService<ObjectStore>().Find(seen));
        Assert.Equal(events, LogRows(host, "events"));
        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        // 1h D11: a start row and an end row, each once, and no other row for the delete.
        // Both refer to the person by their id, never by name: the name is read when a row is shown.
        Assert.Single(audit, entry => entry.Action == "identity_delete_started" && entry.Target == AuditTargets.Identity(a));
        Assert.Single(audit, entry => entry.Action == "identity_deleted" && entry.Target == AuditTargets.Identity(a));
        Assert.DoesNotContain(audit, entry => entry.Description.Contains("Person A", StringComparison.Ordinal));
        Assert.DoesNotContain(audit, entry => entry.Action == "identity_changed" && entry.Description.Contains("deleted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task While_faces_are_off_writes_are_refused_but_a_person_can_still_be_deleted()
    {
        await using ControlHostFixture host = await StartAsync();
        string person = (await Enrol(host, "Person A")).GetProperty("id").GetString()!;
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { FaceRecognition = false });

        using HttpResponseMessage enrol = await host.Client.PostAsJsonAsync(People, new { name = "Person B" });
        using HttpResponseMessage read = await host.Client.GetAsync(People);
        using HttpResponseMessage deleted = await host.Client.DeleteAsync($"{People}/{person}?confirm={person}");

        Assert.Equal(HttpStatusCode.Conflict, enrol.StatusCode);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    /// <summary>A person with one uploaded sample, made through the stores (no API write, so faces need not be on).</summary>
    private static (string Person, string Sample) Stored(ControlHostFixture host, string name, int seed)
    {
        Identity person = host.Services.GetRequiredService<IdentityStore>().Create("faces", "person", name, "admin");
        string crop = host.Services.GetRequiredService<EnrichmentCropStore>().Write("faces_gallery", person.Id, DateTimeOffset.UtcNow, $"s{seed}", [0xFF, 0xD8, (byte)seed, 0xFF, 0xD9]);
        FaceSample sample = host.Services.GetRequiredService<FaceSampleStore>().Add(person.Id, crop, "upload", null, 0.8, "arcface", "1", Vector(seed), "admin")!;
        return (person.Id, sample.Id);
    }

    [Fact]
    public async Task With_no_camera_a_viewer_sees_no_people_and_no_face()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddSingleton(FacesAvailable()));
        await host.SignInAsync();
        (string person, string sample) = Stored(host, "Person A", 1);
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.71"));
        await ScopedUser.ViewOnly("vera").SignInAsync(host, viewer);

        // Without the faces feature a gallery is never shown, cameras or none.
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync(People)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync($"{People}/{person}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync($"{People}/{person}/samples/{sample}/crop")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync($"{People}/{person}/samples/{sample}/crop")).StatusCode);
    }

    [Fact]
    public async Task A_face_push_picture_is_served_to_whoever_may_see_the_cameras_recordings()
    {
        // 1h Task 11: a face list's push carries the address of its best crop, which the device fetches with the user's session.
        await using ControlHostFixture host = await StartAsync();
        string sighting = Sighting(host, "gate", new Face(120, 0.8, Seed: 4));
        string crop = Assert.Single(host.Services.GetRequiredService<EnrichmentStore>().ForObject(sighting, "faces")).Id;
        string url = $"api/v1/faces/reads/{crop}/crop";

        using HttpResponseMessage mine = await host.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        Assert.Equal([0xFF, 0xD8, 4, 0xFF, 0xD9], await mine.Content.ReadAsByteArrayAsync());

        HttpClient yard = host.NewBrowser(IPAddress.Parse("192.0.2.72"));
        await (ScopedUser.ViewOnly("yuri", "yard") with { Features = FaceAccessTests.Views }).SignInAsync(host, yard);
        // A face of a camera they may not see is not there for them, faces access or not.
        Assert.Equal(HttpStatusCode.NotFound, (await yard.GetAsync(url)).StatusCode);
        HttpClient gate = host.NewBrowser(IPAddress.Parse("192.0.2.73"));
        await ScopedUser.ViewOnly("gina", "gate").SignInAsync(host, gate);
        // Seeing the face's camera is not enough; faces are read with the faces feature at view.
        Assert.Equal(HttpStatusCode.Forbidden, (await gate.GetAsync(url)).StatusCode);
        HttpClient viewing = host.NewBrowser(IPAddress.Parse("192.0.2.75"));
        await (ScopedUser.ViewOnly("vic", "gate") with { Features = FaceAccessTests.Views }).SignInAsync(host, viewing);
        Assert.Equal(HttpStatusCode.OK, (await viewing.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync($"api/v1/faces/reads/{GlobalIds.New(DateTimeOffset.UtcNow, Random)}/crop")).StatusCode);
    }

    [Fact]
    public async Task A_face_lists_break_is_its_own_or_follows_the_setting_and_is_audited()
    {
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        string staff = await NewList(host, "Staff");
        JsonElement made = Assert.Single((await host.Client.GetFromJsonAsync<JsonElement>(Lists)).GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, made.GetProperty("cooldownSeconds").ValueKind);

        JsonElement own = await Json(await host.Client.PutAsJsonAsync($"{Lists}/{staff}/cooldown", new { seconds = 300 }), HttpStatusCode.OK);
        Assert.Equal(300, own.GetProperty("cooldownSeconds").GetInt32());
        Assert.Equal(TimeSpan.FromMinutes(5), host.Services.GetRequiredService<ListStore>().Get(staff)!.Cooldown);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PutAsJsonAsync($"{Lists}/{staff}/cooldown", new { seconds = 86_401 })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PutAsJsonAsync($"{Lists}/{staff}/cooldown", new { seconds = -1 })).StatusCode);

        JsonElement back = await Json(await host.Client.PutAsJsonAsync($"{Lists}/{staff}/cooldown", new { seconds = (int?)null }), HttpStatusCode.OK);
        Assert.Equal(JsonValueKind.Null, back.GetProperty("cooldownSeconds").ValueKind);
        Assert.Null(host.Services.GetRequiredService<ListStore>().Get(staff)!.Cooldown);

        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.74"));
        await ScopedUser.ViewOnly("vera", "gate").SignInAsync(host, viewer);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PutAsJsonAsync($"{Lists}/{staff}/cooldown", new { seconds = 60 })).StatusCode);

        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Contains(audit, entry => entry.Action == "list_changed" && entry.Description.Contains("break of the list Staff", StringComparison.Ordinal)
            && entry.Description.Contains("5 min", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_filter_on_a_plate_list_is_refused_while_only_faces_is_on()
    {
        // PR 458 review: list_match is offered by faces and plates; a list's own module must be on, not just any that offers the kind.
        await using ControlHostFixture host = await StartAsync();
        IdentityList banned = host.Services.GetRequiredService<ListStore>().Create("plates", "Banned")!;
        string staff = await NewList(host, "Staff");

        using HttpResponseMessage plate = await host.Client.PostAsJsonAsync("api/v1/filters", new
        {
            name = "Banned cars",
            visibility = "private",
            conditions = Conditions(banned.Id)
        });
        using HttpResponseMessage face = await host.Client.PostAsJsonAsync("api/v1/filters", new
        {
            name = "Staff seen",
            visibility = "private",
            conditions = Conditions(staff)
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, plate.StatusCode);
        Assert.Equal(HttpStatusCode.Created, face.StatusCode);
    }

    private static JsonElement Conditions(string list) =>
        JsonDocument.Parse(new Bullseye.Control.Domain.Filters.FilterConditions([new Bullseye.Control.Domain.Filters.ListMatchCondition([list])]).ToJson()).RootElement;

    [Fact]
    public void The_faces_manifest_offers_list_match_and_its_break_setting()
    {
        Bullseye.Control.Domain.Modules.ModuleManifest faces = FacesAvailable().All.Single(module => module.Id == "faces");

        Assert.Contains(Bullseye.Control.Domain.Filters.ListMatchCondition.Name, faces.Contributes.FilterConditions);
        Assert.Contains(SettingPaths.FaceListCooldown, faces.Settings);
        Assert.Equal(SettingPaths.FaceListCooldown, faces.Tier2!.ListCooldown);
    }

    [Fact]
    public async Task A_sample_picture_is_served_only_through_its_own_person()
    {
        await using ControlHostFixture host = await StartAsync();
        (string a, string mine) = Stored(host, "Person A", 1);
        (_, string theirs) = Stored(host, "Person B", 2);

        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync($"{People}/{a}/samples/{theirs}/crop")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync($"{People}/{a}/samples/{mine}/crop")).StatusCode);
    }

    [Fact]
    public async Task With_a_manifest_marked_coming_later_writes_are_refused_reads_are_empty_and_a_delete_finds_nobody()
    {
        // A fixture manifest marking faces "Coming later", whatever the camera's switch says.
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddSingleton(FacesFlag(comingLater: true)));
        MediaLinkTests.AddCamera(host, "gate");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { FaceRecognition = true });
        await host.SignInAsync();

        using HttpResponseMessage list = await host.Client.PostAsJsonAsync(Lists, new { name = "Staff" });
        using HttpResponseMessage enrol = await host.Client.PostAsJsonAsync(People, new { name = "Person A" });
        using HttpResponseMessage deleted = await host.Client.DeleteAsync($"{People}/nobody?confirm=nobody");

        Assert.Equal(HttpStatusCode.Conflict, list.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, enrol.StatusCode);
        Assert.Empty((await host.Client.GetFromJsonAsync<JsonElement>(People)).GetProperty("items").EnumerateArray());
        Assert.Empty((await host.Client.GetFromJsonAsync<JsonElement>(Lists)).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, deleted.StatusCode);
    }

    [Fact]
    public async Task A_person_delete_retried_after_the_person_went_finishes_the_sightings()
    {
        await using ControlHostFixture host = await StartAsync();
        string seen = Sighting(host, "gate", new Face(120, 0.8));
        string a = (await Enrol(host, "Person A", seen)).GetProperty("id").GetString()!;
        host.Services.GetRequiredService<FaceSightingStore>().SetNamed(seen, a, [.. host.Services.GetRequiredService<EnrichmentStore>().ForObject(seen).Select(face => face.Id)]);
        // A delete that stopped after the person: the sightings still name them.
        host.Services.GetRequiredService<FaceSampleStore>().DeleteIdentity(a);

        using HttpResponseMessage retried = await host.Client.DeleteAsync($"{People}/{a}?confirm={a}");
        using HttpResponseMessage again = await host.Client.DeleteAsync($"{People}/{a}?confirm={a}");

        Assert.Equal(HttpStatusCode.NoContent, retried.StatusCode);
        Assert.Empty(host.Services.GetRequiredService<EnrichmentStore>().ForObject(seen));
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    private static long LogRows(ControlHostFixture host, string table)
    {
        using SqliteConnection connection = host.Services.GetRequiredService<LogDatabase>().Connect();
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // A test's own table name.
        command.CommandText = $"SELECT count(*) FROM {table}";
#pragma warning restore CA2100
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static int Rows(ControlHostFixture host, string table) => host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // A test's own table name.
        command.CommandText = $"SELECT count(*) FROM {table}";
#pragma warning restore CA2100
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    });
}
