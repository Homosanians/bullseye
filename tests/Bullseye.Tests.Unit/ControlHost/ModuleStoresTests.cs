using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>1f Task 10: the migrations of the enrichments, the queue, the identities and the lists, and their stores.</summary>
public sealed class ModuleStoresTests : IDisposable
{
    private readonly LogsHarness _logs = new();
    private readonly TempDirectory _directory = new();
    private readonly ControlDatabase _control;

    public ModuleStoresTests() => _control = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));

    public void Dispose()
    {
        _control.Dispose();
        _directory.Dispose();
        _logs.Dispose();
    }

    private sealed class Crops : IEnrichmentCrops
    {
        public List<string> Deleted { get; } = [];

        public void Delete(IReadOnlyList<string> cropRefs) => Deleted.AddRange(cropRefs);
    }

    private static Enrichment Read(EnrichmentStore store, string objectId, string module, string? crop = null, string version = "v1") => new(
        store.NewId(), objectId, module, "plate", "recorded", "ocr", version, """{"text":"A123BC45"}""", 0.9, "A123BC45", crop, LogsHarness.Start, LogsHarness.Start);

    [Fact]
    public void Purging_an_object_removes_its_enrichments_and_jobs()
    {
        // One old ended event with one object, and one open event with another: only the old one's derived rows go.
        Run(_logs.Database, """
            INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, updated_ms) VALUES ('000000000001aaaa', 'server_analytics', 'object', 'gate', 'info', 1, 2, 'm', 2);
            INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, updated_ms) VALUES ('000000000002bbbb', 'server_analytics', 'object', 'gate', 'info', 2, NULL, 'm', 2);
            INSERT INTO objects (id, camera_id, source, label, start_ms, event_id, updated_ms) VALUES ('old', 'gate', 'server_analytics', 'vehicle', 1, '000000000001aaaa', 1);
            INSERT INTO objects (id, camera_id, source, label, start_ms, event_id, updated_ms) VALUES ('open', 'gate', 'server_analytics', 'vehicle', 2, '000000000002bbbb', 2);
            INSERT INTO tier2_jobs (id, object_id, camera_id, module, klass, from_ms, to_ms, state, enqueued_ms) VALUES ('j1', 'old', 'gate', 'plates', 'alert', 1, 2, 'queued', 1);
            INSERT INTO tier2_jobs (id, object_id, camera_id, module, klass, from_ms, to_ms, state, enqueued_ms) VALUES ('j2', 'open', 'gate', 'plates', 'alert', 1, 2, 'queued', 1);
            INSERT INTO tier2_jobs (id, object_id, camera_id, module, klass, from_ms, to_ms, state, enqueued_ms) VALUES ('j3', NULL, 'gate', 'plates', 'offset', 1, 2, 'queued', 1);
            """);
        var enrichments = new EnrichmentStore(_logs.Database, _logs.Time);
        enrichments.Add(Read(enrichments, "old", "plates", crop: "2026-10-24/a.jpg"));
        enrichments.Add(Read(enrichments, "old", "plates"));
        enrichments.Add(Read(enrichments, "open", "plates", crop: "2026-10-24/b.jpg"));
        var crops = new Crops();
        var events = new EventStore(_logs.Database, _logs.Time, crops: crops);

        Assert.Equal(1, events.Purge(LogsHarness.Start, keepAtMost: 1000));

        Assert.Empty(enrichments.ForObject("old"));
        Assert.Single(enrichments.ForObject("open"));
        Assert.Equal("j2,j3", Scalar(_logs.Database, "SELECT group_concat(id) FROM (SELECT id FROM tier2_jobs ORDER BY id);"));
        Assert.Equal(["2026-10-24/a.jpg"], crops.Deleted);
    }

    [Fact]
    public void A_module_delete_removes_only_its_rows()
    {
        var identities = new IdentityStore(_control, _logs.Time);
        var lists = new ListStore(_control, _logs.Time);
        var enrichments = new EnrichmentStore(_logs.Database, _logs.Time);
        AnObject("o");
        foreach (string module in new[] { "plates", "faces" })
        {
            Identity known = identities.Create(module, module == "plates" ? "plate" : "person", "Known", "admin");
            identities.AddMember(module, known.Id, "plate_text", "A123BC45", "A123BC45");
            IdentityList list = lists.Create(module, "Watch")!;
            Assert.True(lists.AddMember(module, list.Id, known.Id, "admin"));
            Assert.True(enrichments.Add(Read(enrichments, "o", module, crop: $"{module}.jpg")));
        }

        var registry = ModuleRegistry.Builtin();
        var crops = new Crops();
        ModuleDataDeletion deletion = new ModuleData(_control, _logs.Database, crops).Delete(registry.Find("plates")!);

        Assert.Null(deletion.Failure);
        // The crops of its enrichments go with them, after the commit; the other module's stay.
        Assert.Equal(["plates.jpg"], crops.Deleted);
        // The manifest names the children first, so each table counts its own rows and none is taken by a cascade before it.
        Assert.All(["control.identities", "control.identity_members", "control.lists", "control.list_members", "logs.enrichments"],
            table => Assert.Equal(1, deletion.Deleted[table]));
        Assert.Empty(identities.List("plates"));
        Assert.Empty(lists.List("plates"));
        Assert.Single(identities.List("faces"));
        Assert.Single(lists.Members(Assert.Single(lists.List("faces")).Id));
        Assert.Equal(["faces"], enrichments.ForObject("o").Select(row => row.Module));
        Assert.Equal("0", Scalar(_control, "SELECT count(*) FROM identity_members WHERE module = 'plates';"));
    }

    [Fact]
    public void Identity_kinds_other_than_the_three_are_refused()
    {
        var identities = new IdentityStore(_control, _logs.Time);

        Assert.Throws<ArgumentException>(() => identities.Create("plates", "vehicle", null, "admin"));
        Assert.Throws<SqliteException>(() => Run(_control, "INSERT INTO identities (id, module, kind, created_ms, created_by, updated_ms) VALUES ('x', 'plates', 'vehicle', 1, 'a', 1);"));
        Assert.All(IdentityStore.Kinds, kind => identities.Create("plates", kind, null, "admin"));
    }

    [Fact]
    public void A_list_holds_only_identities_of_its_own_module_and_its_name_once_per_module()
    {
        var identities = new IdentityStore(_control, _logs.Time);
        var lists = new ListStore(_control, _logs.Time);
        Identity face = identities.Create("faces", "person", "Ann", "admin");
        IdentityList plates = lists.Create("plates", "Banned", TimeSpan.FromSeconds(30))!;

        Assert.False(lists.AddMember("plates", plates.Id, face.Id, "admin"));
        Assert.Null(lists.Create("plates", "Banned"));
        Assert.NotNull(lists.Create("faces", "Banned"));
        Assert.Equal(TimeSpan.FromSeconds(30), lists.Get(plates.Id)!.Cooldown);
        Assert.Null(lists.Create("plates", "Family")!.Cooldown);
    }

    [Fact]
    public void Deleting_an_identity_takes_it_off_its_lists_and_deleting_a_list_keeps_its_identities()
    {
        var identities = new IdentityStore(_control, _logs.Time);
        var lists = new ListStore(_control, _logs.Time);
        Identity car = identities.Create("plates", "plate", "Mum's car", "admin");
        identities.AddMember("plates", car.Id, "plate_text", "A123BC45", "A123BC45");
        Identity van = identities.Create("plates", "plate", null, "admin");
        IdentityList family = lists.Create("plates", "Family")!;
        lists.AddMember("plates", family.Id, car.Id, "admin");
        lists.AddMember("plates", family.Id, van.Id, "admin");
        Run(_control, $"INSERT INTO list_cooldowns (list_id, identity_id, camera_id, module, last_push_ms) VALUES ('{family.Id}', '{car.Id}', 'gate', 'plates', 1);");

        Assert.Equal([car.Id], identities.FindByKey("plates", "A123BC45").Select(identity => identity.Id));
        Assert.True(identities.Delete(car.Id));

        Assert.Equal([van.Id], lists.Members(family.Id).Select(member => member.IdentityId));
        Assert.Equal("0", Scalar(_control, "SELECT count(*) FROM list_cooldowns;"));
        Assert.Equal("0", Scalar(_control, "SELECT count(*) FROM identity_members;"));
        Assert.True(lists.Delete(family.Id));
        Assert.NotNull(identities.Get(van.Id));
        Assert.Empty(lists.ListsOf(van.Id));
    }

    [Fact]
    public void Replacing_an_objects_enrichments_of_a_module_and_kind_keeps_the_rest_and_returns_the_crops_no_longer_named()
    {
        var enrichments = new EnrichmentStore(_logs.Database, _logs.Time);
        AnObject("o");
        enrichments.Add(Read(enrichments, "o", "plates", crop: "old.jpg"));
        enrichments.Add(Read(enrichments, "o", "plates", crop: "kept.jpg"));
        enrichments.Add(Read(enrichments, "o", "faces", crop: "face.jpg"));

        IReadOnlyList<string> gone = enrichments.Replace("o", "plates", "plate", [Read(enrichments, "o", "plates", crop: "kept.jpg", version: "v2")]);

        Assert.Equal(["old.jpg"], gone);
        Assert.Equal(["v2"], enrichments.ForObject("o", "plates").Select(row => row.ModelVersion));
        Assert.Single(enrichments.ForObject("o", "faces"));
        Assert.Throws<ArgumentException>(() => enrichments.Replace("o", "plates", "plate", [Read(enrichments, "p", "plates")]));
    }

    [Fact]
    public void A_result_that_lands_after_its_object_was_purged_writes_no_row_and_its_crop_is_deleted()
    {
        var crops = new Crops();
        var enrichments = new EnrichmentStore(_logs.Database, _logs.Time, crops);
        AnObject("gone");
        Run(_logs.Database, "DELETE FROM objects WHERE id = 'gone';");

        Assert.False(enrichments.Add(Read(enrichments, "gone", "plates", crop: "late.jpg")));
        IReadOnlyList<string> orphans = enrichments.Replace("gone", "plates", "plate", [Read(enrichments, "gone", "plates", crop: "later.jpg")]);

        Assert.Equal("0", Scalar(_logs.Database, "SELECT count(*) FROM enrichments;"));
        Assert.Equal(["late.jpg"], crops.Deleted);
        Assert.Equal(["later.jpg"], orphans);
    }

    [Fact]
    public void A_child_row_cannot_hang_from_a_parent_of_another_module()
    {
        var identities = new IdentityStore(_control, _logs.Time);
        var lists = new ListStore(_control, _logs.Time);
        Identity face = identities.Create("faces", "person", "Ann", "admin");
        IdentityList plates = lists.Create("plates", "Banned")!;

        Assert.Null(identities.AddMember("plates", face.Id, "plate_text", "A1", "A1"));
        Assert.False(lists.AddMember("faces", plates.Id, face.Id, "admin"));
        Assert.Throws<SqliteException>(() => Run(_control, $"INSERT INTO identity_members (id, identity_id, module, member_kind, value, created_ms) VALUES ('m', '{face.Id}', 'plates', 'plate_text', 'A1', 1);"));
        Assert.Throws<SqliteException>(() => Run(_control, $"INSERT INTO list_members (list_id, identity_id, module, added_ms, added_by) VALUES ('{plates.Id}', '{face.Id}', 'plates', 1, 'a');"));
        Assert.Throws<SqliteException>(() => Run(_control, $"INSERT INTO list_cooldowns (list_id, identity_id, camera_id, module, last_push_ms) VALUES ('{plates.Id}', '{face.Id}', 'gate', 'faces', 1);"));
    }

    [Fact]
    public void The_cores_module_value_is_no_module_id()
    {
        Assert.DoesNotMatch("^[a-z][a-z0-9_]{0,31}$", Bullseye.Control.Domain.Modules.ModuleTableRules.Core);
    }

    [Fact]
    public void Tier2_usage_hours_past_what_is_shown_are_swept()
    {
        // Task 9: the dispatcher sweeps hourly; what the budget and the backlog read (Tier2JobStore.UsageKept) stays.
        var jobs = new Bullseye.Control.Host.Tier2.Tier2JobStore(_logs.Database, _logs.Time);
        jobs.RecordUsage("gate", "plates", 1, 2);
        _logs.Time.Advance(Bullseye.Control.Host.Tier2.Tier2JobStore.UsageKept);
        jobs.RecordUsage("gate", "plates", 1, 2);

        Assert.Equal(0, jobs.SweepUsage());
        _logs.Time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(1, jobs.SweepUsage());
        Assert.Single(jobs.Usage(LogsHarness.Start));
    }

    [Fact]
    public void Finished_reindex_runs_are_swept()
    {
        // Task 15: the dispatcher sweeps hourly with the event log's days; a run still going is kept whatever its age.
        Run(_control, """
            INSERT INTO reindex_runs (id, camera_id, module, from_ms, to_ms, model_version, state, requested_by, requested_ms) VALUES ('done', 'gate', 'plates', 1, 2, 'v1', 'done', 'Ann', 1);
            INSERT INTO reindex_runs (id, camera_id, module, from_ms, to_ms, model_version, state, requested_by, requested_ms) VALUES ('cancelled', 'gate', 'plates', 1, 2, 'v1', 'cancelled', 'Ann', 1);
            INSERT INTO reindex_runs (id, camera_id, module, from_ms, to_ms, model_version, state, requested_by, requested_ms) VALUES ('running', 'gate', 'plates', 1, 2, 'v1', 'running', 'Ann', 1);
            """);
        Run(_logs.Database, "INSERT INTO tier2_jobs (id, object_id, camera_id, module, klass, from_ms, to_ms, state, reindex_id, enqueued_ms) VALUES ('j', NULL, 'gate', 'plates', 'reindex', 1, 2, 'queued', 'running', 1);");
        using var directory = new TempDirectory();
        var grants = new Bullseye.Control.Host.Tier2.ReadGrants(directory.Path, _logs.Time, new NoAudit(), _logs.Meter);
        var runs = new Bullseye.Control.Host.Tier2.ReindexJobs(_control, _logs.Database, new Bullseye.Control.Host.Tier2.Tier2JobStore(_logs.Database, _logs.Time), grants,
            ModuleRegistry.Builtin().All, _logs.Time);

        Assert.Equal(0, runs.Sweep(LogsHarness.Start - DateTimeOffset.FromUnixTimeMilliseconds(0)));
        Assert.Equal(2, runs.Sweep(TimeSpan.FromDays(1)));
        Assert.Equal("running", Assert.Single(runs.List()).Id);
    }

    private sealed class NoAudit : Bullseye.Control.Host.Audit.IAuditLog
    {
        public void Write(Bullseye.Control.Host.Audit.AuditEntry entry)
        {
        }
    }

    private void AnObject(string id) =>
        Run(_logs.Database, $"INSERT INTO objects (id, camera_id, source, label, start_ms, updated_ms) VALUES ('{id}', 'gate', 'server_analytics', 'vehicle', 1, 1);");

    [Fact]
    public void The_logs_migration_runs_on_a_1d_database_and_keeps_its_rows()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(LogsHarness.Start);
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        using (LogDatabase old = LogDatabase.Open(path, time, NullLogger.Instance, [.. LogDatabase.Migrations.Take(13)]))
        {
            Run(old, "INSERT INTO objects (id, camera_id, source, label, start_ms, updated_ms) VALUES ('a', 'gate', 'server_analytics', 'vehicle', 1, 1);");
        }

        using LogDatabase database = LogDatabase.Open(path, time, NullLogger.Instance);

        Assert.Equal("1", Scalar(database, "SELECT count(*) FROM objects;"));
        Assert.Equal("3", Scalar(database, "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name IN ('enrichments', 'tier2_jobs', 'tier2_usage');"));
        Assert.Throws<SqliteException>(() => Run(database, "INSERT INTO tier2_jobs (id, camera_id, module, klass, from_ms, to_ms, state, enqueued_ms) VALUES ('j', 'gate', 'plates', 'soon', 1, 2, 'queued', 1);"));
    }

    [Fact]
    public void The_control_migration_runs_on_a_1d_database_and_keeps_its_rows()
    {
        using var directory = new TempDirectory();
        string path = Path.Combine(directory.Path, ControlDatabase.FileName);
        using (ControlDatabase old = ControlDatabase.Open(path, [.. ControlDatabase.Migrations.Take(23)]))
        {
            Run(old, "INSERT INTO settings (scope, json, updated_ms) VALUES ('global', '{}', 5);");
        }

        using ControlDatabase database = ControlDatabase.Open(path);

        Assert.Equal("1", Scalar(database, "SELECT count(*) FROM settings WHERE scope = 'global';"));
        Assert.Equal("7", Scalar(database, """
            SELECT count(*) FROM sqlite_master WHERE type = 'table'
            AND name IN ('identities', 'identity_members', 'lists', 'list_members', 'list_cooldowns', 'camera_stream_offsets', 'reindex_runs');
            """));
    }

    private static void Run(LogDatabase database, string sql)
    {
        using SqliteConnection connection = database.Connect();
        Execute(connection, sql);
    }

    private static void Run(ControlDatabase database, string sql)
    {
        using SqliteConnection connection = database.Connect();
        Execute(connection, sql);
    }

    private static string? Scalar(LogDatabase database, string sql)
    {
        using SqliteConnection connection = database.Connect();
        return Query(connection, sql);
    }

    private static string? Scalar(ControlDatabase database, string sql)
    {
        using SqliteConnection connection = database.Connect();
        return Query(connection, sql);
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // A test's own statements.
        command.CommandText = sql;
#pragma warning restore CA2100
        command.ExecuteNonQuery();
    }

    private static string? Query(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // A test's own statements.
        command.CommandText = sql;
#pragma warning restore CA2100
        return command.ExecuteScalar()?.ToString();
    }
}
