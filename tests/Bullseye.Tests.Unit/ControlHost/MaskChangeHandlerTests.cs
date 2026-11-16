using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Contracts.Ai;
using Zone = Bullseye.Control.Domain.Analysis.Zone;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.SmartSearch;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.SmartSearch;
using Bullseye.Control.Host.Stills;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Security;
using Bullseye.Tests.Unit.Control;
using WireEnrichment = Bullseye.Contracts.Ai.Enrichment;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// 1g Task 11: a privacy mask drawn (or changed) after the module ran. The camera's scenes made with other masks go with their vectors,
/// its objects whose best frame lies at least half under the new masks lose their vectors and attributes (their appearance event says
/// nothing any more), the vector index drops them, and a re-index is queued over what the module held; nothing comes back by itself.
/// On a real log database, zone store, privacy masks, vector index and re-index runs.
/// </summary>
public sealed class MaskChangeHandlerTests : IDisposable
{
    private const string Camera = "gate";
    private const string Module = "smart_search";
    private const string Model = "siglip2-b16-224";

    private static readonly DateTimeOffset B = LogsHarness.Start.AddHours(-2);
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    /// <summary>The left half of the picture.</summary>
    private static readonly IReadOnlyList<ZonePoint> LeftHalf = [new(0, 0), new(0.5, 0), new(0.5, 1), new(0, 1)];

    private readonly LogsHarness _harness = new();
    private readonly Meter _meter = new("Bullseye.Control.MaskChangeHandlerTests." + Guid.NewGuid().ToString("N"));
    private readonly ControlDatabase _control;
    private readonly SettingsStore _settings;
    private readonly ZoneStore _zones;
    private readonly PrivacyMasks _masks;
    private readonly EnrichmentStore _enrichments;
    private readonly EmbeddingStore _embeddings;
    private readonly SceneStore _scenes;
    private readonly VectorSearch _index;
    private readonly AppearanceIngest _appearance;
    private readonly Tier2JobStore _jobs;
    private readonly Audits _audit = new();
    private readonly ReindexJobs _reindex;
    private readonly MaskChangeHandler _handler;
    private readonly Dictionary<string, DateTimeOffset> _starts = new(StringComparer.Ordinal);
    private bool _on = true;

    public MaskChangeHandlerTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_harness.Directory.Path, ControlDatabase.FileName));
        _settings = new SettingsStore(_control, _harness.Time, _meter);
        new CameraStore(_control, new SecretBox([.. Enumerable.Range(1, 32).Select(i => (byte)i)], SecretPurposes.CameraCredential), _harness.Time).Add(
            new CameraRecord(Camera, "Gate", "Acme", "Dome", "192.0.2.10", null, null, null, _harness.Time.GetUtcNow()),
            new CameraSecret(string.Empty, string.Empty, new Uri("rtsp://192.0.2.10/main"), null));
        Assert.True(_settings.SaveGlobal(new SettingsLayer { SmartSearch = true, SmartSearchMinConfidence = 0.5 }).IsSaved);
        _zones = new ZoneStore(_control, _harness.Time, _harness.Loggers.CreateLogger("test"));
        _masks = new PrivacyMasks(_zones);
        var objects = new ObjectStore(_harness.Database, _harness.Time);
        _enrichments = new EnrichmentStore(_harness.Database, _harness.Time);
        _embeddings = new EmbeddingStore(_harness.Database, _harness.Time);
        _scenes = new SceneStore(_harness.Database, _harness.Time, Module);
        _index = new VectorSearch(_harness.Database, Module, () => true);
        ModuleRegistry registry = ModuleRegistry.Builtin();
        _appearance = new AppearanceIngest(registry.Find(Module)!, _enrichments, objects, _harness.Events, _harness.Open, _settings, _harness.Time, _harness.Loggers)
        {
            Index = _index,
            Scenes = _scenes,
            Embeddings = _embeddings,
            MaskRevision = camera => _masks.Set(camera).Revision,
        };
        _jobs = new Tier2JobStore(_harness.Database, _harness.Time);
        string keys = Path.Combine(_harness.Directory.Path, "keys");
        Directory.CreateDirectory(keys);
        _reindex = new ReindexJobs(_control, _harness.Database, _jobs, new ReadGrants(keys, _harness.Time, _audit, _meter), registry.All, _harness.Time)
        {
            ModuleOn = (_, _) => _on,
        };
        _handler = new MaskChangeHandler(_appearance, _harness.Database, _masks.Set, _harness.Time, _harness.Loggers)
        {
            Scenes = _scenes,
            Index = _index,
            Reindex = _reindex,
            ModuleOn = _ => _on,
        };
        _masks.Changed += _handler.Changed;
    }

    public void Dispose()
    {
        _handler.Dispose();
        _appearance.Dispose();
        _control.Dispose();
        _meter.Dispose();
        _harness.Dispose();
    }

    [Fact]
    public void Drawing_a_mask_removes_the_cameras_scenes_made_without_it()
    {
        Scene before = AddScene(B.AddMinutes(5), Unit(0), revision: string.Empty);
        Scene other = AddScene(B.AddMinutes(6), Unit(1), revision: string.Empty, camera: "yard");

        DrawMask(LeftHalf);
        Scene after = AddScene(B.AddMinutes(30), Unit(2), revision: _masks.Revision(Camera));
        _handler.ProcessPending();

        Assert.Null(_scenes.Find(before.Id));
        Assert.Empty(_embeddings.ForOwner("scene", before.Id));
        Assert.NotNull(_scenes.Find(after.Id));
        Assert.Single(_embeddings.ForOwner("scene", after.Id));
        Assert.NotNull(_scenes.Find(other.Id));
    }

    [Fact]
    public void Drawing_a_mask_removes_objects_under_it_and_keeps_the_others()
    {
        // Under the left half at its best frame, though not at every moment; and one that never touches it.
        string under = Person(B.AddMinutes(10), bestAfterMs: 0, (0, 0.1f, 0.3f, 0.3f, 0.7f), (4000, 0.6f, 0.3f, 0.8f, 0.7f));
        string clear = Person(B.AddMinutes(20), bestAfterMs: 4000, (0, 0.55f, 0.3f, 0.7f, 0.7f), (4000, 0.6f, 0.3f, 0.8f, 0.7f));
        Answer(under, Unit(0), "red");
        Answer(clear, Unit(1), "blue");
        Assert.Equal(["red"], Attributes(AppearanceEvent(under)).Values);

        DrawMask(LeftHalf);
        _handler.ProcessPending();

        Assert.Empty(_embeddings.ForOwner("object", under));
        Assert.Empty(_enrichments.ForObject(under, Module));
        Assert.Single(_embeddings.ForOwner("object", clear));
        Assert.NotEmpty(_enrichments.ForObject(clear, Module));

        // Its appearance event no longer names what was under the mask, so neither form of a filter finds it.
        BoxEvent emptied = AppearanceEvent(under);
        Assert.Empty(Attributes(emptied));
        Assert.Equal("[]", emptied.Data[AppearanceIngest.EnrichmentsData]);
        Assert.Equal(["blue"], Attributes(AppearanceEvent(clear)).Values);
    }

    [Fact]
    public void After_a_mask_no_sentence_finds_what_was_under_it()
    {
        string under = Person(B.AddMinutes(10), bestAfterMs: 0, (0, 0.1f, 0.3f, 0.3f, 0.7f));
        string clear = Person(B.AddMinutes(20), bestAfterMs: 0, (0, 0.6f, 0.3f, 0.8f, 0.7f));
        Answer(under, Unit(0), "red");
        Answer(clear, Unit(1), "blue");
        Scene scene = AddScene(B.AddMinutes(30), Unit(0), revision: string.Empty);

        // The index is built before the mask, so what it held must be dropped, not merely never read.
        IReadOnlyList<RankedOwner> found = _index.Query(Ask(0));
        Assert.Contains(found, hit => hit.OwnerId == under);
        Assert.Contains(found, hit => hit.OwnerId == scene.Id);
        Assert.True(_index.IsBuilt);

        DrawMask(LeftHalf);
        _handler.ProcessPending();

        Assert.True(_index.IsBuilt);
        Assert.DoesNotContain(_index.Query(Ask(0)), hit => hit.OwnerId == under || hit.OwnerId == scene.Id);
        Assert.Contains(_index.Query(Ask(1)), hit => hit.OwnerId == clear);
    }

    [Fact]
    public void Removing_a_mask_queues_reindex_and_restores_nothing_by_itself()
    {
        string under = Person(B.AddMinutes(10), bestAfterMs: 0, (0, 0.1f, 0.3f, 0.3f, 0.7f));
        string clear = Person(B.AddMinutes(20), bestAfterMs: 0, (0, 0.6f, 0.3f, 0.8f, 0.7f));
        Answer(under, Unit(0), "red");
        Answer(clear, Unit(1), "blue");
        DrawMask(LeftHalf);
        _handler.ProcessPending();
        Scene masked = AddScene(B.AddMinutes(40), Unit(2), revision: _masks.Revision(Camera));
        ReindexRun drawn = Assert.Single(_reindex.List());
        Assert.Equal((Camera, Module), (drawn.CameraId, drawn.Module));
        Assert.True(drawn.From <= B.AddMinutes(10));

        DrawMask();
        _handler.ProcessPending();

        // The scene made with the mask is gone too (its revision is not the camera's), and a run is queued over what was held; the
        // object under the old mask has nothing back until that run reads it again.
        Assert.Null(_scenes.Find(masked.Id));
        Assert.Equal(2, _reindex.List().Count);
        ReindexRun removed = _reindex.List()[0];
        // The first change's run gave way to this one, which reaches as far back and reads both tracks again.
        Assert.True(removed.From <= B.AddMinutes(10));
        Assert.Equal(2, removed.Total);
        Assert.Empty(_embeddings.ForOwner("object", under));
        Assert.Empty(_enrichments.ForObject(under, Module));
        Assert.All(_audit.Entries, entry => Assert.Equal(AuditActions.ReadGrantIssued, entry.Action));
    }

    [Fact]
    public void Scenes_a_mask_removed_on_a_camera_with_no_tracks_are_walked_again_by_its_reindex()
    {
        // 1g Task 12: the re-index is what rebuilds them, from the earliest scene removed, its interval moments read again.
        ModuleRegistry registry = ModuleRegistry.Builtin();
        var scheduler = new SceneScheduler(registry.All, _jobs, _settings, new SceneJobOrigins(), _harness.Time, _harness.Loggers);
        var reindex = new ReindexJobs(_control, _harness.Database, _jobs, new ReadGrants(Path.Combine(_harness.Directory.Path, "keys"), _harness.Time, _audit, _meter),
            registry.All, _harness.Time)
        {
            Walk = scheduler.Walk,
            ClearScenes = (_, camera, from, to) => _appearance.ClearScenes(camera, from, to),
        };
        using var handler = new MaskChangeHandler(_appearance, _harness.Database, _masks.Set, _harness.Time, _harness.Loggers)
        {
            Scenes = _scenes,
            Index = _index,
            Reindex = reindex,
        };
        Scene removed = AddScene(B.AddMinutes(12), Unit(0), revision: string.Empty);

        DrawMask(LeftHalf);
        MaskChange change = handler.Handle(Camera);

        Assert.Equal([removed.Id], change.Scenes);
        ReindexRun run = Assert.IsType<ReindexRun>(change.Reindex);
        var queued = new List<Tier2QueuedJob>();
        while (_jobs.Ready() is { Count: > 0 } ready)
        {
            queued.AddRange(ready.Select(each => _jobs.Claim(each.Id)!));
        }

        Assert.Equal(run.Total, queued.Count);
        Assert.All(queued, job => Assert.Equal((null, Tier2Classes.Reindex, run.Id), (job.ObjectId, job.Klass, job.ReindexId)));
        Assert.Equal(B.AddMinutes(12), queued.Min(job => job.Moments[0]));
        Assert.Equal(TimeSpan.FromMinutes(5), queued.Select(job => job.Moments[0]).Order().Skip(1).First() - B.AddMinutes(12));
    }

    [Fact]
    public void A_zone_edit_that_leaves_the_masks_as_they_were_removes_nothing_and_queues_nothing()
    {
        DrawMask(LeftHalf);
        _handler.ProcessPending();
        Scene scene = AddScene(B.AddMinutes(30), Unit(2), revision: _masks.Revision(Camera));
        string clear = Person(B.AddMinutes(20), bestAfterMs: 0, (0, 0.6f, 0.3f, 0.8f, 0.7f));
        Answer(clear, Unit(1), "blue");
        int runs = _reindex.List().Count;

        Assert.True(_zones.Replace(Camera, [Mask("m1", LeftHalf), new Zone("z1", "Drive", ZoneKind.Zone, [new(0.5, 0.5), new(1, 0.5), new(1, 1)], [], null, null, "blue")]));
        _handler.ProcessPending();

        Assert.NotNull(_scenes.Find(scene.Id));
        Assert.Single(_embeddings.ForOwner("object", clear));
        Assert.Equal(runs, _reindex.List().Count);
    }

    [Fact]
    public void With_the_module_off_a_mask_still_removes_what_was_under_it_but_queues_no_reindex()
    {
        string under = Person(B.AddMinutes(10), bestAfterMs: 0, (0, 0.1f, 0.3f, 0.3f, 0.7f));
        Answer(under, Unit(0), "red");
        Scene scene = AddScene(B.AddMinutes(30), Unit(0), revision: string.Empty);
        _on = false;

        DrawMask(LeftHalf);
        _handler.ProcessPending();

        Assert.Empty(_embeddings.ForOwner("object", under));
        Assert.Null(_scenes.Find(scene.Id));
        Assert.Empty(_reindex.List());
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public void A_scene_answer_made_with_masks_the_camera_no_longer_has_is_let_go()
    {
        DrawMask(LeftHalf);
        _handler.ProcessPending();
        string current = _masks.Revision(Camera);

        _appearance.Accept(SceneJob("01JC0000000000000000000001"), SceneReply(B.AddMinutes(50), Unit(0), revision: string.Empty));
        _appearance.Accept(SceneJob("01JC0000000000000000000002"), SceneReply(B.AddMinutes(51), Unit(1), revision: current));

        Scene kept = Assert.Single(Scenes());
        Assert.Equal(current, kept.MaskRevision);
        Assert.Equal(B.AddMinutes(51), kept.From);
    }

    [Fact]
    public void A_scene_never_extends_one_made_with_other_masks()
    {
        // Made before the mask and not yet removed: a still picture with the mask is a scene of its own.
        Scene before = AddScene(B.AddMinutes(5), Unit(0), revision: "older");
        DrawMask(LeftHalf);
        string current = _masks.Revision(Camera);
        using var extending = new AppearanceIngest(ModuleRegistry.Builtin().Find(Module)!, _enrichments, new ObjectStore(_harness.Database, _harness.Time),
            _harness.Events, _harness.Open, null, _harness.Time, _harness.Loggers)
        {
            Scenes = _scenes,
            Embeddings = _embeddings,
            SceneExtendOf = (_, _) => 0.5,
            MaskRevision = camera => _masks.Set(camera).Revision,
        };

        extending.Accept(SceneJob("01JC0000000000000000000003"), SceneReply(B.AddMinutes(6), Unit(0), revision: current));

        Assert.Equal(before.To, _scenes.Find(before.Id)!.To);
        Assert.Equal(2, Scenes().Length);
    }

    [Fact]
    public void An_object_answer_made_with_masks_the_camera_no_longer_has_is_let_go()
    {
        string clear = Person(B.AddMinutes(20), bestAfterMs: 0, (0, 0.6f, 0.3f, 0.8f, 0.7f));
        DrawMask(LeftHalf);
        _handler.ProcessPending();

        Answer(clear, Unit(1), "blue", revision: string.Empty);
        Assert.Empty(_embeddings.ForOwner("object", clear));

        Answer(clear, Unit(1), "blue", revision: _masks.Revision(Camera));
        Assert.Single(_embeddings.ForOwner("object", clear));
    }

    [Fact]
    public void An_answer_written_while_the_masks_changed_undoes_itself()
    {
        // The masks change between the ingest's check and its write: it reads the old revision first, the new one after.
        string under = Person(B.AddMinutes(10), bestAfterMs: 0, (0, 0.1f, 0.3f, 0.3f, 0.7f));
        int reads = 0;
        using var racing = new AppearanceIngest(ModuleRegistry.Builtin().Find(Module)!, _enrichments, new ObjectStore(_harness.Database, _harness.Time),
            _harness.Events, _harness.Open, null, _harness.Time, _harness.Loggers)
        {
            Index = _index,
            Scenes = _scenes,
            Embeddings = _embeddings,
            MaskRevision = _ => reads++ % 2 == 0 ? "old" : "new",
        };
        DateTimeOffset start = _starts[under];
        var job = new Tier2QueuedJob(GlobalIds.New(start, Random), under, Camera, Module, Tier2Classes.Detection, start, start.AddSeconds(5),
            [start.AddSeconds(1)], "running", 1, null, start, start);
        Tier2Reply reply = ObjectReply(job.Id, start, Unit(0), "red", "old");

        racing.Accept(job, reply);
        racing.Accept(SceneJob("01JC0000000000000000000004"), SceneReply(B.AddMinutes(50), Unit(1), revision: "old"));

        Assert.Empty(_embeddings.ForOwner("object", under));
        Assert.Empty(_enrichments.ForObject(under, Module));
        Assert.Empty(Scenes());
    }

    [Fact]
    public void Each_change_leaves_one_live_run_reaching_as_far_back_as_the_last()
    {
        string under = Person(B.AddMinutes(10), bestAfterMs: 0, (0, 0.1f, 0.3f, 0.3f, 0.7f));
        Answer(under, Unit(0), "red");
        AddScene(B.AddMinutes(30), Unit(2), revision: string.Empty);
        DrawMask(LeftHalf);
        _handler.ProcessPending();
        AddScene(B.AddMinutes(40), Unit(2), revision: _masks.Revision(Camera));

        DrawMask([new ZonePoint(0, 0), new ZonePoint(0.4, 0), new ZonePoint(0.4, 1), new ZonePoint(0, 1)]);
        _handler.ProcessPending();

        ReindexRun[] runs = [.. _reindex.List()];
        Assert.Equal(2, runs.Length);
        ReindexRun live = Assert.Single(runs, run => run.State is ReindexJobs.Queued or ReindexJobs.Running);
        Assert.Equal(ReindexJobs.Cancelled, Assert.Single(runs, run => run.Id != live.Id).State);
        Assert.True(live.From <= B.AddMinutes(10));
    }

    [Fact]
    public void A_person_partly_under_a_new_mask_loses_its_rows_and_is_read_again()
    {
        // A fifth of its box (0.40 to 0.60) lies under the new mask (to 0.44): below the skip share, but made partly of what is now hidden.
        string partly = Person(B.AddMinutes(10), bestAfterMs: 0, (0, 0.4f, 0.3f, 0.6f, 0.7f));
        string clear = Person(B.AddMinutes(20), bestAfterMs: 0, (0, 0.7f, 0.3f, 0.9f, 0.7f));
        Answer(partly, Unit(0), "red");
        Answer(clear, Unit(1), "blue");
        DrawMask([new ZonePoint(0, 0), new ZonePoint(0.44, 0), new ZonePoint(0.44, 1), new ZonePoint(0, 1)]);
        _handler.ProcessPending();

        Assert.Empty(_embeddings.ForOwner("object", partly));
        Assert.Empty(_enrichments.ForObject(partly, Module));
        Assert.Empty(Attributes(AppearanceEvent(partly)));
        Assert.DoesNotContain(_index.Query(Ask(0)), hit => hit.OwnerId == partly);
        Assert.Single(_embeddings.ForOwner("object", clear));
        ReindexRun run = Assert.Single(_reindex.List());
        Assert.Contains(partly, JobObjects(run.Id));
    }

    [Fact]
    public void Removing_a_mask_reads_again_what_it_hid_though_nothing_was_deleted()
    {
        // Skipped under the mask: it holds no rows, and the camera no scenes, so the removal deletes nothing.
        DrawMask(LeftHalf);
        _handler.ProcessPending();
        string hidden = Person(B.AddMinutes(10), bestAfterMs: 0, (0, 0.1f, 0.3f, 0.3f, 0.7f));
        int before = _reindex.List().Count;

        DrawMask();
        _handler.ProcessPending();

        Assert.Equal(before + 1, _reindex.List().Count);
        ReindexRun run = _reindex.List()[0];
        Assert.True(run.From <= B.AddMinutes(10));
        Assert.Contains(hidden, JobObjects(run.Id));
    }

    [Fact]
    public void Shrinking_a_mask_reads_again_with_the_module_on_only()
    {
        DrawMask(LeftHalf);
        _handler.ProcessPending();
        Person(B.AddMinutes(10), bestAfterMs: 0, (0, 0.1f, 0.3f, 0.3f, 0.7f));
        _on = false;
        int before = _reindex.List().Count;

        DrawMask([new ZonePoint(0, 0), new ZonePoint(0.2, 0), new ZonePoint(0.2, 1), new ZonePoint(0, 1)]);
        _handler.ProcessPending();

        Assert.Equal(before, _reindex.List().Count);
    }

    /// <summary>The handler as the box makes it again after a restart: the same databases, nothing in memory.</summary>
    private MaskChangeHandler Restarted(Func<string, bool>? moduleOn = null, Func<string, PictureSizes?>? sizes = null) =>
        new(_appearance, _harness.Database, _masks.Set, _harness.Time, _harness.Loggers)
        {
            Scenes = _scenes,
            Index = _index,
            Reindex = _reindex,
            ModuleOn = moduleOn ?? (_ => _on),
            Cameras = () => [Camera],
            Sizes = sizes,
        };

    [Fact]
    public void A_camera_with_masks_whose_stream_sizes_are_not_known_yet_waits_for_them()
    {
        // A 4:3 sub on a 16:9 main: the box at 0.90 to 1.00 is embedded as 0.80 to 1.00, which the mask at 0.82 to 0.88 touches.
        string edge = Person(B.AddMinutes(10), bestAfterMs: 0, (0, 0.9f, 0.3f, 1f, 0.7f));
        Answer(edge, Unit(0), "red");
        PictureSizes? known = null;
        _masks.Changed -= _handler.Changed;
        _handler.Dispose();
        using MaskChangeHandler waiting = Restarted(sizes: _ => known);
        _masks.Changed += waiting.Changed;

        DrawMask([new ZonePoint(0.82, 0), new ZonePoint(0.88, 0), new ZonePoint(0.88, 1), new ZonePoint(0.82, 1)]);
        waiting.ProcessPending();

        Assert.True(waiting.HasFailures);
        Assert.Single(_embeddings.ForOwner("object", edge));
        using (MaskChangeHandler other = Restarted())
        {
            Assert.Equal(1, other.CatchUp());
        }

        known = new PictureSizes(640, 480, 1920, 1080);
        waiting.ProcessPending();

        Assert.False(waiting.HasFailures);
        Assert.Empty(_embeddings.ForOwner("object", edge));
        Assert.Single(_reindex.List());
    }

    [Fact]
    public void An_answer_made_with_other_masks_during_a_handling_is_never_dropped()
    {
        DrawMask(LeftHalf);
        _handler.ProcessPending();
        string before = Person(B.AddMinutes(10), bestAfterMs: 0, (0, 0.3f, 0.3f, 0.45f, 0.7f));
        string during = Person(B.AddMinutes(20), bestAfterMs: 0, (0, 0.2f, 0.3f, 0.35f, 0.7f));
        _masks.Changed -= _handler.Changed;
        _handler.Dispose();
        bool flipped = false;
        using MaskChangeHandler handling = Restarted(moduleOn: _ =>
        {
            if (!flipped)
            {
                // While the change is handled, the masks move and come back, and another answer is made with the moved ones.
                flipped = true;
                DrawMask(RightBand);
                Answer(during, Unit(1), "blue", revision: _masks.Revision(Camera));
                DrawMask(LeftHalf);
            }

            return true;
        });
        _masks.Changed += handling.Changed;

        // An answer under the moved masks before the handling: the camera is dirty with that revision.
        DrawMask(RightBand);
        Answer(before, Unit(0), "red", revision: _masks.Revision(Camera));
        DrawMask(LeftHalf);
        handling.ProcessPending();
        Assert.Empty(_embeddings.ForOwner("object", before));

        handling.ProcessPending();

        Assert.True(flipped);
        Assert.Empty(_embeddings.ForOwner("object", during));
    }

    [Fact]
    public void Answers_made_with_the_masks_being_handled_lead_to_no_second_handling()
    {
        string under = Person(B.AddMinutes(10), bestAfterMs: 0, (0, 0.1f, 0.3f, 0.3f, 0.7f));
        string clear = Person(B.AddMinutes(20), bestAfterMs: 0, (0, 0.6f, 0.3f, 0.8f, 0.7f));
        Answer(under, Unit(0), "red");
        _masks.Changed -= _handler.Changed;
        _handler.Dispose();
        int handlings = 0;
        MaskChangeHandler? handler = null;
        handler = Restarted(moduleOn: _ =>
        {
            // The run's answers (and others made with the new masks) come in while the change is still being handled.
            handlings++;
            Answer(clear, Unit(1), "blue");
            return true;
        });
        using MaskChangeHandler handling = handler;
        _masks.Changed += handling.Changed;

        DrawMask(LeftHalf);
        handling.ProcessPending();
        Answer(clear, Unit(2), "blue");
        handling.ProcessPending();

        Assert.Equal(1, handlings);
        ReindexRun run = Assert.Single(_reindex.List());
        Assert.NotEqual(ReindexJobs.Cancelled, run.State);
        using MaskChangeHandler other = Restarted();
        Assert.Equal(0, other.CatchUp());
    }

    private static readonly IReadOnlyList<ZonePoint> RightBand = [new(0.8, 0), new(1, 0), new(1, 1), new(0.8, 1)];

    [Fact]
    public void After_a_restart_a_zone_edit_that_leaves_the_masks_as_they_were_clears_nothing()
    {
        DrawMask(LeftHalf);
        _handler.ProcessPending();
        // Made with the mask, partly under it: the worker blacked out what the mask hides.
        string partly = Person(B.AddMinutes(10), bestAfterMs: 0, (0, 0.4f, 0.3f, 0.6f, 0.7f));
        Answer(partly, Unit(0), "red");
        using MaskChangeHandler restarted = Restarted();
        _masks.Changed += restarted.Changed;

        Assert.Equal(0, restarted.CatchUp());
        Assert.True(_zones.Replace(Camera, [Mask("m1", LeftHalf), new Zone("z1", "Drive", ZoneKind.Zone, [new(0.5, 0.5), new(1, 0.5), new(1, 1)], [], null, null, "blue")]));
        restarted.ProcessPending();

        Assert.Single(_embeddings.ForOwner("object", partly));
    }

    [Fact]
    public void A_change_made_while_the_box_was_down_is_handled_at_start()
    {
        DrawMask(LeftHalf);
        _handler.ProcessPending();
        string right = Person(B.AddMinutes(10), bestAfterMs: 0, (0, 0.85f, 0.3f, 0.95f, 0.7f));
        Answer(right, Unit(0), "red");
        _masks.Changed -= _handler.Changed;
        DrawMask(LeftHalf, RightBand);
        using MaskChangeHandler restarted = Restarted();

        Assert.Equal(1, restarted.CatchUp());
        restarted.ProcessPending();

        Assert.Empty(_embeddings.ForOwner("object", right));
        Assert.Equal(0, restarted.CatchUp());
    }

    [Fact]
    public void A_camera_whose_handling_failed_stays_pending_and_is_tried_again()
    {
        string under = Person(B.AddMinutes(10), bestAfterMs: 0, (0, 0.1f, 0.3f, 0.3f, 0.7f));
        Answer(under, Unit(0), "red");
        int asked = 0;
        using MaskChangeHandler failing = Restarted(_ => ++asked == 1 ? throw new ArgumentException("not now") : true);
        _masks.Changed -= _handler.Changed;
        _masks.Changed += failing.Changed;

        DrawMask(LeftHalf);
        failing.ProcessPending();
        Assert.True(failing.HasFailures);
        Assert.Empty(_reindex.List());
        using (MaskChangeHandler other = Restarted())
        {
            Assert.Equal(1, other.CatchUp());
        }

        failing.ProcessPending();

        Assert.False(failing.HasFailures);
        Assert.Single(_reindex.List());
        Assert.Empty(_embeddings.ForOwner("object", under));
    }

    [Fact]
    public void The_run_of_the_last_change_is_cancelled_after_a_restart_too()
    {
        string under = Person(B.AddMinutes(10), bestAfterMs: 0, (0, 0.1f, 0.3f, 0.3f, 0.7f));
        Answer(under, Unit(0), "red");
        DrawMask(LeftHalf);
        _handler.ProcessPending();
        ReindexRun first = Assert.Single(_reindex.List());
        _masks.Changed -= _handler.Changed;
        using MaskChangeHandler restarted = Restarted();
        _masks.Changed += restarted.Changed;

        DrawMask(LeftHalf, RightBand);
        restarted.ProcessPending();

        Assert.Equal(ReindexJobs.Cancelled, _reindex.Find(first.Id)!.State);
        Assert.Single(_reindex.List(), run => run.State is ReindexJobs.Queued or ReindexJobs.Running);
    }

    [Fact]
    public void Masks_changed_and_changed_back_while_waiting_still_take_what_was_made_in_between()
    {
        DrawMask(LeftHalf);
        _handler.ProcessPending();
        string current = _masks.Revision(Camera);

        // The masks move to the right band; before that is handled, an answer and a scene are made with them, showing the left half.
        DrawMask(RightBand);
        string between = _masks.Revision(Camera);
        string left = Person(B.AddMinutes(10), bestAfterMs: 0, (0, 0.3f, 0.3f, 0.45f, 0.7f));
        Answer(left, Unit(0), "red", revision: between);
        _appearance.Accept(SceneJob("01JC0000000000000000000005"), SceneReply(B.AddMinutes(50), Unit(1), revision: between));
        Assert.Single(_embeddings.ForOwner("object", left));
        Assert.Single(Scenes());

        // And back, so the change seen at last is no change at all.
        DrawMask(LeftHalf);
        Assert.Equal(current, _masks.Revision(Camera));
        _handler.ProcessPending();

        Assert.Empty(_embeddings.ForOwner("object", left));
        Assert.Empty(Scenes());
    }

    [Fact]
    public void A_cleared_objects_event_is_emptied_though_its_kind_was_switched_off_since()
    {
        string under = Person(B.AddMinutes(10), bestAfterMs: 0, (0, 0.1f, 0.3f, 0.3f, 0.7f));
        Answer(under, Unit(0), "red");
        Assert.Equal(["red"], Attributes(AppearanceEvent(under)).Values);
        Assert.True(_settings.SaveGlobal(new SettingsLayer
        {
            SmartSearch = true,
            SmartSearchMinConfidence = 0.5,
            EventRecording = new Dictionary<string, bool>(StringComparer.Ordinal) { [EventRecordPaths.Of(AnalysisSources.ServerAnalytics, "appearance")] = false },
        }).IsSaved);

        DrawMask(LeftHalf);
        _handler.ProcessPending();

        Assert.Empty(Attributes(AppearanceEvent(under)));
    }

    private string[] JobObjects(string runId)
    {
        var found = new List<string>();
        using Microsoft.Data.Sqlite.SqliteConnection connection = _harness.Database.Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT object_id FROM tier2_jobs WHERE reindex_id = $run AND object_id IS NOT NULL;";
        command.Parameters.AddWithValue("$run", runId);
        using Microsoft.Data.Sqlite.SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            found.Add(reader.GetString(0));
        }

        return [.. found];
    }

    private void DrawMask(params IReadOnlyList<ZonePoint>[] masks) =>
        Assert.True(_zones.Replace(Camera, [.. masks.Select((points, i) => Mask("m" + (i + 1), points))]));

    private static Zone Mask(string id, IReadOnlyList<ZonePoint> points) => new(id, "Window " + id, ZoneKind.PrivacyMask, points, [], null, null, "muted");

    private Scene AddScene(DateTimeOffset at, float[] vector, string revision, string camera = Camera)
    {
        var scene = new Scene(_scenes.NewId(), camera, at, at, SceneTriggers.Interval, null, revision, 10, Model, "1", _harness.Time.GetUtcNow());
        Assert.True(_scenes.Add(scene, vector));
        _index.Refresh("scene", [scene.Id]);
        return scene;
    }

    private Scene[] Scenes()
    {
        var found = new List<Scene>();
        using Microsoft.Data.Sqlite.SqliteConnection connection = _harness.Database.Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM smart_search_scenes ORDER BY from_ms;";
        using Microsoft.Data.Sqlite.SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            found.Add(_scenes.Find(reader.GetString(0))!);
        }

        return [.. found];
    }

    /// <summary>A person track of ours on the camera, its box path and its best frame <paramref name="bestAfterMs"/> after its start.</summary>
    private string Person(DateTimeOffset start, int bestAfterMs, params (int Ms, float X1, float Y1, float X2, float Y2)[] boxes)
    {
        string id = GlobalIds.New(start, Random);
        _harness.Database.Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO objects (id, camera_id, source, label, start_ms, end_ms, best_frame_at_ms, box_path, updated_ms)
                VALUES ($id, $camera, $source, $label, $start, $end, $best, $box, $start);
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$camera", Camera);
            command.Parameters.AddWithValue("$source", AnalysisSources.ServerAnalytics);
            command.Parameters.AddWithValue("$label", DetectorLabels.Person);
            command.Parameters.AddWithValue("$start", start.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$end", start.AddSeconds(20).ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$best", start.AddMilliseconds(bestAfterMs).ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$box", SmartSearchDirectionTests.Boxes(boxes));
            return command.ExecuteNonQuery();
        });
        _starts[id] = start;
        return id;
    }

    /// <summary>A done job's answer about the object: one crop with its vector and a top colour, made with the masks named.</summary>
    private void Answer(string objectId, float[] vector, string colour, string? revision = null)
    {
        DateTimeOffset start = _starts[objectId];
        var job = new Tier2QueuedJob(GlobalIds.New(_harness.Time.GetUtcNow(), Random), objectId, Camera, Module, Tier2Classes.Detection, start, start.AddSeconds(5),
            [start.AddSeconds(1)], "running", 1, null, start, start);
        _appearance.Accept(job, ObjectReply(job.Id, start, vector, colour, revision ?? _masks.Revision(Camera)));
    }

    private static Tier2Reply ObjectReply(string jobId, DateTimeOffset start, float[] vector, string colour, string revision)
    {
        var reply = new Tier2Reply { JobId = jobId, State = "done", WallSeconds = 1, MaskRevision = revision };
        reply.Enrichments.Add(new WireEnrichment
        {
            Kind = "appearance",
            Model = Model,
            ModelVersion = "1",
            ValueJson = JsonSerializer.Serialize(new { attributes = new Dictionary<string, Dictionary<string, double>> { ["upper_color"] = new() { [colour] = 0.9 } } }),
            Confidence = 0.9,
            AtUnixMs = start.AddSeconds(1).ToUnixTimeMilliseconds(),
            Vector = { vector },
            VectorModel = Model,
            VectorModelVersion = "1",
        });
        return reply;
    }

    private static Tier2QueuedJob SceneJob(string id) =>
        new(id, null, Camera, Module, Tier2Classes.Detection, B, B.AddSeconds(1), [B], "running", 1, null, B, B);

    private static Tier2Reply SceneReply(DateTimeOffset at, float[] vector, string revision)
    {
        var reply = new Tier2Reply { JobId = "scene", State = "done", WallSeconds = 1, MaskRevision = revision };
        reply.Enrichments.Add(new WireEnrichment
        {
            Kind = "scene",
            ValueJson = "{}",
            Confidence = 1,
            AtUnixMs = at.ToUnixTimeMilliseconds(),
            Vector = { vector },
            VectorModel = Model,
            VectorModelVersion = "1",
        });
        return reply;
    }

    private BoxEvent AppearanceEvent(string objectId) => _harness.Events.Find(AppearanceIngest.EventIdOf(Module, objectId))!;

    private static Dictionary<string, string> Attributes(BoxEvent e) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(e.Data[AppearanceIngest.AttributesData])!;

    private static VectorQuery Ask(int axis) => new(Unit(axis), Model, "1", null, B.AddHours(-1), B.AddHours(2), 10);

    private static float[] Unit(int axis)
    {
        float[] vector = new float[8];
        vector[axis] = 1;
        return vector;
    }

    private sealed class Audits : IAuditLog
    {
        public ConcurrentQueue<AuditEntry> Entries { get; } = new();

        public void Write(AuditEntry entry) => Entries.Enqueue(entry);
    }
}
