using System.Diagnostics.Metrics;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.SmartSearch;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.SmartSearch;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Tests.Unit.Contracts;
using WireEnrichment = Bullseye.Contracts.Ai.Enrichment;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// 1g Task 7: the scene scheduler queues a whole-frame job for a review item's start, a newly confirmed track, a motion episode that
/// made no scene, a changed picture at an interval tick and the interval floor, each limited by the event gap; and the module's ingest
/// makes the scene row from the answer, or extends the camera's last scene when the picture is still (D8). On a fake clock, a real log
/// database and real settings.
/// </summary>
public sealed class SceneSchedulerTests : IDisposable
{
    private const string Camera = "gate";
    private const string Module = "smart_search";
    private const string Model = "siglip2-b16-224";

    private readonly LogsHarness _harness = new();
    private readonly Meter _meter = new("Bullseye.Control.SceneSchedulerTests." + Guid.NewGuid().ToString("N"));
    private readonly ControlDatabase _control;
    private readonly SettingsStore _settings;
    private readonly ObjectStore _objects;
    private readonly EmbeddingStore _embeddings;
    private readonly Tier2JobStore _jobs;
    private readonly SceneStore _scenes;
    private readonly SceneJobOrigins _origins = new();
    private readonly SceneScheduler _scheduler;
    private readonly AppearanceIngest _appearance;
    private readonly List<string> _refreshed = [];
    private readonly VectorSearch _index;
    private PictureSample? _picture;
    private int _pictures;
    private int _settingsReads;
    private int _cameraLists;
    private bool _live = true;

    public SceneSchedulerTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_harness.Directory.Path, ControlDatabase.FileName));
        _settings = new SettingsStore(_control, _harness.Time, _meter);
        Settings(new SettingsLayer { SmartSearch = true, SmartSearchSceneInterval = TimeSpan.FromSeconds(300), SmartSearchSceneEventGap = TimeSpan.FromSeconds(30), SmartSearchSceneChange = 8 });
        _objects = new ObjectStore(_harness.Database, _harness.Time);
        _embeddings = new EmbeddingStore(_harness.Database, _harness.Time);
        _jobs = new Tier2JobStore(_harness.Database, _harness.Time);
        _scenes = new SceneStore(_harness.Database, _harness.Time, Module);
        ModuleRegistry registry = ModuleRegistry.Builtin();
        _picture = Pattern(0);
        _scheduler = new SceneScheduler(registry.All, _jobs, _settings, _origins, _harness.Time, _harness.Loggers)
        {
            TicksEvery = TimeSpan.Zero,
            CameraLive = _ => _live,
            Cameras = () =>
            {
                _cameraLists++;
                return [Camera];
            },
            SettingsOf = camera =>
            {
                _settingsReads++;
                return _settings.Resolve(camera).Settings;
            },
            Picture = (_, _) =>
            {
                _pictures++;
                return Task.FromResult<PictureSample?>(_picture);
            },
        };
        _index = new VectorSearch(_harness.Database, Module, () => true);
        Action<string> refresh = AppearanceIngest.RefreshScene(_index, _harness.Loggers.CreateLogger("test"));
        _appearance = new AppearanceIngest(registry.Find(Module)!, new EnrichmentStore(_harness.Database, _harness.Time), _objects, _harness.Open,
            _settings, _harness.Time, _harness.Loggers)
        {
            Scenes = _scenes,
            Embeddings = _embeddings,
            SceneOrigins = _origins,
            SceneExtendOf = (model, version) => model == Model && version == "1" ? 0.95 : null,
            MaskRevision = _ => "r7",
            SceneChanged = id =>
            {
                _refreshed.Add(id);
                refresh(id);
            },
        };
    }

    public void Dispose()
    {
        _scheduler.Dispose();
        _appearance.Dispose();
        _control.Dispose();
        _meter.Dispose();
        _harness.Dispose();
    }

    private void Settings(SettingsLayer layer) => Assert.True(_settings.SaveGlobal(layer).IsSaved);

    private DateTimeOffset Now => _harness.Time.GetUtcNow();

    private void Advance(double seconds) => _harness.Time.Advance(TimeSpan.FromSeconds(seconds));

    private Task PassAsync() => _scheduler.PassAsync(CancellationToken.None);

    /// <summary>Every scene job queued so far, taken out of the queue, with its trigger.</summary>
    private readonly List<(Tier2QueuedJob Job, SceneOrigin? Origin)> _taken = [];

    private (Tier2QueuedJob Job, SceneOrigin? Origin)[] Scenes()
    {
        while (_jobs.Ready() is { Count: > 0 } ready)
        {
            foreach (Tier2Candidate each in ready)
            {
                Tier2QueuedJob job = _jobs.Claim(each.Id)!;
                _taken.Add((job, _origins.Find(job.Id)));
            }
        }

        return [.. _taken];
    }

    private string[] Triggers() => [.. Scenes().Select(scene => scene.Origin?.Trigger ?? "?")];

    /// <summary>A 64 x 36 grey picture: a gradient, or a checkerboard when <paramref name="kind"/> is 1.</summary>
    private PictureSample Pattern(int kind, double gain = 1, double offset = 0)
    {
        const int w = 64, h = 36;
        byte[] grey = new byte[w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                double v = kind == 0 ? 40 + (x * 2) + y : ((x / 8) + (y / 8)) % 2 == 0 ? 50 : 200;
                grey[(y * w) + x] = (byte)Math.Clamp((v * gain) + offset, 0, 255);
            }
        }

        return new PictureSample(w, h, grey, Now);
    }

    private ObjectRow Track(string id, string? item = null) =>
        new(id, Camera, AnalysisSources.ServerAnalytics, DetectorLabels.Person, null, Now, null, null, 0.9, "t-" + id, "event-" + id, item ?? "item-" + id, Now);

    private static BoxEvent Motion(string id, DateTimeOffset start, DateTimeOffset end) =>
        new(id, AnalysisSources.ServerMotion, CameraEventKinds.Motion, Camera, EventSeverity.Info, start, end, "Detector: motion", new Dictionary<string, string>());

    private static Tier2Reply SceneReply(Tier2QueuedJob job, float[] vector, string version = "1", double wall = 1.25)
    {
        var reply = new Tier2Reply { JobId = job.Id, State = "done", WallSeconds = wall, MaskRevision = "r7" };
        reply.Enrichments.Add(new WireEnrichment
        {
            Kind = "scene",
            ValueJson = "{}",
            Confidence = 1,
            AtUnixMs = job.Moments[0].ToUnixTimeMilliseconds(),
            Vector = { vector },
            VectorModel = Model,
            VectorModelVersion = version,
        });
        return reply;
    }

    private static float[] Unit(params (int Axis, float Value)[] parts)
    {
        float[] vector = new float[8];
        foreach ((int axis, float value) in parts)
        {
            vector[axis] = value;
        }

        float norm = MathF.Sqrt(vector.Sum(x => x * x));
        return [.. vector.Select(x => x / norm)];
    }

    private IEnumerable<Scene> AllScenes()
    {
        using Microsoft.Data.Sqlite.SqliteConnection connection = _harness.Database.Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM smart_search_scenes ORDER BY from_ms;";
        var ids = new List<string>();
        using (Microsoft.Data.Sqlite.SqliteDataReader reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                ids.Add(reader.GetString(0));
            }
        }

        return ids.Select(id => _scenes.Find(id)!);
    }

    [Fact]
    public async Task An_idle_camera_gets_one_scene_every_interval()
    {
        DateTimeOffset start = Now;
        await PassAsync();
        Advance(299);
        await PassAsync();
        Assert.Empty(Scenes());

        Advance(1);
        await PassAsync();
        Advance(300);
        await PassAsync();

        (Tier2QueuedJob Job, SceneOrigin? Origin)[] made = Scenes();
        Assert.Equal([SceneTriggers.Interval, SceneTriggers.Interval], Triggers());
        Assert.Equal([start.AddSeconds(300), start.AddSeconds(600)], made.Select(scene => scene.Job.Moments.Single()));
        Assert.All(made, scene =>
        {
            Assert.Null(scene.Job.ObjectId);
            Assert.Equal(Module, scene.Job.Module);
            Assert.Equal(Tier2Classes.Detection, scene.Job.Klass);
        });
    }

    [Fact]
    public async Task A_review_item_start_makes_a_scene_and_resets_the_interval()
    {
        DateTimeOffset start = Now;
        await PassAsync();
        Advance(100);
        _scheduler.ItemStarted(new ReviewItemRow("item-1", Camera, Now, null, ObjectStore.Detection));
        await PassAsync();
        Assert.Equal([SceneTriggers.Event], Triggers());

        // The floor would have come at 300 s; the item's scene moved it to 400 s.
        Advance(250);
        await PassAsync();
        Assert.Single(Scenes());
        Advance(50);
        await PassAsync();

        Assert.Equal([SceneTriggers.Event, SceneTriggers.Interval], Triggers());
        Assert.Equal(start.AddSeconds(400), Scenes()[1].Job.Moments.Single());
    }

    [Fact]
    public async Task Two_confirmed_tracks_inside_the_event_gap_make_one_scene()
    {
        await PassAsync();
        ObjectRow first = Track("a");
        _scheduler.Stored(first, "confirmed");
        await PassAsync();
        Advance(10);
        _scheduler.Stored(Track("b"), "confirmed");
        await PassAsync();

        (Tier2QueuedJob Job, SceneOrigin? Origin) scene = Assert.Single(Scenes());
        Assert.Equal(new SceneOrigin(SceneTriggers.Event, first.EventId), scene.Origin);

        // Past the gap, the next track makes its own; an update or a weak track makes none.
        Advance(30);
        _scheduler.Stored(Track("c") with { Weak = true }, "confirmed");
        _scheduler.Stored(Track("d"), "updated");
        await PassAsync();
        Assert.Single(Scenes());
        _scheduler.Stored(Track("e"), "confirmed");
        await PassAsync();
        Assert.Equal(2, Scenes().Length);
    }

    [Fact]
    public async Task A_camera_with_no_live_stream_gets_no_timer_or_picture_scene_until_it_is_back()
    {
        _live = false;
        await PassAsync();
        Advance(900);
        await PassAsync();
        Assert.Empty(Scenes());
        Assert.Equal(0, _pictures);

        _live = true;
        await PassAsync();
        Advance(300);
        await PassAsync();

        Assert.Equal([SceneTriggers.Interval], Triggers());
    }

    [Fact]
    public async Task Interval_zero_makes_no_interval_scenes()
    {
        Settings(new SettingsLayer { SmartSearch = true, SmartSearchSceneInterval = TimeSpan.Zero, SmartSearchSceneChange = 8 });
        for (int i = 0; i < 5; i++)
        {
            _picture = Pattern(i % 2);
            await PassAsync();
            Advance(3600);
        }

        Assert.Empty(Scenes());
        Assert.Equal(0, _pictures);

        // The events still make theirs.
        _scheduler.Stored(Track("a"), "confirmed");
        await PassAsync();
        Assert.Equal([SceneTriggers.Event], Triggers());
    }

    [Fact]
    public async Task A_motion_episode_with_no_event_makes_one_scene_at_its_end()
    {
        await PassAsync();
        DateTimeOffset from = Now.AddSeconds(10), to = Now.AddSeconds(40);
        Advance(41);
        _scheduler.Changed(new EventChange(Motion("m1", from, to), EventPhase.Ended));
        _scheduler.Changed(new EventChange(Motion("m0", from, to), EventPhase.Started));
        await PassAsync();

        (Tier2QueuedJob Job, SceneOrigin? Origin) scene = Assert.Single(Scenes());
        Assert.Equal(new SceneOrigin(SceneTriggers.Motion, "m1"), scene.Origin);
        Assert.Equal(to, scene.Job.Moments.Single());

        // An episode in which a track made a scene makes none of its own.
        Advance(60);
        DateTimeOffset second = Now;
        _scheduler.Stored(Track("a"), "confirmed");
        await PassAsync();
        Advance(60);
        _scheduler.Changed(new EventChange(Motion("m2", second.AddSeconds(-5), Now), EventPhase.Ended));
        await PassAsync();
        Assert.Equal([SceneTriggers.Motion, SceneTriggers.Event], Triggers());
    }

    [Fact]
    public async Task A_changed_picture_at_an_interval_tick_makes_a_scene_and_an_unchanged_one_extends()
    {
        await PassAsync();
        Advance(300);
        await PassAsync();
        _picture = Pattern(1);
        Advance(300);
        await PassAsync();
        Advance(300);
        await PassAsync();
        Assert.Equal([SceneTriggers.Interval, SceneTriggers.Change, SceneTriggers.Interval], Triggers());

        // The answers: the first picture, the changed one, then the same changed one again, which extends it.
        (Tier2QueuedJob Job, SceneOrigin? Origin)[] jobs = Scenes();
        _appearance.Accept(jobs[0].Job, SceneReply(jobs[0].Job, Unit((0, 1))));
        _appearance.Accept(jobs[1].Job, SceneReply(jobs[1].Job, Unit((1, 1))));
        _appearance.Accept(jobs[2].Job, SceneReply(jobs[2].Job, Unit((1, 1), (2, 0.1f))));

        Scene[] stored = [.. AllScenes()];
        Assert.Equal([SceneTriggers.Interval, SceneTriggers.Change], stored.Select(scene => scene.Trigger));
        Assert.Equal(jobs[1].Job.Moments[0], stored[1].From);
        Assert.Equal(jobs[2].Job.Moments[0], stored[1].To);
    }

    [Fact]
    public async Task Light_change_below_scene_change_makes_no_change_scene()
    {
        await PassAsync();
        Advance(300);
        await PassAsync();

        // Half the light and a grey veil: the same picture once each copy is brought to one mean and spread.
        _picture = Pattern(0, gain: 0.5, offset: 30);
        Assert.True(SceneChange.Difference(Pattern(0), _picture) < 1);
        Advance(300);
        await PassAsync();

        Assert.Equal([SceneTriggers.Interval, SceneTriggers.Interval], Triggers());
    }

    [Fact]
    public async Task Motion_and_change_scenes_respect_the_event_gap()
    {
        Settings(new SettingsLayer { SmartSearch = true, SmartSearchSceneInterval = TimeSpan.FromSeconds(60), SmartSearchSceneEventGap = TimeSpan.FromSeconds(120), SmartSearchSceneChange = 8 });
        DateTimeOffset start = Now;
        await PassAsync();
        Advance(60);
        await PassAsync();

        // A motion episode 40 s after that scene: inside the gap, none.
        Advance(40);
        _scheduler.Changed(new EventChange(Motion("m1", Now.AddSeconds(-10), Now), EventPhase.Ended));
        await PassAsync();

        // The next tick, 60 s after the scene, sees a changed picture: inside the gap, so the floor's interval scene, not a change one.
        _picture = Pattern(1);
        Advance(20);
        await PassAsync();
        Assert.Equal([SceneTriggers.Interval, SceneTriggers.Interval], Triggers());

        // A motion episode 130 s after the last scene is past the gap.
        Advance(50);
        _picture = Pattern(0);
        Settings(new SettingsLayer { SmartSearch = true, SmartSearchSceneInterval = TimeSpan.FromSeconds(600), SmartSearchSceneEventGap = TimeSpan.FromSeconds(120), SmartSearchSceneChange = 8 });
        Advance(80);
        _scheduler.Changed(new EventChange(Motion("m2", Now.AddSeconds(-5), Now), EventPhase.Ended));
        await PassAsync();
        Assert.Equal([SceneTriggers.Interval, SceneTriggers.Interval, SceneTriggers.Motion], Triggers());
        Assert.Equal(start.AddSeconds(250), Scenes()[2].Job.Moments.Single());
    }

    [Fact]
    public async Task Scene_change_zero_turns_change_scenes_off()
    {
        Settings(new SettingsLayer { SmartSearch = true, SmartSearchSceneInterval = TimeSpan.FromSeconds(300), SmartSearchSceneChange = 0 });
        await PassAsync();
        Advance(300);
        await PassAsync();
        _picture = Pattern(1);
        Advance(300);
        await PassAsync();

        Assert.Equal([SceneTriggers.Interval, SceneTriggers.Interval], Triggers());
    }

    [Fact]
    public async Task A_still_scene_extends_the_previous_one_and_writes_no_vector()
    {
        await PassAsync();
        Advance(300);
        await PassAsync();
        Advance(300);
        await PassAsync();
        (Tier2QueuedJob Job, SceneOrigin? Origin)[] jobs = Scenes();
        _appearance.Accept(jobs[0].Job, SceneReply(jobs[0].Job, Unit((0, 1))));
        _appearance.Accept(jobs[1].Job, SceneReply(jobs[1].Job, Unit((0, 1), (1, 0.05f))));

        Scene scene = Assert.Single(AllScenes());
        Assert.Equal(jobs[0].Job.Moments[0], scene.From);
        Assert.Equal(jobs[1].Job.Moments[0], scene.To);
        Assert.Single(_embeddings.ForOwner("scene", scene.Id));
        Assert.Equal([scene.Id, scene.Id], _refreshed);
        Assert.Equal(1, _appearance.ScenesExtended);

        // A picture unlike it (cosine below the model's 0.95) is a scene of its own, with its vector.
        Advance(300);
        await PassAsync();
        Tier2QueuedJob third = Scenes()[2].Job;
        _appearance.Accept(third, SceneReply(third, Unit((0, 1), (1, 1))));
        Assert.Equal(2, AllScenes().Count());
        Assert.Equal(1, _appearance.ScenesExtended);
    }

    [Fact]
    public async Task A_scene_of_another_model_version_is_never_extended()
    {
        await PassAsync();
        Advance(300);
        await PassAsync();
        Advance(300);
        await PassAsync();
        Advance(300);
        await PassAsync();
        (Tier2QueuedJob Job, SceneOrigin? Origin)[] jobs = Scenes();
        _appearance.Accept(jobs[0].Job, SceneReply(jobs[0].Job, Unit((0, 1))));
        _appearance.Accept(jobs[1].Job, SceneReply(jobs[1].Job, Unit((0, 1)), version: "2"));

        Assert.Equal(["1", "2"], AllScenes().Select(scene => scene.ModelVersion));

        // A version the catalogue gives no sceneExtend never extends, even its own kind.
        _appearance.Accept(jobs[2].Job, SceneReply(jobs[2].Job, Unit((0, 1)), version: "2"));
        Assert.Equal(3, AllScenes().Count());
    }

    [Fact]
    public async Task Each_scene_records_its_cost_and_mask_revision()
    {
        await PassAsync();
        Advance(5);
        _scheduler.Stored(Track("a"), "confirmed");
        await PassAsync();
        Tier2QueuedJob job = Assert.Single(Scenes()).Job;
        _appearance.Accept(job, SceneReply(job, Unit((0, 1)), wall: 1.25));
        _appearance.Accept(job, SceneReply(job, Unit((0, 1)), wall: 1.25));

        Scene scene = Assert.Single(AllScenes());
        Assert.Equal(1250, scene.CostMs);
        Assert.Equal("r7", scene.MaskRevision);
        Assert.Equal(SceneTriggers.Event, scene.Trigger);
        Assert.Equal("event-a", scene.EventId);
        Assert.Equal(Camera, scene.CameraId);
        Assert.Equal(Model, scene.Model);
        Assert.Single(_embeddings.ForOwner("scene", scene.Id));
    }

    [Fact]
    public async Task No_scene_is_queued_for_a_camera_with_the_module_off()
    {
        Settings(new SettingsLayer { SmartSearch = false, SmartSearchSceneInterval = TimeSpan.FromSeconds(60) });
        await PassAsync();
        _scheduler.ItemStarted(new ReviewItemRow("item-1", Camera, Now, null, ObjectStore.Detection));
        _scheduler.Stored(Track("a"), "confirmed");
        _scheduler.Changed(new EventChange(Motion("m1", Now, Now), EventPhase.Ended));
        for (int i = 0; i < 5; i++)
        {
            Advance(600);
            await PassAsync();
        }

        Assert.Empty(Scenes());
        Assert.Equal(0, _pictures);

        // Nor while its models are missing.
        Settings(new SettingsLayer { SmartSearch = true, SmartSearchSceneInterval = TimeSpan.FromSeconds(60) });
        using var withoutModels = new SceneScheduler(ModuleRegistry.Builtin().All, _jobs, _settings, _origins, _harness.Time, _harness.Loggers)
        {
            TicksEvery = TimeSpan.Zero,
            Cameras = () => [Camera],
            ModelsPresent = _ => false,
            Picture = (_, _) => Task.FromResult<PictureSample?>(_picture),
        };
        for (int i = 0; i < 3; i++)
        {
            await withoutModels.PassAsync(CancellationToken.None);
            Advance(600);
        }

        Assert.Empty(Scenes());
    }

    [Fact]
    public void The_scheduler_names_no_module()
    {
        foreach (string path in new[] { "src/Bullseye.Control.Host/Tier2/SceneScheduler.cs", "src/Bullseye.Control.Host/Tier2/SceneJobOrigins.cs", "src/Bullseye.Control.Domain/Tier2/SceneChange.cs", "src/Bullseye.Control.Domain/Tier2/SceneTriggers.cs" })
        {
            string text = File.ReadAllText(SolutionFiles.File(path));
            Assert.DoesNotContain("smart_search", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("SmartSearch", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("siglip", text, StringComparison.OrdinalIgnoreCase);
        }

        // Its settings come from the manifest's scenes block, never the typed catalogue.
        string scheduler = File.ReadAllText(SolutionFiles.File("src/Bullseye.Control.Host/Tier2/SceneScheduler.cs"));
        Assert.Contains("Scenes", scheduler, StringComparison.Ordinal);
        Assert.DoesNotContain("SettingPaths.", scheduler, StringComparison.Ordinal);
    }

    [Fact]
    public void The_change_measure_takes_out_the_light_and_keeps_what_moved()
    {
        PictureSample a = Pattern(0);
        Assert.Equal(0, SceneChange.Difference(a, a));
        Assert.True(SceneChange.Difference(a, Pattern(0, gain: 0.3, offset: 100)) < 1);
        Assert.True(SceneChange.Difference(a, Pattern(1)) > 8);
        Assert.Null(SceneChange.Difference(a, new PictureSample(32, 18, new byte[32 * 18], Now)));

        // A flat picture (a black night) is taken as all mean grey, never divided by nothing.
        var black = new PictureSample(64, 36, new byte[64 * 36], Now);
        Assert.Equal(0, SceneChange.Difference(black, black));
        Assert.True(SceneChange.Difference(black, a) is { } d && double.IsFinite(d) && d > 8);
    }

    [Fact]
    public async Task The_object_store_tells_each_item_it_opens_once()
    {
        _objects.ItemStarted = _scheduler.ItemStarted;
        await PassAsync();
        var opened = new List<ReviewItemRow>();
        _objects.ItemStarted += opened.Add;
        ObjectRow first = Track("a", item: null) with { ReviewItemId = null, EventId = null };
        _objects.Place(first);
        Advance(1);
        _objects.Place(Track("b") with { ReviewItemId = null, EventId = null });

        ReviewItemRow item = Assert.Single(opened);
        Assert.Equal(first.Start, item.Start);
        await PassAsync();
        Assert.Equal([SceneTriggers.Event], Triggers());
    }

    [Fact]
    public void The_catalogue_gives_each_image_model_its_scene_extend()
    {
        Bullseye.Control.Host.Library.ModelCatalogue catalogue = Bullseye.Control.Host.Library.ModelCatalogue.Builtin();
        Bullseye.Control.Host.Library.CatalogueModel image = catalogue.Models.First(model => model.Task == "image_embed");
        string embedModel = image.Entry["embedModel"]!.GetValue<string>();

        Assert.Equal(0.95, catalogue.SceneExtendOf(embedModel, image.Version));
        Assert.Null(catalogue.SceneExtendOf(embedModel, "another"));
        Assert.Null(catalogue.SceneExtendOf("unknown", image.Version));
    }

    [Fact]
    public async Task A_change_between_ticks_makes_a_change_scene_long_before_the_interval()
    {
        DateTimeOffset start = Now;
        await PassAsync();
        _scheduler.Stored(Track("a"), "confirmed");
        await PassAsync();

        // The picture changes (a moment no detector named): inside the 30 s gap at 20 s nothing, at 40 s a change scene, long before 300 s.
        _picture = Pattern(1);
        Advance(20);
        await PassAsync();
        Advance(20);
        await PassAsync();

        Assert.Equal([SceneTriggers.Event, SceneTriggers.Change], Triggers());
        Assert.Equal(start.AddSeconds(40), Scenes()[1].Job.Moments.Single());
    }

    [Fact]
    public async Task A_change_inside_the_gap_makes_nothing()
    {
        Settings(new SettingsLayer { SmartSearch = true, SmartSearchSceneInterval = TimeSpan.FromSeconds(300), SmartSearchSceneEventGap = TimeSpan.FromSeconds(60), SmartSearchSceneChange = 8 });
        await PassAsync();
        _scheduler.Stored(Track("a"), "confirmed");
        await PassAsync();
        _picture = Pattern(1);
        for (int i = 0; i < 5; i++)
        {
            Advance(10);
            await PassAsync();
        }

        Assert.Equal([SceneTriggers.Event], Triggers());

        // Slow drift adds up: the check is against the last scene's picture, so once past the gap the change shows.
        Advance(10);
        await PassAsync();
        Assert.Equal([SceneTriggers.Event, SceneTriggers.Change], Triggers());
    }

    [Fact]
    public async Task A_flat_unchanged_picture_makes_no_scene_until_the_interval()
    {
        _picture = new PictureSample(64, 36, new byte[64 * 36], Now);
        DateTimeOffset start = Now;
        await PassAsync();
        _scheduler.Stored(Track("a"), "confirmed");
        await PassAsync();
        for (int i = 0; i < 29; i++)
        {
            Advance(10);
            await PassAsync();
        }

        Assert.Equal([SceneTriggers.Event], Triggers());
        Advance(10);
        await PassAsync();
        Assert.Equal([SceneTriggers.Event, SceneTriggers.Interval], Triggers());
        Assert.Equal(start.AddSeconds(300), Scenes()[1].Job.Moments.Single());
    }

    [Fact]
    public async Task Interval_zero_still_makes_change_scenes()
    {
        Settings(new SettingsLayer { SmartSearch = true, SmartSearchSceneInterval = TimeSpan.Zero, SmartSearchSceneChange = 8 });
        await PassAsync();
        _scheduler.Stored(Track("a"), "confirmed");
        await PassAsync();
        _picture = Pattern(1);
        Advance(40);
        await PassAsync();

        Assert.Equal([SceneTriggers.Event, SceneTriggers.Change], Triggers());
    }

    [Fact]
    public async Task A_shorter_interval_takes_effect_at_once()
    {
        DateTimeOffset start = Now;
        Settings(new SettingsLayer { SmartSearch = true, SmartSearchSceneInterval = TimeSpan.FromSeconds(3600) });
        await PassAsync();
        Advance(400);
        await PassAsync();
        Assert.Empty(Scenes());

        Settings(new SettingsLayer { SmartSearch = true, SmartSearchSceneInterval = TimeSpan.FromSeconds(300) });
        await PassAsync();
        Assert.Equal([SceneTriggers.Interval], Triggers());
        Assert.Equal(start.AddSeconds(400), Scenes()[0].Job.Moments.Single());
    }

    [Fact]
    public async Task A_module_on_for_no_camera_reads_no_camera_and_no_settings()
    {
        Settings(new SettingsLayer { SmartSearch = false });
        for (int i = 0; i < 5; i++)
        {
            _scheduler.Stored(Track("t" + i), "confirmed");
            _scheduler.ItemStarted(new ReviewItemRow("item-" + i, Camera, Now, null, ObjectStore.Detection));
            await PassAsync();
            Advance(600);
        }

        Assert.Equal(0, _cameraLists);
        Assert.Equal(0, _settingsReads);

        // On for the camera: one read of its settings per sweep, the triggers' included.
        Settings(new SettingsLayer { SmartSearch = true });
        await PassAsync();
        Assert.Equal(1, _settingsReads);
        _scheduler.Stored(Track("x"), "confirmed");
        await PassAsync();
        Assert.Equal(3, _settingsReads);
    }

    [Fact]
    public void A_throwing_item_listener_never_fails_the_write()
    {
        _objects.Logger = _harness.Loggers.CreateLogger("test");
        _objects.ItemStarted = _ => throw new InvalidOperationException("listener");
        ObjectRow placed = _objects.Place(Track("a") with { ReviewItemId = null, EventId = null });
        Assert.NotNull(_objects.Find(placed.Id));
        Assert.Contains("listener", _harness.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_event_scene_is_never_absorbed_by_extend()
    {
        await PassAsync();
        Advance(300);
        await PassAsync();
        Advance(40);
        _scheduler.Stored(Track("a"), "confirmed");
        await PassAsync();
        (Tier2QueuedJob Job, SceneOrigin? Origin)[] jobs = Scenes();
        Assert.Equal([SceneTriggers.Interval, SceneTriggers.Event], Triggers());
        _appearance.Accept(jobs[0].Job, SceneReply(jobs[0].Job, Unit((0, 1))));
        _appearance.Accept(jobs[1].Job, SceneReply(jobs[1].Job, Unit((0, 1))));

        Scene[] stored = [.. AllScenes()];
        Assert.Equal([SceneTriggers.Interval, SceneTriggers.Event], stored.Select(scene => scene.Trigger));
        Assert.Equal("event-a", stored[1].EventId);
    }

    [Fact]
    public async Task A_pass_that_throws_is_logged_and_the_loop_goes_on()
    {
        int calls = 0;
        using var failing = new SceneScheduler(ModuleRegistry.Builtin().All, _jobs, _settings, _origins, _harness.Time, _harness.Loggers)
        {
            TicksEvery = TimeSpan.Zero,
            Cameras = () =>
            {
                Interlocked.Increment(ref calls);
                throw new InvalidOperationException("broken");
            },
        };
        await failing.StartAsync(CancellationToken.None);
        await Until(() => Volatile.Read(ref calls) >= 1);
        for (int i = 0; i < 50 && Volatile.Read(ref calls) < 2; i++)
        {
            Advance(1);
            await Task.Delay(20);
        }

        Assert.True(Volatile.Read(ref calls) >= 2);
        Assert.Contains("InvalidOperationException", _harness.Logs.Text, StringComparison.Ordinal);
        await failing.StopAsync(CancellationToken.None);
    }

    private static async Task Until(Func<bool> done)
    {
        for (int i = 0; i < 200 && !done(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(done());
    }

    [Fact]
    public async Task A_scene_added_then_extended_is_found_in_a_built_index_across_its_new_span()
    {
        await PassAsync();
        Advance(300);
        await PassAsync();
        Tier2QueuedJob first = Scenes()[0].Job;
        DateTimeOffset from = first.Moments[0];

        // The index is built before the scene exists: what it learns of the scene comes through the ingest's refresh.
        float[] vector = Unit((0, 1));
        Assert.Empty(_index.Query(new VectorQuery(vector, Model, "1", [Camera], from.AddHours(-1), from.AddHours(1), 10)));
        Assert.True(_index.IsBuilt);
        _appearance.Accept(first, SceneReply(first, vector));
        string id = Assert.Single(AllScenes()).Id;

        // Extended to 600 s: a query of only the later part of the span finds it.
        Advance(300);
        await PassAsync();
        Tier2QueuedJob second = Scenes()[1].Job;
        _appearance.Accept(second, SceneReply(second, Unit((0, 1), (1, 0.05f))));
        Assert.Equal(from.AddSeconds(300), Assert.Single(AllScenes()).To);

        RankedOwner found = Assert.Single(_index.Query(new VectorQuery(vector, Model, "1", [Camera], from.AddSeconds(200), from.AddSeconds(250), 10)));
        Assert.Equal(("scene", id), (found.OwnerKind, found.OwnerId));
        Assert.Equal(1, _index.Builds);
    }

    [Fact]
    public void Scene_extend_compares_by_cosine()
    {
        Assert.True(SceneExtend.Extends([1, 0], [1, 0], 0.95));
        Assert.False(SceneExtend.Extends([1, 0], [1, 1], 0.95));
        Assert.False(SceneExtend.Extends([1, 0], [1, 0, 0], 0.95));
        Assert.Null(SceneExtend.Cosine([0, 0], [1, 0]));
    }
}
