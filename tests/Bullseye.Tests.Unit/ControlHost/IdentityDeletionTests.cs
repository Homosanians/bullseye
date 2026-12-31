using System.Globalization;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Microsoft.Data.Sqlite;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Deleting a person removes their gallery, list rows, cooldowns, reviews, and every face of the sightings that named
/// or suggested them or that they were enrolled from (rows, vectors and crop files), rewrites those sightings' face events to "deleted
/// identity" with no crop, is written to the audit log as a start and an end, and is finished at start when a stop cut it short.
/// The never-deleted invariants: another person's samples, faces, reviews, list rows and cooldowns; the objects and every event; case
/// clips; another module's rows on the same objects; the audit log. Names, vectors and crops are synthetic.
/// </summary>
public sealed class IdentityDeletionTests : IDisposable
{
    private const string Module = "faces";
    private const string Name = "Person Xq";
    private const string Source = "server_analytics";
    private const string Kind = "face";

    /// <summary>The sightings of the person deleted: named, only suggested, and the one they were enrolled from.</summary>
    private static readonly string[] ItsSightings = ["namedA", "suggestA", "srcA"];

    private readonly LogsHarness _logs = new();
    private readonly ControlDatabase _control;
    private readonly EnrichmentCropStore _crops;
    private readonly IdentityStore _identities;
    private readonly ListStore _lists;
    private readonly FaceSampleStore _samples;
    private readonly FaceSightingStore _sightings;
    private readonly FaceCalibrationStore _verdicts;
    private readonly RecordedAudit _audit = new();
    private readonly IdentityDeletion _deletion;

    // The fixture: A (the one deleted) and B, both on Staff.
    private readonly Identity _a;
    private readonly Identity _b;
    private readonly IdentityList _staff;
    private readonly Identity _plates;

    public IdentityDeletionTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_logs.Directory.Path, ControlDatabase.FileName));
        _crops = new EnrichmentCropStore(_logs.Directory.Path, _logs.Loggers);
        _identities = new IdentityStore(_control, _logs.Time);
        _lists = new ListStore(_control, _logs.Time);
        _samples = new FaceSampleStore(_control, Module, _logs.Time, _crops, _logs.Database);
        _sightings = new FaceSightingStore(_logs.Database, _crops, Module);
        _verdicts = new FaceCalibrationStore(_control, _logs.Time);
        _deletion = NewDeletion();

        _a = _identities.Create(Module, "person", Name, "admin");
        _b = _identities.Create(Module, "person", "Person B", "admin");
        _plates = _identities.Create("plates", "plate", "Grey van", "admin");
        _identities.AddMember("plates", _plates.Id, "plate", "QX7KZ93", "QX7KZ93");
        _staff = _lists.Create(Module, "Staff")!;
        Assert.True(_lists.AddMember(Module, _staff.Id, _a.Id, "admin"));
        Assert.True(_lists.AddMember(Module, _staff.Id, _b.Id, "admin"));
        Cooldown(_a.Id, "door");
        Cooldown(_b.Id, "door");

        // A's sightings: one named, one only suggested, one A was enrolled from while it named nobody.
        Track("namedA", "door", named: _a.Id, claim: Claim.Named, person: _a);
        Track("suggestA", "yard", named: null, claim: Claim.Suggested, person: _a);
        Track("srcA", "porch", named: null, claim: Claim.Unknown, person: null);
        // B's sighting, which A also has a sample from, and a stranger nobody named.
        Track("namedB", "door", named: _b.Id, claim: Claim.Named, person: _b);
        Track("otherU", "door", named: null, claim: Claim.Unknown, person: null);

        Sample(_a, "upload", null, null, seed: 21);
        Sample(_a, "sighting", "srcA", "porch", seed: 22);
        Sample(_a, "sighting", "namedB", "door", seed: 23);
        Sample(_b, "sighting", "namedB", "door", seed: 24);
        _verdicts.SetVerdict("namedA", _a.Id, "admin", FaceCalibrationStore.Right, 0.8);
        _verdicts.SetVerdict("namedB", _b.Id, "admin", FaceCalibrationStore.Right, 0.8);

        // Another module's rows on A's named track: a plate read, an appearance vector and a face row of a module that is not faces.
        var enrichments = new EnrichmentStore(_logs.Database, _logs.Time);
        Assert.True(enrichments.Add(new Enrichment(enrichments.NewId(), "namedA", "plates", "plate", "recorded", "lpr", "1", "{}", 0.9, "QX7KZ93", null,
            LogsHarness.Start, LogsHarness.Start)));
        Assert.True(enrichments.Add(new Enrichment(enrichments.NewId(), "namedA", "other", "face", "recorded", "x", "1", "{}", 0.5, null, null,
            LogsHarness.Start, LogsHarness.Start)));
        var vectors = new EmbeddingStore(_logs.Database, _logs.Time);
        Assert.True(vectors.Add(new Embedding(vectors.NewId(), "object", "namedA", "appearance", "body", "clip", "1", Vector(31), LogsHarness.Start)));

        // A case clip over A's named sighting.
        RunControl("""
            INSERT INTO cases (id, title, owner_name, created_ms, updated_ms) VALUES ('case1', 'Gate', 'admin', 1, 1);
            INSERT INTO case_clips (id, case_id, camera_id, stream, start_ms, end_ms, added_by, added_ms) VALUES ('clip1', 'case1', 'door', 'main', 0, 999999999999999, 'admin', 1);
            """);
    }

    public void Dispose()
    {
        _control.Dispose();
        _logs.Dispose();
    }

    private IdentityDeletion NewDeletion() => new(Module, "Face recognition", (Source, Kind), _control, _identities, _samples, _sightings, _logs.Events,
        _logs.Bus, _audit, _logs.Time);

    private static AuditEntry ByAdmin(string action, string description) => new(action, "done", "user", "u-admin", "admin", null, null, description, null);

    private enum Claim
    {
        Named,
        Suggested,
        Unknown,
    }

    private static float[] Vector(int seed) => [.. Enumerable.Range(0, 8).Select(n => (float)Math.Sin(seed + (n * 0.7)))];

    /// <summary>A person track with its own detection event, one face (row, vector under the same id, crop file) and its face event.</summary>
    private void Track(string objectId, string camera, string? named, Claim claim, Identity? person)
    {
        RunLogs($"""
            INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, updated_ms)
            VALUES ('det-{objectId}', 'server_analytics', 'detection', '{camera}', 'info', 1, 2, 'Person', 2);
            INSERT INTO objects (id, camera_id, source, label, start_ms, end_ms, event_id, updated_ms)
            VALUES ('{objectId}', '{camera}', 'server_analytics', 'person', 1, 2, 'det-{objectId}', 1);
            """);
        var enrichments = new EnrichmentStore(_logs.Database, _logs.Time);
        string face = enrichments.NewId();
        string crop = _crops.Write(Module, camera, LogsHarness.Start, face, [0xFF, 0xD8, 0x01, 0xFF, 0xD9]);
        Assert.True(enrichments.Add(new Enrichment(face, objectId, Module, Kind, "recorded", "face_embed", "v1", """{"quality":0.8,"size_px":120}""", 0.8,
            named, crop, LogsHarness.Start, LogsHarness.Start)));
        var vectors = new EmbeddingStore(_logs.Database, _logs.Time);
        Assert.True(vectors.Add(new Embedding(face, "object", objectId, Module, Kind, "face_embed", "v1", Vector(objectId.Length), LogsHarness.Start)));

        var data = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [EnrichmentIngest.ObjectData] = objectId,
            [EnrichmentIngest.EnrichmentData] = face,
            [EnrichmentIngest.ModelData] = "face_embed",
            [EnrichmentIngest.ModelVersionData] = "v1",
            [EnrichmentIngest.ListsData] = "[]",
        };
        if (claim == Claim.Named && person is not null)
        {
            data[FaceIngest.IdentityData] = person.Id;
            data[FaceIngest.NameData] = person.Name!;
            data[FaceIngest.MethodData] = "face";
            data[EnrichmentIngest.ConfidenceData] = "0.820";
            data[FaceIngest.WordData] = "likely";
            data[EnrichmentIngest.ListsData] = JsonSerializer.Serialize(new[] { _staff.Id });
            data[EnrichmentIngest.ListIdentitiesData] = JsonSerializer.Serialize(new Dictionary<string, string> { [_staff.Id] = person.Id });
        }
        else
        {
            data[FaceIngest.UnknownData] = "true";
        }

        if (claim == Claim.Suggested && person is not null)
        {
            data[FaceIngest.SuggestionData] = $$"""{"identityId":"{{person.Id}}","name":"{{person.Name}}","confidence":0.47,"method":"face crops + body"}""";
        }

        _logs.Events.Insert(new Bullseye.Control.Domain.Events.BoxEvent(EnrichmentIngest.EventIdOf(Module, objectId), Source, Kind, camera,
            Bullseye.Control.Domain.Events.EventSeverity.Info, LogsHarness.Start, LogsHarness.Start.AddSeconds(5), "Face recognition: face", data));
    }

    private void Sample(Identity person, string source, string? fromObject, string? camera, int seed)
    {
        string crop = _crops.Write(Module + FaceCropStore.GallerySuffix, person.Id, LogsHarness.Start, "s" + seed.ToString(CultureInfo.InvariantCulture),
            [0xFF, 0xD8, (byte)seed, 0xFF, 0xD9]);
        FaceSample sample = _samples.Add(person.Id, crop, source, fromObject, 0.8, "face_embed", "v1", Vector(seed), "admin")!;
        if (camera is not null)
        {
            RunControl($"UPDATE faces_samples SET camera_id = '{camera}' WHERE id = '{sample.Id}';");
        }
    }

    private void Cooldown(string identity, string camera) => RunControl($"""
        INSERT INTO list_cooldowns (list_id, identity_id, camera_id, module, last_push_ms) VALUES ('{_staff.Id}', '{identity}', '{camera}', 'faces', 1);
        """);

    private Dictionary<string, string> EventData(string objectId) => _logs.Events.Find(EnrichmentIngest.EventIdOf(Module, objectId))!.Data
        .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

    private long Logs(string sql) => Convert.ToInt64(ScalarLogs(sql), CultureInfo.InvariantCulture);

    private long Control(string sql) => _control.Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    });

    private void Delete() => Assert.True(_deletion.Delete(_a.Id, ByAdmin));

    [Fact]
    public void After_delete_no_row_or_file_names_the_identity()
    {
        Delete();

        // Every table of both databases, every text and blob column, is searched for the id and the name; only the audit log may say them.
        Assert.DoesNotContain(Mentions(_logs.Database.Connect, [_a.Id, Name]), place => !place.StartsWith("audit.", StringComparison.Ordinal));
        Assert.Empty(MentionsInControl([_a.Id, Name]));
        Assert.DoesNotContain(Directory.EnumerateFileSystemEntries(_crops.Folder, "*", SearchOption.AllDirectories),
            path => path.Contains(_a.Id, StringComparison.Ordinal));
    }

    [Fact]
    public void After_delete_no_crop_enrichment_or_vector_of_its_sightings_remains()
    {
        string[] crops = [.. ItsSightings.Select(id => _sightings.Crop(Module, EventData(id)[EnrichmentIngest.EnrichmentData])!.Value.CropRef!)];

        Delete();

        foreach (string objectId in ItsSightings)
        {
            Assert.Equal(0, Logs($"SELECT count(*) FROM enrichments WHERE object_id = '{objectId}' AND module = 'faces';"));
            Assert.Equal(0, Logs($"SELECT count(*) FROM embeddings WHERE owner_id = '{objectId}' AND module = 'faces';"));
        }

        Assert.All(crops, crop => Assert.False(File.Exists(Path.Combine(_crops.Folder, crop))));
        Assert.Equal(0, Control($"SELECT count(*) FROM faces_samples WHERE identity_id = '{_a.Id}';"));
        Assert.False(Directory.Exists(Path.Combine(_crops.Folder, Module + FaceCropStore.GallerySuffix, _a.Id)));
    }

    [Fact]
    public void After_delete_its_sightings_appear_in_no_unknown_group()
    {
        Delete();

        HashSet<string> grouped = [.. _sightings.Unknown(Module, 4000).Rows.Select(row => row.ObjectId)];
        Assert.DoesNotContain("namedA", grouped);
        Assert.DoesNotContain("suggestA", grouped);
        Assert.DoesNotContain("srcA", grouped);
        Assert.Contains("otherU", grouped);
    }

    [Fact]
    public void The_events_it_rewrites_are_corrections_of_the_past_in_the_journal()
    {
        long before = _logs.Events.Changes().Last;

        Delete();

        Assert.Empty(_logs.Events.ChangedAfter(before, 100, live: true).Items);
        Assert.Equal(ItsSightings.Select(id => EnrichmentIngest.EventIdOf(Module, id)).Order(StringComparer.Ordinal),
            _logs.Events.ChangedAfter(before, 100, live: false).Items.Select(item => item.Event.Id).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Events_of_its_sightings_remain_as_deleted_identity_without_a_crop()
    {
        long events = Logs("SELECT count(*) FROM events;");

        Delete();

        Assert.Equal(events, Logs("SELECT count(*) FROM events;"));
        foreach (string objectId in ItsSightings)
        {
            Dictionary<string, string> data = EventData(objectId);
            Assert.Equal("true", data[IdentityDeletion.DeletedData]);
            Assert.Equal(objectId, data[EnrichmentIngest.ObjectData]);
            Assert.Equal("[]", data[EnrichmentIngest.ListsData]);
            foreach (string gone in new[]
            {
                FaceIngest.IdentityData, FaceIngest.NameData, FaceIngest.SuggestionData, FaceIngest.MethodData, FaceIngest.WordData,
                EnrichmentIngest.ConfidenceData, EnrichmentIngest.EnrichmentData, EnrichmentIngest.ListIdentitiesData, FaceIngest.UnknownData,
            })
            {
                Assert.False(data.ContainsKey(gone), $"{objectId} keeps {gone}");
            }
        }

        // The track's own detection event is not touched.
        Assert.Equal(3, Logs("SELECT count(*) FROM events WHERE kind = 'detection' AND id IN ('det-namedA', 'det-suggestA', 'det-srcA');"));
    }

    [Fact]
    public async Task A_delete_interrupted_after_the_sightings_step_resumes_on_start()
    {
        // The faces go, then the first event rewrite fails: the stop leaves the person and their events.
        RunLogs("CREATE TRIGGER injected BEFORE UPDATE ON events BEGIN SELECT RAISE(ABORT, 'injected'); END;");
        Assert.ThrowsAny<SqliteException>(() => _deletion.Delete(_a.Id, ByAdmin));
        Assert.Equal([_a.Id], _deletion.Pending());
        Assert.NotNull(_identities.Get(_a.Id));
        RunLogs("DROP TRIGGER injected;");

        // A restart: a new deletion over the same databases, run by the start-up service.
        IdentityDeletion restarted = NewDeletion();
        await new IdentityDeletionResume(restarted, _logs.Loggers).StartAsync(CancellationToken.None);

        Assert.Empty(restarted.Pending());
        Assert.Null(_identities.Get(_a.Id));
        Assert.Equal("true", EventData("suggestA")[IdentityDeletion.DeletedData]);
        Assert.Empty(MentionsInControl([_a.Id, Name]));
        Assert.Equal(["identity_delete_started", "identity_deleted"], _audit.Entries.Select(entry => entry.Action));
        Assert.Equal(("system", IdentityDeletion.SystemActor), (_audit.Entries[1].ActorKind, _audit.Entries[1].ActorName));
    }

    [Fact]
    public async Task A_delete_interrupted_after_the_events_step_resumes_on_start()
    {
        RunControl("CREATE TRIGGER injected BEFORE DELETE ON faces_samples BEGIN SELECT RAISE(ABORT, 'injected'); END;");
        Assert.ThrowsAny<SqliteException>(() => _deletion.Delete(_a.Id, ByAdmin));
        Assert.Equal("true", EventData("namedA")[IdentityDeletion.DeletedData]);
        Assert.Equal(3, _samples.Samples(_a.Id).Count);
        RunControl("DROP TRIGGER injected;");

        IdentityDeletion restarted = NewDeletion();
        await new IdentityDeletionResume(restarted, _logs.Loggers).StartAsync(CancellationToken.None);

        Assert.Empty(restarted.Pending());
        Assert.Null(_identities.Get(_a.Id));
        Assert.Empty(_samples.Samples(_a.Id));
        Assert.DoesNotContain(_lists.Members(_staff.Id), member => member.IdentityId == _a.Id);
        Assert.Equal(1, _audit.Entries.Count(entry => entry.Action == "identity_deleted"));
    }

    [Fact]
    public void Another_persons_samples_faces_reviews_list_row_and_cooldown_stay()
    {
        Delete();

        Assert.Single(_samples.Samples(_b.Id));
        Assert.NotNull(_identities.Get(_b.Id));
        Assert.Equal(1, Control($"SELECT count(*) FROM faces_verdicts WHERE identity_id = '{_b.Id}';"));
        Assert.Equal(1, Control($"SELECT count(*) FROM list_cooldowns WHERE identity_id = '{_b.Id}';"));
        Assert.Equal([_b.Id], _lists.Members(_staff.Id).Select(member => member.IdentityId));
        Assert.Equal(1, Control($"SELECT count(*) FROM lists WHERE id = '{_staff.Id}';"));
        Assert.Contains("otherU", _sightings.Unknown(Module, 4000).Rows.Select(row => row.ObjectId));
    }

    [Fact]
    public void A_track_another_person_named_keeps_its_face_even_with_a_sample_of_the_deleted_person_from_it()
    {
        Dictionary<string, string> before = EventData("namedB");
        string crop = _sightings.Crop(Module, before[EnrichmentIngest.EnrichmentData])!.Value.CropRef!;

        Delete();

        Assert.Equal(1, Logs($"SELECT count(*) FROM enrichments WHERE object_id = 'namedB' AND module = 'faces' AND search_key = '{_b.Id}';"));
        Assert.Equal(1, Logs("SELECT count(*) FROM embeddings WHERE owner_id = 'namedB' AND module = 'faces';"));
        Assert.True(File.Exists(Path.Combine(_crops.Folder, crop)));
        Assert.Equal(before, EventData("namedB"));
    }

    [Fact]
    public void Objects_events_case_clips_and_other_modules_rows_stay()
    {
        long objects = Logs("SELECT count(*) FROM objects;");
        long events = Logs("SELECT count(*) FROM events;");

        Delete();

        Assert.Equal(objects, Logs("SELECT count(*) FROM objects;"));
        Assert.Equal(events, Logs("SELECT count(*) FROM events;"));
        Assert.Equal(1, Control("SELECT count(*) FROM cases WHERE id = 'case1';"));
        Assert.Equal(1, Control("SELECT count(*) FROM case_clips WHERE id = 'clip1';"));
        Assert.Equal(1, Logs("SELECT count(*) FROM enrichments WHERE object_id = 'namedA' AND module = 'plates';"));
        Assert.Equal(1, Logs("SELECT count(*) FROM enrichments WHERE object_id = 'namedA' AND module = 'other';"));
        Assert.Equal(1, Logs("SELECT count(*) FROM embeddings WHERE owner_id = 'namedA' AND module = 'appearance';"));
        Assert.NotNull(_identities.Get(_plates.Id));
        Assert.Single(_identities.Members(_plates.Id));
    }

    [Fact]
    public void The_audit_log_gets_one_start_and_one_end_row_and_its_old_rows_stay()
    {
        RunLogs("INSERT INTO audit (at_ms, actor_kind, actor_name, action, outcome, description) VALUES (1, 'user', 'admin', 'identity_changed', 'done', 'An old row.');");
        long audit = Logs("SELECT count(*) FROM audit;");

        Delete();

        Assert.Equal(["identity_delete_started", "identity_deleted"], _audit.Entries.Select(entry => entry.Action));
        Assert.All(_audit.Entries, entry => Assert.Equal(("user", "admin"), (entry.ActorKind, entry.ActorName)));
        Assert.Equal(audit, Logs("SELECT count(*) FROM audit;"));
        Assert.Equal(1, Logs("SELECT count(*) FROM audit WHERE description = 'An old row.';"));
    }

    [Fact]
    public void Deleting_again_touches_nothing()
    {
        Delete();
        Dictionary<string, long> logs = Counts(_logs.Database.Connect);
        Dictionary<string, long> control = ControlCounts();
        string[] files = [.. Directory.EnumerateFiles(_crops.Folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];

        Assert.False(_deletion.Delete(_a.Id, ByAdmin));

        Assert.Equal(logs, Counts(_logs.Database.Connect));
        Assert.Equal(control, ControlCounts());
        Assert.Equal(files, Directory.EnumerateFiles(_crops.Folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
        Assert.Equal(2, _audit.Entries.Count);
    }

    [Fact]
    public void After_delete_neither_database_file_nor_its_log_holds_the_id_or_the_name()
    {
        // SQLite reads cannot see a replaced page left in the file or its write-ahead log: the bytes on the disk are read.
        Delete();

        string[] files =
        [
            Path.Combine(_logs.Directory.Path, ControlDatabase.FileName),
            Path.Combine(_logs.Directory.Path, ControlDatabase.FileName + "-wal"),
            Path.Combine(_logs.Directory.Path, LogDatabase.FileName),
            Path.Combine(_logs.Directory.Path, LogDatabase.FileName + "-wal"),
        ];
        foreach (string file in files.Where(File.Exists))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            byte[] bytes = copy.ToArray();
            Assert.True(bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes(_a.Id)) < 0, $"{Path.GetFileName(file)} holds the id");
            Assert.True(bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes(Name)) < 0, $"{Path.GetFileName(file)} holds the name");
        }
    }

    [Fact]
    public void A_face_named_while_the_delete_runs_is_taken_too()
    {
        // A face job decided against the gallery before the person went lands as the person goes: its name is taken by the same delete.
        _samples.Changed += () =>
        {
            if (!Directory.Exists(Path.Combine(_crops.Folder, Module, "gate")))
            {
                Track("lateA", "gate", named: _a.Id, claim: Claim.Named, person: _a);
            }
        };

        Delete();

        Assert.Equal(0, Logs("SELECT count(*) FROM enrichments WHERE object_id = 'lateA' AND module = 'faces';"));
        Assert.Equal("true", EventData("lateA")[IdentityDeletion.DeletedData]);
        Assert.DoesNotContain(Mentions(_logs.Database.Connect, [_a.Id, Name]), place => !place.StartsWith("audit.", StringComparison.Ordinal));
        Assert.Empty(_deletion.Pending());
    }

    private int Logged(string words) => _logs.Logs.Lines.Count(line => line.Message.Contains(words, StringComparison.Ordinal));

    [Fact]
    public void A_delete_that_keeps_failing_is_logged_once_as_it_fails_and_once_as_it_clears()
    {
        // PR 486 re-review: the minute's try does not log the same failure every minute.
        RunControl("CREATE TRIGGER injected BEFORE DELETE ON faces_samples BEGIN SELECT RAISE(ABORT, 'injected'); END;");
        Assert.ThrowsAny<SqliteException>(() => _deletion.Delete(_a.Id, ByAdmin));
        var resume = new IdentityDeletionResume(NewDeletion(), _logs.Loggers);

        resume.Tick();
        resume.Tick();
        resume.Tick();
        Assert.Equal(1, Logged("did not finish"));

        RunControl("DROP TRIGGER injected;");
        resume.Tick();
        resume.Tick();

        Assert.Equal(1, Logged("did not finish"));
        Assert.Equal(1, Logged("has finished after failing"));
        Assert.Empty(NewDeletion().Pending());
    }

    [Fact]
    public void A_delete_whose_log_stays_busy_warns_once_after_ten_tries()
    {
        // PR 486 re-review: a delete left pending by a busy log (each try answers false) is said once, past ten tries, never every minute.
        using SqliteConnection reader = _logs.Database.Connect();
        using SqliteTransaction snapshot = reader.BeginTransaction(deferred: true);
        using (SqliteCommand read = reader.CreateCommand())
        {
            read.Transaction = snapshot;
            read.CommandText = "SELECT count(*) FROM events;";
            read.ExecuteScalar();
        }

        Delete();
        var resume = new IdentityDeletionResume(NewDeletion(), _logs.Loggers);
        for (int tries = 0; tries < 10; tries++)
        {
            resume.Tick();
        }

        Assert.Equal(0, Logged("still pending"));
        resume.Tick();
        resume.Tick();
        resume.Tick();

        Assert.Equal(1, Logged("still pending"));
        Assert.Equal([_a.Id], NewDeletion().Pending());
    }

    [Fact]
    public void A_try_that_never_waits_leaves_the_connections_busy_timeout_as_it_was()
    {
        // PR 486 re-review: the pooled connection goes back to the pool with the wait it came with.
        string path = Path.Combine(_logs.Directory.Path, "pool.sqlite");
        string text = $"Data Source={path};Pooling=True";
        SqliteConnection Connect()
        {
            var connection = new SqliteConnection(text);
            connection.Open();
            return connection;
        }

        using (SqliteConnection first = Connect())
        using (SqliteCommand setup = first.CreateCommand())
        {
            setup.CommandText = "PRAGMA journal_mode = WAL; PRAGMA busy_timeout = 1234; CREATE TABLE t (x); INSERT INTO t VALUES (1);";
            setup.ExecuteNonQuery();
        }

        Assert.True(Bullseye.Control.Host.Store.WalCheckpoint.TryOnce(Connect));

        using SqliteConnection after = Connect();
        using SqliteCommand read = after.CreateCommand();
        read.CommandText = "PRAGMA busy_timeout;";
        Assert.Equal(1234L, Convert.ToInt64(read.ExecuteScalar(), CultureInfo.InvariantCulture));
        SqliteConnection.ClearPool(after);
    }

    [Fact]
    public void A_log_a_reader_holds_leaves_the_delete_pending_until_it_can_be_emptied()
    {
        // PR 486 review: the person's data is gone, but the delete is not finished (no end row) while the log still holds old pages.
        using (SqliteConnection reader = _logs.Database.Connect())
        using (SqliteTransaction snapshot = reader.BeginTransaction(deferred: true))
        {
            using (SqliteCommand read = reader.CreateCommand())
            {
                read.Transaction = snapshot;
                read.CommandText = "SELECT count(*) FROM events;";
                read.ExecuteScalar();
            }

            Delete();

            Assert.Null(_identities.Get(_a.Id));
            Assert.Equal([_a.Id], _deletion.Pending());
            Assert.DoesNotContain(_audit.Entries, entry => entry.Action == "identity_deleted");
        }

        Assert.Equal(1, NewDeletion().Resume());

        Assert.Empty(_deletion.Pending());
        Assert.Equal(["identity_delete_started", "identity_deleted"], _audit.Entries.Select(entry => entry.Action));
    }

    [Fact]
    public void A_link_inside_the_persons_gallery_folder_is_never_followed()
    {
        // PR 486 review: a link under the gallery folder points outside it; the empty-folder walk neither enters nor removes through it.
        string outside = Path.Combine(_logs.Directory.Path, "outside");
        Directory.CreateDirectory(Path.Combine(outside, "empty"));
        File.WriteAllBytes(Path.Combine(outside, "keep.jpg"), [1]);
        string gallery = Path.Combine(_crops.Folder, Module + FaceCropStore.GallerySuffix, _a.Id);
        Link(Path.Combine(gallery, "2026-11-30"), outside);

        Delete();

        Assert.True(Directory.Exists(Path.Combine(outside, "empty")));
        Assert.True(File.Exists(Path.Combine(outside, "keep.jpg")));
    }

    [Fact]
    public void A_stop_after_the_person_went_and_before_their_files_leaves_no_gallery_folder_after_the_resume()
    {
        // PR 486 review: the person's rows committed and the process stopped before the files went: the resume takes the id's folder.
        Identity c = _identities.Create(Module, "person", "Person C", "admin");
        Sample(c, "upload", null, null, seed: 41);
        string gallery = Path.Combine(_crops.Folder, Module + FaceCropStore.GallerySuffix, c.Id);
        Assert.True(Directory.Exists(gallery));
        RunControl($"""
            DELETE FROM faces_samples WHERE identity_id = '{c.Id}';
            DELETE FROM identities WHERE id = '{c.Id}';
            INSERT INTO faces_identity_deletions (identity_id, started_ms, step) VALUES ('{c.Id}', 1, 'person');
            """);

        Assert.Equal(1, NewDeletion().Resume());

        Assert.False(Directory.Exists(gallery));
        Assert.True(Directory.Exists(Path.Combine(_crops.Folder, Module + FaceCropStore.GallerySuffix, _a.Id)));
    }

    [Fact]
    public void The_rewritten_events_are_told_quietly()
    {
        var told = new List<Bullseye.Control.Domain.Events.EventChange>();
        using IDisposable subscription = _logs.Bus.Subscribe("test", (change, _) =>
        {
            lock (told)
            {
                told.Add(change);
                Monitor.PulseAll(told);
            }

            return ValueTask.CompletedTask;
        });

        Delete();
        var marker = LogsHarness.Event("marker", LogsHarness.Start);
        _logs.Bus.Publish(new Bullseye.Control.Domain.Events.EventChange(marker, Bullseye.Control.Domain.Events.EventPhase.Started));
        lock (told)
        {
            DateTime limit = DateTime.UtcNow.AddSeconds(10);
            while (!told.Any(change => change.Event.Id == "marker"))
            {
                Assert.True(Monitor.Wait(told, limit - DateTime.UtcNow), "The bus did not deliver.");
            }
        }

        string[] faces = [.. ItsSightings.Select(id => EnrichmentIngest.EventIdOf(Module, id))];
        Bullseye.Control.Domain.Events.EventChange[] rewritten = [.. told.Where(change => faces.Contains(change.Event.Id))];
        Assert.Equal(faces.Order(StringComparer.Ordinal), rewritten.Select(change => change.Event.Id).Distinct().Order(StringComparer.Ordinal));
        Assert.All(rewritten, change =>
        {
            Assert.True(change.Quiet);
            Assert.Equal(Bullseye.Control.Domain.Events.EventPhase.Updated, change.Phase);
            Assert.Equal("true", change.Event.Data[IdentityDeletion.DeletedData]);
        });
    }

    /// <summary>A link at <paramref name="path"/> to the folder <paramref name="target"/>: a junction on Windows, a symbolic link elsewhere.</summary>
    internal static void Link(string path, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (OperatingSystem.IsWindows())
        {
            using var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{path}\" \"{target}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            })!;
            mklink.WaitForExit();
            Assert.Equal(0, mklink.ExitCode);
        }
        else
        {
            Directory.CreateSymbolicLink(path, target);
        }
    }

    [Fact]
    public void After_a_resumed_delete_the_id_is_no_person_and_has_no_data()
    {
        RunControl("CREATE TRIGGER injected BEFORE DELETE ON faces_samples BEGIN SELECT RAISE(ABORT, 'injected'); END;");
        Assert.ThrowsAny<SqliteException>(() => _deletion.Delete(_a.Id, ByAdmin));
        RunControl("DROP TRIGGER injected;");
        Assert.True(_deletion.HasData(_a.Id));

        Assert.Equal(1, NewDeletion().Resume());

        var readers = new FaceReaders(FacesApiTests.FacesAvailable().Find(Module)!, identities: _identities, samples: _samples, sightings: _sightings);
        Assert.False(readers.IsPerson(_a.Id));
        Assert.True(readers.IsPerson(_b.Id));
        Assert.False(_deletion.HasData(_a.Id));
    }

    [Fact]
    public void Its_cameras_are_every_camera_its_data_is_on()
    {
        // The upload has no known camera (null); the sample from B's track is on the door, as is A's named sighting.
        Assert.Equal(new string?[] { null, "door", "porch", "yard" }, _deletion.Cameras(_a.Id).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Another_modules_identity_is_never_deleted()
    {
        Assert.False(_deletion.Delete(_plates.Id, ByAdmin));

        Assert.NotNull(_identities.Get(_plates.Id));
        Assert.Empty(_deletion.Pending());
        Assert.Empty(_audit.Entries);
    }

    /// <summary>The audit entries written, in order.</summary>
    private sealed class RecordedAudit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public void Write(AuditEntry entry)
        {
            lock (Entries)
            {
                Entries.Add(entry);
            }
        }
    }

    /// <summary>Every <c>table.column</c> of the database whose text or blob holds one of <paramref name="needles"/>.</summary>
    internal static List<string> Mentions(Func<SqliteConnection> connect, IReadOnlyList<string> needles)
    {
        using SqliteConnection connection = connect();
        return Mentions(connection, null, needles);
    }

    private List<string> MentionsInControl(IReadOnlyList<string> needles) =>
        _control.Write((connection, transaction) => Mentions(connection, transaction, needles));

    internal static List<string> Mentions(SqliteConnection connection, SqliteTransaction? transaction, IReadOnlyList<string> needles)
    {
        var found = new List<string>();
        foreach (string table in Tables(connection, transaction))
        {
            using SqliteCommand select = connection.CreateCommand();
            select.Transaction = transaction;
#pragma warning disable CA2100 // Table names read from sqlite_master.
            select.CommandText = $"SELECT * FROM \"{table}\";";
#pragma warning restore CA2100
            using SqliteDataReader reader = select.ExecuteReader();
            while (reader.Read())
            {
                for (int column = 0; column < reader.FieldCount; column++)
                {
                    string? text = reader.IsDBNull(column) ? null : reader.GetValue(column) switch
                    {
                        string value => value,
                        byte[] blob => Encoding.UTF8.GetString(blob),
                        _ => null,
                    };
                    if (text is not null && needles.Any(needle => text.Contains(needle, StringComparison.Ordinal)))
                    {
                        found.Add($"{table}.{reader.GetName(column)}");
                    }
                }
            }
        }

        return [.. found.Distinct(StringComparer.Ordinal)];
    }

    private static List<string> Tables(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name;";
        var tables = new List<string>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            tables.Add(reader.GetString(0));
        }

        return tables;
    }

    private static Dictionary<string, long> Counts(SqliteConnection connection, SqliteTransaction? transaction)
    {
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (string table in Tables(connection, transaction))
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
#pragma warning disable CA2100 // Table names read from sqlite_master.
            command.CommandText = $"SELECT count(*) FROM \"{table}\";";
#pragma warning restore CA2100
            counts[table] = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        return counts;
    }

    private static Dictionary<string, long> Counts(Func<SqliteConnection> connect)
    {
        using SqliteConnection connection = connect();
        return Counts(connection, null);
    }

    private Dictionary<string, long> ControlCounts() => _control.Write((connection, transaction) => Counts(connection, transaction));

    private void RunControl(string sql) => _control.Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    });

    private void RunLogs(string sql)
    {
        using SqliteConnection connection = _logs.Database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private object? ScalarLogs(string sql)
    {
        using SqliteConnection connection = _logs.Database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
