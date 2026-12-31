using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.SmartSearch;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.SmartSearch;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The ranked search on a real control host, over objects, read events, vectors and scenes as the ingest writes them. The
/// worker is a fake that reads a sentence as a vector the test chose; the vectors are of the catalogue's SigLIP 2 entry, so its bands apply
/// (English good 0.137, strong 0.153).
/// </summary>
public sealed class SmartSearchApiTests
{
    private const string Module = "smart_search";
    private const string Route = "api/v1/smart-search/search";
    private const string Model = "siglip2-b16-224", Version = "2026-11-16-6233b0d8";
    private const string Walk = "a person in a red jacket";

    private static readonly string[] PlanParameters = ["$camera", "$low", "$high", "$from", "$to", "$cap"];

    private static readonly string[] Words = ["good", "strong"], Yard = ["yard"], Taken = ["gate", "yesterday"];

    private static DateTimeOffset At(ControlHostFixture host, int minutesAgo) => host.Time.GetUtcNow().AddMinutes(-minutesAgo);

    private static float[] Axis(int axis)
    {
        float[] vector = new float[8];
        vector[axis] = 1;
        return vector;
    }

    /// <summary>A unit vector at this cosine to <see cref="Axis"/>(<paramref name="axis"/>).</summary>
    private static float[] Near(int axis, double cosine)
    {
        float[] vector = new float[8];
        vector[axis] = (float)cosine;
        vector[(axis + 4) % 8] = (float)Math.Sqrt(1 - (cosine * cosine));
        return vector;
    }

    private static Task<(ControlHostFixture Host, Worker Worker)> StartAsync(params string[] cameras) => StartAsync(null, cameras);

    private static async Task<(ControlHostFixture Host, Worker Worker)> StartAsync(SmartSearchCaps? caps, params string[] cameras)
    {
        var worker = new Worker();
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.AddSingleton<ITier2Runner>(worker);
            if (caps is not null)
            {
                services.AddSingleton(caps);
            }
        });
        foreach (string camera in cameras)
        {
            MediaLinkTests.AddCamera(host, camera);
        }

        Assert.True(host.Services.GetRequiredService<SettingsStore>().SaveGlobal(new SettingsLayer { SmartSearch = true, SmartSearchMinConfidence = 0.5 }).IsSaved);
        worker.Sentences[Walk] = Axis(0);
        return (host, worker);
    }

    /// <summary>
    /// A tracked object with its detection event (enriched with its attributes), its attribute rows and its crop vectors; the detection
    /// event's id.
    /// </summary>
    private static string Track(ControlHostFixture host, string camera, DateTimeOffset at, string label = "person",
        Dictionary<string, double>? attributes = null, string version = Version, params float[][] crops) =>
        Track(host, camera, at, enriched: true, label, attributes, version, crops);

    /// <summary>As above; not <paramref name="enriched"/>: described before results were kept on the event, so only its rows and vectors say so.</summary>
    private static string Track(ControlHostFixture host, string camera, DateTimeOffset at, bool enriched, string label,
        Dictionary<string, double>? attributes, string version, float[][] crops)
    {
        string objectId = GlobalIds.New(at, RandomNumberGenerator.Create());
        string detection = GlobalIds.New(at, RandomNumberGenerator.Create());
        LogDatabase logs = host.Services.GetRequiredService<LogDatabase>();
        var rows = new List<string>();
        logs.Write((connection, transaction) =>
        {
            Run(connection, transaction, """
                INSERT INTO objects (id, camera_id, source, label, start_ms, end_ms, event_id, updated_ms)
                VALUES ($id, $camera, 'server_analytics', $label, $at, $end, $event, $at);
                """, ("$id", objectId), ("$camera", camera), ("$label", label), ("$at", at.ToUnixTimeMilliseconds()), ("$end", at.AddSeconds(20).ToUnixTimeMilliseconds()), ("$event", detection));
            int n = 0;
            foreach ((string key, double confidence) in attributes ?? [])
            {
                string row = GlobalIds.New(at, RandomNumberGenerator.Create());
                rows.Add(row);
                Run(connection, transaction, """
                    INSERT INTO enrichments (id, object_id, module, kind, source, model, model_version, value, confidence, search_key, at_ms, created_ms)
                    VALUES ($id, $object, $module, 'attribute', 'live', $model, $version, '{}', $confidence, $key, $at, $at);
                    """, ("$id", row), ("$object", objectId), ("$module", Module), ("$model", Model), ("$version", version), ("$confidence", confidence),
                    ("$key", key), ("$at", at.ToUnixTimeMilliseconds()));
            }

            foreach (float[] crop in crops)
            {
                Run(connection, transaction, """
                    INSERT INTO embeddings (id, owner_kind, owner_id, module, kind, model, model_version, dim, vector, created_ms)
                    VALUES ($id, 'object', $owner, $module, 'image', $model, $version, $dim, $vector, $at);
                    """, ("$id", GlobalIds.New(at, RandomNumberGenerator.Create())), ("$owner", objectId), ("$module", Module), ("$model", Model),
                    ("$version", version), ("$dim", crop.Length), ("$vector", EmbeddingVectors.Encode(crop)), ("$at", at.AddSeconds(++n).ToUnixTimeMilliseconds()));
            }

            return 0;
        });

        EventStore events = host.Events;
        var best = (attributes ?? []).OrderByDescending(pair => pair.Value).DistinctBy(pair => pair.Key.Split(':')[0]).ToList();
        var values = best.ToDictionary(pair => pair.Key.Split(':')[0], pair => pair.Key.Split(':')[1]);
        var confidences = best.ToDictionary(pair => pair.Key.Split(':')[0], pair => pair.Value);
        events.Insert(new BoxEvent(detection, "server_analytics", label, camera, EventSeverity.Info, at, at.AddSeconds(20), "Person",
            enriched ? new Dictionary<string, string> { [EnrichedEvents.Key] = EnrichedEvents.PartOf(values, confidences, rows, crops.Length) } : []));
        return detection;
    }

    private static string Scene(ControlHostFixture host, string camera, DateTimeOffset from, DateTimeOffset to, float[] vector)
    {
        string id = GlobalIds.New(from, RandomNumberGenerator.Create());
        host.Services.GetRequiredService<LogDatabase>().Write((connection, transaction) =>
        {
            Run(connection, transaction, """
                INSERT INTO smart_search_scenes (id, camera_id, from_ms, to_ms, trigger, cost_ms, model, model_version, created_ms)
                VALUES ($id, $camera, $from, $to, 'interval', 100, $model, $version, $from);
                INSERT INTO embeddings (id, owner_kind, owner_id, module, kind, model, model_version, dim, vector, created_ms)
                VALUES ($vid, 'scene', $id, $module, 'image', $model, $version, $dim, $vector, $from);
                """, ("$id", id), ("$vid", GlobalIds.New(from, RandomNumberGenerator.Create())), ("$camera", camera), ("$from", from.ToUnixTimeMilliseconds()),
                ("$to", to.ToUnixTimeMilliseconds()), ("$module", Module), ("$model", Model), ("$version", Version), ("$dim", vector.Length),
                ("$vector", EmbeddingVectors.Encode(vector)));
            return 0;
        });
        return id;
    }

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

    private static string[] Ids(JsonElement answer) => [.. answer.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()!)];

    /// <summary>Saves a private filter through the API; its id.</summary>
    private static async Task<HttpResponseMessage> SaveFilterAsync(HttpClient client, params FilterCondition[] conditions) =>
        await client.PostAsJsonAsync("api/v1/filters", new { name = "Smart " + Guid.NewGuid().ToString("N")[..6], conditions = JsonDocument.Parse(new FilterConditions(conditions).ToJson()).RootElement });

    [Fact]
    public async Task The_red_jacket_walk_on_two_cameras_is_the_top_two_by_sentence()
    {
        (ControlHostFixture host, Worker _) = await StartAsync("gate", "yard");
        await using (host)
        {
            string atGate = Track(host, "gate", At(host, 30), crops: [Near(0, 0.5), Near(0, 0.1)]);
            string inYard = Track(host, "yard", At(host, 28), crops: [Near(0, 0.4)]);
            Track(host, "gate", At(host, 20), crops: [Near(0, 0.05)]);
            Track(host, "yard", At(host, 10), label: "vehicle", crops: [Near(1, 0.9)]);
            await host.SignInAsync();

            JsonElement answer = await SearchAsync(host.Client, new { text = Walk });

            Assert.Equal([atGate, inYard], Ids(answer));
            Assert.Equal(JsonValueKind.Null, answer.GetProperty("textNotRead").ValueKind);
            Assert.Empty(answer.GetProperty("notSearched").EnumerateArray());
            JsonElement first = answer.GetProperty("items")[0];
            Assert.Equal(("event", "gate", 0.5), (first.GetProperty("kind").GetString(), first.GetProperty("cameraId").GetString(), Math.Round(first.GetProperty("score").GetDouble(), 2)));
        }
    }

    [Fact]
    public async Task An_object_item_carries_its_label_and_its_events_type_and_a_scene_neither()
    {
        (ControlHostFixture host, Worker _) = await StartAsync("gate", "dune");
        await using (host)
        {
            Track(host, "gate", At(host, 30), crops: [Near(0, 0.5)]);
            Scene(host, "dune", At(host, 50), At(host, 20), Near(0, 0.5));
            await host.SignInAsync();

            JsonElement answer = await SearchAsync(host.Client, new { text = Walk });

            JsonElement[] items = [.. answer.GetProperty("items").EnumerateArray()];
            JsonElement person = Assert.Single(items, item => item.GetProperty("kind").GetString() == "event");
            Assert.Equal(("person", "server_analytics.person"), (person.GetProperty("label").GetString(), person.GetProperty("type").GetString()));
            JsonElement scene = Assert.Single(items, item => item.GetProperty("kind").GetString() == "scene");
            Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (scene.GetProperty("label").ValueKind, scene.GetProperty("type").ValueKind));
        }
    }

    [Fact]
    public async Task An_object_described_before_events_were_enriched_is_still_found_with_its_reason()
    {
        (ControlHostFixture host, Worker _) = await StartAsync("gate");
        await using (host)
        {
            string old = Track(host, "gate", At(host, 30), enriched: false, "person", new() { ["upper_color:red"] = 0.9, ["upper_color:blue"] = 0.6 }, Version, [Near(0, 0.5)]);
            Track(host, "gate", At(host, 20), enriched: false, "person", new() { ["upper_color:red"] = 0.3 }, Version, [Near(0, 0.05)]);
            await host.SignInAsync();
            using HttpResponseMessage saved = await SaveFilterAsync(host.Client, new AttributeCondition("upper_color", ["red"]));
            string filter = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;

            JsonElement answer = await SearchAsync(host.Client, new { filter });

            Assert.Equal([old], Ids(answer));
            Assert.False(string.IsNullOrEmpty(answer.GetProperty("items")[0].GetProperty("objectId").GetString()));
            Assert.Equal("upper_color:red", answer.GetProperty("items")[0].GetProperty("reasons")[0].GetProperty("label").GetString());
        }
    }

    [Fact]
    public async Task The_same_walk_is_found_by_upper_color_red()
    {
        (ControlHostFixture host, Worker _) = await StartAsync("gate", "yard");
        await using (host)
        {
            string atGate = Track(host, "gate", At(host, 30), attributes: new() { ["upper_color:red"] = 0.91 }, crops: [Near(0, 0.5)]);
            string inYard = Track(host, "yard", At(host, 28), attributes: new() { ["upper_color:red"] = 0.7 }, crops: [Near(0, 0.4)]);
            Track(host, "gate", At(host, 20), attributes: new() { ["upper_color:blue"] = 0.9 }, crops: [Near(0, 0.05)]);
            await host.SignInAsync();
            using HttpResponseMessage saved = await SaveFilterAsync(host.Client, new AttributeCondition("upper_color", ["red"]));
            Assert.Equal(HttpStatusCode.Created, saved.StatusCode);
            string filter = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;

            JsonElement answer = await SearchAsync(host.Client, new { filter });

            // No sentence: the objects the filter passes, newest first, each with its attribute's reason.
            Assert.Equal([inYard, atGate], Ids(answer));
            JsonElement reason = Assert.Single(answer.GetProperty("items")[1].GetProperty("reasons").EnumerateArray());
            Assert.Equal(("attribute", "upper_color:red", 0.91, "strong"),
                (reason.GetProperty("kind").GetString(), reason.GetProperty("label").GetString(), reason.GetProperty("score").GetDouble(), reason.GetProperty("word").GetString()));
            Assert.Equal("good", answer.GetProperty("items")[0].GetProperty("reasons")[0].GetProperty("word").GetString());
            // Unranked: newest first, with no score.
            Assert.All(answer.GetProperty("items").EnumerateArray(), item => Assert.False(item.TryGetProperty("score", out _)));
        }
    }

    [Fact]
    public async Task Every_item_has_at_least_one_reason_with_score_and_word()
    {
        (ControlHostFixture host, Worker _) = await StartAsync("gate");
        await using (host)
        {
            Track(host, "gate", At(host, 30), attributes: new() { ["upper_color:red"] = 0.9 }, crops: [Near(0, 0.5)]);
            Track(host, "gate", At(host, 25), crops: [Near(0, 0.14)]);
            Scene(host, "gate", At(host, 40), At(host, 35), Near(0, 0.2));
            await host.SignInAsync();
            using HttpResponseMessage saved = await SaveFilterAsync(host.Client, new AttributeCondition("upper_color", ["red"]));
            string filter = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;

            JsonElement[] items = [.. (await SearchAsync(host.Client, new { text = Walk })).GetProperty("items").EnumerateArray(),
                .. (await SearchAsync(host.Client, new { text = Walk, filter })).GetProperty("items").EnumerateArray()];

            Assert.Equal(4, items.Length);
            Assert.All(items, item => Assert.NotEmpty(item.GetProperty("reasons").EnumerateArray()));
            Assert.All(items, item => Assert.All(item.GetProperty("reasons").EnumerateArray(), reason =>
            {
                Assert.Contains(reason.GetProperty("word").GetString(), Words);
                Assert.True(reason.GetProperty("score").GetDouble() > 0);
                Assert.False(string.IsNullOrEmpty(reason.GetProperty("label").GetString()));
            }));
            // With the filter: the sentence's reason and the attribute's.
            Assert.Equal(["describes", "attribute"], items[^1].GetProperty("reasons").EnumerateArray().Select(reason => reason.GetProperty("kind").GetString()));
        }
    }

    [Fact]
    public async Task A_parked_car_scene_is_found_by_parked_white_car()
    {
        (ControlHostFixture host, Worker worker) = await StartAsync("dune");
        await using (host)
        {
            worker.Sentences["a parked white car"] = Axis(2);
            string parked = Scene(host, "dune", At(host, 300), At(host, 150), Near(2, 0.4));
            Scene(host, "dune", At(host, 100), At(host, 100), Near(3, 0.9));
            Track(host, "dune", At(host, 299), label: "vehicle", crops: [Near(2, 0.15)]);
            await host.SignInAsync();

            JsonElement answer = await SearchAsync(host.Client, new { text = "a parked white car" });

            JsonElement first = answer.GetProperty("items")[0];
            Assert.Equal(("scene", parked), (first.GetProperty("kind").GetString(), first.GetProperty("id").GetString()));
            Assert.Equal(At(host, 300), first.GetProperty("from").GetDateTimeOffset());
            Assert.Equal(At(host, 150), first.GetProperty("to").GetDateTimeOffset());
            Assert.Equal(2, answer.GetProperty("items").GetArrayLength());

            // A filter is another condition: scenes have no attributes or labels, so they do not join it.
            using HttpResponseMessage saved = await SaveFilterAsync(host.Client, new LabelCondition(Pick.Only("vehicle"), null));
            string filter = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
            Assert.All((await SearchAsync(host.Client, new { text = "a parked white car", filter })).GetProperty("items").EnumerateArray(),
                item => Assert.Equal("event", item.GetProperty("kind").GetString()));
        }
    }

    [Fact]
    public async Task A_scoped_user_gets_a_full_page_of_their_own_cameras()
    {
        (ControlHostFixture host, Worker _) = await StartAsync("gate", "yard");
        await using (host)
        {
            // The yard's walks score best; the user sees only the gate.
            for (int n = 0; n < 4; n++)
            {
                Track(host, "yard", At(host, 30 + n), crops: [Near(0, 0.9)]);
            }

            string[] gate = [Track(host, "gate", At(host, 10), crops: [Near(0, 0.3)]), Track(host, "gate", At(host, 11), crops: [Near(0, 0.2)])];
            HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.65"));
            await ScopedUser.ViewOnly("userf", "gate").SignInAsync(host, viewer);

            JsonElement answer = await SearchAsync(viewer, new { text = Walk, limit = 2 });
            JsonElement asked = await SearchAsync(viewer, new { text = Walk, cameras = Yard });

            Assert.Equal(gate, Ids(answer));
            Assert.All(answer.GetProperty("items").EnumerateArray(), item => Assert.Equal("gate", item.GetProperty("cameraId").GetString()));
            // A camera the user may not see is as one that does not exist.
            Assert.Empty(Ids(asked));
        }
    }

    [Fact]
    public async Task A_match_under_good_is_answered_as_possible_with_its_score()
    {
        (ControlHostFixture host, Worker _) = await StartAsync("gate");
        await using (host)
        {
            string weak = Track(host, "gate", At(host, 30), crops: [Near(0, 0.12)]);
            string sure = Track(host, "gate", At(host, 31), crops: [Near(0, 0.14)]);
            Track(host, "gate", At(host, 32), crops: [Near(0, 0.02)]);
            await host.SignInAsync();

            JsonElement answer = await SearchAsync(host.Client, new { text = Walk });

            Assert.Equal([sure, weak], Ids(answer));
            JsonElement reason = answer.GetProperty("items")[1].GetProperty("reasons")[0];
            Assert.Equal("possible", reason.GetProperty("word").GetString());
            Assert.Equal(0.12, reason.GetProperty("score").GetDouble(), 2);
        }
    }

    [Fact]
    public async Task The_spread_is_of_everything_in_the_scope_not_of_the_page()
    {
        (ControlHostFixture host, Worker _) = await StartAsync("gate", "yard");
        await using (host)
        {
            for (int n = 0; n < 40; n++)
            {
                Track(host, "gate", At(host, 30 + n), crops: [Near(0, 0.02 + (n * 0.001))]);
            }

            Track(host, "yard", At(host, 30), crops: [Near(0, 0.9)]);
            Scene(host, "gate", At(host, 20), At(host, 10), Near(0, 0.1));
            VectorSearch index = host.Services.GetRequiredService<IReadOnlyList<VectorSearch>>()[0];
            var query = new VectorQuery(Axis(0), Model, Version, ["gate"], At(host, 120), At(host, 0), 2);

            IReadOnlyList<KindAnswer> kinds = index.QueryByKind(query);

            KindAnswer objects = Assert.Single(kinds, kind => kind.Kind == "object");
            Assert.Equal(40, objects.Spread.Count);
            Assert.Equal(2, objects.Best.Count);
            Assert.Equal(1, Assert.Single(kinds, kind => kind.Kind == "scene").Spread.Count);
        }
    }

    [Fact]
    public async Task A_sentence_nothing_resembles_answers_nothing()
    {
        (ControlHostFixture host, Worker _) = await StartAsync("gate");
        await using (host)
        {
            Track(host, "gate", At(host, 30), crops: [Near(0, 0.08)]);
            await host.SignInAsync();

            Assert.Empty(Ids(await SearchAsync(host.Client, new { text = Walk })));
        }
    }

    [Fact]
    public async Task Objects_and_scenes_of_one_word_are_ordered_by_score_alone()
    {
        (ControlHostFixture host, Worker _) = await StartAsync("gate");
        await using (host)
        {
            string first = Track(host, "gate", At(host, 30), crops: [Near(0, 0.13)]);
            string second = Track(host, "gate", At(host, 31), crops: [Near(0, 0.11)]);
            string scene = Scene(host, "gate", At(host, 40), At(host, 35), Near(0, 0.12));
            await host.SignInAsync();

            Assert.Equal([first, scene, second], Ids(await SearchAsync(host.Client, new { text = Walk })));
        }
    }

    [Fact]
    public async Task A_kept_vector_of_a_model_not_in_use_does_not_answer_and_its_hours_are_named()
    {
        const string OldModel = "mobileclip2-s0", OldVersion = "2026-11-16-a3a6810b";
        (ControlHostFixture host, Worker _) = await StartAsync("gate");
        await using (host)
        {
            string current = Track(host, "gate", At(host, 30), crops: [Near(0, 0.14)]);
            // The old set's crop scores far above anything of the current model, on that model's own scale.
            string old = Track(host, "gate", At(host, 90), crops: [Near(0, 0.14)]);
            LogDatabase logs = host.Services.GetRequiredService<LogDatabase>();
            logs.Write((connection, transaction) =>
            {
                Run(connection, transaction, "UPDATE embeddings SET model = $model, model_version = $version, vector = $vector WHERE owner_id = $owner;",
                    ("$model", OldModel), ("$version", OldVersion), ("$vector", EmbeddingVectors.Encode(Near(0, 0.9))), ("$owner", ObjectIdOf(host, old)));
                return 0;
            });
            host.Services.GetRequiredService<TextVectorCache>().Put(Walk, OldModel, OldVersion, Axis(0));
            await host.Services.GetRequiredService<CatchUpSweep>().ScanNowAsync(default);
            await host.SignInAsync();

            JsonElement answer = await SearchAsync(host.Client, new { text = Walk });

            Assert.Equal([current], Ids(answer));
            JsonElement hours = Assert.Single(answer.GetProperty("notSearched").EnumerateArray());
            Assert.Equal("not_indexed", hours.GetProperty("why").GetString());
        }
    }

    [Fact]
    public async Task Hours_of_another_model_are_not_indexed_when_the_worker_answered_with_the_one_in_use()
    {
        (ControlHostFixture host, Worker _) = await StartAsync("gate");
        await using (host)
        {
            string current = Track(host, "gate", At(host, 30), crops: [Near(0, 0.14)]);
            string old = Track(host, "gate", At(host, 90), crops: [Near(0, 0.14)]);
            host.Services.GetRequiredService<LogDatabase>().Write((connection, transaction) =>
            {
                Run(connection, transaction, "UPDATE embeddings SET model = 'mobileclip2-s0', model_version = '2026-11-16-a3a6810b' WHERE owner_id = $owner;",
                    ("$owner", ObjectIdOf(host, old)));
                return 0;
            });
            await host.Services.GetRequiredService<CatchUpSweep>().ScanNowAsync(default);
            await host.SignInAsync();

            JsonElement answer = await SearchAsync(host.Client, new { text = Walk });

            Assert.Equal([current], Ids(answer));
            Assert.Equal("not_indexed", Assert.Single(answer.GetProperty("notSearched").EnumerateArray()).GetProperty("why").GetString());
        }
    }

    [Fact]
    public async Task A_kept_vector_of_a_model_not_in_use_does_not_count_as_reading_the_sentence()
    {
        const string OldModel = "mobileclip2-s0", OldVersion = "2026-11-16-a3a6810b";
        (ControlHostFixture host, Worker worker) = await StartAsync("gate");
        await using (host)
        {
            string old = Track(host, "gate", At(host, 90), crops: [Near(0, 0.14)]);
            host.Services.GetRequiredService<LogDatabase>().Write((connection, transaction) =>
            {
                Run(connection, transaction, "UPDATE embeddings SET model = $model, model_version = $version WHERE owner_id = $owner;",
                    ("$model", OldModel), ("$version", OldVersion), ("$owner", ObjectIdOf(host, old)));
                return 0;
            });
            host.Services.GetRequiredService<TextVectorCache>().Put(Walk, OldModel, OldVersion, Axis(0));
            worker.Away = true;
            var reader = new SentenceReader(
                Module, host.Services.GetRequiredService<TextVectorCache>(), host.Services.GetRequiredService<IReadOnlyList<VectorSearch>>()[0], () => [(Model, Version)], () => worker);

            SentenceRead read = await reader.ReadForSearchAsync(Walk, CancellationToken.None);

            Assert.Equal(TextNotRead.WorkerAway, read.NotRead);
            Assert.Empty(read.Vectors);
            Assert.Contains((OldModel, OldVersion, SentenceRead.NotIndexed), read.Unread);
            // A saved filter's reading of the sentence is as it was: its kept vector still counts.
            Assert.Null((await reader.ReadAsync(Walk, CancellationToken.None)).NotRead);
        }
    }

    [Fact]
    public async Task A_refusal_reads_model_missing_only_while_the_library_has_no_text_model()
    {
        (ControlHostFixture host, Worker worker) = await StartAsync("gate");
        await using (host)
        {
            Track(host, "gate", At(host, 30), crops: [Near(0, 0.5)]);
            SentenceReader Reader(bool present) => new(
                Module, host.Services.GetRequiredService<TextVectorCache>(), host.Services.GetRequiredService<IReadOnlyList<VectorSearch>>()[0],
                () => [(Model, Version)], () => worker, () => new TextModelState("embed-text", present));
            worker.Refuse = "module_off";

            SentenceRead installed = await Reader(present: true).ReadForSearchAsync("a bus that was never asked about", CancellationToken.None);
            SentenceRead missing = await Reader(present: false).ReadForSearchAsync("a van that was never asked about", CancellationToken.None);
            worker.Refuse = "no_model";
            SentenceRead notSent = await Reader(present: true).ReadForSearchAsync("a car that was never asked about", CancellationToken.None);
            // A Described as save reads its sentence the same way.
            SentenceRead notSentOnSave = await Reader(present: true).ReadAsync("a truck that was never asked about", CancellationToken.None);
            SentenceRead noModelAtAll = await Reader(present: false).ReadAsync("a bike that was never asked about", CancellationToken.None);

            // Installed, a refusal is the worker's: it is away for this sentence, and there is nothing to install.
            Assert.Equal((TextNotRead.WorkerAway, (string?)null), (installed.NotRead, installed.MissingFamily));
            Assert.Equal((TextNotRead.ModelMissing, "embed-text"), (missing.NotRead, missing.MissingFamily));
            // Installed, the AI host's no_model is the worker's state (not sent yet after a restart, a load that failed, a worker not
            // synced): nothing to install, so the worker is away.
            Assert.Equal((TextNotRead.WorkerAway, (string?)null), (notSent.NotRead, notSent.MissingFamily));
            Assert.Equal((TextNotRead.WorkerAway, (string?)null), (notSentOnSave.NotRead, notSentOnSave.MissingFamily));
            Assert.Equal((TextNotRead.ModelMissing, "embed-text"), (noModelAtAll.NotRead, noModelAtAll.MissingFamily));
        }
    }

    [Fact]
    public async Task Hours_on_an_older_model_version_are_named_not_searched()
    {
        (ControlHostFixture host, Worker _) = await StartAsync("gate");
        await using (host)
        {
            string current = Track(host, "gate", At(host, 30), crops: [Near(0, 0.5)]);
            DateTimeOffset old = new(2026, 10, 12, 14, 20, 0, TimeSpan.Zero);
            Track(host, "gate", old, version: "2026-01-01-old", crops: [Near(0, 0.9)]);
            Track(host, "gate", old.AddHours(1), version: "2026-01-01-old", crops: [Near(0, 0.9)]);
            await host.Services.GetRequiredService<CatchUpSweep>().ScanNowAsync(default);
            await host.SignInAsync();

            JsonElement answer = await SearchAsync(host.Client, new { text = Walk });

            Assert.Equal([current], Ids(answer));
            JsonElement hours = Assert.Single(answer.GetProperty("notSearched").EnumerateArray());
            Assert.Equal(("gate", "not_indexed"), (hours.GetProperty("cameraId").GetString(), hours.GetProperty("why").GetString()));
            Assert.Equal(new DateTimeOffset(2026, 10, 12, 14, 0, 0, TimeSpan.Zero), hours.GetProperty("from").GetDateTimeOffset());
            Assert.Equal(new DateTimeOffset(2026, 10, 12, 16, 0, 0, TimeSpan.Zero), hours.GetProperty("to").GetDateTimeOffset());
        }
    }

    [Fact]
    public async Task With_the_worker_away_attribute_results_still_answer_and_the_sentence_is_named_unread()
    {
        (ControlHostFixture host, Worker worker) = await StartAsync("gate");
        await using (host)
        {
            string red = Track(host, "gate", At(host, 30), attributes: new() { ["upper_color:red"] = 0.9 }, crops: [Near(0, 0.5)]);
            Track(host, "gate", At(host, 20), attributes: new() { ["upper_color:blue"] = 0.9 }, crops: [Near(0, 0.6)]);
            await host.SignInAsync();
            using HttpResponseMessage saved = await SaveFilterAsync(host.Client, new AttributeCondition("upper_color", ["red"]));
            string filter = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
            worker.Away = true;

            JsonElement answer = await SearchAsync(host.Client, new { text = "a person who was never asked about", filter });
            JsonElement alone = await SearchAsync(host.Client, new { text = "a person who was never asked about" });
            // A sentence read before is answered from its kept vector.
            worker.Away = false;
            await SearchAsync(host.Client, new { text = Walk });
            worker.Away = true;
            JsonElement kept = await SearchAsync(host.Client, new { text = Walk });

            Assert.Equal("worker_away", answer.GetProperty("textNotRead").GetString());
            Assert.Equal([red], Ids(answer));
            Assert.Equal("attribute", answer.GetProperty("items")[0].GetProperty("reasons")[0].GetProperty("kind").GetString());
            Assert.Equal(("worker_away", 0), (alone.GetProperty("textNotRead").GetString(), alone.GetProperty("items").GetArrayLength()));
            Assert.Equal(JsonValueKind.Null, kept.GetProperty("textNotRead").ValueKind);
            Assert.Equal(2, kept.GetProperty("items").GetArrayLength());
            // A worker that is away is no missing model: nothing to install.
            Assert.Equal(JsonValueKind.Null, answer.GetProperty("missingFamily").ValueKind);
        }
    }

    [Fact]
    public async Task A_text_model_not_installed_is_named_model_missing_with_its_family_never_worker_away()
    {
        // A fresh install: Smart search on, no text model in the library (the fixture's library is empty), the worker reachable.
        (ControlHostFixture host, Worker worker) = await StartAsync("gate");
        await using (host)
        {
            Track(host, "gate", At(host, 30), crops: [Near(0, 0.5)]);
            await host.SignInAsync();

            // The AI host's own word: no text model of that name was sent to it.
            worker.Refuse = "no_model";
            JsonElement noModel = await SearchAsync(host.Client, new { text = "a person who was never asked about" });
            // Refused before anything loads (its module on for no camera there), while the library has no text model either.
            worker.Refuse = "module_off";
            JsonElement off = await SearchAsync(host.Client, new { text = "a dog that was never asked about" });
            // Unreachable: the worker is away, whatever the library holds.
            worker.Refuse = null;
            worker.Away = true;
            JsonElement away = await SearchAsync(host.Client, new { text = "a cat that was never asked about" });

            Assert.Equal(("model_missing", "embed-text"), (noModel.GetProperty("textNotRead").GetString(), noModel.GetProperty("missingFamily").GetString()));
            Assert.Equal(("model_missing", "embed-text"), (off.GetProperty("textNotRead").GetString(), off.GetProperty("missingFamily").GetString()));
            Assert.Equal("worker_away", away.GetProperty("textNotRead").GetString());
            Assert.Equal(JsonValueKind.Null, away.GetProperty("missingFamily").ValueKind);
        }
    }

    [Fact]
    public async Task Yesterday_and_a_camera_name_in_the_sentence_narrow_the_search_and_come_back_as_chips()
    {
        (ControlHostFixture host, Worker _) = await StartAsync("gate", "yard");
        await using (host)
        {
            DateTimeOffset yesterday = host.Time.GetUtcNow().AddDays(-1);
            string wanted = Track(host, "gate", yesterday, crops: [Near(0, 0.5)]);
            Track(host, "gate", At(host, 30), crops: [Near(0, 0.6)]);
            Track(host, "yard", yesterday, crops: [Near(0, 0.6)]);
            await host.SignInAsync();

            JsonElement answer = await SearchAsync(host.Client, new { text = "a person in a red jacket at the gate yesterday" });
            JsonElement taken = await SearchAsync(host.Client, new { text = "a person in a red jacket at the gate yesterday", keep = Taken });

            Assert.Equal([wanted], Ids(answer));
            Assert.Equal(["camera", "day"], answer.GetProperty("chips").EnumerateArray().Select(chip => chip.GetProperty("kind").GetString()));
            Assert.Equal("gate", answer.GetProperty("chips")[0].GetProperty("id").GetString());
            Assert.Empty(taken.GetProperty("chips").EnumerateArray());
        }
    }

    [Fact]
    public async Task A_saved_filter_id_runs_its_conditions_before_the_vector_top_k()
    {
        (ControlHostFixture host, Worker _) = await StartAsync("gate");
        await using (host)
        {
            for (int n = 0; n < 3; n++)
            {
                Track(host, "gate", At(host, 20 + n), attributes: new() { ["upper_color:blue"] = 0.9 }, crops: [Near(0, 0.9)]);
            }

            string red = Track(host, "gate", At(host, 40), attributes: new() { ["upper_color:red"] = 0.9 }, crops: [Near(0, 0.2)]);
            await host.SignInAsync();
            using HttpResponseMessage saved = await SaveFilterAsync(host.Client, new AttributeCondition("upper_color", ["red"]));
            string filter = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;

            JsonElement answer = await SearchAsync(host.Client, new { text = Walk, filter, limit = 1 });

            Assert.Equal([red], Ids(answer));
        }
    }

    [Fact]
    public async Task A_describes_filter_reads_its_sentence_on_save_and_is_refused_only_when_the_worker_cannot()
    {
        (ControlHostFixture host, Worker worker) = await StartAsync("gate");
        await using (host)
        {
            Track(host, "gate", At(host, 30), crops: [Near(0, 0.5)]);
            await host.SignInAsync();

            using HttpResponseMessage read = await SaveFilterAsync(host.Client, new DescribesCondition("a man with a dog", StrengthWords.Good));
            worker.Away = true;
            using HttpResponseMessage away = await SaveFilterAsync(host.Client, new DescribesCondition("a woman with a pram", StrengthWords.Good));
            using HttpResponseMessage kept = await SaveFilterAsync(host.Client, new DescribesCondition("a man with a dog", StrengthWords.Strong));

            Assert.Equal(HttpStatusCode.Created, read.StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, away.StatusCode);
            Assert.Equal(HttpStatusCode.Created, kept.StatusCode);
            Assert.Single(host.Services.GetRequiredService<TextVectorCache>().Kept("a man with a dog"));
        }
    }

    [Fact]
    public async Task A_filter_keeping_a_list_of_a_module_that_is_off_still_takes_a_new_description()
    {
        (ControlHostFixture host, Worker _) = await StartAsync("gate");
        await using (host)
        {
            await host.SignInAsync();
            // Faces are off, and the list stays in the filter: the sentence is new and the worker is there to read it.
            string staff = host.Services.GetRequiredService<ListStore>().Create("faces", "Staff")!.Id;
            (Filter? held, _) = host.Services.GetRequiredService<FilterStore>().AddPublic("admin", "Staff with a dog",
                new FilterConditions([new ListMatchCondition([staff]), new DescribesCondition("a man with a dog", StrengthWords.Good)]));
            JsonElement conditions = JsonDocument.Parse(new FilterConditions(
                [new ListMatchCondition([staff]), new DescribesCondition("a woman with a pram", StrengthWords.Good)]).ToJson()).RootElement;

            using HttpResponseMessage saved = await host.Client.PutAsJsonAsync($"api/v1/filters/{held!.Id}", new { name = "Staff with a dog", conditions });

            Assert.True(saved.StatusCode == HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task A_describes_filter_without_a_text_model_is_refused_for_the_model_never_the_worker()
    {
        // A fresh install: the worker answers, but no text model is installed or sent to it.
        (ControlHostFixture host, Worker worker) = await StartAsync("gate");
        await using (host)
        {
            await host.SignInAsync();
            worker.Refuse = "no_model";
            using HttpResponseMessage missing = await SaveFilterAsync(host.Client, new DescribesCondition("a woman with a pram", StrengthWords.Good));
            worker.Refuse = null;
            worker.Away = true;
            using HttpResponseMessage away = await SaveFilterAsync(host.Client, new DescribesCondition("a man with a dog", StrengthWords.Good));

            Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.StatusCode);
            string said = await missing.Content.ReadAsStringAsync();
            Assert.Contains("its text model is not installed", said, StringComparison.Ordinal);
            Assert.DoesNotContain("worker is away", said, StringComparison.Ordinal);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, away.StatusCode);
            Assert.Contains("the AI worker is away", await away.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_camera_the_module_is_off_for_is_named_and_a_question_with_nothing_is_refused()
    {
        (ControlHostFixture host, Worker _) = await StartAsync("gate", "yard");
        await using (host)
        {
            host.Services.GetRequiredService<SettingsStore>().SaveCamera("yard", new SettingsLayer { SmartSearch = false });
            Track(host, "yard", At(host, 30), crops: [Near(0, 0.9)]);
            await host.SignInAsync();

            JsonElement answer = await SearchAsync(host.Client, new { text = Walk });
            using HttpResponseMessage empty = await host.Client.PostAsJsonAsync(Route, new { limit = 5 });
            using HttpResponseMessage tooMany = await host.Client.PostAsJsonAsync(Route, new { text = Walk, limit = 101 });

            Assert.Empty(Ids(answer));
            JsonElement off = Assert.Single(answer.GetProperty("notSearched").EnumerateArray());
            Assert.Equal(("yard", "module_off"), (off.GetProperty("cameraId").GetString(), off.GetProperty("why").GetString()));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, empty.StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, tooMany.StatusCode);
        }
    }

    [Fact]
    public async Task An_object_a_scene_and_the_vocabulary_are_read_on_the_cameras_the_user_sees()
    {
        (ControlHostFixture host, Worker _) = await StartAsync("gate", "yard");
        await using (host)
        {
            Track(host, "gate", At(host, 30), attributes: new() { ["upper_color:red"] = 0.91, ["lower_color:blue"] = 0.3 }, crops: [Near(0, 0.5)]);
            Track(host, "yard", At(host, 20), crops: [Near(0, 0.5)]);
            string scene = Scene(host, "gate", At(host, 60), At(host, 40), Near(0, 0.2));
            string hiddenScene = Scene(host, "yard", At(host, 60), At(host, 40), Near(0, 0.2));
            string[] objects = ObjectIds(host);
            HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.66"));
            await ScopedUser.ViewOnly("userf", "gate").SignInAsync(host, viewer);

            JsonElement read = await viewer.GetFromJsonAsync<JsonElement>($"api/v1/smart-search/objects/{objects[0]}");
            JsonElement still = await viewer.GetFromJsonAsync<JsonElement>($"api/v1/smart-search/scenes/{scene}");
            JsonElement words = await viewer.GetFromJsonAsync<JsonElement>("api/v1/smart-search/vocabulary");

            Assert.Equal(["upper_color:red:strong", "lower_color:blue:"], read.GetProperty("attributes").EnumerateArray()
                .Select(one => $"{one.GetProperty("attribute").GetString()}:{one.GetProperty("value").GetString()}:{(one.GetProperty("word").ValueKind == JsonValueKind.Null ? string.Empty : one.GetProperty("word").GetString())}"));
            Assert.Equal((Model, Version), (read.GetProperty("vector").GetProperty("model").GetString(), read.GetProperty("vector").GetProperty("modelVersion").GetString()));
            Assert.Equal(("gate", "interval"), (still.GetProperty("cameraId").GetString(), still.GetProperty("trigger").GetString()));
            Assert.StartsWith("api/v1/devices/gate/footage/still?at=", still.GetProperty("stillUrl").GetString(), StringComparison.Ordinal);
            Assert.Contains(words.GetProperty("items").EnumerateArray(), entry => entry.GetProperty("attribute").GetString() == "upper_color"
                && entry.GetProperty("values").GetArrayLength() == 12);
            // The probability from which an attribute reads strong, in one place: the web's Strong asks it.
            Assert.Equal(StrengthWords.AttributeStrong, words.GetProperty("attributeStrong").GetDouble());
            Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"api/v1/smart-search/objects/{objects[1]}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"api/v1/smart-search/scenes/{hiddenScene}")).StatusCode);
        }
    }

    [Fact]
    public async Task Off_on_every_camera_reads_no_sentence_and_names_each_camera_from_its_oldest_object()
    {
        (ControlHostFixture host, Worker worker) = await StartAsync("gate", "yard");
        await using (host)
        {
            DateTimeOffset oldest = At(host, 600);
            Track(host, "gate", oldest, crops: [Near(0, 0.9)]);
            Track(host, "gate", At(host, 30), crops: [Near(0, 0.9)]);
            Assert.True(host.Services.GetRequiredService<SettingsStore>().SaveGlobal(new SettingsLayer { SmartSearch = false }).IsSaved);
            await host.SignInAsync();

            JsonElement answer = await SearchAsync(host.Client, new { text = Walk });

            Assert.Equal(0, worker.Calls);
            Assert.Empty(Ids(answer));
            Assert.Equal(JsonValueKind.Null, answer.GetProperty("textNotRead").ValueKind);
            JsonElement[] off = [.. answer.GetProperty("notSearched").EnumerateArray()];
            Assert.Equal(["gate", "yard"], off.Select(span => span.GetProperty("cameraId").GetString()));
            Assert.All(off, span => Assert.Equal("module_off", span.GetProperty("why").GetString()));
            // Never 1970: the gate's span starts at its oldest object; the yard keeps none, so its span is the present moment.
            Assert.Equal(oldest, off[0].GetProperty("from").GetDateTimeOffset());
            Assert.Equal(host.Time.GetUtcNow(), off[1].GetProperty("from").GetDateTimeOffset());
        }
    }

    [Fact]
    public async Task A_sentence_of_chips_alone_is_no_failure_and_a_long_one_is_refused()
    {
        (ControlHostFixture host, Worker worker) = await StartAsync("gate", "yard");
        await using (host)
        {
            DateTimeOffset yesterday = host.Time.GetUtcNow().AddDays(-1);
            string wanted = Track(host, "gate", yesterday, crops: [Near(0, 0.5)]);
            Track(host, "yard", yesterday, crops: [Near(0, 0.5)]);
            await host.SignInAsync();

            JsonElement answer = await SearchAsync(host.Client, new { text = "gate yesterday" });
            using HttpResponseMessage tooLong = await host.Client.PostAsJsonAsync(Route, new { text = new string('a', DescribesCondition.MaxLength + 1) });

            Assert.Equal(JsonValueKind.Null, answer.GetProperty("textNotRead").ValueKind);
            Assert.Equal([wanted], Ids(answer));
            Assert.Equal(0, worker.Calls);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLong.StatusCode);
        }
    }

    [Fact]
    public async Task Matches_past_the_cap_are_named_too_many_not_dropped_silently()
    {
        (ControlHostFixture host, Worker _) = await StartAsync(new SmartSearchCaps(2), "gate");
        await using (host)
        {
            DateTimeOffset oldest = At(host, 50);
            Track(host, "gate", oldest, attributes: new() { ["upper_color:red"] = 0.9 }, crops: [Near(0, 0.9)]);
            Track(host, "gate", At(host, 40), attributes: new() { ["upper_color:red"] = 0.9 }, crops: [Near(0, 0.9)]);
            string[] newest = [Track(host, "gate", At(host, 20), attributes: new() { ["upper_color:red"] = 0.9 }, crops: [Near(0, 0.3)]),
                Track(host, "gate", At(host, 30), attributes: new() { ["upper_color:red"] = 0.9 }, crops: [Near(0, 0.2)])];
            await host.SignInAsync();
            using HttpResponseMessage saved = await SaveFilterAsync(host.Client, new AttributeCondition("upper_color", ["red"]));
            string filter = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;

            JsonElement answer = await SearchAsync(host.Client, new { text = Walk, filter });

            // Only the newest two are ranked; the older hours are named, from the camera's oldest object to the oldest one kept.
            Assert.Equal(newest, Ids(answer));
            JsonElement cut = Assert.Single(answer.GetProperty("notSearched").EnumerateArray());
            Assert.Equal(("gate", "too_many"), (cut.GetProperty("cameraId").GetString(), cut.GetProperty("why").GetString()));
            Assert.Equal(oldest, cut.GetProperty("from").GetDateTimeOffset());
            Assert.Equal(At(host, 30), cut.GetProperty("to").GetDateTimeOffset());
        }
    }

    [Fact]
    public async Task The_objects_of_a_camera_are_read_by_their_id_range_in_the_index_order()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        using SqliteConnection connection = host.Services.GetRequiredService<LogDatabase>().Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + SmartSearchApi.ObjectsSql(string.Empty);
        foreach (string name in PlanParameters)
        {
            command.Parameters.AddWithValue(name, name is "$from" or "$to" or "$cap" ? 1 : "a");
        }

        var plan = new List<string>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            plan.Add(reader.GetString(3));
        }

        Assert.Contains(plan, step => step.Contains("objects_by_camera (camera_id=? AND id>? AND id<?)", StringComparison.Ordinal));
        Assert.DoesNotContain(plan, step => step.Contains("TEMP B-TREE", StringComparison.Ordinal));
    }

    /// <summary>The object of a detection event.</summary>
    private static string ObjectIdOf(ControlHostFixture host, string detection)
    {
        using SqliteConnection connection = host.Services.GetRequiredService<LogDatabase>().Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM objects WHERE event_id = $event;";
        command.Parameters.AddWithValue("$event", detection);
        return (string)command.ExecuteScalar()!;
    }

    /// <summary>The objects' ids, oldest first.</summary>
    private static string[] ObjectIds(ControlHostFixture host)
    {
        using SqliteConnection connection = host.Services.GetRequiredService<LogDatabase>().Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM objects ORDER BY start_ms;";
        using SqliteDataReader reader = command.ExecuteReader();
        var ids = new List<string>();
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }

        return [.. ids];
    }

    /// <summary>The worker's text tower: a sentence's vector is the one the test gave it (another sentence reads far from every crop).</summary>
    private sealed class Worker : ITier2Runner
    {
        public Dictionary<string, float[]> Sentences { get; } = new(StringComparer.Ordinal);

        public bool Away { get; set; }

        /// <summary>The worker's refusal of every sentence (<c>no_model</c>, <c>module_off</c>, <c>unavailable</c>); null to read them.</summary>
        public string? Refuse { get; set; }

        public int Calls { get; private set; }

        public Task<Tier2Reply> RunTier2Async(Tier2Job job, CancellationToken cancellation) => throw new AiHostUnavailableException();

        public Task<TextEmbedReply> EmbedTextAsync(TextEmbedRequest request, CancellationToken cancellation)
        {
            Calls++;
            if (Away)
            {
                throw new AiHostUnavailableException();
            }

            if (Refuse is not null)
            {
                return Task.FromResult(new TextEmbedReply { Refused = Refuse });
            }

            if (request.Model != Model)
            {
                return Task.FromResult(new TextEmbedReply { Refused = "no_model" });
            }

            var reply = new TextEmbedReply { Model = Model, ModelVersion = Version };
            reply.Vector.AddRange(Sentences.TryGetValue(request.Text, out float[]? vector) ? vector : Axis(7));
            return Task.FromResult(reply);
        }
    }
}
