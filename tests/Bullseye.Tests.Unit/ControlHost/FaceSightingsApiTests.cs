using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Faces;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The Faces screen's Recent sightings and Unknown faces on a real host (1h Task 12's server side). Every route goes through
/// <see cref="FaceReaders"/>: the faces feature at view and the cameras whose recordings the user may watch; naming a group needs manage.
/// Faces are synthetic: placeholder JPEG bytes and made-up unit vectors, one axis per made-up person; no real face or name.
/// </summary>
public sealed class FaceSightingsApiTests
{
    private const string Sightings = "api/v1/faces/sightings";
    private const string Groups = "api/v1/faces/unknown-groups";
    private const string People = "api/v1/faces/identities";
    private const string Lists = "api/v1/faces/lists";
    private const int Dim = 8;
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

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

    /// <summary>A made-up person's face: their axis, turned a little by <paramref name="turn"/> (still alike above the threshold).</summary>
    internal static float[] FaceOf(int person, double turn = 0)
    {
        var vector = new float[Dim];
        vector[person % Dim] = (float)Math.Cos(turn);
        vector[(person + 1) % Dim] = (float)Math.Sin(turn);
        return vector;
    }

    /// <summary>A person track with one face (120 px unless <paramref name="small"/>), made <paramref name="ago"/> before now; its id.</summary>
    internal static string Track(ControlHostFixture host, string camera, float[] vector, double quality = 0.8, bool small = false, TimeSpan? ago = null,
        int size = 120)
    {
        DateTimeOffset start = host.Time.GetUtcNow() - (ago ?? TimeSpan.FromMinutes(10));
        string objectId = GlobalIds.New(start, Random);
        LogsHarness.PutObject(host.Services.GetRequiredService<LogDatabase>(), host.Services.GetRequiredService<ObjectStore>(),
            new ObjectRow(objectId, camera, AnalysisSources.ServerAnalytics, DetectorLabels.Person, null, start, start.AddSeconds(5), "event", 0.9, "t", null, null, start));
        var enrichments = host.Services.GetRequiredService<EnrichmentStore>();
        string id = enrichments.NewId();
        string crop = new FaceCropStore(host.Services.GetRequiredService<EnrichmentCropStore>(), "faces")
            .WriteSighting(camera, start, id, [0xFF, 0xD8, (byte)(quality * 100), 0xFF, 0xD9]);
        var value = new JsonObject { ["quality"] = quality, ["size_px"] = small ? 40 : size };
        if (small)
        {
            value["small"] = true;
        }

        Assert.True(enrichments.Add(new Enrichment(id, objectId, "faces", "face", "recorded", "scrfd", "1", value.ToJsonString(), 0.1, null, crop, start, start)));
        Assert.True(host.Services.GetRequiredService<EmbeddingStore>().Add(new Embedding(id, "object", objectId, "faces", "face", "arcface", "1", vector, start)));
        return objectId;
    }

    /// <summary>The track's face event, as the ingest writes it, with <paramref name="claim"/>'s keys on top of the shared ones.</summary>
    internal static void FaceEvent(ControlHostFixture host, string objectId, IReadOnlyDictionary<string, string> claim)
    {
        ObjectRow track = host.Services.GetRequiredService<ObjectStore>().Find(objectId)!;
        var data = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [EnrichmentIngest.ObjectData] = objectId,
            [EnrichmentIngest.EnrichmentData] = host.Services.GetRequiredService<EnrichmentStore>().ForObject(objectId, "faces")[0].Id,
            [EnrichmentIngest.ModelData] = "scrfd",
            [EnrichmentIngest.ModelVersionData] = "1",
            [EnrichmentIngest.ListsData] = "[]",
        };
        foreach ((string key, string text) in claim)
        {
            data[key] = text;
        }

        host.Services.GetRequiredService<EventStore>().Insert(new BoxEvent(EnrichmentIngest.EventIdOf("faces", objectId), AnalysisSources.ServerAnalytics, "face",
            track.CameraId, EventSeverity.Info, track.Start, track.End, "Faces: face", data));

        // As the ingest does: the faces a name rests on carry the person as their search key, a suggestion or an unknown face none.
        if (claim.TryGetValue(FaceIngest.IdentityData, out string? named))
        {
            host.Services.GetRequiredService<FaceSightingStore>().SetNamed(objectId, named,
                [.. host.Services.GetRequiredService<EnrichmentStore>().ForObject(objectId, "faces").Select(face => face.Id)]);
        }
    }

    internal static Dictionary<string, string> Named(string identity, string confidence = "0.820", string word = "likely", string method = "face") => new()
    {
        [FaceIngest.IdentityData] = identity,
        [FaceIngest.MethodData] = method,
        [EnrichmentIngest.ConfidenceData] = confidence,
        [FaceIngest.WordData] = word,
    };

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

    private static JsonElement[] Items(JsonElement page) => [.. page.GetProperty("items").EnumerateArray()];

    // ---------- Recent sightings ----------

    [Fact]
    public async Task Sightings_are_newest_first_and_only_from_cameras_the_user_may_watch()
    {
        await using ControlHostFixture host = await StartAsync();
        string older = Track(host, "gate", FaceOf(1), ago: TimeSpan.FromMinutes(30));
        string newer = Track(host, "gate", FaceOf(2), ago: TimeSpan.FromMinutes(5));
        string yard = Track(host, "yard", FaceOf(3), ago: TimeSpan.FromMinutes(1));
        foreach (string track in new[] { older, newer, yard })
        {
            FaceEvent(host, track, new Dictionary<string, string>());
        }

        JsonElement all = await host.Client.GetFromJsonAsync<JsonElement>(Sightings);
        Assert.Equal([yard, newer, older], Items(all).Select(item => item.GetProperty("id").GetString()));

        HttpClient gina = await UserAsync(host, ScopedUser.ViewOnly("gina", "gate") with { Features = FaceAccessTests.Views }, 91);
        JsonElement mine = await gina.GetFromJsonAsync<JsonElement>(Sightings);
        Assert.Equal([newer, older], Items(mine).Select(item => item.GetProperty("id").GetString()));
        // A camera the user may not watch, asked by name, is answered as having nothing.
        Assert.Empty(Items(await gina.GetFromJsonAsync<JsonElement>($"{Sightings}?camera=yard")));

        HttpClient eve = await UserAsync(host, ScopedUser.ViewOnly("eve", "gate", "yard"), 92);
        Assert.Equal(HttpStatusCode.Forbidden, (await eve.GetAsync(Sightings)).StatusCode);
    }

    [Fact]
    public async Task A_sighting_names_a_person_only_with_its_method_score_and_word()
    {
        await using ControlHostFixture host = await StartAsync();
        string staff = (await Json(await host.Client.PostAsJsonAsync(Lists, new { name = "Staff" }), HttpStatusCode.Created)).GetProperty("id").GetString()!;
        string named = Track(host, "gate", FaceOf(1));
        string person = await PersonAsync(host, "Person A", named);
        using (HttpResponseMessage added = await host.Client.PostAsJsonAsync($"{Lists}/{staff}/members", new { identityId = person }))
        {
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        }

        FaceEvent(host, named, Named(person, method: "face crops + body"));
        string wordless = Track(host, "gate", FaceOf(1, 0.1));
        Dictionary<string, string> broken = Named(person);
        broken.Remove(FaceIngest.WordData);
        FaceEvent(host, wordless, broken);

        JsonElement[] items = Items(await host.Client.GetFromJsonAsync<JsonElement>(Sightings));
        JsonElement full = items.Single(item => item.GetProperty("id").GetString() == named);
        Assert.Equal(person, full.GetProperty("identity").GetProperty("id").GetString());
        Assert.Equal("Person A", full.GetProperty("identity").GetProperty("name").GetString());
        Assert.Equal("face_crops_body", full.GetProperty("method").GetString());
        Assert.Equal(0.82, full.GetProperty("confidence").GetDouble(), 3);
        Assert.Equal("likely", full.GetProperty("word").GetString());
        Assert.Equal(["Staff"], full.GetProperty("lists").EnumerateArray().Select(list => list.GetProperty("name").GetString()));
        Assert.Equal(named, full.GetProperty("objectId").GetString());

        // A person without the word that named them is never drawn as a name: the screen gets an unknown face.
        JsonElement unnamed = items.Single(item => item.GetProperty("id").GetString() == wordless);
        Assert.Equal(JsonValueKind.Null, unnamed.GetProperty("identity").ValueKind);
        Assert.Equal(JsonValueKind.Null, unnamed.GetProperty("confidence").ValueKind);
        Assert.Equal(JsonValueKind.Null, unnamed.GetProperty("word").ValueKind);
        Assert.Empty(unnamed.GetProperty("lists").EnumerateArray());
    }

    [Fact]
    public async Task A_suggestion_is_never_a_name_and_one_of_a_deleted_person_is_dropped()
    {
        await using ControlHostFixture host = await StartAsync();
        string person = await PersonAsync(host, "Person A", Track(host, "gate", FaceOf(1)));
        string suggested = Track(host, "gate", FaceOf(1, 0.2));
        FaceEvent(host, suggested, new Dictionary<string, string>
        {
            [FaceIngest.SuggestionData] = new JsonObject { ["identityId"] = person, ["name"] = "Person A", ["confidence"] = 0.25, ["method"] = "face" }.ToJsonString(),
        });
        string gone = Track(host, "gate", FaceOf(4));
        FaceEvent(host, gone, new Dictionary<string, string>
        {
            [FaceIngest.SuggestionData] = new JsonObject { ["identityId"] = "nobody", ["name"] = "Person Z", ["confidence"] = 0.25, ["method"] = "face" }.ToJsonString(),
        });

        JsonElement[] items = Items(await host.Client.GetFromJsonAsync<JsonElement>(Sightings));
        JsonElement face = items.Single(item => item.GetProperty("id").GetString() == suggested);
        Assert.Equal(JsonValueKind.Null, face.GetProperty("identity").ValueKind);
        Assert.Equal(JsonValueKind.Null, face.GetProperty("word").ValueKind);
        Assert.Equal(person, face.GetProperty("suggestion").GetProperty("identity").GetProperty("id").GetString());
        Assert.Equal(0.25, face.GetProperty("suggestion").GetProperty("confidence").GetDouble(), 3);
        Assert.Equal(JsonValueKind.Null, items.Single(item => item.GetProperty("id").GetString() == gone).GetProperty("suggestion").ValueKind);
    }

    [Fact]
    public async Task A_sighting_whose_face_retention_took_is_not_listed()
    {
        await using ControlHostFixture host = await StartAsync();
        string kept = Track(host, "gate", FaceOf(1));
        string taken = Track(host, "gate", FaceOf(2));
        FaceEvent(host, kept, new Dictionary<string, string>());
        FaceEvent(host, taken, new Dictionary<string, string>());
        host.Services.GetRequiredService<FaceSightingStore>().DeleteObjects([taken]);

        Assert.Equal([kept], Items(await host.Client.GetFromJsonAsync<JsonElement>(Sightings)).Select(item => item.GetProperty("id").GetString()));
    }

    [Fact]
    public async Task Sightings_come_a_bounded_page_at_a_time_and_every_one_once()
    {
        await using ControlHostFixture host = await StartAsync();
        int count = FaceSightings.PageSize + 3;
        var made = new List<string>();
        for (int n = 0; n < count; n++)
        {
            string track = Track(host, n % 2 == 0 ? "gate" : "yard", FaceOf(n), ago: TimeSpan.FromSeconds(10 * (count - n)));
            FaceEvent(host, track, new Dictionary<string, string>());
            made.Add(track);
        }

        JsonElement first = await host.Client.GetFromJsonAsync<JsonElement>(Sightings);
        Assert.Equal(FaceSightings.PageSize, Items(first).Length);
        string next = first.GetProperty("next").GetString()!;
        JsonElement second = await host.Client.GetFromJsonAsync<JsonElement>($"{Sightings}?cursor={Uri.EscapeDataString(next)}");
        Assert.Equal(JsonValueKind.Null, second.GetProperty("next").ValueKind);

        string[] seen = [.. Items(first).Concat(Items(second)).Select(item => item.GetProperty("id").GetString()!)];
        Assert.Equal(made.AsEnumerable().Reverse(), seen);
    }

    [Fact]
    public async Task A_sightings_picture_is_its_faces_for_who_may_watch_its_camera()
    {
        await using ControlHostFixture host = await StartAsync();
        string gate = Track(host, "gate", FaceOf(1));
        string yard = Track(host, "yard", FaceOf(2));
        FaceEvent(host, gate, new Dictionary<string, string>());
        FaceEvent(host, yard, new Dictionary<string, string>());
        string cropUrl = Items(await host.Client.GetFromJsonAsync<JsonElement>(Sightings))
            .Single(item => item.GetProperty("id").GetString() == gate).GetProperty("cropUrl").GetString()!;
        Assert.Equal($"{Sightings}/{gate}/crop", cropUrl);

        HttpClient gina = await UserAsync(host, ScopedUser.ViewOnly("gina", "gate") with { Features = FaceAccessTests.Views }, 93);
        Assert.Equal(HttpStatusCode.OK, (await gina.GetAsync(cropUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await gina.GetAsync($"{Sightings}/{yard}/crop")).StatusCode);
    }

    // ---------- Unknown faces ----------

    [Fact]
    public async Task Unknown_faces_alike_are_one_group_and_named_faces_are_in_none()
    {
        await using ControlHostFixture host = await StartAsync();
        Track(host, "gate", FaceOf(1), ago: TimeSpan.FromHours(3));
        Track(host, "gate", FaceOf(1, 0.2), ago: TimeSpan.FromHours(1));
        Track(host, "gate", FaceOf(5));
        string named = Track(host, "gate", FaceOf(1, 0.1));
        string person = await PersonAsync(host, "Person A");
        host.Services.GetRequiredService<FaceSightingStore>().SetNamed(named, person,
            [host.Services.GetRequiredService<EnrichmentStore>().ForObject(named, "faces")[0].Id]);
        // Small faces only link a track: they are in no group.
        Track(host, "gate", FaceOf(6), small: true);

        JsonElement[] groups = Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups));

        Assert.Equal([2, 1], groups.Select(group => group.GetProperty("count").GetInt32()).Order().Reverse());
        JsonElement two = groups.Single(group => group.GetProperty("count").GetInt32() == 2);
        Assert.Equal(["gate"], two.GetProperty("cameras").EnumerateArray().Select(camera => camera.GetString()));
        Assert.True(two.GetProperty("firstAt").GetDateTimeOffset() < two.GetProperty("lastAt").GetDateTimeOffset());
        using HttpResponseMessage crop = await host.Client.GetAsync(two.GetProperty("cropUrl").GetString()!);
        Assert.Equal(HttpStatusCode.OK, crop.StatusCode);
    }

    [Fact]
    public async Task A_group_shows_a_viewer_only_its_faces_from_cameras_they_watch()
    {
        // The safe rule: faces of cameras the user may not watch are left out before grouping, so they neither show nor link two faces.
        await using ControlHostFixture host = await StartAsync();
        Track(host, "gate", FaceOf(1));
        Track(host, "yard", FaceOf(1, 0.1));
        Track(host, "yard", FaceOf(3));

        JsonElement[] admin = Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups));
        Assert.Contains(admin, group => group.GetProperty("count").GetInt32() == 2
            && group.GetProperty("cameras").EnumerateArray().Select(camera => camera.GetString()).Order().SequenceEqual(["gate", "yard"]));

        HttpClient gina = await UserAsync(host, ScopedUser.ViewOnly("gina", "gate") with { Features = FaceAccessTests.Views }, 94);
        JsonElement only = Assert.Single(Items(await gina.GetFromJsonAsync<JsonElement>(Groups)));
        Assert.Equal(1, only.GetProperty("count").GetInt32());
        Assert.Equal(["gate"], only.GetProperty("cameras").EnumerateArray().Select(camera => camera.GetString()));
    }

    [Fact]
    public async Task Unknown_faces_older_than_their_cameras_retention_are_in_no_group()
    {
        await using ControlHostFixture host = await StartAsync();
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer
        {
            FaceRecognition = true,
            UnknownFaceRetention = UnknownFaceRetention.OfDays(2),
        });
        Track(host, "gate", FaceOf(1), ago: TimeSpan.FromDays(3));
        Track(host, "gate", FaceOf(2), ago: TimeSpan.FromHours(1));

        JsonElement only = Assert.Single(Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups)));
        Assert.Equal(1, only.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task Naming_a_group_enrols_its_best_faces_with_their_camera_on_the_lists_once_and_is_audited()
    {
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        string staff = (await Json(await host.Client.PostAsJsonAsync(Lists, new { name = "Staff" }), HttpStatusCode.Created)).GetProperty("id").GetString()!;
        string[] tracks = [.. Enumerable.Range(0, 7).Select(n => Track(host, "gate", FaceOf(1, n * 0.03), quality: 0.6 + (n * 0.05)))];
        string group = Assert.Single(Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups))).GetProperty("id").GetString()!;

        JsonElement person = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/name", new { name = "Person C", listIds = new[] { staff } }),
            HttpStatusCode.Created);

        string id = person.GetProperty("id").GetString()!;
        Assert.Equal(["Staff"], person.GetProperty("lists").EnumerateArray().Select(list => list.GetProperty("name").GetString()));
        IReadOnlyList<FaceSample> samples = host.Services.GetRequiredService<FaceSampleStore>().Samples(id);
        // The five best faces, through the enrolment path: each a copy that keeps its camera.
        Assert.Equal(5, samples.Count);
        Assert.All(samples, sample => Assert.Equal("gate", sample.CameraId));
        Assert.Equal(tracks[2..].Order(StringComparer.Ordinal), samples.Select(sample => sample.SourceObjectId!).Order(StringComparer.Ordinal));
        // Named once: its faces now name the person, so the group is gone.
        Assert.Empty(Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups)));

        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Contains(audit, entry => entry.Action == "identity_changed" && entry.Description.Contains("named a group of unknown faces \"Person C\"", StringComparison.Ordinal));
        Assert.DoesNotContain("Person C", host.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Naming_a_group_rewrites_only_events_still_there_quietly_and_revives_nothing()
    {
        // PR 469 review: the group's tracks are matched again, but a past event is only revised, never made or revived, and the revision
        // is quiet; a track whose event was purged, or whose faces retention took, stays as it is.
        await using ControlHostFixture host = await StartAsync();
        // Qualities apart, so the group is known by tracks[0]'s face whichever face ids were drawn: taking tracks[3]'s faces never changes it
        // (equal qualities made the id the lowest random face id: when that was tracks[3]'s, the group was gone, 404).
        string[] tracks = [.. Enumerable.Range(0, 4).Select(n => Track(host, "gate", FaceOf(1, n * 0.05), quality: 0.9 - (n * 0.1)))];
        FaceEvent(host, tracks[0], new Dictionary<string, string>());
        FaceEvent(host, tracks[1], new Dictionary<string, string>());
        // tracks[2] has no face event (purged, or never recorded); tracks[3]'s faces go before the naming.
        string group = Assert.Single(Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups))).GetProperty("id").GetString()!;
        host.Services.GetRequiredService<FaceSightingStore>().DeleteObjects([tracks[3]]);
        var changes = new System.Collections.Concurrent.ConcurrentQueue<EventChange>();
        // Only the group's face events: the host's own events (a camera's health) come and go meanwhile. A sentinel published after the
        // naming reaches this subscriber after everything the naming published, in order: its arrival is the condition waited for.
        HashSet<string> faceEvents = [.. tracks.Select(track => EnrichmentIngest.EventIdOf("faces", track))];
        var sentinel = new BoxEvent("sentinel-of-the-naming-test", AnalysisSources.ServerAnalytics, "face", "gate", EventSeverity.Info,
            host.Time.GetUtcNow(), null, "sentinel", new Dictionary<string, string>());
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IEventBus bus = host.Services.GetRequiredService<IEventBus>();
        using IDisposable listening = bus.Subscribe("test-naming", (change, _) =>
        {
            if (change.Event.Id == sentinel.Id)
            {
                drained.TrySetResult();
            }
            else if (faceEvents.Contains(change.Event.Id))
            {
                changes.Enqueue(change);
            }

            return ValueTask.CompletedTask;
        });

        JsonElement person = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/name", new { name = "Person C", listIds = Array.Empty<string>() }),
            HttpStatusCode.Created);
        bus.Publish(new EventChange(sentinel, EventPhase.Started));
        await drained.Task.WaitAsync(TimeSpan.FromSeconds(30));

        EventStore events = host.Services.GetRequiredService<EventStore>();
        Assert.Equal(2, changes.Count);
        Assert.All(changes, change => Assert.True(change.Quiet && change.Phase == EventPhase.Updated, $"{change.Phase} quiet={change.Quiet}"));
        Assert.Equal(person.GetProperty("id").GetString(), events.Find(EnrichmentIngest.EventIdOf("faces", tracks[0]))!.Data[FaceIngest.IdentityData]);
        Assert.Null(events.Find(EnrichmentIngest.EventIdOf("faces", tracks[2])));
        Assert.Null(events.Find(EnrichmentIngest.EventIdOf("faces", tracks[3])));
        Assert.Empty(host.Services.GetRequiredService<EnrichmentStore>().ForObject(tracks[3], "faces"));
        Assert.DoesNotContain(host.Services.GetRequiredService<FaceSampleStore>().Samples(person.GetProperty("id").GetString()!),
            sample => sample.SourceObjectId == tracks[3]);
    }

    [Fact]
    public async Task A_group_named_once_is_never_named_into_a_second_person()
    {
        // Five tracks close to one face and a chain of two further off: the five best become the samples; the far end of the chain is not
        // matched by them and stays unknown, but it was in the named group, so naming it again answers with the same person.
        await using ControlHostFixture host = await StartAsync();
        foreach (int n in Enumerable.Range(0, 5))
        {
            Track(host, "gate", FaceOf(1, n * 0.02), quality: 0.9);
        }

        Track(host, "gate", FaceOf(1, 0.9), quality: 0.4);
        string far = Track(host, "gate", FaceOf(1, 1.8), quality: 0.35);
        string group = Assert.Single(Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups))).GetProperty("id").GetString()!;
        string first = (await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/name", new { name = "Person C", listIds = Array.Empty<string>() }),
            HttpStatusCode.Created)).GetProperty("id").GetString()!;
        host.Time.Advance(TimeSpan.FromHours(2));

        JsonElement left = Assert.Single(Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups)));
        Assert.Equal(host.Services.GetRequiredService<EnrichmentStore>().ForObject(far, "faces")[0].Id, left.GetProperty("id").GetString());
        using HttpResponseMessage again = await host.Client.PostAsJsonAsync($"{Groups}/{left.GetProperty("id").GetString()}/name",
            new { name = "Person D", listIds = Array.Empty<string>() });

        // PR 469 re-review: never answered silently with the linked person: a conflict that names them, and nothing made.
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        JsonElement problem = await again.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("urn:bullseye:problem:face-group-linked", problem.GetProperty("type").GetString());
        Assert.Equal(first, problem.GetProperty("linkedPerson").GetProperty("id").GetString());
        Assert.Equal("Person C", problem.GetProperty("linkedPerson").GetProperty("name").GetString());
        Assert.Single(host.Services.GetRequiredService<IdentityStore>().List("faces", "person"));
    }

    [Fact]
    public async Task A_group_linked_to_a_person_before_a_restart_asks_and_then_adds_to_them_or_makes_a_new_one()
    {
        // Owner, via the PR 469 reviews: a group whose faces link to a person's named tracks is read from the data, so a restart (nothing
        // remembered) still knows the link; naming it asks first (409), then adds to that person or makes a new one, as the manager says.
        await using ControlHostFixture host = await StartAsync();
        foreach (int n in Enumerable.Range(0, 5))
        {
            Track(host, "gate", FaceOf(1, n * 0.02), quality: 0.9);
        }

        // A chain off each side of the five: its near link is matched by the samples, its far end is not.
        Track(host, "gate", FaceOf(1, 0.9), quality: 0.4);
        string farOne = Track(host, "gate", FaceOf(1, 1.8), quality: 0.35);
        Track(host, "gate", FaceOf(1, -0.9), quality: 0.4);
        string farTwo = Track(host, "gate", FaceOf(1, -1.8), quality: 0.35);
        string group = Assert.Single(Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups))).GetProperty("id").GetString()!;
        string first = (await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/name", new { name = "Person C", listIds = Array.Empty<string>() }),
            HttpStatusCode.Created)).GetProperty("id").GetString()!;

        // A new service over the same store, as after a restart: both far ends are known as linked to that person from the data alone.
        ModuleManifest module = host.Services.GetRequiredService<ModuleRegistry>().All.Single(each => each.Id == "faces");
        var fresh = new UnknownFaceGroups(module, host.Services.GetRequiredService<FaceSightingStore>(), host.Services.GetRequiredService<SettingsStore>(),
            host.Services.GetRequiredService<TimeProvider>());
        IReadOnlyList<UnknownGroup> left = fresh.Groups(new Principal(User.Admin("a")), FaceReaders.Of(host.Services, module)).Groups;
        Assert.Equal(2, left.Count);
        Assert.All(left, each => Assert.Equal(first, each.NamedAs));
        UnknownGroup one = left.Single(each => each.Faces.Any(face => face.ObjectId == farOne));
        UnknownGroup two = left.Single(each => each.Faces.Any(face => face.ObjectId == farTwo));

        using (HttpResponseMessage asked = await host.Client.PostAsJsonAsync($"{Groups}/{one.Id}/name", new { name = "Person D", listIds = Array.Empty<string>() }))
        {
            Assert.Equal(HttpStatusCode.Conflict, asked.StatusCode);
        }

        JsonElement added = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{one.Id}/name",
            new { name = "Person D", listIds = Array.Empty<string>(), resolve = "addToExisting" }), HttpStatusCode.OK);
        Assert.Equal(first, added.GetProperty("id").GetString());
        Assert.Equal("Person C", added.GetProperty("name").GetString());
        Assert.Contains(host.Services.GetRequiredService<FaceSampleStore>().Samples(first), sample => sample.SourceObjectId == farOne);

        JsonElement made = await Json(await host.Client.PostAsJsonAsync($"{Groups}/{two.Id}/name",
            new { name = "Person D", listIds = Array.Empty<string>(), resolve = "newPerson" }), HttpStatusCode.Created);
        Assert.NotEqual(first, made.GetProperty("id").GetString());
        Assert.Equal("Person D", made.GetProperty("name").GetString());
        Assert.Equal(["Person C", "Person D"], host.Services.GetRequiredService<IdentityStore>().List("faces", "person").Select(person => person.Name).Order());
    }

    [Fact]
    public async Task A_link_to_a_person_the_manager_is_not_shown_is_never_told_and_a_new_person_is_made()
    {
        // Person C is enrolled only from yard; a manager of gate alone is shown the gate leftover, never told of the link.
        await using ControlHostFixture host = await StartAsync();
        foreach (int n in Enumerable.Range(0, 5))
        {
            Track(host, "yard", FaceOf(1, n * 0.02), quality: 0.9);
        }

        Track(host, "yard", FaceOf(1, 0.9), quality: 0.4);
        Track(host, "gate", FaceOf(1, 1.8), quality: 0.35);
        string group = Assert.Single(Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups))).GetProperty("id").GetString()!;
        string first = (await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/name", new { name = "Person C", listIds = Array.Empty<string>() }),
            HttpStatusCode.Created)).GetProperty("id").GetString()!;
        HttpClient max = await UserAsync(host, ScopedUser.ViewOnly("max", "gate") with { Features = FaceAccessTests.Manages }, 97);
        string left = Assert.Single(Items(await max.GetFromJsonAsync<JsonElement>(Groups))).GetProperty("id").GetString()!;

        using HttpResponseMessage asked = await max.PostAsJsonAsync($"{Groups}/{left}/name",
            new { name = "Person D", listIds = Array.Empty<string>(), resolve = "addToExisting" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, asked.StatusCode);
        Assert.DoesNotContain(first, await asked.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using HttpResponseMessage named = await max.PostAsJsonAsync($"{Groups}/{left}/name", new { name = "Person D", listIds = Array.Empty<string>() });
        string body = await named.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Created, named.StatusCode);
        Assert.DoesNotContain(first, body, StringComparison.Ordinal);
        Assert.DoesNotContain("Person C", body, StringComparison.Ordinal);
        Assert.Equal(2, host.Services.GetRequiredService<IdentityStore>().List("faces", "person").Count);
    }

    [Fact]
    public async Task A_repeat_naming_is_answered_by_whether_the_manager_is_shown_the_person()
    {
        // An admin names a group whose best faces are all on yard; a manager of gate alone sends the same request for the same group.
        // Before the naming decides the group's tracks again, Max is shown no one; once the gate face names Person C, he is (owner,
        // 2026-11-26: a person named on a face is shown to whoever may read it), and the repeat is the same person, nothing made twice.
        await using ControlHostFixture host = await StartAsync();
        foreach (int n in Enumerable.Range(0, 5))
        {
            Track(host, "yard", FaceOf(1, n * 0.02), quality: 0.9);
        }

        Track(host, "gate", FaceOf(1, 0.05), quality: 0.5);
        string group = Assert.Single(Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups))).GetProperty("id").GetString()!;
        var request = new { name = "Person C", listIds = Array.Empty<string>() };
        await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/name", request), HttpStatusCode.Created);
        HttpClient max = await UserAsync(host, ScopedUser.ViewOnly("max", "gate") with { Features = FaceAccessTests.Manages }, 98);

        string gate = host.Services.GetRequiredService<ObjectStore>().Find(host.Services.GetRequiredService<FaceSightingStore>()
            .NamingObjects(Assert.Single(host.Services.GetRequiredService<IdentityStore>().List("faces", "person")).Id)
            .Single(id => host.Services.GetRequiredService<ObjectStore>().Find(id)!.CameraId == "gate"))!.Id;
        host.Services.GetRequiredService<FaceSightingStore>().SetNamed(gate, null, []);
        using (HttpResponseMessage hidden = await max.PostAsJsonAsync($"{Groups}/{group}/name", request))
        {
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        }

        host.Services.GetRequiredService<FaceSightingStore>().SetNamed(gate, Assert.Single(host.Services.GetRequiredService<IdentityStore>().List("faces", "person")).Id,
            [.. host.Services.GetRequiredService<EnrichmentStore>().ForObject(gate, "faces").Select(face => face.Id)]);
        using HttpResponseMessage again = await max.PostAsJsonAsync($"{Groups}/{group}/name", request);

        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        Assert.Single(host.Services.GetRequiredService<IdentityStore>().List("faces", "person"));
    }

    [Fact]
    public async Task Faces_of_named_tracks_never_count_toward_the_cap()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.AddSingleton(FacesApiTests.FacesAvailable());
            services.AddSingleton(new UnknownFaceGroupLimits(Scan: 50, MostFaces: 2));
        });
        MediaLinkTests.AddCamera(host, "gate");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { FaceRecognition = true });
        await host.SignInAsync();
        string person = (await Json(await host.Client.PostAsJsonAsync(People, new { name = "Person A" }), HttpStatusCode.Created)).GetProperty("id").GetString()!;
        foreach (int n in Enumerable.Range(0, 3))
        {
            string named = Track(host, "gate", FaceOf(4, n * 0.02), ago: TimeSpan.FromMinutes(1));
            host.Services.GetRequiredService<FaceSightingStore>().SetNamed(named, person,
                [host.Services.GetRequiredService<EnrichmentStore>().ForObject(named, "faces")[0].Id]);
        }

        Track(host, "gate", FaceOf(1), ago: TimeSpan.FromMinutes(20));
        Track(host, "gate", FaceOf(3), ago: TimeSpan.FromMinutes(20));

        JsonElement groups = await host.Client.GetFromJsonAsync<JsonElement>(Groups);
        Assert.False(groups.GetProperty("truncated").GetBoolean());
        Assert.Equal(2, Items(groups).Length);
    }

    [Fact]
    public async Task A_group_list_cut_short_says_so()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.AddSingleton(FacesApiTests.FacesAvailable());
            services.AddSingleton(new UnknownFaceGroupLimits(Scan: 10, MostFaces: 2));
        });
        MediaLinkTests.AddCamera(host, "gate");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { FaceRecognition = true });
        await host.SignInAsync();
        Track(host, "gate", FaceOf(1));
        Track(host, "gate", FaceOf(3));
        Assert.False((await host.Client.GetFromJsonAsync<JsonElement>(Groups)).GetProperty("truncated").GetBoolean());

        Track(host, "gate", FaceOf(5));

        JsonElement cut = await host.Client.GetFromJsonAsync<JsonElement>(Groups);
        Assert.True(cut.GetProperty("truncated").GetBoolean());
        Assert.Equal(2, Items(cut).Length);
    }

    [Fact]
    public async Task Naming_a_group_twice_at_once_makes_one_person()
    {
        await using ControlHostFixture host = await StartAsync();
        foreach (int n in Enumerable.Range(0, 3))
        {
            Track(host, "gate", FaceOf(1, n * 0.05));
        }

        string group = Assert.Single(Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups))).GetProperty("id").GetString()!;
        HttpResponseMessage[] answers = await Task.WhenAll(
            host.Client.PostAsJsonAsync($"{Groups}/{group}/name", new { name = "Person C", listIds = Array.Empty<string>() }),
            host.Client.PostAsJsonAsync($"{Groups}/{group}/name", new { name = "Person C", listIds = Array.Empty<string>() }));

        string[] ids = [.. await Task.WhenAll(answers.Select(async answer =>
        {
            using (answer)
            {
                Assert.True(answer.IsSuccessStatusCode, ((int)answer.StatusCode).ToString(CultureInfo.InvariantCulture));
                return (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
            }
        }))];
        Assert.Single(ids.Distinct());
        Assert.Single(host.Services.GetRequiredService<IdentityStore>().List("faces", "person"));
    }

    [Fact]
    public async Task A_group_with_no_face_fit_to_enrol_names_nobody()
    {
        await using ControlHostFixture host = await StartAsync();
        Track(host, "gate", FaceOf(1), quality: 0.05);
        string group = Assert.Single(Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups))).GetProperty("id").GetString()!;

        using HttpResponseMessage refused = await host.Client.PostAsJsonAsync($"{Groups}/{group}/name", new { name = "Person C", listIds = Array.Empty<string>() });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Empty(host.Services.GetRequiredService<IdentityStore>().List("faces", "person"));
    }

    [Fact]
    public async Task Naming_needs_manage_and_a_group_the_user_is_shown()
    {
        await using ControlHostFixture host = await StartAsync();
        Track(host, "yard", FaceOf(1));
        string group = Assert.Single(Items(await host.Client.GetFromJsonAsync<JsonElement>(Groups))).GetProperty("id").GetString()!;
        HttpClient vic = await UserAsync(host, ScopedUser.ViewOnly("vic", "gate", "yard") with { Features = FaceAccessTests.Views }, 95);
        HttpClient max = await UserAsync(host, ScopedUser.ViewOnly("max", "gate") with { Features = FaceAccessTests.Manages }, 96);

        using HttpResponseMessage viewer = await vic.PostAsJsonAsync($"{Groups}/{group}/name", new { name = "Person C", listIds = Array.Empty<string>() });
        using HttpResponseMessage manager = await max.PostAsJsonAsync($"{Groups}/{group}/name", new { name = "Person C", listIds = Array.Empty<string>() });

        Assert.Equal(HttpStatusCode.Forbidden, viewer.StatusCode);
        // A group of a camera the manager may not watch is answered as no such group.
        Assert.Equal(HttpStatusCode.NotFound, manager.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await max.GetAsync($"{Groups}/{group}/crop")).StatusCode);
        Assert.Empty(host.Services.GetRequiredService<IdentityStore>().List("faces", "person"));
    }
}
