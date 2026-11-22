using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.SmartSearch;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.SmartSearch;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Security;
using Microsoft.Extensions.Logging.Abstractions;
using MediaWire = Bullseye.Contracts.Media;
using StoredEnrichment = Bullseye.Control.Host.Store.Enrichment;
using WireEnrichment = Bullseye.Contracts.Ai.Enrichment;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// 1g Task 12 (D18): a re-index of smart search replaces, for both kinds. An object's attribute rows and vectors are read again with the
/// module's current model; the scenes that start in the range are deleted and the interval moments walked again where footage exists
/// (<see cref="SceneScheduler.Walk"/>), each new scene read into the vector index. A model change queues nothing by itself; the hours on
/// an older version are counted from the attribute rows a tier-2 job wrote. On a real log and control database, queue, dispatcher,
/// read grants, scene scheduler, ingest and vector index; the family is a fake.
/// </summary>
public sealed class SmartSearchReindexTests : IDisposable
{
    private const string Camera = "gate";
    private const string Model = "siglip2-b16-224";

    private static readonly DateTimeOffset Hour = LogsHarness.Start.AddHours(-2);
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private readonly string _module;
    private readonly LogsHarness _logs = new();
    private readonly Meter _meter = new("Bullseye.Control.SmartSearchReindexTests." + Guid.NewGuid().ToString("N"));
    private readonly ControlDatabase _control;
    private readonly SettingsStore _settings;
    private readonly EnrichmentStore _enrichments;
    private readonly EmbeddingStore _embeddings;
    private readonly SceneStore _scenes;
    private readonly VectorSearch _index;
    private readonly Tier2JobStore _jobs;
    private readonly FakeMediaCore _media = new();
    private readonly Runner _runner = new();
    private readonly AppearanceIngest _appearance;
    private readonly SceneScheduler _scheduler;
    private readonly ReindexJobs _reindex;

    /// <summary>The set the module's model choice uses now, by its vectors' model and version; null for none.</summary>
    private (string Model, string Version)? _chosen;
    private readonly Tier2Dispatcher _dispatcher;

    public SmartSearchReindexTests()
    {
        ModuleRegistry registry = ModuleRegistry.Builtin();
        Bullseye.Control.Domain.Modules.ModuleManifest manifest = registry.All.Single(module => module.Scenes is not null && module.Tier2 is not null);
        _module = manifest.Id;
        _control = ControlDatabase.Open(Path.Combine(_logs.Directory.Path, ControlDatabase.FileName));
        _settings = new SettingsStore(_control, _logs.Time, _meter);
        Assert.True(_settings.SaveGlobal(new SettingsLayer { TimeZone = "Etc/UTC", SmartSearch = true, SmartSearchMinConfidence = 0.5 }).IsSaved);
        var objects = new ObjectStore(_logs.Database, _logs.Time);
        _enrichments = new EnrichmentStore(_logs.Database, _logs.Time);
        _embeddings = new EmbeddingStore(_logs.Database, _logs.Time);
        _scenes = new SceneStore(_logs.Database, _logs.Time, _module);
        _index = new VectorSearch(_logs.Database, _module, () => true);
        _jobs = new Tier2JobStore(_logs.Database, _logs.Time);
        _appearance = new AppearanceIngest(manifest, _enrichments, objects, _logs.Open, _settings, _logs.Time, _logs.Loggers)
        {
            Index = _index,
            Scenes = _scenes,
            Embeddings = _embeddings,
            SceneChanged = AppearanceIngest.RefreshScene(_index, NullLogger.Instance),
            SceneExtendOf = (_, _) => 0.95,
        };
        _scheduler = new SceneScheduler(registry.All, _jobs, _settings, new SceneJobOrigins(), _logs.Time, _logs.Loggers) { Cameras = () => [Camera], NewestScene = (_, camera) => _scenes.NewestStart(camera) };
        string keys = Path.Combine(_logs.Directory.Path, "keys");
        Directory.CreateDirectory(keys);
        var grants = new ReadGrants(keys, _logs.Time, new NoAudit(), _meter);
        ITier2Results results = _appearance;
        _reindex = new ReindexJobs(_control, _logs.Database, _jobs, grants, registry.All, _logs.Time)
        {
            KindOf = module => module == results.ModuleId ? results.ReadKind : null,
            Walk = _scheduler.Walk,
            SceneVersions = _ => _scenes.Versions(),
            Chosen = _ => _chosen,
            Rescenes = (_, camera, from, to) => _scenes.NotIntervalIn(camera, from, to),
        };
        _dispatcher = new Tier2Dispatcher(_jobs, _runner, grants, _settings, _logs.Time, NullLogger<Tier2Dispatcher>.Instance, _media)
        {
            Results = [_appearance],
            Reindex = _reindex,
        };
    }

    public void Dispose()
    {
        _dispatcher.Dispose();
        _appearance.Dispose();
        _control.Dispose();
        _meter.Dispose();
        _logs.Dispose();
    }

    [Fact]
    public async Task Reindexing_an_hour_replaces_its_vectors_and_attributes_with_the_new_version()
    {
        NoIntervalScenes();
        string person = Person(Hour.AddMinutes(10), version: "1");
        string later = Person(Hour.AddMinutes(130), version: "2");
        Direction(person);

        // The newest version is the attribute rows' (never the direction's, written last by the track), and the hour of v1 is counted.
        ReindexStaleModel before = Assert.Single(_reindex.Stale(), model => model.Module == _module);
        Assert.Equal((Model, "2", 1), (before.Model, before.ModelVersion, before.Hours));

        ReindexRun run = _reindex.Start(Camera, _module, Hour, Hour.AddHours(1), Admin);
        Assert.Equal((1, "2"), (run.Total, run.ModelVersion));

        await DrainAsync();

        // The job read its best frame and the moment of its attribute row, newest first (never the direction's, which no job read).
        Tier2Job sent = Assert.Single(_runner.Ran);
        Assert.Equal([Hour.AddMinutes(10).AddSeconds(4).ToUnixTimeMilliseconds(), Hour.AddMinutes(10).AddSeconds(3).ToUnixTimeMilliseconds()], sent.MomentsUnixMs);
        Assert.Equal(["2"], Attributes(person).Select(row => row.ModelVersion));
        Assert.Equal(["2"], _embeddings.ForOwner("object", person).Select(vector => vector.ModelVersion));
        Assert.Equal(["2"], Attributes(later).Select(row => row.ModelVersion));
        ReindexRun done = _reindex.Find(run.Id)!;
        Assert.Equal((ReindexJobs.Done, 1, 0, 0, "2"), (done.State, done.Done, done.Unchanged, done.Failed, done.ModelVersion));
        Assert.Equal(0, Assert.Single(_reindex.Stale(), model => model.Module == _module).Hours);
    }

    [Fact]
    public async Task Reindexing_an_hour_rebuilds_its_scenes_where_footage_exists()
    {
        Scene earlier = OldScene(Hour.AddMinutes(-10), 0);
        Scene gone = OldScene(Hour.AddMinutes(5), 1);
        Scene held = OldScene(Hour.AddMinutes(40), 2);
        Scene live = LiveScene();
        Scene eventScene = OldScene(Hour.AddMinutes(41), 3, SceneTriggers.Event);
        FootageFrom(Hour.AddMinutes(30));
        Assert.Contains(_index.Query(Ask(Unit(2), "1")), hit => hit.OwnerId == held.Id); // the index is built

        ReindexRun run = _reindex.Start(Camera, _module, Hour, Hour.AddHours(1), Admin);
        Assert.NotNull(_scenes.Find(held.Id)); // nothing is deleted before its moment is read
        await DrainAsync();

        // The hour's twelve interval moments: those before the footage are counted gone and keep their scenes, the others read again.
        ReindexRun done = _reindex.Find(run.Id)!;
        Assert.Equal((ReindexJobs.Done, 12, 6, 6), (done.State, done.Total, done.Done, done.Gone));
        Assert.NotNull(_scenes.Find(gone.Id));
        Assert.Single(_embeddings.ForOwner("scene", gone.Id));
        Assert.Null(_scenes.Find(held.Id));
        Assert.Empty(_embeddings.ForOwner("scene", held.Id));
        Assert.NotNull(_scenes.Find(earlier.Id));
        Assert.NotNull(_scenes.Find(eventScene.Id)); // an event's scene is never replaced
        Assert.NotNull(_scenes.Find(live.Id));
        List<Scene> rebuilt = [.. Scenes().Where(scene => scene.ModelVersion == "2")];
        Assert.Equal([.. Enumerable.Range(6, 6).Select(step => Hour.AddMinutes(5 * step))], rebuilt.Select(scene => scene.From));

        // Each new vector is dated by its moment (the index's order), and the index dropped the old scene and took in the new ones.
        Assert.All(rebuilt, scene => Assert.Equal(scene.From, Assert.Single(_embeddings.ForOwner("scene", scene.Id)).Created));
        Assert.DoesNotContain(_index.Query(Ask(Unit(2), "1")), hit => hit.OwnerId == held.Id);
        Assert.Equal(rebuilt[0].Id, _index.Query(Ask(SceneVector(rebuilt[0].From), "2"))[0].OwnerId);
    }

    [Fact]
    public async Task A_walked_moment_whose_answer_holds_no_scene_keeps_its_scene_and_is_counted_unchanged()
    {
        Scene held = OldScene(Hour.AddMinutes(40), 2);
        LiveScene();
        _runner.SceneEmpty = true;

        ReindexRun run = _reindex.Start(Camera, _module, Hour.AddMinutes(40), Hour.AddMinutes(45), Admin);
        await DrainAsync();

        ReindexRun done = _reindex.Find(run.Id)!;
        Assert.Equal((1, 0, 1), (done.Total, done.Done, done.Unchanged));
        Assert.NotNull(_scenes.Find(held.Id));
    }

    [Fact]
    public async Task Objects_whose_footage_is_gone_keep_their_old_rows_and_are_counted()
    {
        NoIntervalScenes();
        string gone = Person(Hour.AddMinutes(5), version: "1");
        string kept = Person(Hour.AddMinutes(40), version: "1");
        FootageFrom(Hour.AddMinutes(30));

        ReindexRun run = _reindex.Start(Camera, _module, Hour, Hour.AddHours(1), Admin);
        await DrainAsync();

        Assert.Equal(["1"], Attributes(gone).Select(row => row.ModelVersion));
        Assert.Equal(["1"], _embeddings.ForOwner("object", gone).Select(vector => vector.ModelVersion));
        Assert.Equal(["2"], Attributes(kept).Select(row => row.ModelVersion));
        Assert.Equal(["2"], _embeddings.ForOwner("object", kept).Select(vector => vector.ModelVersion));
        ReindexRun done = _reindex.Find(run.Id)!;
        Assert.Equal((ReindexJobs.Done, 2, 1, 1), (done.State, done.Total, done.Done, done.Gone));
    }

    [Fact]
    public async Task A_model_change_enqueues_nothing_by_itself()
    {
        Person(Hour.AddMinutes(10), version: "1");
        OldScene(Hour.AddMinutes(20), 1);

        // The model changes: a new track is read with v2.
        Person(Hour.AddMinutes(130), version: "2");
        await _dispatcher.PassAsync(CancellationToken.None);

        Assert.False(_jobs.Any());
        Assert.Empty(_reindex.List());
        ReindexStaleModel stale = Assert.Single(_reindex.Stale(), model => model.Module == _module);
        Assert.Equal(("2", 1), (stale.ModelVersion, stale.Hours));
    }

    [Fact]
    public async Task A_reindex_answer_that_finds_nothing_clears_the_objects_rows_and_is_counted_read_again()
    {
        NoIntervalScenes();
        string person = Person(Hour.AddMinutes(10), version: "1");
        _runner.Empty = true;

        ReindexRun run = _reindex.Start(Camera, _module, Hour, Hour.AddHours(1), Admin);
        await DrainAsync();

        Assert.Empty(Attributes(person));
        Assert.Empty(_embeddings.ForOwner("object", person));
        ReindexRun done = _reindex.Find(run.Id)!;
        Assert.Equal((1, 0), (done.Done, done.Unchanged));
    }

    [Fact]
    public async Task Walked_moments_extend_only_their_runs_scenes_up_to_the_moment_before_even_answered_out_of_order()
    {
        // One still picture all hour; an older scene of the same model sits in the 25 minutes' slot. The 20 minutes' moment is refused
        // once, so it is answered after the later ones.
        _runner.SameVector = true;
        _runner.RefuseOnce = Hour.AddMinutes(20);
        Scene old = OldScene(Hour.AddMinutes(25), 4, version: "2");
        LiveScene();

        ReindexRun run = _reindex.Start(Camera, _module, Hour, Hour.AddHours(1), Admin);
        for (int i = 0; i < 40 && _jobs.Any(); i++)
        {
            await _dispatcher.PassAsync(CancellationToken.None);
            await _dispatcher.IdleAsync();
            _logs.Time.Advance(Tier2Dispatcher.RetryAfter);
        }

        Assert.False(_jobs.Any());
        Assert.Equal(12, _reindex.Find(run.Id)!.Done);
        // The 25 minutes' moment never extended over the unread 20 (nor the older scene, which it replaced); the 20 minutes' extended the
        // scene of the moment before it when it came.
        Assert.Null(_scenes.Find(old.Id));
        Assert.Equal(
            [(Hour, Hour.AddMinutes(20)), (Hour.AddMinutes(25), Hour.AddMinutes(55))],
            Scenes().Where(scene => scene.ModelVersion == "2").Select(scene => (scene.From, scene.To)));
    }

    [Fact]
    public async Task The_last_walked_slot_never_takes_the_live_scene_it_reaches()
    {
        // The camera's live moment is 52 minutes in: the walk stops at 50, whose slot reaches 55, but the live scene stays.
        Scene old = OldScene(Hour.AddMinutes(50), 2);
        Scene live = OldScene(Hour.AddMinutes(52), 3);

        ReindexRun run = _reindex.Start(Camera, _module, Hour.AddMinutes(45), Hour.AddHours(1), Admin);
        await DrainAsync();

        Assert.Equal(2, _reindex.Find(run.Id)!.Done);
        Assert.Null(_scenes.Find(old.Id));
        Assert.NotNull(_scenes.Find(live.Id));
    }

    [Fact]
    public void After_a_restart_the_walk_stops_before_the_live_scene_job_still_queued()
    {
        DateTimeOffset queued = LogsHarness.Start.AddMinutes(-3);
        _jobs.Enqueue(null, Camera, _module, Tier2Classes.Detection, queued, queued.AddMilliseconds(1), [queued]);
        var restarted = new SceneScheduler(ModuleRegistry.Builtin().All, _jobs, _settings, new SceneJobOrigins(), _logs.Time, _logs.Loggers)
        {
            NewestScene = (_, camera) => _scenes.NewestStart(camera),
        };

        IReadOnlyList<SceneMoment> walked = restarted.Walk(_module, Camera, queued.AddHours(-1), LogsHarness.Start);

        Assert.Equal(12, walked.Count);
        Assert.True(walked.Max(moment => moment.At) < queued);
    }

    [Fact]
    public async Task A_live_scene_never_extends_one_that_ended_longer_ago_than_an_interval_and_a_gap()
    {
        _runner.SameVector = true;
        DateTimeOffset at = Hour.AddMinutes(100);
        Scene old = OldScene(at.AddMinutes(-20), 4, version: "2");

        _jobs.Enqueue(null, Camera, _module, Tier2Classes.Detection, at, at.AddMilliseconds(1), [at]);
        await DrainAsync();
        _jobs.Enqueue(null, Camera, _module, Tier2Classes.Detection, at.AddMinutes(5), at.AddMinutes(5).AddMilliseconds(1), [at.AddMinutes(5)]);
        await DrainAsync();

        // 20 minutes is past the reach (5 minutes and 30 seconds by default): a scene of its own, which the next interval extends.
        Assert.Equal(
            [(old.From, old.To), (at, at.AddMinutes(5))],
            Scenes().Select(scene => (scene.From, scene.To)));
    }

    [Fact]
    public async Task The_walk_stops_before_the_cameras_last_live_scene()
    {
        await _scheduler.PassAsync(CancellationToken.None);
        _logs.Time.Advance(TimeSpan.FromMinutes(5));
        await _scheduler.PassAsync(CancellationToken.None);
        DateTimeOffset live = Assert.Single(Ready()).Moments[0];

        IReadOnlyList<SceneMoment> walked = _scheduler.Walk(_module, Camera, live.AddHours(-1), live.AddHours(1));

        Assert.Equal(12, walked.Count);
        Assert.True(walked.Max(moment => moment.At) < live);
    }

    [Fact]
    public void A_camera_with_old_scenes_and_no_tracks_counts_as_stale()
    {
        OldScene(Hour.AddMinutes(5), 1);
        OldScene(Hour.AddMinutes(70), 2, version: "2");

        ReindexStaleModel stale = Assert.Single(_reindex.Stale(), model => model.Module == _module);

        Assert.Equal((Model, "2", 1), (stale.Model, stale.ModelVersion, stale.Hours));
        Assert.Equal((Camera, 1, 0), (stale.Cameras[0].Camera, stale.Cameras[0].Hours, stale.Cameras[0].Objects));
    }

    [Fact]
    public void Right_after_a_switch_every_hour_read_by_the_set_left_is_stale()
    {
        Person(Hour.AddMinutes(10), version: "1");
        Person(Hour.AddMinutes(70), version: "1");
        OldScene(Hour.AddMinutes(130), 1);
        Assert.Equal(0, Assert.Single(_reindex.Stale(), model => model.Module == _module).Hours);

        // The admin switches to another set: nothing was read with it yet, so every hour holds reads of the old one.
        _chosen = ("mobileclip2-s0", "7");
        ReindexStaleModel stale = Assert.Single(_reindex.Stale(), model => model.Module == _module);

        Assert.Equal(("mobileclip2-s0", "7", 3), (stale.Model, stale.ModelVersion, stale.Hours));
        Assert.Equal((Camera, 3, 2), (stale.Cameras[0].Camera, stale.Cameras[0].Hours, stale.Cameras[0].Objects));
    }

    [Fact]
    public async Task A_switch_reindexes_each_camera_over_its_own_stale_hours_and_the_count_reaches_zero()
    {
        NoIntervalScenes();
        Person(Hour.AddMinutes(10), version: "1");
        Person(Hour.AddMinutes(70), version: "1");
        _chosen = (Model, "2");

        ReindexRun run = Assert.Single(_reindex.StartStale(_module, Admin));
        Assert.Equal((Camera, Hour, Hour.AddHours(2)), (run.CameraId, run.From, run.To));
        Assert.True(_reindex.Going(_module));

        await DrainAsync();

        Assert.False(_reindex.Going(_module));
        Assert.Equal(0, Assert.Single(_reindex.Stale(), model => model.Module == _module).Hours);
        Assert.Empty(_reindex.StartStale(_module, Admin));
    }

    [Fact]
    public async Task Event_motion_and_change_scenes_take_the_new_vector_so_the_count_reaches_zero()
    {
        // Interval scenes on: the walk makes the interval one again; the event's, motion's and picture change's are read at their moments.
        OldScene(Hour.AddMinutes(5), 1);
        Scene byEvent = OldScene(Hour.AddMinutes(17), 2, SceneTriggers.Event);
        Scene byMotion = OldScene(Hour.AddMinutes(27), 3, SceneTriggers.Motion);
        Scene byChange = OldScene(Hour.AddMinutes(37), 5, SceneTriggers.Change);
        OldScene(LogsHarness.Start.AddMinutes(-1), 7, version: "2");
        _chosen = (Model, "2");
        Assert.Equal(1, Assert.Single(_reindex.Stale(), model => model.Module == _module).Hours);

        Assert.Single(_reindex.StartStale(_module, Admin));
        await DrainAsync();

        Assert.Equal(0, Assert.Single(_reindex.Stale(), model => model.Module == _module).Hours);
        foreach (Scene kept in new[] { byEvent, byMotion, byChange })
        {
            Scene now = _scenes.Find(kept.Id)!;
            Assert.Equal((kept.Trigger, kept.From, "2"), (now.Trigger, now.From, now.ModelVersion));
            Assert.Equal(["2"], _embeddings.ForOwner("scene", kept.Id).Select(vector => vector.ModelVersion));
        }
    }

    [Fact]
    public async Task A_second_stale_reindex_while_one_goes_returns_the_same_run()
    {
        NoIntervalScenes();
        Person(Hour.AddMinutes(10), version: "1");
        _chosen = (Model, "2");

        ReindexRun first = Assert.Single(_reindex.StartStale(_module, Admin));
        ReindexRun again = Assert.Single(_reindex.StartStale(_module, Admin));

        Assert.Equal(first.Id, again.Id);
        Assert.Single(_reindex.List());
        await DrainAsync();
        Assert.Empty(_reindex.StartStale(_module, Admin));
    }

    [Fact]
    public void The_stale_count_compares_with_the_chosen_set_not_the_newest_read()
    {
        Person(Hour.AddMinutes(10), version: "1");
        Person(Hour.AddMinutes(70), version: "2");

        // Switched back to version 1: the hour read with version 2 is the stale one.
        _chosen = (Model, "1");
        ReindexStaleModel stale = Assert.Single(_reindex.Stale(), model => model.Module == _module);

        Assert.Equal((Model, "1", 1), (stale.Model, stale.ModelVersion, stale.Hours));
    }

    private Tier2QueuedJob[] Ready()
    {
        var jobs = new List<Tier2QueuedJob>();
        while (_jobs.Ready() is { Count: > 0 } ready)
        {
            jobs.AddRange(ready.Select(each => _jobs.Claim(each.Id)!));
        }

        return [.. jobs];
    }

    [Fact]
    public void A_camera_whose_interval_is_zero_keeps_its_scenes_and_walks_nothing()
    {
        NoIntervalScenes();
        Scene scene = OldScene(Hour.AddMinutes(5), 1);

        ReindexRun run = _reindex.Start(Camera, _module, Hour, Hour.AddHours(1), Admin);

        Assert.Equal((0, ReindexJobs.Done), (run.Total, run.State));
        Assert.NotNull(_scenes.Find(scene.Id));
    }

    private static GrantRequester Admin => new("u1", "Ann", "192.0.2.5");

    private void NoIntervalScenes() =>
        Assert.True(_settings.SaveGlobal(new SettingsLayer { TimeZone = "Etc/UTC", SmartSearch = true, SmartSearchMinConfidence = 0.5, SmartSearchSceneInterval = TimeSpan.Zero }).IsSaved);

    private void FootageFrom(DateTimeOffset start) => _media.Extent = _ => new MediaWire.ExtentReply
    {
        Streams = { new MediaWire.StreamExtent { Role = MediaWire.StreamRole.Main, Range = new MediaWire.TimeRange { StartUnixMs = start.ToUnixTimeMilliseconds(), EndUnixMs = LogsHarness.Start.ToUnixTimeMilliseconds() } } },
    };

    private IReadOnlyList<StoredEnrichment> Attributes(string objectId) =>
        [.. _enrichments.ForObject(objectId, _module).Where(row => row.Source == Tier2Tracks.Source)];

    /// <summary>The camera's scenes, oldest first.</summary>
    private List<Scene> Scenes()
    {
        var ids = new List<string>();
        using (Microsoft.Data.Sqlite.SqliteConnection connection = _logs.Database.Connect())
        using (Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "SELECT id FROM smart_search_scenes ORDER BY from_ms, id;";
            using Microsoft.Data.Sqlite.SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                ids.Add(reader.GetString(0));
            }
        }

        return [.. ids.Select(id => _scenes.Find(id)!)];
    }

    /// <summary>A person track of ours with an attribute row and a vector of <paramref name="version"/>, both at 3 s in; its id.</summary>
    private string Person(DateTimeOffset start, string version)
    {
        string id = GlobalIds.New(start, Random);
        _logs.Database.Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO objects (id, camera_id, source, label, start_ms, end_ms, best_frame_at_ms, updated_ms)
                VALUES ($id, $camera, $source, $label, $start, $end, $best, $start);
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$camera", Camera);
            command.Parameters.AddWithValue("$source", AnalysisSources.ServerAnalytics);
            command.Parameters.AddWithValue("$label", DetectorLabels.Person);
            command.Parameters.AddWithValue("$start", start.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$end", start.AddSeconds(20).ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$best", start.AddSeconds(4).ToUnixTimeMilliseconds());
            return command.ExecuteNonQuery();
        });
        DateTimeOffset at = start.AddSeconds(3);
        Assert.True(_enrichments.Add(new StoredEnrichment(_enrichments.NewId(), id, _module, AppearanceIngest.AttributeKind, Tier2Tracks.Source, Model, version,
            """{"attribute":"upper_color","value":"blue"}""", 0.8, "upper_color:blue", null, at, _logs.Time.GetUtcNow())));
        Assert.True(_embeddings.Add(new Embedding(_embeddings.NewId(), "object", id, _module, SceneStore.VectorKind, Model, version, Unit(5), at)));
        _logs.Time.Advance(TimeSpan.FromSeconds(1));
        return id;
    }

    /// <summary>The direction a track wrote itself at its end: newer than every read, by no model of the module.</summary>
    private void Direction(string objectId)
    {
        _logs.Time.Advance(TimeSpan.FromMinutes(5));
        Assert.True(_enrichments.Add(new StoredEnrichment(_enrichments.NewId(), objectId, _module, AppearanceIngest.AttributeKind, Tier2Tracks.TrackSource,
            AppearanceIngest.DirectionModel, AppearanceIngest.DirectionModelVersion, """{"attribute":"direction","value":"left"}""", 1, "direction:left", null,
            Hour.AddMinutes(10).AddSeconds(20), _logs.Time.GetUtcNow())));
    }

    /// <summary>The camera's live scene, a minute ago: the walk and its replacing stop before it.</summary>
    private Scene LiveScene() => OldScene(LogsHarness.Start.AddMinutes(-1), 7);

    /// <summary>A scene made at its moment (before any run), a minute long.</summary>
    private Scene OldScene(DateTimeOffset at, int axis, string trigger = SceneTriggers.Interval, string version = "1")
    {
        var scene = new Scene(_scenes.NewId(), Camera, at, at.AddMinutes(1), trigger, null, string.Empty, 100, Model, version, at);
        Assert.True(_scenes.Add(scene, Unit(axis)));
        return scene;
    }

    private static VectorQuery Ask(float[] vector, string version) =>
        new(vector, Model, version, null, Hour.AddHours(-1), LogsHarness.Start, 10);

    private static float[] Unit(int axis)
    {
        float[] vector = new float[8];
        vector[axis % vector.Length] = 1;
        return vector;
    }

    /// <summary>A scene moment's vector: its own direction, so no two walked scenes are the same picture.</summary>
    private static float[] SceneVector(DateTimeOffset at)
    {
        return Unit((int)((at - Hour).TotalMinutes / 5));
    }

    private async Task DrainAsync()
    {
        for (int i = 0; i < 40 && _jobs.Any(); i++)
        {
            await _dispatcher.PassAsync(CancellationToken.None);
            await _dispatcher.IdleAsync();
        }

        Assert.False(_jobs.Any());
    }

    private sealed class Runner : ITier2Runner
    {
        public List<Tier2Job> Ran { get; } = [];

        /// <summary>Whether an object's answer finds nothing.</summary>
        public bool Empty { get; set; }

        /// <summary>Whether a scene moment's answer holds no scene.</summary>
        public bool SceneEmpty { get; set; }

        /// <summary>Whether every scene is the same still picture.</summary>
        public bool SameVector { get; set; }

        /// <summary>A scene moment refused (busy) the first time it is asked for.</summary>
        public DateTimeOffset? RefuseOnce { get; set; }

        public Task<Tier2Reply> RunTier2Async(Tier2Job job, CancellationToken cancellation)
        {
            lock (Ran)
            {
                Ran.Add(job);
            }

            var reply = new Tier2Reply { JobId = job.JobId, State = "done", WallSeconds = 1 };
            DateTimeOffset at = DateTimeOffset.FromUnixTimeMilliseconds(job.MomentsUnixMs.FirstOrDefault());
            if (RefuseOnce == at)
            {
                RefuseOnce = null;
                return Task.FromResult(new Tier2Reply { JobId = job.JobId, State = "refused", Reason = "busy" });
            }

            if (job.ObjectId.Length == 0 && !SceneEmpty)
            {
                reply.Enrichments.Add(new WireEnrichment
                {
                    Kind = AppearanceIngest.SceneKind,
                    Model = Model,
                    ModelVersion = "2",
                    ValueJson = "{}",
                    AtUnixMs = at.ToUnixTimeMilliseconds(),
                    Vector = { SameVector ? Unit(4) : SceneVector(at) },
                    VectorModel = Model,
                    VectorModelVersion = "2",
                });
            }
            else if (job.ObjectId.Length > 0 && !Empty)
            {
                reply.Enrichments.Add(new WireEnrichment
                {
                    Kind = AppearanceIngest.Tier2Kind,
                    Model = Model,
                    ModelVersion = "2",
                    ValueJson = JsonSerializer.Serialize(new { attributes = new Dictionary<string, Dictionary<string, double>> { ["upper_color"] = new() { ["red"] = 0.9 } } }),
                    Confidence = 0.9,
                    AtUnixMs = at.ToUnixTimeMilliseconds(),
                    Vector = { Unit(6) },
                    VectorModel = Model,
                    VectorModelVersion = "2",
                });
            }

            return Task.FromResult(reply);
        }
    }

    private sealed class NoAudit : IAuditLog
    {
        public void Write(AuditEntry entry)
        {
        }
    }
}
