using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Security;
using Google.Protobuf;
using Microsoft.Extensions.Logging.Abstractions;
using MediaWire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The re-index job on a real log and control database, queue, dispatcher, read grants and plate ingest. A run's
/// objects are queued as <c>reindex</c> jobs that go after every other class, each sent with the run's audited <c>range</c> grant; a
/// done job replaces the object's reads; an object whose footage is gone keeps its rows and is counted. Plates are synthetic strings.
/// </summary>
public sealed class ReindexTests : IDisposable
{
    private const string Camera = "gate";
    private const string Module = "plates";

    private static readonly DateTimeOffset Hour = LogsHarness.Start.AddHours(-2); // 06:00 UTC
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private readonly LogsHarness _logs = new();
    private readonly Meter _meter = new("Bullseye.Control.ReindexTests." + Guid.NewGuid().ToString("N"));
    private readonly ControlDatabase _control;
    private readonly SettingsStore _settings;
    private readonly ObjectStore _objects;
    private readonly EnrichmentStore _enrichments;
    private readonly Tier2JobStore _jobs;
    private readonly Audits _audit = new();
    private readonly string _keys;
    private readonly ReadGrants _grants;
    private readonly FakeMediaCore _media = new();
    private readonly Runner _runner = new();
    private readonly ReindexJobs _reindex;
    private readonly Tier2Dispatcher _dispatcher;

    public ReindexTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_logs.Directory.Path, ControlDatabase.FileName));
        _settings = new SettingsStore(_control, _logs.Time, _meter);
        Assert.True(_settings.SaveGlobal(new SettingsLayer { TimeZone = "Etc/UTC", Plates = true }).IsSaved);
        _objects = new ObjectStore(_logs.Database, _logs.Time);
        var crops = new EnrichmentCropStore(_logs.Directory.Path, _logs.Loggers);
        _enrichments = new EnrichmentStore(_logs.Database, _logs.Time, crops);
        _jobs = new Tier2JobStore(_logs.Database, _logs.Time);
        _keys = Path.Combine(_logs.Directory.Path, "keys");
        Directory.CreateDirectory(_keys);
        _grants = new ReadGrants(_keys, _logs.Time, _audit, _meter);
        ModuleRegistry registry = ModuleRegistry.Builtin();
        _reindex = new ReindexJobs(_control, _logs.Database, _jobs, _grants, registry.All, _logs.Time);
        var plates = new EnrichmentIngest(registry.Find(Module)!, _enrichments, crops, _objects, _logs.Events, _logs.Open, _settings, _logs.Time, _logs.Loggers);
        _dispatcher = new Tier2Dispatcher(_jobs, _runner, _grants, _settings, _logs.Time, NullLogger<Tier2Dispatcher>.Instance, _media)
        {
            Results = [plates],
            Reindex = _reindex,
        };
    }

    public void Dispose()
    {
        _dispatcher.Dispose();
        _control.Dispose();
        _meter.Dispose();
        _logs.Dispose();
    }

    [Fact]
    public async Task Reindexing_an_hour_replaces_its_plate_enrichments_with_the_new_version()
    {
        string first = Car(Hour.AddMinutes(10), read: "v1");
        string second = Car(Hour.AddMinutes(20));
        string later = Car(Hour.AddMinutes(70), read: "v1");
        string person = Car(Hour.AddMinutes(30), label: DetectorLabels.Person);

        ReindexRun run = _reindex.Start(Camera, Module, Hour, Hour.AddHours(1), Admin);
        Assert.Equal(2, run.Total);
        Assert.Single(_audit.Entries, entry => entry.Action == AuditActions.ReadGrantIssued);

        await DrainAsync();

        Assert.Equal(["v2"], _enrichments.ForObject(first, Module).Select(read => read.ModelVersion));
        Assert.Equal(["v2"], _enrichments.ForObject(second, Module).Select(read => read.ModelVersion));
        Assert.Equal(["v1"], _enrichments.ForObject(later, Module).Select(read => read.ModelVersion));
        Assert.Empty(_enrichments.ForObject(person, Module));
        ReindexRun done = _reindex.Find(run.Id)!;
        Assert.Equal((ReindexJobs.Done, 2, 2, 0, "v2"), (done.State, done.Total, done.Done, done.Gone, done.ModelVersion));

        // Every job went with the run's range grant, issued (and audited) once; it covers what each job reads.
        var verifier = new ReadGrantVerifier(() => ReadGrantKeys.LoadAll(_keys), _logs.Time);
        Assert.Equal(2, _runner.Ran.Count);
        foreach (Tier2Job sent in _runner.Ran)
        {
            Assert.True(verifier.TryRead(sent.ReadGrant, out ReadGrant? grant));
            Assert.Equal(ReadGrant.Range, grant.Kind);
            foreach (RecordedExtent read in Tier2ReadWindows.Of(sent.Klass, DateTimeOffset.FromUnixTimeMilliseconds(sent.FromUnixMs),
                DateTimeOffset.FromUnixTimeMilliseconds(sent.ToUnixMs), TimeSpan.FromMilliseconds(sent.SubToMainOffsetMs), TimeSpan.FromMilliseconds(sent.WidenMs),
                [.. sent.MomentsUnixMs.Select(DateTimeOffset.FromUnixTimeMilliseconds)]))
            {
                Assert.True(grant.Covers(Camera, read.Stream, read.From, read.To));
            }
        }

        Assert.Single(_audit.Entries, entry => entry.Action == AuditActions.ReadGrantIssued);
    }

    [Fact]
    public async Task A_reindexed_track_event_names_its_new_read_even_when_the_old_one_was_surer()
    {
        // The track's event is made by a v1 read at 0.99; the re-index reads v2 at 0.95 and replaces that read.
        string car = Car(Hour.AddMinutes(10));
        _runner.ReadOthers = true;
        _jobs.Enqueue(car, Camera, Module, Tier2Classes.Detection, Hour.AddMinutes(10), Hour.AddMinutes(10).AddSeconds(5));
        await DrainAsync();
        Assert.Equal("v1", PlateEvent().Data[EnrichmentIngest.ModelVersionData]);

        _reindex.Start(Camera, Module, Hour, Hour.AddHours(1), Admin);
        await DrainAsync();

        Bullseye.Control.Host.Store.Enrichment read = Assert.Single(_enrichments.ForObject(car, Module));
        Bullseye.Control.Domain.Events.BoxEvent plate = PlateEvent();
        Assert.Equal((read.Id, "v2"), (plate.Data[EnrichmentIngest.EnrichmentData], plate.Data[EnrichmentIngest.ModelVersionData]));
    }

    private Bullseye.Control.Domain.Events.BoxEvent PlateEvent() =>
        Assert.Single(_logs.Events.List(new EventQuery(null, null, AnalysisSources.ServerAnalytics, null, null, null, 100)),
            e => e.Kind == "plate");

    [Fact]
    public async Task Objects_whose_footage_is_gone_keep_their_old_rows_and_are_counted()
    {
        string gone = Car(Hour.AddMinutes(5), read: "v1");
        string kept = Car(Hour.AddMinutes(40), read: "v1");
        _media.Extent = _ => new MediaWire.ExtentReply
        {
            Streams = { new MediaWire.StreamExtent { Role = MediaWire.StreamRole.Main, Range = new MediaWire.TimeRange { StartUnixMs = Hour.AddMinutes(30).ToUnixTimeMilliseconds(), EndUnixMs = LogsHarness.Start.ToUnixTimeMilliseconds() } } },
        };

        ReindexRun run = _reindex.Start(Camera, Module, Hour, Hour.AddHours(1), Admin);
        await DrainAsync();

        Assert.Equal(["v1"], _enrichments.ForObject(gone, Module).Select(read => read.ModelVersion));
        Assert.Equal(["v2"], _enrichments.ForObject(kept, Module).Select(read => read.ModelVersion));
        ReindexRun done = _reindex.Find(run.Id)!;
        Assert.Equal((ReindexJobs.Done, 2, 1, 1), (done.State, done.Total, done.Done, done.Gone));
    }

    [Fact]
    public async Task The_classes_run_in_order_with_the_reindex_last()
    {
        Car(Hour.AddMinutes(10), read: "v1");
        _reindex.Start(Camera, Module, Hour, Hour.AddHours(1), Admin);
        _logs.Time.Advance(TimeSpan.FromMinutes(1));
        foreach (string klass in new[] { Tier2Classes.Offset, Tier2Classes.Catchup, Tier2Classes.Detection, Tier2Classes.Alert })
        {
            _jobs.Enqueue(null, Camera, Module, klass, Hour.AddMinutes(1), Hour.AddMinutes(2));
        }

        await DrainAsync();

        // The catch-up is recent work the user notices; a long re-index goes after it.
        Assert.Equal([Tier2Classes.Alert, Tier2Classes.Detection, Tier2Classes.Offset, Tier2Classes.Catchup, Tier2Classes.Reindex], _runner.Ran.Select(job => job.Klass));
    }

    [Fact]
    public async Task A_cancelled_reindex_leaves_finished_objects_replaced_and_the_rest_untouched()
    {
        string[] cars = [Car(Hour.AddMinutes(10), read: "v1"), Car(Hour.AddMinutes(20), read: "v1"), Car(Hour.AddMinutes(30), read: "v1")];
        ReindexRun run = _reindex.Start(Camera, Module, Hour, Hour.AddHours(1), Admin);

        // One finishes; the next is in flight when the run is cancelled, and its answer comes after.
        await PassAsync();
        _runner.Hold = true;
        await _dispatcher.PassAsync(CancellationToken.None);
        Assert.True(SpinWait.SpinUntil(() => _runner.Ran.Count == 2, TimeSpan.FromSeconds(10)));
        ReindexRun cancelled = _reindex.Cancel(run.Id)!;
        _runner.Release();
        await _dispatcher.IdleAsync();
        await DrainAsync();

        Assert.Equal(ReindexJobs.Cancelled, cancelled.State);
        Assert.Equal(2, _runner.Ran.Count);
        string finished = _runner.Ran[0].ObjectId;
        foreach (string car in cars)
        {
            Assert.Equal([car == finished ? "v2" : "v1"], _enrichments.ForObject(car, Module).Select(read => read.ModelVersion));
        }

        Assert.Empty(_jobs.Backlog());
        Assert.Equal((ReindexJobs.Cancelled, 1), (_reindex.Find(run.Id)!.State, _reindex.Find(run.Id)!.Done));
    }

    [Fact]
    public async Task The_stale_count_names_the_hours_holding_an_older_version()
    {
        Car(Hour.AddMinutes(10), read: "v1");
        Car(Hour.AddMinutes(20), read: "v1");
        Car(Hour.AddMinutes(70), read: "v1");
        _logs.Time.Advance(TimeSpan.FromMinutes(1));
        Car(Hour.AddMinutes(130), read: "v2");

        ReindexStaleModel before = Assert.Single(_reindex.Stale(), model => model.Module == "plates");
        Assert.Equal((Module, "v2", 2), (before.Module, before.ModelVersion, before.Hours));
        Assert.Equal((Camera, 2, 3), (before.Cameras[0].Camera, before.Cameras[0].Hours, before.Cameras[0].Objects));

        _reindex.Start(Camera, Module, Hour, Hour.AddHours(1), Admin);
        await DrainAsync();

        ReindexStaleModel after = Assert.Single(_reindex.Stale(), model => model.Module == "plates");
        Assert.Equal(1, after.Hours);
    }

    [Fact]
    public void A_run_over_every_camera_goes_with_one_audited_all_grant()
    {
        Car(Hour.AddMinutes(10), read: "v1");
        Car(Hour.AddMinutes(10), camera: "yard");

        ReindexRun run = _reindex.Start(null, Module, Hour, Hour.AddHours(1), Admin);

        Assert.Equal((ReadGrant.AnyCamera, 2), (run.CameraId, run.Total));
        AuditEntry entry = Assert.Single(_audit.Entries);
        Assert.Equal((AuditActions.ReadGrantIssued, ReadGrant.All), (entry.Action, entry.Target));
    }

    [Fact]
    public void A_run_over_every_camera_has_a_grant_for_the_cameras_its_module_is_on_for_alone()
    {
        Car(Hour.AddMinutes(10), read: "v1");
        Car(Hour.AddMinutes(10), camera: "yard");
        var reindex = new ReindexJobs(_control, _logs.Database, _jobs, _grants, ModuleRegistry.Builtin().All, _logs.Time) { ModuleOn = (camera, _) => camera == Camera };

        ReindexRun run = reindex.Start(null, Module, Hour, Hour.AddHours(1), Admin);
        Tier2QueuedJob job = _jobs.Claim(Assert.Single(_jobs.Ready()).Id)!;

        Assert.Equal(1, run.Total);
        var verifier = new ReadGrantVerifier(() => ReadGrantKeys.LoadAll(_keys), _logs.Time);
        Assert.True(verifier.TryRead(reindex.GrantFor(job), out ReadGrant? grant));
        Assert.Equal(ReadGrant.All, grant.Kind);
        Assert.True(grant.Covers(Camera, ReadGrant.Main, Hour, Hour.AddMinutes(1)));
        Assert.False(grant.Covers("yard", ReadGrant.Main, Hour, Hour.AddMinutes(1)));
    }

    [Fact]
    public void A_run_row_is_written_only_after_its_jobs()
    {
        // The queue cannot be written: the run fails before its row exists, so no reader ever sees it done with nothing left.
        Car(Hour.AddMinutes(10), read: "v1");
        _logs.Database.Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DROP TABLE tier2_jobs;";
            return command.ExecuteNonQuery();
        });

        Assert.ThrowsAny<Microsoft.Data.Sqlite.SqliteException>(() => _reindex.Start(Camera, Module, Hour, Hour.AddHours(1), Admin));

        Assert.Empty(_reindex.List());
    }

    [Fact]
    public void After_a_restart_and_near_its_end_the_grant_is_issued_again_alike_and_audited_as_the_system()
    {
        Car(Hour.AddMinutes(10), read: "v1");
        Car(Hour.AddMinutes(10), camera: "yard");
        ReindexRun one = _reindex.Start(Camera, Module, Hour, Hour.AddHours(1), Admin);
        ReindexRun all = _reindex.Start(null, Module, Hour, Hour.AddHours(1), Admin);
        var jobs = new List<Tier2QueuedJob>();
        while (_jobs.Ready() is { Count: > 0 } ready)
        {
            jobs.AddRange(ready.Select(each => _jobs.Claim(each.Id)!));
        }

        var verifier = new ReadGrantVerifier(() => ReadGrantKeys.LoadAll(_keys), _logs.Time);
        var names = new Dictionary<string, string>(StringComparer.Ordinal) { ["u1"] = "Ann" };

        // Within its life the grant is the one issued; a new process (nothing held) issues it again, as does nearing the end.
        Tier2QueuedJob gateJob = jobs.First(job => job.ReindexId == one.Id);
        Tier2QueuedJob allJob = jobs.First(job => job.ReindexId == all.Id);
        Assert.NotNull(_reindex.GrantFor(gateJob));
        Assert.Equal(2, _audit.Entries.Count);
        var restarted = new ReindexJobs(_control, _logs.Database, _jobs, _grants, ModuleRegistry.Builtin().All, _logs.Time) { UserName = id => names.GetValueOrDefault(id) };
        _logs.Time.Advance(ReadGrants.WideLifetime - ReadGrants.JobLifetime);

        foreach ((Tier2QueuedJob job, ReindexRun run, string kind, string camera) in new[] { (gateJob, one, ReadGrant.Range, Camera), (allJob, all, ReadGrant.All, "gate,yard") })
        {
            Assert.True(verifier.TryRead(restarted.GrantFor(job), out ReadGrant? grant));
            Assert.Equal((kind, camera), (grant.Kind, grant.CameraId));
            Assert.Equal(_logs.Time.GetUtcNow() + ReadGrants.WideLifetime, grant.Expires);
            Assert.True(grant.Covers(Camera, ReadGrant.Main, Hour - ReindexJobs.GrantPadding, Hour.AddHours(1) + ReindexJobs.GrantPadding));
            Assert.False(grant.Covers(Camera, ReadGrant.Main, Hour - ReindexJobs.GrantPadding - TimeSpan.FromMilliseconds(1), Hour));
            AuditEntry entry = _audit.Entries.Last();
            Assert.Equal((AuditActions.ReadGrantIssued, "system", (string?)null), (entry.Action, entry.ActorKind, entry.ActorId));
            Assert.Contains($"re-index run {run.Id}, started by Ann", entry.Description, StringComparison.Ordinal);
        }

        Assert.Equal(4, _audit.Entries.Count);
    }

    [Fact]
    public void After_a_cancel_a_job_of_the_run_gets_no_run_grant_and_goes_with_a_job_grant()
    {
        Car(Hour.AddMinutes(10), read: "v1");
        ReindexRun run = _reindex.Start(Camera, Module, Hour, Hour.AddHours(1), Admin);
        Tier2QueuedJob job = _jobs.Claim(Assert.Single(_jobs.Ready()).Id)!;

        _reindex.Cancel(run.Id);

        Assert.Null(_reindex.GrantFor(job));
        var verifier = new ReadGrantVerifier(() => ReadGrantKeys.LoadAll(_keys), _logs.Time);
        Assert.True(verifier.TryRead(_dispatcher.ToWire(job).ReadGrant, out ReadGrant? grant));
        Assert.Equal(ReadGrant.Job, grant.Kind);
    }

    [Fact]
    public async Task Failed_dropped_purged_and_unchanged_jobs_are_counted_apart_from_done()
    {
        string read = Car(Hour.AddMinutes(10), read: "v1");
        string nothing = Car(Hour.AddMinutes(20), read: "v1");
        string invalid = Car(Hour.AddMinutes(30), read: "v1");
        string failing = Car(Hour.AddMinutes(40), read: "v1");
        string purged = Car(Hour.AddMinutes(50), read: "v1");
        _runner.Reply = job =>
            job.ObjectId == nothing ? new Tier2Reply { JobId = job.JobId, State = "done", WallSeconds = 1 }
            : job.ObjectId == invalid ? new Tier2Reply { JobId = job.JobId, State = "refused", Reason = "invalid" }
            : job.ObjectId == failing ? new Tier2Reply { JobId = job.JobId, State = "failed", WallSeconds = 1 }
            : null;
        ReindexRun run = _reindex.Start(Camera, Module, Hour, Hour.AddHours(1), Admin);
        _logs.Database.Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"DELETE FROM tier2_jobs WHERE object_id = '{purged}';";
            return command.ExecuteNonQuery();
        });

        for (int i = 0; i < 40 && _jobs.Any(); i++)
        {
            await PassAsync();
            _logs.Time.Advance(Tier2Dispatcher.RetryAfter);
        }

        ReindexRun done = _reindex.Find(run.Id)!;
        Assert.Equal((ReindexJobs.Done, 5, 1, 0, 1, 3), (done.State, done.Total, done.Done, done.Gone, done.Unchanged, done.Failed));
        Assert.Equal(["v2"], _enrichments.ForObject(read, Module).Select(row => row.ModelVersion));
        Assert.All(new[] { nothing, invalid, failing, purged }, car => Assert.Equal(["v1"], _enrichments.ForObject(car, Module).Select(row => row.ModelVersion)));
    }

    [Fact]
    public async Task A_done_reindex_reply_with_no_enrichments_reaches_Accept_and_a_normal_empty_reply_does_not()
    {
        string first = Car(Hour.AddMinutes(10), read: "v1");
        string second = Car(Hour.AddMinutes(20), read: "v1");
        foreach (bool clears in new[] { false, true })
        {
            var results = new Counting(clears);
            _runner.Reply = job => new Tier2Reply { JobId = job.JobId, State = "done", WallSeconds = 1 };
            using var dispatcher = new Tier2Dispatcher(_jobs, _runner, _grants, _settings, _logs.Time, NullLogger<Tier2Dispatcher>.Instance, _media)
            {
                Results = [results],
                Reindex = _reindex,
            };
            _jobs.Enqueue(first, Camera, Module, Tier2Classes.Detection, Hour.AddMinutes(10), Hour.AddMinutes(10).AddSeconds(5));
            ReindexRun run = _reindex.Start(Camera, Module, Hour.AddMinutes(15), Hour.AddMinutes(25), Admin);
            for (int i = 0; i < 10 && _jobs.Any(); i++)
            {
                await dispatcher.PassAsync(CancellationToken.None);
                await dispatcher.IdleAsync();
            }

            // Only the re-index's empty answer is handed over; it is counted unchanged unless the module clears on one.
            Assert.Equal([(second, Tier2Classes.Reindex)], results.Accepted);
            ReindexRun done = _reindex.Find(run.Id)!;
            Assert.Equal(clears ? (1, 0) : (0, 1), (done.Done, done.Unchanged));
        }
    }

    /// <summary>A pass that is not over is its live look's to tell: read as old footage first, it would tell no one.</summary>
    [Theory]
    [InlineData("plates", DetectorLabels.Vehicle)]
    [InlineData("faces", DetectorLabels.Person)]
    [InlineData("smart_search", DetectorLabels.Person)]
    public void A_track_that_runs_or_waits_for_its_live_read_is_left_to_it(string module, string label)
    {
        string other = module == "plates" ? "smart_search" : "plates";
        string ended = Car(Hour.AddMinutes(5), label: label);
        string running = Car(Hour.AddMinutes(10), label: label, ended: false);
        string waiting = Car(Hour.AddMinutes(15), label: label);
        string alert = Car(Hour.AddMinutes(20), label: label);
        string others = Car(Hour.AddMinutes(25), label: label);
        string caughtUp = Car(Hour.AddMinutes(30), label: label);
        _jobs.Enqueue(waiting, Camera, module, Tier2Classes.Detection, Hour.AddMinutes(15), Hour.AddMinutes(16));
        _jobs.Enqueue(alert, Camera, module, Tier2Classes.Alert, Hour.AddMinutes(20), Hour.AddMinutes(21));
        _jobs.Enqueue(others, Camera, other, Tier2Classes.Detection, Hour.AddMinutes(25), Hour.AddMinutes(26));
        _jobs.Enqueue(caughtUp, Camera, module, Tier2Classes.Catchup, Hour.AddMinutes(30), Hour.AddMinutes(31));
        // One the AI host is reading now is waited for too.
        Assert.NotNull(_jobs.Claim(_jobs.Ready().Single(job => job.Klass == Tier2Classes.Alert).Id));

        ReindexRun run = _reindex.Start(Camera, module, Hour, Hour.AddHours(1), Admin);

        Assert.Equal(new[] { ended, others, caughtUp }.Order(StringComparer.Ordinal), ObjectsOf(run).Order(StringComparer.Ordinal));
        Assert.Equal((ReindexJobs.Queued, 3), (run.State, run.Total));
        Assert.DoesNotContain(running, ObjectsOf(run));
    }

    [Fact]
    public async Task A_run_counts_only_the_tracks_it_reads_and_ends_while_others_still_run()
    {
        string ended = Car(Hour.AddMinutes(5), read: "v1");
        string running = Car(Hour.AddMinutes(10), read: "v1", ended: false);

        ReindexRun run = _reindex.Start(Camera, Module, Hour, Hour.AddHours(1), Admin);
        await DrainAsync();

        ReindexRun done = _reindex.Find(run.Id)!;
        Assert.Equal((ReindexJobs.Done, 1, 1, 0, 0, 0), (done.State, done.Total, done.Done, done.Gone, done.Unchanged, done.Failed));
        Assert.Equal(["v2"], _enrichments.ForObject(ended, Module).Select(read => read.ModelVersion));
        Assert.Equal(["v1"], _enrichments.ForObject(running, Module).Select(read => read.ModelVersion));

        // Nothing but running tracks: nothing to read, and the run is done at once.
        ReindexRun none = _reindex.Start(Camera, Module, Hour.AddMinutes(9), Hour.AddMinutes(11), Admin);
        Assert.Equal((ReindexJobs.Done, 0), (none.State, none.Total));

        // Once it has ended it is read as any other.
        End(running);
        Assert.Equal(1, _reindex.Start(Camera, Module, Hour.AddMinutes(9), Hour.AddMinutes(11), Admin).Total);
    }

    /// <summary>One short lookup for each track, by its own jobs: never a walk over the module's queue, which may be long.</summary>
    [Fact]
    public void A_tracks_live_jobs_are_looked_up_by_the_track()
    {
        using Microsoft.Data.Sqlite.SqliteConnection connection = _logs.Database.Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + ReindexJobs.TargetsQuery;
        foreach (string name in new[] { "$source", "$camera", "$from", "$to", "$module", "$alert", "$detection" })
        {
            command.Parameters.AddWithValue(name, "x");
        }

        var plan = new List<string>();
        using Microsoft.Data.Sqlite.SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            plan.Add(reader.GetString(3));
        }

        string jobs = Assert.Single(plan, step => step.StartsWith("SEARCH j ", StringComparison.Ordinal) || step.StartsWith("SCAN j", StringComparison.Ordinal));
        Assert.Equal("SEARCH j USING INDEX tier2_jobs_by_object (object_id=?)", jobs);
        // Pinned, as the statistics SQLite would choose by are never made.
        Assert.Contains("INDEXED BY tier2_jobs_by_object", ReindexJobs.TargetsQuery, StringComparison.Ordinal);
    }

    /// <summary>The tracks a run has jobs for.</summary>
    private List<string> ObjectsOf(ReindexRun run)
    {
        using Microsoft.Data.Sqlite.SqliteConnection connection = _logs.Database.Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT object_id FROM tier2_jobs WHERE reindex_id = $id;";
        command.Parameters.AddWithValue("$id", run.Id);
        using Microsoft.Data.Sqlite.SqliteDataReader reader = command.ExecuteReader();
        var objects = new List<string>();
        while (reader.Read())
        {
            objects.Add(reader.GetString(0));
        }

        return objects;
    }

    private void End(string id) => _logs.Database.Write((connection, transaction) =>
    {
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE objects SET end_ms = start_ms + 20000 WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteNonQuery();
    });

    private sealed class Counting(bool clears) : ITier2Results
    {
        public List<(string? Object, string Klass)> Accepted { get; } = [];

        public string ModuleId => Module;

        public bool ReadAgain(Tier2QueuedJob job, Tier2Reply reply) => clears || reply.Enrichments.Count > 0;

        public void Accept(Tier2QueuedJob job, Tier2Reply reply) => Accepted.Add((job.ObjectId, job.Klass));
    }

    private static GrantRequester Admin => new("u1", "Ann", "192.0.2.5");

    /// <summary>A stored vehicle track of ours, with a read of <paramref name="read"/>'s version when given; its id.</summary>
    private string Car(DateTimeOffset start, string? read = null, string label = DetectorLabels.Vehicle, string camera = Camera, bool ended = true)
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
            command.Parameters.AddWithValue("$camera", camera);
            command.Parameters.AddWithValue("$source", AnalysisSources.ServerAnalytics);
            command.Parameters.AddWithValue("$label", label);
            command.Parameters.AddWithValue("$start", start.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$end", ended ? start.AddSeconds(20).ToUnixTimeMilliseconds() : DBNull.Value);
            command.Parameters.AddWithValue("$best", start.AddSeconds(4).ToUnixTimeMilliseconds());
            return command.ExecuteNonQuery();
        });
        if (read is not null)
        {
            Assert.True(_enrichments.Add(new Bullseye.Control.Host.Store.Enrichment(_enrichments.NewId(), id, Module, "plate", Tier2Tracks.Source, "ocr", read, """{"text":"QX7KZ93","low":false}""",
                0.9, "QX7KZ93", null, start.AddSeconds(2), _logs.Time.GetUtcNow())));
        }

        return id;
    }

    private async Task PassAsync()
    {
        await _dispatcher.PassAsync(CancellationToken.None);
        await _dispatcher.IdleAsync();
    }

    /// <summary>Passes until the queue is empty, one job at a time (one module).</summary>
    private async Task DrainAsync()
    {
        for (int i = 0; i < 20 && _jobs.Any(); i++)
        {
            await PassAsync();
        }

        Assert.False(_jobs.Any());
    }

    private sealed class Runner : ITier2Runner
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<Tier2Job> Ran { get; } = [];

        public bool Hold { get; set; }

        /// <summary>Whether a track's job of another class reads too: v1, more sure than the re-index's v2.</summary>
        public bool ReadOthers { get; set; }

        /// <summary>The answer to a job, when it gives one; else a read (re-index) or nothing.</summary>
        public Func<Tier2Job, Tier2Reply?>? Reply { get; set; }

        public void Release() => _gate.TrySetResult();

        public async Task<Tier2Reply> RunTier2Async(Tier2Job job, CancellationToken cancellation)
        {
            lock (Ran)
            {
                Ran.Add(job);
            }

            if (Hold)
            {
                await _gate.Task.WaitAsync(cancellation);
            }

            if (Reply?.Invoke(job) is { } given)
            {
                return given;
            }

            var reply = new Tier2Reply { JobId = job.JobId, State = "done", WallSeconds = 1 };
            if (job.Klass == Tier2Classes.Reindex || (ReadOthers && job.ObjectId.Length > 0))
            {
                bool reindex = job.Klass == Tier2Classes.Reindex;
                reply.Enrichments.Add(new Bullseye.Contracts.Ai.Enrichment
                {
                    Kind = "plate",
                    Model = "ocr",
                    ModelVersion = reindex ? "v2" : "v1",
                    ValueJson = JsonSerializer.Serialize(new { text = "QX7KZ93" }),
                    Confidence = reindex ? 0.95 : 0.99,
                    CropJpeg = ByteString.CopyFrom([0xFF, 0xD8, 2]),
                    AtUnixMs = job.MomentsUnixMs.FirstOrDefault(),
                });
            }

            return reply;
        }
    }

    private sealed class Audits : IAuditLog
    {
        public ConcurrentQueue<AuditEntry> Entries { get; } = new();

        public void Write(AuditEntry entry) => Entries.Enqueue(entry);
    }
}
