using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.SmartSearch;
using Bullseye.Control.Host.SmartSearch;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// "Find similar": <c>similarTo</c> on the ranked search, on a real control host. The vectors are of the catalogue's
/// SigLIP 2 entry, so its image bands apply: nothing under 0.875 or more than 0.05 under the best, good from 0.90, strong from 0.94.
/// </summary>
public sealed class SmartSearchSimilarTests
{
    private const string Module = "smart_search";
    private const string Route = "api/v1/smart-search/search";
    private const string Model = "siglip2-b16-224", Version = "2026-11-16-6233b0d8";

    private static readonly string[] Yard = ["yard"], Vehicles = ["server_analytics.vehicle"];

    private static DateTimeOffset At(ControlHostFixture host, int minutesAgo) => host.Time.GetUtcNow().AddMinutes(-minutesAgo);

    private static float[] Axis(int axis)
    {
        float[] vector = new float[8];
        vector[axis] = 1;
        return vector;
    }

    /// <summary>A unit vector at this cosine to <see cref="Axis"/>(<paramref name="axis"/>), and square to every other axis but its partner's.</summary>
    private static float[] Near(int axis, double cosine)
    {
        float[] vector = new float[8];
        vector[axis] = (float)cosine;
        vector[(axis + 4) % 8] = (float)Math.Sqrt(1 - (cosine * cosine));
        return vector;
    }

    private static async Task<ControlHostFixture> StartAsync(bool on = true)
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        Assert.True(host.Services.GetRequiredService<SettingsStore>().SaveGlobal(new SettingsLayer { SmartSearch = on }).IsSaved);
        await host.SignInAsync();
        return host;
    }

    /// <summary>A tracked object with its detection event and its crops' vectors; the object's id and the event's.</summary>
    private static (string Object, string Event) Track(ControlHostFixture host, string camera, DateTimeOffset at, string label, string version, string model, params float[][] crops)
    {
        string objectId = GlobalIds.New(at, RandomNumberGenerator.Create());
        string detection = GlobalIds.New(at, RandomNumberGenerator.Create());
        host.Services.GetRequiredService<LogDatabase>().Write((connection, transaction) =>
        {
            Run(connection, transaction, """
                INSERT INTO objects (id, camera_id, source, label, start_ms, end_ms, event_id, updated_ms)
                VALUES ($id, $camera, 'server_analytics', $label, $at, $end, $event, $at);
                """, ("$id", objectId), ("$camera", camera), ("$label", label), ("$at", at.ToUnixTimeMilliseconds()),
                ("$end", at.AddSeconds(20).ToUnixTimeMilliseconds()), ("$event", detection));
            int n = 0;
            foreach (float[] crop in crops)
            {
                Run(connection, transaction, """
                    INSERT INTO embeddings (id, owner_kind, owner_id, module, kind, model, model_version, dim, vector, created_ms)
                    VALUES ($id, 'object', $owner, $module, 'image', $model, $version, $dim, $vector, $at);
                    """, ("$id", GlobalIds.New(at, RandomNumberGenerator.Create())), ("$owner", objectId), ("$module", Module), ("$model", model),
                    ("$version", version), ("$dim", crop.Length), ("$vector", EmbeddingVectors.Encode(crop)), ("$at", at.AddSeconds(++n).ToUnixTimeMilliseconds()));
            }

            return 0;
        });
        host.Events.Insert(new BoxEvent(detection, "server_analytics", label, camera, EventSeverity.Info, at, at.AddSeconds(20), label, new Dictionary<string, string>()));
        return (objectId, detection);
    }

    private static (string Object, string Event) Track(ControlHostFixture host, string camera, int minutesAgo, params float[][] crops) =>
        Track(host, camera, At(host, minutesAgo), "person", Version, Model, crops);

    private static void Run(SqliteConnection connection, SqliteTransaction transaction, string sql, params (string Name, object Value)[] values)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach ((string name, object value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }

    private static async Task<JsonElement> SearchAsync(HttpClient client, object request)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(Route, request);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string[] Ids(JsonElement answer) =>
        [.. answer.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("objectId").GetString()!)];

    [Fact]
    public async Task The_object_itself_is_no_result_and_does_not_set_the_floor()
    {
        await using ControlHostFixture host = await StartAsync();
        (string source, string sourceEvent) = Track(host, "gate", 60, Axis(0));
        // At 1.0 the object itself would put the floor at 0.95, and this one under it.
        (string other, string otherEvent) = Track(host, "yard", 30, Near(0, 0.93));

        JsonElement answer = await SearchAsync(host.Client, new { similarTo = source });

        JsonElement item = Assert.Single(answer.GetProperty("items").EnumerateArray());
        Assert.Equal(other, item.GetProperty("objectId").GetString());
        Assert.Equal(otherEvent, item.GetProperty("id").GetString());
        Assert.Equal("person", item.GetProperty("label").GetString());
        JsonElement reason = Assert.Single(item.GetProperty("reasons").EnumerateArray());
        Assert.Equal("similar", reason.GetProperty("kind").GetString());
        Assert.Equal("good", reason.GetProperty("word").GetString());
        Assert.Equal(0.93, reason.GetProperty("score").GetDouble(), 2);

        JsonElement similar = answer.GetProperty("similar");
        Assert.Equal(source, similar.GetProperty("objectId").GetString());
        Assert.Equal(sourceEvent, similar.GetProperty("eventId").GetString());
        Assert.Equal("gate", similar.GetProperty("cameraId").GetString());
        Assert.Equal("person", similar.GetProperty("label").GetString());
        Assert.Equal("server_analytics.person", similar.GetProperty("type").GetString());
        Assert.Equal(JsonValueKind.Null, similar.GetProperty("notComparable").ValueKind);
    }

    [Fact]
    public async Task An_owner_scores_its_best_pair_of_crops_never_a_mean()
    {
        await using ControlHostFixture host = await StartAsync();
        string source = Track(host, "gate", 60, Axis(0), Axis(1)).Object;
        // Close to one of the source's crops only: a mean of the source would put it at about 0.67.
        string onePair = Track(host, "yard", 30, Near(0, 0.95)).Object;
        // Between the two: a mean of the source would put it at about 1, its best pair is 0.71.
        float[] between = new float[8];
        between[0] = between[1] = MathF.Sqrt(0.5f);
        Track(host, "yard", 29, between);
        // One strong crop among poor ones: a mean of its crops would drop it.
        string oneCrop = Track(host, "yard", 28, Axis(3), Near(1, 0.96), Axis(2)).Object;

        JsonElement answer = await SearchAsync(host.Client, new { similarTo = source });

        Assert.Equal([oneCrop, onePair], Ids(answer));
        Assert.Equal(0.96, answer.GetProperty("items")[0].GetProperty("score").GetDouble(), 2);
        Assert.Equal(0.95, answer.GetProperty("items")[1].GetProperty("score").GetDouble(), 2);
    }

    [Fact]
    public async Task The_floor_is_near_the_best_and_never_under_the_models_least()
    {
        await using ControlHostFixture host = await StartAsync();
        string source = Track(host, "gate", 60, Axis(0)).Object;
        string best = Track(host, "yard", 30, Near(0, 0.95)).Object;
        string near = Track(host, "yard", 29, Near(0, 0.91)).Object;
        Track(host, "yard", 28, Near(0, 0.89));
        string alone = Track(host, "gate", 70, Near(2, 0.5)).Object;
        string weak = Track(host, "yard", 27, Near(2, 0.86)).Object;

        JsonElement answer = await SearchAsync(host.Client, new { similarTo = source });
        JsonElement none = await SearchAsync(host.Client, new { similarTo = alone });

        Assert.Equal([best, near], Ids(answer));
        Assert.Equal(["strong", "good"], answer.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("reasons")[0].GetProperty("word").GetString()));
        Assert.DoesNotContain(weak, Ids(none));
        Assert.Empty(Ids(none));
    }

    [Fact]
    public async Task Camera_time_and_type_conditions_narrow_and_do_not_lower_the_floor()
    {
        await using ControlHostFixture host = await StartAsync();
        string source = Track(host, "gate", 300, Axis(0)).Object;
        string recent = Track(host, "yard", 30, Near(0, 0.95)).Object;
        string early = Track(host, "yard", 200, Near(0, 0.94)).Object;
        string atGate = Track(host, "gate", 31, Near(0, 0.93)).Object;
        string vehicle = Track(host, "yard", 32, "vehicle", Near(0, 0.92));
        // Under the floor the best of all sets (0.90): a type that leaves only it does not lift it in.
        Track(host, "yard", 33, "vehicle", Near(0, 0.88));

        JsonElement yard = await SearchAsync(host.Client, new { similarTo = source, anyLabel = true, cameras = Yard });
        JsonElement hour = await SearchAsync(host.Client, new { similarTo = source, anyLabel = true, from = At(host, 100), to = At(host, 1) });
        JsonElement vehicles = await SearchAsync(host.Client, new { similarTo = source, anyLabel = true, types = Vehicles });

        Assert.Equal([recent, early, vehicle], Ids(yard));
        Assert.Equal([recent, atGate, vehicle], Ids(hour));
        Assert.Equal([vehicle], Ids(vehicles));
    }

    [Fact]
    public async Task Other_labels_neither_answer_nor_set_the_floor_unless_asked_for()
    {
        await using ControlHostFixture host = await StartAsync();
        string source = Track(host, "gate", 60, Axis(0)).Object;
        string person = Track(host, "yard", 30, Near(0, 0.91)).Object;
        string vehicle = Track(host, "yard", 29, "vehicle", Near(0, 0.99));

        JsonElement same = await SearchAsync(host.Client, new { similarTo = source });
        JsonElement any = await SearchAsync(host.Client, new { similarTo = source, anyLabel = true });

        // At 0.99 the vehicle would put the floor at 0.94, over the person.
        Assert.Equal([person], Ids(same));
        Assert.Equal([vehicle], Ids(any));
    }

    [Fact]
    public async Task MobileCLIP2_answers_vehicles_further_from_the_best_than_people()
    {
        await using ControlHostFixture host = await StartAsync();
        string[] vehicles = Four("vehicle", 0), people = Four("person", 2);
        string likeBest = One("person", 20, Near(0, 0.88)), likeLess = One("person", 19, Near(0, 0.84));

        JsonElement likeVehicle = await SearchAsync(host.Client, new { similarTo = vehicles[0] });
        JsonElement likePerson = await SearchAsync(host.Client, new { similarTo = people[0] });
        JsonElement anyKind = await SearchAsync(host.Client, new { similarTo = vehicles[0], anyLabel = true });

        // Under the best by 0.09: a vehicle is still answered, a person is not. Both leave out what is 0.11 under it.
        Assert.Equal([vehicles[1], vehicles[2]], Ids(likeVehicle));
        Assert.Equal([people[1]], Ids(likePerson));
        // All kinds adds the other kinds, held to the model's floor, and takes no vehicle away.
        Assert.Equal([vehicles[1], likeBest, vehicles[2]], Ids(anyKind));
        Assert.DoesNotContain(likeLess, Ids(anyKind));

        string[] Four(string label, int axis) =>
            [.. new[] { Axis(axis), Near(axis, 0.92), Near(axis, 0.83), Near(axis, 0.81) }.Select((crop, n) => One(label, 60 - n, crop))];

        string One(string label, int minutesAgo, float[] crop) =>
            Track(host, "yard", At(host, minutesAgo), label, "2026-11-16-a3a6810b", "mobileclip2-s0", crop).Object;
    }

    [Fact]
    public async Task At_most_the_newest_crops_are_compared()
    {
        await using ControlHostFixture host = await StartAsync();
        float[][] crops = [Axis(0), .. Enumerable.Repeat(Axis(1), 9)];
        string source = Track(host, "gate", 60, crops).Object;
        Track(host, "yard", 30, Near(0, 0.99));
        string newest = Track(host, "yard", 29, Near(1, 0.92)).Object;

        Assert.Equal([newest], Ids(await SearchAsync(host.Client, new { similarTo = source })));
    }

    [Fact]
    public async Task The_main_streams_crops_are_the_example_when_there_are_any_and_sub_rows_are_compared()
    {
        await using ControlHostFixture host = await StartAsync();
        string source = Track(host, "gate", 60, Axis(0), Axis(1)).Object;
        MarkSub(host, source, onlyNewest: true);
        string subOnly = Track(host, "gate", 59, Axis(2)).Object;
        MarkSub(host, subOnly, onlyNewest: false);
        string like = Track(host, "yard", 30, Near(0, 0.92)).Object;
        MarkSub(host, like, onlyNewest: false);
        Track(host, "yard", 29, Near(1, 0.99));
        string likeSub = Track(host, "yard", 28, Near(2, 0.93)).Object;

        Assert.Equal([like], Ids(await SearchAsync(host.Client, new { similarTo = source })));
        Assert.Equal([likeSub], Ids(await SearchAsync(host.Client, new { similarTo = subOnly })));
    }

    private static void MarkSub(ControlHostFixture host, string owner, bool onlyNewest) =>
        host.Services.GetRequiredService<LogDatabase>().Write((connection, transaction) =>
        {
            Run(connection, transaction, $"""
                UPDATE embeddings SET stream = 'sub' WHERE owner_id = $owner{(onlyNewest ? " AND created_ms = (SELECT max(created_ms) FROM embeddings WHERE owner_id = $owner)" : string.Empty)};
                """, ("$owner", owner));
            return 0;
        });

    private static string Track(ControlHostFixture host, string camera, int minutesAgo, string label, params float[][] crops) =>
        Track(host, camera, At(host, minutesAgo), label, Version, Model, crops).Object;

    [Fact]
    public async Task A_scoped_user_finds_on_their_cameras_only_and_a_hidden_source_is_as_none()
    {
        await using ControlHostFixture host = await StartAsync();
        string source = Track(host, "gate", 60, Axis(0)).Object;
        string atGate = Track(host, "gate", 30, Near(0, 0.92)).Object;
        string hidden = Track(host, "yard", 29, Near(0, 0.99)).Object;
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.71"));
        await ScopedUser.ViewOnly("userf", "gate").SignInAsync(host, viewer);

        JsonElement answer = await SearchAsync(viewer, new { similarTo = source });
        using HttpResponseMessage refused = await viewer.PostAsJsonAsync(Route, new { similarTo = hidden });
        using HttpResponseMessage missing = await viewer.PostAsJsonAsync(Route, new { similarTo = "no-such-object" });

        // The yard's 0.99 is out of their scope: it neither answers nor sets the floor.
        Assert.Equal([atGate], Ids(answer));
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        JsonElement said = await refused.Content.ReadFromJsonAsync<JsonElement>(), none = await missing.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(none.GetProperty("title").GetString(), said.GetProperty("title").GetString());
        Assert.Equal(none.GetProperty("type").GetString(), said.GetProperty("type").GetString());
    }

    [Fact]
    public async Task Only_the_model_in_use_is_compared_and_the_others_hours_are_named()
    {
        await using ControlHostFixture host = await StartAsync();
        string source = Track(host, "gate", 60, Axis(0)).Object;
        string current = Track(host, "yard", 30, Near(0, 0.92)).Object;
        // Hours of their own, so that the model in use has not described them.
        Track(host, "yard", At(host, 200), "person", "2020-old", Model, Axis(0));
        Track(host, "yard", At(host, 199), "person", Version, "another-model", Axis(0));
        await host.Services.GetRequiredService<CatchUpSweep>().ScanNowAsync(default);

        JsonElement answer = await SearchAsync(host.Client, new { similarTo = source });

        Assert.Equal([current], Ids(answer));
        Assert.Contains(answer.GetProperty("notSearched").EnumerateArray(), span =>
            span.GetProperty("cameraId").GetString() == "yard" && span.GetProperty("why").GetString() == "not_indexed");
    }

    [Fact]
    public async Task A_source_without_a_vector_of_the_model_in_use_says_why()
    {
        await using ControlHostFixture host = await StartAsync();
        string none = Track(host, "gate", 60).Object;
        string other = Track(host, "gate", At(host, 59), "person", "2020-old", Model, Axis(0)).Object;
        string good = Track(host, "gate", 58, Axis(0)).Object;
        Track(host, "yard", 30, Near(0, 0.99));

        JsonElement noVectors = await SearchAsync(host.Client, new { similarTo = none });
        JsonElement otherModel = await SearchAsync(host.Client, new { similarTo = other });

        Assert.Empty(Ids(noVectors));
        Assert.Equal("no_vectors", noVectors.GetProperty("similar").GetProperty("notComparable").GetString());
        Assert.Empty(Ids(otherModel));
        Assert.Equal("other_model", otherModel.GetProperty("similar").GetProperty("notComparable").GetString());

        // The event's details ask the same question, so the action shows only when it can be answered.
        Assert.False((await ObjectAsync(host, none)).GetProperty("canFindSimilar").GetBoolean());
        Assert.False((await ObjectAsync(host, other)).GetProperty("canFindSimilar").GetBoolean());
        Assert.True((await ObjectAsync(host, good)).GetProperty("canFindSimilar").GetBoolean());
    }

    private static Task<JsonElement> ObjectAsync(ControlHostFixture host, string id) =>
        host.Client.GetFromJsonAsync<JsonElement>($"api/v1/smart-search/objects/{id}");

    [Fact]
    public async Task Off_names_the_cameras_and_still_says_what_was_asked()
    {
        await using ControlHostFixture host = await StartAsync(on: false);
        string source = Track(host, "gate", 60, Axis(0)).Object;
        Track(host, "yard", 30, Near(0, 0.95));

        JsonElement answer = await SearchAsync(host.Client, new { similarTo = source });
        using HttpResponseMessage missing = await host.Client.PostAsJsonAsync(Route, new { similarTo = "no-such-object" });

        Assert.Empty(Ids(answer));
        Assert.Equal(source, answer.GetProperty("similar").GetProperty("objectId").GetString());
        Assert.All(answer.GetProperty("notSearched").EnumerateArray(), span => Assert.Equal("module_off", span.GetProperty("why").GetString()));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Rows_too_old_for_the_index_are_compared_by_their_best_pair_too()
    {
        await using ControlHostFixture host = await StartAsync();
        string source = Track(host, "gate", 300, Axis(0), Axis(1)).Object;
        string old = Track(host, "yard", 200, Near(1, 0.97)).Object;
        string recent = Track(host, "yard", 10, Near(0, 0.95)).Object;
        // Held to one row, every older row is read from the database.
        var search = new VectorSearch(host.Services.GetRequiredService<LogDatabase>(), Module, () => true, residentBytes: 1);
        var query = new VectorQuery(Axis(0), Model, Version, ["gate", "yard"], At(host, 400), At(host, 0), 10);

        KindAnswer? answer = search.QueryByExample(query, [Axis(0), Axis(1)], source);

        Assert.NotNull(answer);
        Assert.True(search.ColdRowsRead > 0);
        Assert.Equal([old, recent], answer.Best.Select(owner => owner.OwnerId));
        Assert.Equal(0.97, answer.Top[0].Score, 2);
    }

    [Fact]
    public async Task A_sentence_and_an_example_are_not_asked_together()
    {
        await using ControlHostFixture host = await StartAsync();
        string source = Track(host, "gate", 60, Axis(0)).Object;

        using HttpResponseMessage both = await host.Client.PostAsJsonAsync(Route, new { similarTo = source, text = "a person" });
        using HttpResponseMessage kept = await host.Client.PostAsJsonAsync(Route, new { similarTo = source, keep = Yard });
        using HttpResponseMessage tooLong = await host.Client.PostAsJsonAsync(Route, new { similarTo = new string('a', 65) });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, both.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, kept.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLong.StatusCode);
    }
}
