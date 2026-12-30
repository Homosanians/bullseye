using System.Diagnostics.Metrics;
using System.Text.Json;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Paths;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Faces;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Security;
using Google.Protobuf;
using Microsoft.Extensions.Logging.Abstractions;
using StoredEnrichment = Bullseye.Control.Host.Store.Enrichment;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The face coverage measurement on a real log database: the analysis reads stored person tracks and their face rows; the dense re-read
/// queues <c>measure</c> jobs of the faces module, every half second of each sampled track; their answers are only counted. Nothing is
/// written to the tracks, their face rows, vectors or events, and nothing is deleted; a measure job's answer never reaches the faces
/// ingest, even with no run to take it. Synthetic tracks and faces only.
/// </summary>
public sealed class FaceCoverageRunTests : IDisposable
{
    private const string Gate = "gate";
    private static readonly DateTimeOffset B = LogsHarness.Start.AddMinutes(-30);

    private static readonly string[] Kept = ["objects", "enrichments", "embeddings", "events"];

    private readonly LogsHarness _harness = new();
    private readonly Meter _meter = new("Bullseye.Control.FaceCoverageRunTests." + Guid.NewGuid().ToString("N"));
    private readonly ControlDatabase _control;
    private readonly SettingsStore _settings;
    private readonly ObjectStore _objects;
    private readonly EnrichmentStore _enrichments;
    private readonly Tier2JobStore _jobs;
    private readonly FaceCoverageRuns _runs;

    public FaceCoverageRunTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_harness.Directory.Path, ControlDatabase.FileName));
        _settings = new SettingsStore(_control, _harness.Time, _meter);
        _objects = new ObjectStore(_harness.Database, _harness.Time);
        _enrichments = new EnrichmentStore(_harness.Database, _harness.Time);
        _jobs = new Tier2JobStore(_harness.Database, _harness.Time);
        _runs = Runs(Inline);
    }

    /// <summary>Plans a measurement at once, on the caller's thread.</summary>
    private static Task Inline(Action plan)
    {
        plan();
        return Task.CompletedTask;
    }

    private FaceCoverageRuns Runs(Func<Action, Task> background) =>
        new(ModuleRegistry.Builtin().Find("faces")!, _objects, _enrichments, _settings, _jobs, _harness.Time, _ => (1920, 1080), background);

    public void Dispose()
    {
        _control.Dispose();
        _meter.Dispose();
        _harness.Dispose();
    }

    /// <summary>A person track of <paramref name="seconds"/> on the gate camera, its event, and its face rows (size, quality, job).</summary>
    private string Person(int n, DateTimeOffset start, int seconds, Box nearest, params (int Size, double Quality, string Job)[] faces)
    {
        string eventId = EventIds.Prefix(start) + $"{n:x20}";
        string id = GlobalIds.Prefix(start) + $"{n:x20}";
        DateTimeOffset end = start.AddSeconds(seconds);
        _harness.Events.Insert(new BoxEvent(eventId, AnalysisSources.ServerAnalytics, "person", Gate, EventSeverity.Info, start, end, "Detector: person", new Dictionary<string, string>()));
        byte[] path = PathCodec.WriteBoxes([(0, new Box(0.45f, 0.3f, 0.55f, 0.5f)), (seconds * 1000, nearest)]);
        Assert.NotNull(_objects.UpsertDetector(new ObjectRow(id, Gate, AnalysisSources.ServerAnalytics, "person", null, start, end, "event", 0.8, $"site:s:{n}", eventId, null, end,
            BoxPath: path, Stream: "sub", Model: "m", ModelVersion: "1")));
        int i = 0;
        foreach ((int size, double quality, string job) in faces)
        {
            string value = JsonSerializer.Serialize(new Dictionary<string, object> { ["size_px"] = size, ["quality"] = quality, [FaceIngest.JobKey] = job });
            Assert.True(_enrichments.Add(new StoredEnrichment(id + $"f{i++}", id, "faces", "face", Tier2Tracks.Source, "m", "1", value, 0, null, null, start, start)));
        }

        return id;
    }

    /// <summary>Every row a measurement must leave as it was.</summary>
    private string Snapshot() => string.Join("\n", Kept.Select(table => table + ":" + string.Join(";", _harness.Rows(table).OrderBy(row => row.Key, StringComparer.Ordinal).Select(row => row.Key + "=" + row.Value))));

    private Tier2QueuedJob[] Claimed()
    {
        var jobs = new List<Tier2QueuedJob>();
        while (_jobs.Ready() is { Count: > 0 } ready)
        {
            jobs.AddRange(ready.Select(each => _jobs.Claim(each.Id)!));
        }

        return [.. jobs];
    }

    private static Tier2Reply Measured(Tier2QueuedJob job, int size, bool cut = false) => new()
    {
        JobId = job.Id,
        State = "done",
        WallSeconds = 1,
        Enrichments =
        {
            new Bullseye.Contracts.Ai.Enrichment
            {
                Kind = "face_measure",
                Model = "fake",
                ModelVersion = "1",
                ValueJson = JsonSerializer.Serialize(new { size_px = size, quality = 0.6, cut, native = true }),
                Confidence = 0.9,
                AtUnixMs = job.Moments[^1].ToUnixTimeMilliseconds(),
                ContextJpeg = ByteString.CopyFrom([0xFF, 0xD8, 1]),
            },
        },
    };

    [Fact]
    public void The_analysis_counts_the_stored_person_tracks_of_each_camera()
    {
        Person(1, B, 3, new Box(0.3f, 0.4f, 0.7f, 1f), (50, 0.2, "j1"));
        Person(2, B.AddMinutes(1), 3, new Box(0.3f, 0.2f, 0.7f, 0.8f), (40, 0.4, "j1"), (90, 0.6, "j2"));

        _runs.Start(FaceCoverageRuns.DefaultDays, sample: 0);
        FaceCoverageReport report = _runs.Latest()!;

        CoverageCamera gate = Assert.Single(report.Cameras);
        Assert.Equal(2, gate.Tracks);
        Assert.Equal(2, gate.WithFace);
        Assert.Equal(1, gate.CutNearest);
        Assert.Equal(1, gate.Face80);
        Assert.Equal(1, gate.LostNotRead);
        Assert.Equal(0, report.Sampled);
        Assert.False(_jobs.Any());
        Assert.Equal(report.Cameras, _runs.Latest()!.Cameras);
    }

    [Fact]
    public void The_dense_reread_queues_measure_jobs_every_half_second_of_each_sampled_track()
    {
        Person(1, B, 7, new Box(0.3f, 0.4f, 0.7f, 1f), (50, 0.2, "j1"));

        _runs.Start(FaceCoverageRuns.DefaultDays, sample: 50);
        FaceCoverageReport report = _runs.Latest()!;

        Tier2QueuedJob[] jobs = Claimed();
        Assert.Equal(1, report.Sampled);
        Assert.Equal(2, report.Jobs);
        Assert.Equal(2, jobs.Length);
        Assert.All(jobs, job =>
        {
            Assert.Equal(Tier2Classes.Measure, job.Klass);
            Assert.Equal("faces", job.Module);
            Assert.InRange(job.Moments.Count, 1, FaceReread.MomentsPerJob);
        });
        DateTimeOffset[] moments = [.. jobs.SelectMany(job => job.Moments).Order()];
        Assert.Equal(15, moments.Length);
        Assert.Equal(B, moments[0]);
        Assert.All(moments.Zip(moments.Skip(1)), pair => Assert.Equal(FaceReread.Step, pair.Second - pair.First));
    }

    [Fact]
    public void A_measurement_writes_nothing_to_the_tracks_and_deletes_nothing()
    {
        Person(1, B, 3, new Box(0.3f, 0.4f, 0.7f, 1f), (50, 0.2, "j1"));
        Person(2, B.AddMinutes(1), 3, new Box(0.3f, 0.2f, 0.7f, 0.8f), (90, 0.6, "j2"));
        string before = Snapshot();

        _runs.Start(FaceCoverageRuns.DefaultDays, sample: 50);
        foreach (Tier2QueuedJob job in Claimed())
        {
            _runs.Accept(job, Measured(job, 120, cut: true));
        }

        Assert.Equal(before, Snapshot());
        RereadCamera gate = Assert.Single(_runs.Latest()!.Reread);
        Assert.Equal(2, gate.Tracks);
        Assert.Equal(2, gate.Best80);
        Assert.Equal(1, gate.Normal80);
        Assert.Equal(1, gate.Gained);
        Assert.Equal(2, gate.BestCut);
    }

    [Fact]
    public async Task A_measure_job_s_answer_goes_to_the_measurement_never_to_the_faces_ingest()
    {
        Person(1, B, 3, new Box(0.3f, 0.2f, 0.7f, 0.8f), (50, 0.2, "j1"));
        string before = Snapshot();
        _runs.Start(FaceCoverageRuns.DefaultDays, sample: 50);
        var ingest = new Recording("faces");
        var runner = new ReplyRunner(wire => WithVector(Measured(Job(wire), 120)));
        using var dispatcher = new Tier2Dispatcher(_jobs, runner, Grants(), _settings, _harness.Time, NullLogger<Tier2Dispatcher>.Instance)
        {
            Results = [ingest],
            Measures = [_runs],
        };

        await dispatcher.PassAsync(CancellationToken.None);
        await dispatcher.IdleAsync();

        Assert.Empty(ingest.Accepted);
        Assert.False(_jobs.Any());
        Assert.Equal(1, Assert.Single(_runs.Latest()!.Reread).Best80);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task A_measure_job_left_from_before_a_restart_is_settled_with_nothing_kept()
    {
        string id = Person(1, B, 3, new Box(0.3f, 0.2f, 0.7f, 0.8f));
        _jobs.Enqueue(id, Gate, "faces", Tier2Classes.Measure, B, B.AddSeconds(1), [B, B.AddMilliseconds(500)]);
        string before = Snapshot();
        var ingest = new Recording("faces");
        var runner = new ReplyRunner(wire => WithVector(Measured(Job(wire), 120)));
        using var dispatcher = new Tier2Dispatcher(_jobs, runner, Grants(), _settings, _harness.Time, NullLogger<Tier2Dispatcher>.Instance)
        {
            Results = [ingest],
        };

        await dispatcher.PassAsync(CancellationToken.None);
        await dispatcher.IdleAsync();

        Assert.Empty(ingest.Accepted);
        Assert.False(_jobs.Any());
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void A_measure_job_is_the_last_background_class_and_never_picked_ahead_of_live_or_catch_up_work()
    {
        Assert.Equal(Tier2Classes.Measure, Tier2Classes.InOrder[^1]);

        // The measure job waited longest and its module used nothing this hour; the others came later on a busier module.
        var measure = new Tier2Candidate("m", Gate, "faces", Tier2Classes.Measure, B);
        Tier2Candidate[] ahead =
        [
            new("a", Gate, "plates", Tier2Classes.Alert, B.AddMinutes(1)),
            new("d", Gate, "plates", Tier2Classes.Detection, B.AddMinutes(1)),
            new("c", Gate, "plates", Tier2Classes.Catchup, B.AddMinutes(1)),
            new("r", Gate, "plates", Tier2Classes.Reindex, B.AddMinutes(1)),
        ];
        TimeSpan Use(string module) => module == "faces" ? TimeSpan.Zero : TimeSpan.FromMinutes(30);

        Assert.All(ahead, other => Assert.Equal(other.Id, Tier2Scheduler.Next([measure, other], new HashSet<string>(), Use)!.Id));
    }

    [Fact]
    public async Task The_dispatcher_starts_a_queued_catch_up_job_before_a_measure_job_queued_earlier()
    {
        string id = Person(1, B, 3, new Box(0.3f, 0.2f, 0.7f, 0.8f));
        _jobs.Enqueue(id, Gate, "faces", Tier2Classes.Measure, B, B.AddSeconds(1), [B]);
        _harness.Time.Advance(TimeSpan.FromSeconds(1));
        _jobs.Enqueue(id, Gate, "faces", Tier2Classes.Catchup, B, B.AddSeconds(1), [B]);
        var started = new List<string>();
        var runner = new ReplyRunner(wire =>
        {
            started.Add(wire.Klass);
            return new Tier2Reply { JobId = wire.JobId, State = "done", WallSeconds = 1 };
        });
        using var dispatcher = new Tier2Dispatcher(_jobs, runner, Grants(), _settings, _harness.Time, NullLogger<Tier2Dispatcher>.Instance)
        {
            Measures = [_runs],
        };

        await dispatcher.PassAsync(CancellationToken.None);
        await dispatcher.IdleAsync();

        Assert.Equal(Tier2Classes.Catchup, started[0]);
    }

    [Fact]
    public void A_start_answers_at_once_with_its_run_and_plans_in_the_background()
    {
        Person(1, B, 3, new Box(0.3f, 0.2f, 0.7f, 0.8f), (50, 0.2, "j1"));
        var held = new List<Action>();
        FaceCoverageRuns runs = Runs(plan =>
        {
            held.Add(plan);
            return Task.CompletedTask;
        });

        FaceCoverageReport started = runs.Start(FaceCoverageRuns.DefaultDays, sample: 50);

        Assert.Equal("planning", started.State);
        Assert.NotEmpty(started.Id);
        Assert.Empty(started.Cameras);
        Assert.False(_jobs.Any());

        Assert.Single(held)();
        FaceCoverageReport planned = runs.Latest()!;
        Assert.Equal(started.Id, planned.Id);
        Assert.Equal("reading", planned.State);
        Assert.Equal(1, Assert.Single(planned.Cameras).Tracks);
        Assert.True(_jobs.Any());
    }

    [Fact]
    public void Two_starts_at_once_make_one_run()
    {
        Person(1, B, 3, new Box(0.3f, 0.2f, 0.7f, 0.8f), (50, 0.2, "j1"));
        var held = new System.Collections.Concurrent.ConcurrentBag<Action>();
        FaceCoverageRuns runs = Runs(plan =>
        {
            held.Add(plan);
            return Task.CompletedTask;
        });
        int made = 0, refused = 0;

        Parallel.For(0, 8, _ =>
        {
            try
            {
                runs.Start(FaceCoverageRuns.DefaultDays, sample: 50);
                Interlocked.Increment(ref made);
            }
            catch (InvalidOperationException)
            {
                Interlocked.Increment(ref refused);
            }
        });
        foreach (Action plan in held)
        {
            plan();
        }

        Assert.Equal((1, 7), (made, refused));
        Assert.Single(Claimed());
        Assert.Throws<InvalidOperationException>(() => runs.Start(FaceCoverageRuns.DefaultDays, sample: 0));
    }

    [Fact]
    public void Measure_jobs_left_queued_from_before_a_restart_block_a_new_run()
    {
        string id = Person(1, B, 3, new Box(0.3f, 0.2f, 0.7f, 0.8f));
        _jobs.Enqueue(id, Gate, "faces", Tier2Classes.Measure, B, B.AddSeconds(1), [B]);

        FaceCoverageRuns afterRestart = Runs(Inline);

        Assert.Throws<InvalidOperationException>(() => afterRestart.Start(FaceCoverageRuns.DefaultDays, sample: 0));
        Assert.Null(afterRestart.Latest());
    }

    [Fact]
    public async Task An_empty_answer_is_counted_and_the_run_is_done_once_every_job_has_answered()
    {
        Person(1, B, 3, new Box(0.3f, 0.2f, 0.7f, 0.8f), (50, 0.2, "j1"));
        _runs.Start(FaceCoverageRuns.DefaultDays, sample: 50);
        Assert.Equal("reading", _runs.Latest()!.State);
        var runner = new ReplyRunner(wire => new Tier2Reply { JobId = wire.JobId, State = "done", WallSeconds = 1 });
        using var dispatcher = new Tier2Dispatcher(_jobs, runner, Grants(), _settings, _harness.Time, NullLogger<Tier2Dispatcher>.Instance)
        {
            Measures = [_runs],
        };

        await dispatcher.PassAsync(CancellationToken.None);
        await dispatcher.IdleAsync();

        FaceCoverageReport done = _runs.Latest()!;
        Assert.Equal("done", done.State);
        Assert.Equal(0, done.Pending);
        Assert.Equal(1, Assert.Single(done.Reread).Settled);
    }

    [Fact]
    public void The_measure_migration_runs_again_over_a_copy_left_by_a_stopped_run_and_keeps_every_job()
    {
        string id = Person(1, B, 3, new Box(0.3f, 0.2f, 0.7f, 0.8f));
        Tier2QueuedJob kept = _jobs.Enqueue(id, Gate, "faces", Tier2Classes.Measure, B, B.AddSeconds(1), [B]);
        string before = string.Join(";", _harness.Rows("tier2_jobs").Select(row => row.Key + "=" + row.Value));
        _harness.Database.Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "CREATE TABLE tier2_jobs_new (id TEXT PRIMARY KEY);"
                + LogDatabase.Migrations.Single(migration => migration.Contains("'measure'", StringComparison.Ordinal));
            return command.ExecuteNonQuery();
        });

        Assert.Equal(before, string.Join(";", _harness.Rows("tier2_jobs").Select(row => row.Key + "=" + row.Value)));
        Assert.True(_jobs.Exists(kept.Id));
    }

    [Fact]
    public void The_queue_takes_measure_jobs_once_migrated_and_keeps_the_jobs_from_before()
    {
        using var directory = new Storage.TempDirectory();
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        Tier2QueuedJob kept;
        using (LogDatabase old = LogDatabase.Open(path, _harness.Time, NullLogger.Instance, [.. LogDatabase.Migrations.TakeWhile(migration => !migration.Contains("'measure'", StringComparison.Ordinal))]))
        {
            kept = new Tier2JobStore(old, _harness.Time).Enqueue(null, Gate, "faces", Tier2Classes.Catchup, B, B.AddSeconds(1), [B]);
            Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => new Tier2JobStore(old, _harness.Time).Enqueue(null, Gate, "faces", Tier2Classes.Measure, B, B.AddSeconds(1)));
        }

        using LogDatabase database = LogDatabase.Open(path, _harness.Time, NullLogger.Instance);
        var jobs = new Tier2JobStore(database, _harness.Time);

        Assert.True(jobs.Exists(kept.Id));
        Assert.True(jobs.Exists(jobs.Enqueue(null, Gate, "faces", Tier2Classes.Measure, B, B.AddSeconds(1), [B]).Id));
    }

    private ReadGrants Grants()
    {
        string keys = Path.Combine(_harness.Directory.Path, "keys");
        Directory.CreateDirectory(keys);
        return new ReadGrants(keys, _harness.Time, new NoAudit(), _meter);
    }

    private static Tier2QueuedJob Job(Tier2Job wire) =>
        new(wire.JobId, wire.ObjectId, wire.CameraId, wire.Module, wire.Klass, B, B, [.. wire.MomentsUnixMs.Select(DateTimeOffset.FromUnixTimeMilliseconds)], "running", 0, null, B, B);

    /// <summary>The answer as a faces job would carry it, vector and all: what the ingest would store were it handed it.</summary>
    private static Tier2Reply WithVector(Tier2Reply reply)
    {
        foreach (Bullseye.Contracts.Ai.Enrichment each in reply.Enrichments)
        {
            each.Vector.AddRange([1f, 0f]);
        }

        return reply;
    }

    private sealed class Recording(string module) : ITier2Results
    {
        public List<Tier2QueuedJob> Accepted { get; } = [];

        public string ModuleId => module;

        public void Accept(Tier2QueuedJob job, Tier2Reply reply) => Accepted.Add(job);
    }

    private sealed class ReplyRunner(Func<Tier2Job, Tier2Reply> reply) : Bullseye.Control.Host.Analysis.ITier2Runner
    {
        public Task<Tier2Reply> RunTier2Async(Tier2Job job, CancellationToken cancellation) => Task.FromResult(reply(job));
    }

    private sealed class NoAudit : Bullseye.Control.Host.Audit.IAuditLog
    {
        public void Write(Bullseye.Control.Host.Audit.AuditEntry entry)
        {
        }
    }
}
