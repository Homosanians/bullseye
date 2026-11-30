using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using static Bullseye.Tests.Unit.ControlHost.FaceSightingsApiTests;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// A group of unknown faces opened (every time it was seen, and the wrong faces taken out of it): its sightings, a
/// bounded page at a time, and Split off, which moves the sightings given into a group of their own. Both read as the faces routes do:
/// the faces feature, and only the faces of cameras whose recordings the user may watch. Split never deletes a face, a vector, a track or a
/// sample: it only regroups, by the ids given. Made-up faces only.
/// </summary>
public sealed class FaceGroupSplitTests
{
    private const string Groups = "api/v1/faces/unknown-groups";

    private static async Task<ControlHostFixture> StartAsync(Bullseye.Control.Host.Faces.UnknownFaceGroupLimits? limits = null)
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.AddSingleton(FacesApiTests.FacesAvailable());
            if (limits is not null)
            {
                services.AddSingleton(limits);
            }
        });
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

    private static JsonElement[] Items(JsonElement page) => [.. page.GetProperty("items").EnumerateArray()];

    private static async Task<JsonElement[]> GroupsOf(HttpClient client) => Items(await client.GetFromJsonAsync<JsonElement>(Groups));

    /// <summary>The group the caller is shown that holds <paramref name="count"/> sightings.</summary>
    private static async Task<string> GroupOf(HttpClient client, int count) =>
        (await GroupsOf(client)).Single(group => group.GetProperty("count").GetInt32() == count).GetProperty("id").GetString()!;

    /// <summary>Every sighting of a group, page after page, as track ids.</summary>
    private static async Task<string[]> SightingsOf(HttpClient client, string group)
    {
        var all = new List<string>();
        string? cursor = null;
        do
        {
            JsonElement page = await client.GetFromJsonAsync<JsonElement>(
                $"{Groups}/{Uri.EscapeDataString(group)}/sightings{(cursor is null ? string.Empty : $"?cursor={Uri.EscapeDataString(cursor)}")}");
            all.AddRange(Items(page).Select(item => item.GetProperty("id").GetString()!));
            cursor = page.GetProperty("next").ValueKind == JsonValueKind.Null ? null : page.GetProperty("next").GetString();
        }
        while (cursor is not null);

        return [.. all];
    }

    private static Task<HttpResponseMessage> SplitAsync(HttpClient client, string group, params string[] sightingIds) =>
        client.PostAsJsonAsync($"{Groups}/{Uri.EscapeDataString(group)}/split", new { sightingIds });

    /// <summary>How many face rows, face vectors and tracks the logs hold, and how many samples the people have.</summary>
    private static (long Faces, long Vectors, long Tracks, int Samples) Counts(ControlHostFixture host)
    {
        using SqliteConnection connection = host.Services.GetRequiredService<LogDatabase>().Connect();
        long Count(string sql)
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        return (Count("SELECT count(*) FROM enrichments WHERE kind = 'face';"), Count("SELECT count(*) FROM embeddings WHERE kind = 'face';"),
            Count("SELECT count(*) FROM objects;"), host.Services.GetRequiredService<FaceSampleStore>().All().Count);
    }

    [Fact]
    public async Task A_groups_sightings_are_its_tracks_newest_first_a_bounded_page_at_a_time()
    {
        await using ControlHostFixture host = await StartAsync();
        string oldest = Track(host, "gate", FaceOf(1), ago: TimeSpan.FromHours(30));
        string middle = Track(host, "gate", FaceOf(1, 0.1), ago: TimeSpan.FromHours(5));
        string newest = Track(host, "gate", FaceOf(1, 0.2), ago: TimeSpan.FromMinutes(20));
        Track(host, "gate", FaceOf(4));
        string group = await GroupOf(host.Client, 3);

        JsonElement first = await host.Client.GetFromJsonAsync<JsonElement>($"{Groups}/{group}/sightings?limit=2");
        JsonElement[] items = Items(first);
        Assert.Equal([newest, middle], items.Select(item => item.GetProperty("id").GetString()));
        Assert.Equal("gate", items[0].GetProperty("camera").GetString());
        Assert.True(items[0].GetProperty("at").GetDateTimeOffset() > items[1].GetProperty("at").GetDateTimeOffset());
        string next = first.GetProperty("next").GetString()!;

        JsonElement second = await host.Client.GetFromJsonAsync<JsonElement>($"{Groups}/{group}/sightings?limit=2&cursor={Uri.EscapeDataString(next)}");
        Assert.Equal([oldest], Items(second).Select(item => item.GetProperty("id").GetString()));
        Assert.Equal(JsonValueKind.Null, second.GetProperty("next").ValueKind);

        // Each sighting's face is its picture, read as any unknown face's.
        using HttpResponseMessage crop = await host.Client.GetAsync(items[0].GetProperty("cropUrl").GetString()!);
        Assert.Equal(HttpStatusCode.OK, crop.StatusCode);

        // A bounded page: no more than a page is asked for at once, and a group nobody is shown is no such group.
        using HttpResponseMessage tooMany = await host.Client.GetAsync($"{Groups}/{group}/sightings?limit=500");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooMany.StatusCode);
        using HttpResponseMessage missing = await host.Client.GetAsync($"{Groups}/no-such-group/sightings");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task A_groups_sightings_are_read_with_the_faces_feature_and_only_on_cameras_the_user_may_watch()
    {
        await using ControlHostFixture host = await StartAsync();
        string gate = Track(host, "gate", FaceOf(1), quality: 0.6);
        string yard = Track(host, "yard", FaceOf(1, 0.1), quality: 0.9);
        string mixed = await GroupOf(host.Client, 2);
        Assert.Equal(new[] { gate, yard }.Order(StringComparer.Ordinal), (await SightingsOf(host.Client, mixed)).Order(StringComparer.Ordinal));

        // A viewer of the gate alone is shown the gate's face as a group of its own, and never the yard's.
        HttpClient gina = await UserAsync(host, ScopedUser.ViewOnly("gina", "gate") with { Features = FaceAccessTests.Views }, 111);
        string hers = await GroupOf(gina, 1);
        Assert.Equal([gate], await SightingsOf(gina, hers));
        if (hers != mixed)
        {
            using HttpResponseMessage notHers = await gina.GetAsync($"{Groups}/{mixed}/sightings");
            Assert.Equal(HttpStatusCode.NotFound, notHers.StatusCode);
        }

        // Without the faces feature, nothing is read.
        HttpClient eve = await UserAsync(host, ScopedUser.ViewOnly("eve", "gate", "yard"), 112);
        using HttpResponseMessage refused = await eve.GetAsync($"{Groups}/{mixed}/sightings");
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [Fact]
    public async Task Split_off_moves_only_the_sightings_given_into_a_group_of_their_own()
    {
        await using ControlHostFixture host = await StartAsync();
        string a = Track(host, "gate", FaceOf(1), quality: 0.9, ago: TimeSpan.FromHours(4));
        string b = Track(host, "gate", FaceOf(1, 0.1), ago: TimeSpan.FromHours(3));
        string c = Track(host, "gate", FaceOf(1, 0.2), ago: TimeSpan.FromHours(2));
        string d = Track(host, "yard", FaceOf(1, 0.15), ago: TimeSpan.FromHours(1));
        string other = Track(host, "gate", FaceOf(5));
        string group = await GroupOf(host.Client, 4);

        using HttpResponseMessage split = await SplitAsync(host.Client, group, c, d);
        Assert.Equal(HttpStatusCode.OK, split.StatusCode);
        JsonElement answer = await split.Content.ReadFromJsonAsync<JsonElement>();

        JsonElement[] groups = await GroupsOf(host.Client);
        Assert.Equal([1, 2, 2], groups.Select(each => each.GetProperty("count").GetInt32()).Order());
        string kept = answer.GetProperty("groupId").GetString()!;
        string apart = answer.GetProperty("splitGroupId").GetString()!;
        Assert.Equal(new[] { a, b }.Order(StringComparer.Ordinal), (await SightingsOf(host.Client, kept)).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { c, d }.Order(StringComparer.Ordinal), (await SightingsOf(host.Client, apart)).Order(StringComparer.Ordinal));
        Assert.Equal([other], await SightingsOf(host.Client, await GroupOf(host.Client, 1)));
    }

    [Fact]
    public async Task Split_off_never_deletes_a_face_a_vector_a_track_or_a_sample_and_the_same_split_again_changes_nothing()
    {
        await using ControlHostFixture host = await StartAsync();
        string a = Track(host, "gate", FaceOf(1), quality: 0.9);
        string b = Track(host, "gate", FaceOf(1, 0.1));
        string c = Track(host, "gate", FaceOf(1, 0.2));
        // A person with a sample, whose data must stay as it is.
        string enrolled = Track(host, "gate", FaceOf(6));
        using (HttpResponseMessage made = await host.Client.PostAsJsonAsync("api/v1/faces/identities", new { name = "Person A", sightingId = enrolled }))
        {
            Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        }

        string group = await GroupOf(host.Client, 3);
        (long Faces, long Vectors, long Tracks, int Samples) before = Counts(host);

        using HttpResponseMessage first = await SplitAsync(host.Client, group, c);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        JsonElement once = await first.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(before, Counts(host));
        int[] after = [.. (await GroupsOf(host.Client)).Select(each => each.GetProperty("count").GetInt32()).Order()];

        // The same request again (a double submit) answers the same and moves nothing more.
        using HttpResponseMessage again = await SplitAsync(host.Client, group, c);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        JsonElement twice = await again.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(once.GetProperty("groupId").GetString(), twice.GetProperty("groupId").GetString());
        Assert.Equal(once.GetProperty("splitGroupId").GetString(), twice.GetProperty("splitGroupId").GetString());
        Assert.Equal(after, (await GroupsOf(host.Client)).Select(each => each.GetProperty("count").GetInt32()).Order());
        Assert.Equal(before, Counts(host));
        Assert.Equal(new[] { a, b }.Order(StringComparer.Ordinal), (await SightingsOf(host.Client, once.GetProperty("groupId").GetString()!)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Split_off_is_scoped_by_the_ids_of_the_group_and_refuses_anything_else()
    {
        await using ControlHostFixture host = await StartAsync();
        string a = Track(host, "gate", FaceOf(1), quality: 0.9);
        string b = Track(host, "gate", FaceOf(1, 0.1));
        string other = Track(host, "gate", FaceOf(5));
        string group = await GroupOf(host.Client, 2);
        (long Faces, long Vectors, long Tracks, int Samples) before = Counts(host);

        // A sighting of another group, none at all, or every sighting of the group (nothing would be left) is refused.
        foreach (string[] asked in new[] { new[] { other }, Array.Empty<string>(), new[] { a, b } })
        {
            using HttpResponseMessage refused = await SplitAsync(host.Client, group, asked);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        }

        // A track that is no sighting at all is answered as one the user may not see: no such sighting.
        using (HttpResponseMessage none = await SplitAsync(host.Client, group, "no-such-track"))
        {
            Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        }

        Assert.Equal([1, 2], (await GroupsOf(host.Client)).Select(each => each.GetProperty("count").GetInt32()).Order());
        Assert.Equal(before, Counts(host));

        using HttpResponseMessage missing = await SplitAsync(host.Client, "no-such-group", b);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Split_off_needs_the_faces_feature_at_manage_and_the_cameras_of_every_sighting()
    {
        await using ControlHostFixture host = await StartAsync();
        string gate = Track(host, "gate", FaceOf(1), quality: 0.9);
        string gateToo = Track(host, "gate", FaceOf(1, 0.05));
        string yard = Track(host, "yard", FaceOf(1, 0.1));
        string mixed = await GroupOf(host.Client, 3);

        // A viewer may open the group but never split it.
        HttpClient vic = await UserAsync(host, ScopedUser.ViewOnly("vic", "gate", "yard") with { Features = FaceAccessTests.Views }, 113);
        using (HttpResponseMessage viewer = await SplitAsync(vic, mixed, yard))
        {
            Assert.Equal(HttpStatusCode.Forbidden, viewer.StatusCode);
        }

        // A manager of the gate alone may not move the yard's face: it is no sighting of theirs.
        HttpClient max = await UserAsync(host, ScopedUser.ViewOnly("max", "gate") with { Features = FaceAccessTests.Manages }, 114);
        string his = await GroupOf(max, 2);
        using (HttpResponseMessage notHis = await SplitAsync(max, his, yard))
        {
            Assert.Equal(HttpStatusCode.NotFound, notHis.StatusCode);
        }

        // Without the faces feature, nothing is changed.
        HttpClient eve = await UserAsync(host, ScopedUser.ViewOnly("eve", "gate", "yard"), 115);
        using (HttpResponseMessage refused = await SplitAsync(eve, mixed, yard))
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        Assert.Equal([3], (await GroupsOf(host.Client)).Select(each => each.GetProperty("count").GetInt32()));

        // The gate's manager splits a face of their own camera.
        using HttpResponseMessage done = await SplitAsync(max, his, gateToo);
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        Assert.Equal([gate], await SightingsOf(max, (await done.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("groupId").GetString()!));
    }

    // ---------- PR 548 review: a split holds ----------

    /// <summary>
    /// A group of one made-up person (a, b, alike) with a stranger chained into it (s, alike to b at the default threshold only), the
    /// stranger split off; the tracks and the group of a and b.
    /// </summary>
    private static async Task<(string A, string B, string S, string Group)> SplitStrangerAsync(ControlHostFixture host)
    {
        string a = Track(host, "gate", FaceOf(1), quality: 0.9, ago: TimeSpan.FromHours(3));
        string b = Track(host, "gate", FaceOf(1, 0.1), quality: 0.85, ago: TimeSpan.FromHours(2));
        string s = Track(host, "gate", FaceOf(1, 1.0), quality: 0.8, ago: TimeSpan.FromHours(1));
        string group = await GroupOf(host.Client, 3);
        using HttpResponseMessage split = await SplitAsync(host.Client, group, s);
        Assert.Equal(HttpStatusCode.OK, split.StatusCode);
        string kept = (await split.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("groupId").GetString()!;
        Assert.Equal(new[] { a, b }.Order(StringComparer.Ordinal), (await SightingsOf(host.Client, kept)).Order(StringComparer.Ordinal));
        return (a, b, s, kept);
    }

    /// <summary>A re-index of one track's faces: its face rows and vectors written again in place of the old (only what the ingest writes).</summary>
    private static void ReadAgain(ControlHostFixture host, string objectId)
    {
        Enrichment[] rows = [.. host.Services.GetRequiredService<EnrichmentStore>().ForObject(objectId, "faces")
            .Select(row =>
            {
                var value = System.Text.Json.Nodes.JsonNode.Parse(row.Value)!.AsObject();
                value.Remove("split");
                return row with { Value = value.ToJsonString() };
            })];
        Embedding[] vectors = [.. host.Services.GetRequiredService<EmbeddingStore>().ForOwner("object", objectId, "face")];
        Assert.True(host.Services.GetRequiredService<FaceSightingStore>().Write(objectId, rows, vectors, replace: true, out _));
    }

    [Fact]
    public async Task A_split_holds_after_the_faces_are_read_again()
    {
        await using ControlHostFixture host = await StartAsync();
        (_, _, string s, _) = await SplitStrangerAsync(host);

        ReadAgain(host, s);

        Assert.Equal([1, 2], (await GroupsOf(host.Client)).Select(each => each.GetProperty("count").GetInt32()).Order());
    }

    [Fact]
    public async Task A_splits_rows_go_with_their_tracks_whatever_deletes_them()
    {
        await using ControlHostFixture host = await StartAsync();
        (string a, _, string s, _) = await SplitStrangerAsync(host);
        using SqliteConnection connection = host.Services.GetRequiredService<LogDatabase>().Connect();
        long Rows()
        {
            using SqliteCommand count = connection.CreateCommand();
            count.CommandText = "SELECT count(*) FROM faces_group_splits;";
            return Convert.ToInt64(count.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        Assert.Equal(3, Rows());
        using (SqliteCommand delete = connection.CreateCommand())
        {
            delete.CommandText = "DELETE FROM objects WHERE id IN ($a, $s);";
            delete.Parameters.AddWithValue("$a", a);
            delete.Parameters.AddWithValue("$s", s);
            delete.ExecuteNonQuery();
        }

        Assert.Equal(1, Rows());
    }

    [Fact]
    public async Task A_new_sighting_of_the_one_split_off_joins_their_side_never_the_group()
    {
        await using ControlHostFixture host = await StartAsync();
        (string a, string b, string s, string kept) = await SplitStrangerAsync(host);

        // The stranger again: most alike to their own split-off face, alike to the group's b at the threshold too.
        string again = Track(host, "gate", FaceOf(1, 1.1), quality: 0.7, ago: TimeSpan.FromMinutes(10));

        Assert.Equal([2, 2], (await GroupsOf(host.Client)).Select(each => each.GetProperty("count").GetInt32()).Order());
        Assert.Equal(new[] { a, b }.Order(StringComparer.Ordinal), (await SightingsOf(host.Client, kept)).Order(StringComparer.Ordinal));
        string theirs = (await GroupsOf(host.Client)).Select(each => each.GetProperty("id").GetString()!).Single(id => id != kept);
        Assert.Equal(new[] { s, again }.Order(StringComparer.Ordinal), (await SightingsOf(host.Client, theirs)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Identify_on_the_group_after_a_split_and_a_new_sighting_adds_none_of_the_strangers_faces()
    {
        await using ControlHostFixture host = await StartAsync();
        (string a, string b, string s, string kept) = await SplitStrangerAsync(host);
        string again = Track(host, "gate", FaceOf(1, 1.1), quality: 0.7, ago: TimeSpan.FromMinutes(10));
        ReadAgain(host, s);
        string group = (await GroupsOf(host.Client)).Single(each => each.GetProperty("id").GetString() == kept).GetProperty("id").GetString()!;

        using HttpResponseMessage named = await host.Client.PostAsJsonAsync($"{Groups}/{group}/name", new { name = "Person A", listIds = Array.Empty<string>() });
        Assert.Equal(HttpStatusCode.Created, named.StatusCode);
        string person = (await named.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;

        string[] from = [.. host.Services.GetRequiredService<FaceSampleStore>().Samples(person).Select(sample => sample.SourceObjectId!)];
        Assert.NotEmpty(from);
        Assert.All(from, track => Assert.Contains(track, new[] { a, b }));
        Assert.DoesNotContain(s, from);
        Assert.DoesNotContain(again, from);
    }

    [Fact]
    public async Task A_split_holds_once_the_group_it_left_is_named()
    {
        // PR 548 re-review: the stranger split off, the group they left named Person A, then Person A seen again.
        await using ControlHostFixture host = await StartAsync();
        (_, _, string s, string kept) = await SplitStrangerAsync(host);
        using (HttpResponseMessage named = await host.Client.PostAsJsonAsync($"{Groups}/{kept}/name", new { name = "Person A", listIds = Array.Empty<string>() }))
        {
            Assert.Equal(HttpStatusCode.Created, named.StatusCode);
        }

        string person = host.Services.GetRequiredService<FaceSampleStore>().All().Select(sample => sample.IdentityId).Distinct().Single();
        int before = host.Services.GetRequiredService<FaceSampleStore>().Samples(person).Count;
        string again = Track(host, "gate", FaceOf(1, 0.05), quality: 0.7, ago: TimeSpan.FromMinutes(10));

        // Person A seen again never joins the stranger, and the stranger's group never looks like Person A.
        JsonElement stranger = (await GroupsOf(host.Client)).Single(each => SightingsOf(host.Client, each.GetProperty("id").GetString()!).Result.Contains(s));
        string theirs = stranger.GetProperty("id").GetString()!;
        Assert.Equal([s], await SightingsOf(host.Client, theirs));
        Assert.True(stranger.GetProperty("linkedPerson").ValueKind == JsonValueKind.Null);
        Assert.DoesNotContain(again, await SightingsOf(host.Client, theirs));

        // Identify the stranger as Person A: refused, in words, and none of their faces is Person A's.
        using (HttpResponseMessage added = await host.Client.PostAsJsonAsync($"{Groups}/{theirs}/samples", new { identityId = person, resolve = "addAnyway" }))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, added.StatusCode);
            Assert.Contains("split off", await added.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        Assert.Equal(before, host.Services.GetRequiredService<FaceSampleStore>().Samples(person).Count);
        Assert.DoesNotContain(s, host.Services.GetRequiredService<FaceSampleStore>().Samples(person).Select(sample => sample.SourceObjectId));
    }

    [Fact]
    public async Task A_split_holds_when_the_group_it_left_is_past_the_newest_faces_grouped()
    {
        // At most 3 unknown faces grouped: once two newer faces come, the group the stranger left is past that window.
        await using ControlHostFixture host = await StartAsync(new Bullseye.Control.Host.Faces.UnknownFaceGroupLimits(4000, 3));
        (_, _, string s, _) = await SplitStrangerAsync(host);
        string again = Track(host, "gate", FaceOf(1, 0.05), quality: 0.7, ago: TimeSpan.FromMinutes(10));
        Track(host, "gate", FaceOf(5), quality: 0.7, ago: TimeSpan.FromMinutes(5));

        JsonElement[] groups = await GroupsOf(host.Client);
        string theirs = groups.Select(each => each.GetProperty("id").GetString()!).Single(id => SightingsOf(host.Client, id).Result.Contains(s));
        Assert.Equal([s], await SightingsOf(host.Client, theirs));
        Assert.Contains(groups, each => SightingsOf(host.Client, each.GetProperty("id").GetString()!).Result.SequenceEqual([again]));
    }

    [Fact]
    public async Task Splitting_off_the_best_face_answers_a_retry_with_the_same_groups()
    {
        await using ControlHostFixture host = await StartAsync();
        string best = Track(host, "gate", FaceOf(1), quality: 0.95, ago: TimeSpan.FromHours(3));
        string b = Track(host, "gate", FaceOf(1, 0.1), quality: 0.6, ago: TimeSpan.FromHours(2));
        string c = Track(host, "gate", FaceOf(1, 0.2), quality: 0.5, ago: TimeSpan.FromHours(1));
        string group = await GroupOf(host.Client, 3);

        using HttpResponseMessage first = await SplitAsync(host.Client, group, best);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        JsonElement once = await first.Content.ReadFromJsonAsync<JsonElement>();
        string kept = once.GetProperty("groupId").GetString()!;
        Assert.NotEqual(group, kept);
        Assert.Equal(new[] { b, c }.Order(StringComparer.Ordinal), (await SightingsOf(host.Client, kept)).Order(StringComparer.Ordinal));

        // The retry names the group as it was asked the first time: the same answer, not another group.
        using HttpResponseMessage again = await SplitAsync(host.Client, group, best);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        JsonElement twice = await again.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(kept, twice.GetProperty("groupId").GetString());
        Assert.Equal(once.GetProperty("splitGroupId").GetString(), twice.GetProperty("splitGroupId").GetString());
    }

    [Fact]
    public async Task Show_more_goes_on_after_the_group_id_changed_and_pages_by_the_tracks_start()
    {
        await using ControlHostFixture host = await StartAsync();
        string best = Track(host, "gate", FaceOf(1), quality: 0.95, ago: TimeSpan.FromHours(4));
        string b = Track(host, "gate", FaceOf(1, 0.1), quality: 0.6, ago: TimeSpan.FromHours(3));
        string c = Track(host, "gate", FaceOf(1, 0.2), quality: 0.5, ago: TimeSpan.FromHours(2));
        string d = Track(host, "gate", FaceOf(1, 0.15), quality: 0.5, ago: TimeSpan.FromHours(1));
        // A better face of b made last: the page still goes by b's start.
        AddFace(host, b, FaceOf(1, 0.12), quality: 0.7, made: TimeSpan.FromMinutes(1));
        string group = await GroupOf(host.Client, 4);

        JsonElement first = await host.Client.GetFromJsonAsync<JsonElement>($"{Groups}/{group}/sightings?limit=2");
        Assert.Equal([d, c], Items(first).Select(item => item.GetProperty("id").GetString()));
        string next = first.GetProperty("next").GetString()!;

        // Its best face split off, the group is known by another id; Show more asks with the id it had.
        using (HttpResponseMessage split = await SplitAsync(host.Client, group, best))
        {
            Assert.Equal(HttpStatusCode.OK, split.StatusCode);
        }

        using HttpResponseMessage more = await host.Client.GetAsync($"{Groups}/{group}/sightings?limit=2&cursor={Uri.EscapeDataString(next)}");
        Assert.Equal(HttpStatusCode.OK, more.StatusCode);
        JsonElement second = await more.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal([b], Items(second).Select(item => item.GetProperty("id").GetString()));
        Assert.Equal(JsonValueKind.Null, second.GetProperty("next").ValueKind);
    }

    /// <summary>One more face of a track, made <paramref name="made"/> before now (a later, better crop).</summary>
    private static void AddFace(ControlHostFixture host, string objectId, float[] vector, double quality, TimeSpan made)
    {
        DateTimeOffset at = host.Time.GetUtcNow() - made;
        var enrichments = host.Services.GetRequiredService<EnrichmentStore>();
        string id = enrichments.NewId();
        string camera = host.Services.GetRequiredService<ObjectStore>().Find(objectId)!.CameraId;
        string crop = new Bullseye.Control.Host.Faces.FaceCropStore(host.Services.GetRequiredService<EnrichmentCropStore>(), "faces")
            .WriteSighting(camera, at, id, [0xFF, 0xD8, (byte)(quality * 100), 0xFF, 0xD9]);
        string value = new System.Text.Json.Nodes.JsonObject { ["quality"] = quality, ["size_px"] = 120 }.ToJsonString();
        Assert.True(enrichments.Add(new Enrichment(id, objectId, "faces", "face", "recorded", "scrfd", "1", value, 0.1, null, crop, at, at)));
        Assert.True(host.Services.GetRequiredService<EmbeddingStore>().Add(new Embedding(id, "object", objectId, "faces", "face", "arcface", "1", vector, at)));
    }
}
