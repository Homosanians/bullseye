using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Security;
using Google.Protobuf;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using static Bullseye.Tests.Unit.ControlHost.FaceSightingsApiTests;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Correcting a face in place: "Not &lt;name&gt;" takes a sighting off a person and keeps a negative, this track is not
/// that person, which holds through a re-index, a catch-up, a decision taken again and a group's Identify; "Move to…" goes through the add's
/// own rule; a named sighting says which of the person's samples it matched; a sighting split off from a person's group asks before it is
/// added to them. None of it deletes a face, a sample or an event. Synthetic faces only: placeholder JPEG bytes and made-up unit vectors.
/// </summary>
public sealed class FaceCorrectionTests
{
    private const string People = "api/v1/faces/identities";
    private const string SightingsPath = "api/v1/faces/sightings";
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

    private static FaceIngest Ingest(ControlHostFixture host) =>
        host.Services.GetRequiredService<IReadOnlyList<ITier2Results>>().OfType<FaceIngest>().Single();

    /// <summary>The person the track's faces name now (their search key), or null.</summary>
    private static string? NamedAs(ControlHostFixture host, string track) =>
        host.Services.GetRequiredService<EnrichmentStore>().ForObject(track, "faces").Select(face => face.SearchKey).OfType<string>().FirstOrDefault();

    /// <summary>The track's sighting as Recent sightings lists it.</summary>
    private static async Task<JsonElement> SightingAsync(ControlHostFixture host, string track) =>
        Assert.Single((await host.Client.GetFromJsonAsync<JsonElement>($"{SightingsPath}?object={track}")).GetProperty("items").EnumerateArray());

    /// <summary>A track named <paramref name="person"/> by the ingest itself: its event made unknown, then decided again against the galleries.</summary>
    private static string NamedTrack(ControlHostFixture host, float[] vector)
    {
        string track = Track(host, "gate", vector);
        FaceEvent(host, track, new Dictionary<string, string> { [FaceIngest.UnknownData] = "true" });
        Ingest(host).Redecide(track);
        return track;
    }

    /// <summary>What a correction must never take: the track's faces, vectors and crop files, every sample and every event.</summary>
    private static (int Faces, int Vectors, int Crops, int Samples, long Events) Kept(ControlHostFixture host, string track)
    {
        IReadOnlyList<Bullseye.Control.Host.Store.Enrichment> faces = host.Services.GetRequiredService<EnrichmentStore>().ForObject(track, "faces");
        EnrichmentCropStore crops = host.Services.GetRequiredService<EnrichmentCropStore>();
        using SqliteConnection connection = host.Services.GetRequiredService<LogDatabase>().Connect();
        using SqliteCommand count = connection.CreateCommand();
        count.CommandText = "SELECT count(*) FROM events;";
        long events = Convert.ToInt64(count.ExecuteScalar(), CultureInfo.InvariantCulture);
        return (faces.Count, host.Services.GetRequiredService<EmbeddingStore>().ForOwner("object", track, "face").Count,
            faces.Count(face => face.CropRef is { } crop && crops.PathOf(crop) is { } path && File.Exists(path)),
            host.Services.GetRequiredService<FaceSampleStore>().All().Count, events);
    }

    private static long Negatives(ControlHostFixture host)
    {
        using SqliteConnection connection = host.Services.GetRequiredService<LogDatabase>().Connect();
        using SqliteCommand count = connection.CreateCommand();
        count.CommandText = "SELECT count(*) FROM faces_not_person;";
        return Convert.ToInt64(count.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>The track's faces read again by a re-index (a backfill job's answer replaces its rows), with the same face.</summary>
    private static void Reindex(ControlHostFixture host, string track, float[] vector)
    {
        DateTimeOffset now = host.Time.GetUtcNow();
        var job = new Tier2QueuedJob(GlobalIds.New(now, System.Security.Cryptography.RandomNumberGenerator.Create()), track, "gate", "faces", Tier2Classes.Reindex,
            now.AddMinutes(-11), now.AddMinutes(-10), [], "running", 1, null, now, now);
        var reply = new Tier2Reply { JobId = job.Id, State = "done", WallSeconds = 1, StreamRead = "main" };
        var face = new Bullseye.Contracts.Ai.Enrichment
        {
            Kind = "face",
            Model = "scrfd",
            ModelVersion = "1",
            ValueJson = """{"quality":0.8,"size_px":120}""",
            Confidence = 0.9,
            CropJpeg = ByteString.CopyFrom([0xFF, 0xD8, 7, 0xFF, 0xD9]),
            AtUnixMs = now.AddMinutes(-10).ToUnixTimeMilliseconds(),
            VectorModel = "arcface",
            VectorModelVersion = "1",
        };
        face.Vector.AddRange(vector);
        reply.Enrichments.Add(face);
        Ingest(host).Accept(job, reply);
    }

    [Fact]
    public async Task Not_a_person_takes_the_sighting_off_them_once_keeps_a_negative_and_deletes_nothing()
    {
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        string a = await PersonAsync(host, "Person A", Track(host, "gate", FaceOf(1)));
        string track = NamedTrack(host, FaceOf(1, 0.05));
        Assert.Equal(a, NamedAs(host, track));
        var before = Kept(host, track);

        JsonElement answer = await Json(await host.Client.PostAsJsonAsync($"{SightingsPath}/{track}/not-person", new { identityId = a }), HttpStatusCode.OK);
        JsonElement again = await Json(await host.Client.PostAsJsonAsync($"{SightingsPath}/{track}/not-person", new { identityId = a }), HttpStatusCode.OK);

        // The row comes back as it is now, so a screen updates it in place: it names no one.
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("sighting").GetProperty("identity").ValueKind);
        Assert.Equal(JsonValueKind.Null, again.GetProperty("sighting").GetProperty("identity").ValueKind);
        Assert.Null(NamedAs(host, track));
        Assert.Equal(JsonValueKind.Null, (await SightingAsync(host, track)).GetProperty("identity").ValueKind);
        Assert.Equal(1, Negatives(host));
        Assert.Equal(before, Kept(host, track));
        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Single(audit, entry => entry.Target == AuditTargets.Identity(a) && entry.Description.Contains("is not", StringComparison.Ordinal));
        Assert.DoesNotContain("Person A", host.Logs.Text, StringComparison.Ordinal);
    }

    /// <summary>One more face of the track, a moment after its first, with its crop file and vector.</summary>
    private static void AnotherFace(ControlHostFixture host, string track, float[] vector)
    {
        ObjectRow row = host.Services.GetRequiredService<ObjectStore>().Find(track)!;
        var enrichments = host.Services.GetRequiredService<EnrichmentStore>();
        string id = enrichments.NewId();
        DateTimeOffset at = row.Start.AddSeconds(1);
        string crop = new FaceCropStore(host.Services.GetRequiredService<EnrichmentCropStore>(), "faces")
            .WriteSighting(row.CameraId, at, id, [0xFF, 0xD8, 80, 0xFF, 0xD9]);
        Assert.True(enrichments.Add(new Bullseye.Control.Host.Store.Enrichment(id, track, "faces", "face", "recorded", "scrfd", "1",
            """{"quality":0.8,"size_px":120}""", 0.1, null, crop, at, at)));
        Assert.True(host.Services.GetRequiredService<EmbeddingStore>().Add(new Embedding(id, "object", track, "faces", "face", "arcface", "1", vector, at)));
    }

    [Fact]
    public async Task A_track_said_not_to_be_a_person_is_never_settled_on_them_so_it_keeps_its_second_look()
    {
        await using ControlHostFixture host = await StartAsync();
        string a = await PersonAsync(host, "Person A", Track(host, "gate", FaceOf(1)));
        string track = Track(host, "gate", FaceOf(1, 0.04));
        AnotherFace(host, track, FaceOf(1, 0.05));
        Assert.True(Ingest(host).Settles(track));

        await Json(await host.Client.PostAsJsonAsync($"{SightingsPath}/{track}/not-person", new { identityId = a }), HttpStatusCode.OK);

        Assert.False(Ingest(host).Settles(track));
    }

    [Fact]
    public async Task A_negative_holds_through_a_re_index_and_a_decision_taken_again()
    {
        await using ControlHostFixture host = await StartAsync();
        string a = await PersonAsync(host, "Person A", Track(host, "gate", FaceOf(1)));
        string track = NamedTrack(host, FaceOf(1, 0.05));
        await Json(await host.Client.PostAsJsonAsync($"{SightingsPath}/{track}/not-person", new { identityId = a }), HttpStatusCode.OK);

        Reindex(host, track, FaceOf(1, 0.05));
        Assert.Null(NamedAs(host, track));
        Ingest(host).Redecide(track);
        Ingest(host).Redecide(track);

        Assert.Null(NamedAs(host, track));
        JsonElement sighting = await SightingAsync(host, track);
        Assert.Equal(JsonValueKind.Null, sighting.GetProperty("identity").ValueKind);
        // Never suggested as them either.
        Assert.Equal(JsonValueKind.Null, sighting.GetProperty("suggestion").ValueKind);
        Assert.Equal(1, Negatives(host));
    }

    [Fact]
    public async Task A_group_s_identify_never_gives_a_negated_track_to_that_person()
    {
        await using ControlHostFixture host = await StartAsync();
        string b = await PersonAsync(host, "Person B", Track(host, "gate", FaceOf(5)));
        string[] tracks = [.. Enumerable.Range(1, 3).Select(n => Track(host, "gate", FaceOf(5, n * 0.04)))];
        await Json(await host.Client.PostAsJsonAsync($"{SightingsPath}/{tracks[1]}/not-person", new { identityId = b }), HttpStatusCode.OK);
        string group = Assert.Single((await host.Client.GetFromJsonAsync<JsonElement>(Groups)).GetProperty("items").EnumerateArray()).GetProperty("id").GetString()!;

        await Json(await host.Client.PostAsJsonAsync($"{Groups}/{group}/samples", new { identityId = b, resolve = AddFaceSampleRequest.AddAnyway }), HttpStatusCode.OK);

        Assert.DoesNotContain(host.Services.GetRequiredService<FaceSampleStore>().Samples(b), sample => sample.SourceObjectId == tracks[1]);
        Assert.Null(NamedAs(host, tracks[1]));
        Assert.Equal(b, NamedAs(host, tracks[0]));
    }

    [Fact]
    public async Task Move_takes_the_sighting_off_one_person_and_adds_it_to_another_by_the_add_s_rule()
    {
        await using ControlHostFixture host = await StartAsync();
        string a = await PersonAsync(host, "Person A", Track(host, "gate", FaceOf(1)));
        string b = await PersonAsync(host, "Person B", Track(host, "gate", FaceOf(2)));
        string track = NamedTrack(host, FaceOf(1, 0.05));
        string small = Track(host, "gate", FaceOf(1, 0.06), size: 70);
        FaceEvent(host, small, Named(a));
        var before = Kept(host, small);

        // A face the add refuses (under the 80 px sample floor) is refused here too, and nothing is written: no negative, no sample.
        using HttpResponseMessage refused = await host.Client.PostAsJsonAsync($"{SightingsPath}/{small}/move", new { from = a, identityId = b });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal(0, Negatives(host));
        Assert.Equal(before, Kept(host, small));

        JsonElement moved = await Json(await host.Client.PostAsJsonAsync($"{SightingsPath}/{track}/move", new { from = a, identityId = b }), HttpStatusCode.OK);

        Assert.Equal(b, moved.GetProperty("sighting").GetProperty("identity").GetProperty("id").GetString());
        Assert.Equal(b, NamedAs(host, track));
        Assert.Contains(host.Services.GetRequiredService<FaceSampleStore>().Samples(b), sample => sample.SourceObjectId == track);
        Assert.Equal(1, Negatives(host));
        Ingest(host).Redecide(track);
        Assert.Equal(b, NamedAs(host, track));
    }

    [Fact]
    public async Task Move_of_a_face_that_is_the_person_s_sample_takes_that_sample_off_them_and_nothing_else()
    {
        await using ControlHostFixture host = await StartAsync();
        FaceSampleStore samples = host.Services.GetRequiredService<FaceSampleStore>();
        string track = Track(host, "gate", FaceOf(1, 0.05));
        string a = await PersonAsync(host, "Person A", Track(host, "gate", FaceOf(1)));
        await Json(await host.Client.PostAsJsonAsync($"{People}/{a}/samples", new { sightingId = track }), HttpStatusCode.Created);
        string b = await PersonAsync(host, "Person B", Track(host, "gate", FaceOf(2)));
        string other = await PersonAsync(host, "Person O", Track(host, "gate", FaceOf(5)));
        FaceEvent(host, track, Named(a));
        string[] aKept = [.. samples.Samples(a).Where(sample => sample.SourceObjectId != track).Select(sample => sample.Id)];
        string[] bBefore = [.. samples.Samples(b).Select(sample => sample.Id)];
        string[] otherBefore = [.. samples.Samples(other).Select(sample => sample.Id)];
        var before = Kept(host, track);

        // The row says the face is one of A's samples, so the Move's confirm can say it goes from them too.
        Assert.True((await SightingAsync(host, track)).GetProperty("heldAsSample").GetBoolean());

        await Json(await host.Client.PostAsJsonAsync($"{SightingsPath}/{track}/move", new { from = a, identityId = b }), HttpStatusCode.OK);

        // A keeps no sample cut from the track (A's gallery never holds B's face), B has one, and nothing else is deleted.
        Assert.DoesNotContain(samples.Samples(a), sample => sample.SourceObjectId == track);
        Assert.Equal(aKept, samples.Samples(a).Select(sample => sample.Id));
        Assert.Single(samples.Samples(b), sample => sample.SourceObjectId == track);
        Assert.Equal(bBefore, samples.Samples(b).Where(sample => sample.SourceObjectId != track).Select(sample => sample.Id));
        Assert.Equal(otherBefore, samples.Samples(other).Select(sample => sample.Id));
        Assert.Equal(before, Kept(host, track));
        Assert.Equal(b, NamedAs(host, track));
        Assert.True((await SightingAsync(host, track)).GetProperty("heldAsSample").GetBoolean());

        // Again: nothing more goes (id-scoped and idempotent).
        await Json(await host.Client.PostAsJsonAsync($"{SightingsPath}/{track}/move", new { from = a, identityId = b }), HttpStatusCode.OK);
        Assert.Equal(aKept, samples.Samples(a).Select(sample => sample.Id));
        Assert.Single(samples.Samples(b), sample => sample.SourceObjectId == track);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_move_that_fails_after_the_add_changes_nothing(bool toNew)
    {
        await using ControlHostFixture host = await StartAsync();
        FaceSampleStore samples = host.Services.GetRequiredService<FaceSampleStore>();
        IdentityStore identities = host.Services.GetRequiredService<IdentityStore>();
        string track = Track(host, "gate", FaceOf(1, 0.05));
        string a = await PersonAsync(host, "Person A", Track(host, "gate", FaceOf(1)));
        await Json(await host.Client.PostAsJsonAsync($"{People}/{a}/samples", new { sightingId = track }), HttpStatusCode.Created);
        string b = await PersonAsync(host, "Person B", Track(host, "gate", FaceOf(2)));
        FaceEvent(host, track, Named(a));
        string[] people = [.. identities.List("faces").Select(person => person.Id).Order(StringComparer.Ordinal)];
        string[] aBefore = [.. samples.Samples(a).Select(sample => sample.Id)];
        string[] bBefore = [.. samples.Samples(b).Select(sample => sample.Id)];
        string galleryFolder = Path.Combine(host.DataDirectory, "crops", "faces" + FaceCropStore.GallerySuffix);
        int galleryFiles = Directory.Exists(galleryFolder) ? Directory.GetFiles(galleryFolder, "*", SearchOption.AllDirectories).Length : 0;
        Assert.True(galleryFiles > 0);
        var before = Kept(host, track);

        // A failure after the add (the other database's write refuses), as a full disk or a lost file would.
        using (SqliteConnection connection = host.Services.GetRequiredService<LogDatabase>().Connect())
        using (SqliteCommand fail = connection.CreateCommand())
        {
            fail.CommandText = "CREATE TRIGGER fail_not_person BEFORE INSERT ON faces_not_person BEGIN SELECT RAISE(ABORT, 'injected'); END;";
            fail.ExecuteNonQuery();
        }

        using HttpResponseMessage failed = await host.Client.PostAsJsonAsync($"{SightingsPath}/{track}/move",
            toNew ? new { from = a, identityId = (string?)null, name = (string?)"Person C" } : new { from = a, identityId = (string?)b, name = (string?)null });

        // All or nothing: no person made, no sample added or taken, no negative, and the event still names A.
        Assert.False(failed.IsSuccessStatusCode);
        Assert.Equal(people, identities.List("faces").Select(person => person.Id).Order(StringComparer.Ordinal));
        Assert.Equal(aBefore, samples.Samples(a).Select(sample => sample.Id));
        Assert.Equal(bBefore, samples.Samples(b).Select(sample => sample.Id));
        Assert.Equal(0, Negatives(host));
        Assert.Equal(before, Kept(host, track));
        Assert.Equal(a, NamedAs(host, track));
        Assert.Equal(a, (await SightingAsync(host, track)).GetProperty("identity").GetProperty("id").GetString());
        Assert.Equal(galleryFiles, Directory.Exists(galleryFolder) ? Directory.GetFiles(galleryFolder, "*", SearchOption.AllDirectories).Length : 0);
    }

    [Fact]
    public async Task Move_to_a_new_person_makes_them_from_the_face()
    {
        await using ControlHostFixture host = await StartAsync();
        string a = await PersonAsync(host, "Person A", Track(host, "gate", FaceOf(1)));
        string track = NamedTrack(host, FaceOf(1, 0.05));

        JsonElement moved = await Json(await host.Client.PostAsJsonAsync($"{SightingsPath}/{track}/move", new { from = a, name = "Person C" }), HttpStatusCode.OK);

        string c = moved.GetProperty("sighting").GetProperty("identity").GetProperty("id").GetString()!;
        Assert.NotEqual(a, c);
        Assert.Equal("Person C", moved.GetProperty("sighting").GetProperty("identity").GetProperty("name").GetString());
        Assert.Equal(c, NamedAs(host, track));
    }

    [Fact]
    public async Task A_sighting_split_off_from_a_person_asks_before_it_is_added_to_them()
    {
        await using ControlHostFixture host = await StartAsync();
        string kept = Track(host, "gate", FaceOf(3));
        string apart = Track(host, "gate", FaceOf(3, 0.05));
        host.Services.GetRequiredService<FaceSightingStore>().SplitOff(GlobalIds.New(host.Time.GetUtcNow(), System.Security.Cryptography.RandomNumberGenerator.Create()),
            [kept], [apart], host.Time.GetUtcNow());
        string a = await PersonAsync(host, "Person A", kept);

        using HttpResponseMessage asked = await host.Client.PostAsJsonAsync($"{People}/{a}/samples", new { sightingId = apart });

        Assert.Equal(HttpStatusCode.Conflict, asked.StatusCode);
        JsonElement problem = await asked.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("urn:bullseye:problem:face-split-from", problem.GetProperty("type").GetString());
        Assert.Equal(a, problem.GetProperty("splitFrom").GetProperty("id").GetString());
        Assert.Single(host.Services.GetRequiredService<FaceSampleStore>().Samples(a));

        await Json(await host.Client.PostAsJsonAsync($"{People}/{a}/samples", new { sightingId = apart, confirmSplit = true }), HttpStatusCode.Created);
        Assert.Equal(2, host.Services.GetRequiredService<FaceSampleStore>().Samples(a).Count);
    }

    [Fact]
    public async Task An_add_to_a_person_the_face_was_said_not_to_be_asks_first_even_from_a_stale_tab()
    {
        await using ControlHostFixture host = await StartAsync();
        FaceSampleStore samples = host.Services.GetRequiredService<FaceSampleStore>();
        string a = await PersonAsync(host, "Person A", Track(host, "gate", FaceOf(1)));
        string b = await PersonAsync(host, "Person B", Track(host, "gate", FaceOf(2)));
        string track = NamedTrack(host, FaceOf(1, 0.05));
        HttpClient stale = host.NewBrowser(IPAddress.Parse("192.0.2.80"));
        using (HttpResponseMessage signedIn = await stale.PostAsJsonAsync("api/v1/session",
            new { username = ControlHostFixture.AdminUser, password = ControlHostFixture.AdminPassword }))
        {
            signedIn.EnsureSuccessStatusCode();
        }

        // One tab says Not A; a second tab, still showing the row as it was, adds the face to A.
        await Json(await host.Client.PostAsJsonAsync($"{SightingsPath}/{track}/not-person", new { identityId = a }), HttpStatusCode.OK);
        using HttpResponseMessage asked = await stale.PostAsJsonAsync($"{People}/{a}/samples", new { sightingId = track });

        // It is asked, not done: nothing is added, the negative stays, and the face names no one.
        Assert.Equal(HttpStatusCode.Conflict, asked.StatusCode);
        JsonElement problem = await asked.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("urn:bullseye:problem:face-not-person", problem.GetProperty("type").GetString());
        Assert.Equal(a, problem.GetProperty("notPerson").GetProperty("id").GetString());
        Assert.Equal("Person A", problem.GetProperty("notPerson").GetProperty("name").GetString());
        Assert.Single(samples.Samples(a));
        Assert.Equal(1, Negatives(host));
        Assert.Null(NamedAs(host, track));

        // A move to A asks the same, and writes nothing.
        await Json(await host.Client.PostAsJsonAsync($"{People}/{b}/samples", new { sightingId = track }), HttpStatusCode.Created);
        using HttpResponseMessage moveAsked = await host.Client.PostAsJsonAsync($"{SightingsPath}/{track}/move", new { from = b, identityId = a });
        Assert.Equal(HttpStatusCode.Conflict, moveAsked.StatusCode);
        Assert.Equal("urn:bullseye:problem:face-not-person", (await moveAsked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString());
        Assert.Single(samples.Samples(a));
        Assert.Equal(2, samples.Samples(b).Count);
        Assert.Equal(1, Negatives(host));

        // Confirmed (and added although it is B's face now), the add is done and the negative goes: the manager's later word.
        await Json(await stale.PostAsJsonAsync($"{People}/{a}/samples", new { sightingId = track, resolve = "addAnyway", confirmNotPerson = true }),
            HttpStatusCode.Created);
        Assert.Equal(2, samples.Samples(a).Count);
        Assert.Equal(0, Negatives(host));
    }

    [Fact]
    public async Task A_named_sighting_says_the_sample_it_matched_and_an_old_one_says_none()
    {
        await using ControlHostFixture host = await StartAsync();
        string a = await PersonAsync(host, "Person A", Track(host, "gate", FaceOf(1)));
        string sample = Assert.Single(host.Services.GetRequiredService<FaceSampleStore>().Samples(a)).Id;
        string decided = NamedTrack(host, FaceOf(1, 0.05));
        string old = Track(host, "gate", FaceOf(1, 0.06));
        FaceEvent(host, old, Named(a));

        JsonElement matched = (await SightingAsync(host, decided)).GetProperty("matchedSample");
        Assert.Equal(sample, matched.GetProperty("id").GetString());
        Assert.EndsWith($"identities/{a}/samples/{sample}/crop", matched.GetProperty("cropUrl").GetString(), StringComparison.Ordinal);
        Assert.Equal(JsonValueKind.Null, (await SightingAsync(host, old)).GetProperty("matchedSample").ValueKind);

        // A sample removed since is shown no more.
        using (HttpResponseMessage removed = await host.Client.DeleteAsync($"{People}/{a}/samples/{sample}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        }

        Assert.Equal(JsonValueKind.Null, (await SightingAsync(host, decided)).GetProperty("matchedSample").ValueKind);
    }

    [Fact]
    public async Task A_negative_follows_a_merge_and_goes_with_a_deleted_person()
    {
        await using ControlHostFixture host = await StartAsync();
        string a = await PersonAsync(host, "Person A", Track(host, "gate", FaceOf(1)));
        string c = await PersonAsync(host, "Person C", Track(host, "gate", FaceOf(4)));
        string track = NamedTrack(host, FaceOf(1, 0.05));
        await Json(await host.Client.PostAsJsonAsync($"{SightingsPath}/{track}/not-person", new { identityId = a }), HttpStatusCode.OK);

        await Json(await host.Client.PostAsJsonAsync($"{People}/{c}/merge", new { from = a, confirm = "Person A" }), HttpStatusCode.OK);
        Ingest(host).Redecide(track);

        // A's samples are C's now; the track was not A, so it is not C either.
        Assert.Null(NamedAs(host, track));
        Assert.Equal(1, Negatives(host));

        using (HttpResponseMessage deleted = await host.Client.DeleteAsync($"{People}/{c}?confirm={c}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        Assert.Equal(0, Negatives(host));
    }

    [Fact]
    public async Task Correcting_needs_faces_manage_the_face_s_camera_and_a_person_the_manager_is_shown()
    {
        await using ControlHostFixture host = await StartAsync();
        string a = await PersonAsync(host, "Person A", Track(host, "gate", FaceOf(1)));
        string b = await PersonAsync(host, "Person B", Track(host, "gate", FaceOf(2)));
        string hidden = await PersonAsync(host, "Person H", Track(host, "yard", FaceOf(6)));
        string gate = NamedTrack(host, FaceOf(1, 0.05));
        string yard = Track(host, "yard", FaceOf(1, 0.04));
        FaceEvent(host, yard, Named(a));
        HttpClient vic = await UserAsync(host, ScopedUser.ViewOnly("vic", "gate", "yard") with { Features = FaceAccessTests.Views }, 74);
        HttpClient max = await UserAsync(host, ScopedUser.ViewOnly("max", "gate") with { Features = FaceAccessTests.Manages }, 75);

        using HttpResponseMessage viewerNot = await vic.PostAsJsonAsync($"{SightingsPath}/{gate}/not-person", new { identityId = a });
        using HttpResponseMessage viewerMove = await vic.PostAsJsonAsync($"{SightingsPath}/{gate}/move", new { from = a, identityId = b });
        using HttpResponseMessage otherCamera = await max.PostAsJsonAsync($"{SightingsPath}/{yard}/not-person", new { identityId = a });
        using HttpResponseMessage otherCameraMove = await max.PostAsJsonAsync($"{SightingsPath}/{yard}/move", new { from = a, identityId = b });
        using HttpResponseMessage notShown = await max.PostAsJsonAsync($"{SightingsPath}/{gate}/not-person", new { identityId = hidden });
        using HttpResponseMessage notShownMove = await max.PostAsJsonAsync($"{SightingsPath}/{gate}/move", new { from = a, identityId = hidden });
        using HttpResponseMessage badId = await max.PostAsJsonAsync($"{SightingsPath}/not-an-id/not-person", new { identityId = a });

        Assert.Equal(HttpStatusCode.Forbidden, viewerNot.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, viewerMove.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, otherCamera.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, otherCameraMove.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, notShown.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, notShownMove.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, badId.StatusCode);
        Assert.Equal(0, Negatives(host));
        Assert.Equal(a, NamedAs(host, gate));
        Assert.Single(host.Services.GetRequiredService<FaceSampleStore>().Samples(b));

        await Json(await max.PostAsJsonAsync($"{SightingsPath}/{gate}/not-person", new { identityId = a }), HttpStatusCode.OK);
        Assert.Equal(1, Negatives(host));
    }
}
