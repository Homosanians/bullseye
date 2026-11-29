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
}
