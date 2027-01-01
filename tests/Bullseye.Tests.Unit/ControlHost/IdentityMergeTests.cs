using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Microsoft.Data.Sqlite;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Merging person B into person A. A keeps its id and name; B's samples (the best <see cref="FaceSampleStore.MostPerIdentity"/>
/// kept), list rows, cooldowns, reviews, faces, events and saved filters become A's; B goes; one audit row. Interrupted after any step, a
/// second run finishes it. The never-changed invariants: another person's rows (one whose id starts with B's too), footage and events (the
/// count), case clips, another module's rows, and the audit log. Names, vectors and crops are synthetic.
/// </summary>
public sealed class IdentityMergeTests : IDisposable
{
    private const string Module = "faces";
    private const string Source = "server_analytics";
    private const string Kind = "face";
    private const string NameA = "Person Xa", NameB = "Person Xb";

    private readonly LogsHarness _logs = new();
    private readonly ControlDatabase _control;
    private readonly EnrichmentCropStore _crops;
    private readonly IdentityStore _identities;
    private readonly ListStore _lists;
    private readonly FaceSampleStore _samples;
    private readonly FaceSightingStore _sightings;
    private readonly FaceCalibrationStore _verdicts;
    private readonly FilterStore _filters;
    private readonly FaceDecisionGate _gate = new();
    private readonly RecordedAudit _audit = new();

    // A absorbs B. C and the decoy (whose id starts with B's) are other people; the plate is another module's identity.
    private readonly Identity _a;
    private readonly Identity _b;
    private readonly Identity _c;
    private readonly Identity _decoy;
    private readonly Identity _plates;
    private readonly IdentityList _staff;
    private readonly IdentityList _visitors;
    private readonly IdentityList _gateList;
    private readonly string _onlyB, _bothAB, _onlyC, _unreadable;

    public IdentityMergeTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_logs.Directory.Path, ControlDatabase.FileName));
        _crops = new EnrichmentCropStore(_logs.Directory.Path, _logs.Loggers);
        _identities = new IdentityStore(_control, _logs.Time);
        _lists = new ListStore(_control, _logs.Time);
        _samples = new FaceSampleStore(_control, Module, _logs.Time, _crops, _logs.Database, _identities);
        _sightings = new FaceSightingStore(_logs.Database, _crops, Module);
        _verdicts = new FaceCalibrationStore(_control, _logs.Time);
        _filters = new FilterStore(_control, _logs.Time);

        _a = _identities.Create(Module, "person", NameA, "admin");
        _b = _identities.Create(Module, "person", NameB, "admin");
        _c = _identities.Create(Module, "person", "Person Xc", "admin");
        RunControl($"INSERT INTO identities (id, module, kind, name, created_ms, created_by, updated_ms) VALUES ('{_b.Id}z', 'faces', 'person', 'Person Xd', 1, 'admin', 1);");
        _decoy = _identities.Get(_b.Id + "z")!;
        _plates = _identities.Create("plates", "plate", "Grey van", "admin");
        _identities.AddMember("plates", _plates.Id, "plate", "QX7KZ93", "QX7KZ93");

        _staff = _lists.Create(Module, "Staff")!;
        _visitors = _lists.Create(Module, "Visitors")!;
        _gateList = _lists.Create(Module, "Gate")!;
        foreach ((IdentityList list, Identity person) in new[] { (_staff, _a), (_staff, _b), (_staff, _c), (_visitors, _b), (_visitors, _decoy), (_gateList, _a) })
        {
            Assert.True(_lists.AddMember(Module, list.Id, person.Id, "admin"));
        }

        Cooldown(_staff, _a, "door", 1);
        Cooldown(_staff, _b, "door", 5);
        Cooldown(_visitors, _b, "yard", 3);
        Cooldown(_staff, _c, "door", 7);
        Cooldown(_visitors, _decoy, "yard", 2);

        Track("namedA", "door", _a, Claim.Named);
        Track("namedB", "door", _b, Claim.Named);
        Track("suggestB", "yard", _b, Claim.Suggested);
        Track("namedC", "door", _c, Claim.Named);
        Track("namedD", "porch", _decoy, Claim.Named);
        Track("otherU", "door", null, Claim.Unknown);

        Sample(_a, "upload", null, null, seed: 21, quality: 0.8);
        Sample(_a, "sighting", "namedA", "door", seed: 22, quality: 0.7);
        Sample(_b, "sighting", "namedB", "door", seed: 23, quality: 0.9);
        Sample(_b, "sighting", "suggestB", "yard", seed: 24, quality: 0.6);
        Sample(_c, "sighting", "namedC", "door", seed: 25, quality: 0.8);
        Sample(_decoy, "sighting", "namedD", "porch", seed: 26, quality: 0.8);

        _verdicts.SetVerdict("namedA", _a.Id, "admin", FaceCalibrationStore.Right, 0.8);
        _verdicts.SetVerdict("namedB", _b.Id, "admin", FaceCalibrationStore.Right, 0.8);
        _verdicts.SetVerdict("namedB", _a.Id, "admin", FaceCalibrationStore.Wrong, 0.4);
        _verdicts.SetVerdict("suggestB", _b.Id, "admin", FaceCalibrationStore.Right, 0.5);
        _verdicts.SetVerdict("namedC", _c.Id, "admin", FaceCalibrationStore.Right, 0.8);
        _verdicts.SetVerdict("namedD", _decoy.Id, "admin", FaceCalibrationStore.Right, 0.8);

        // Saved filters: one of B, one of A or B inside an any-of, one of C, and one this release cannot read that names B.
        _onlyB = Filter("Person B", [new IdentityMatchCondition([_b.Id])]);
        _bothAB = Filter("A or B", [new AnyOfCondition([[new IdentityMatchCondition([_a.Id, _b.Id])], [new IdentityMatchCondition([_decoy.Id])]])]);
        _onlyC = Filter("Person C", [new IdentityMatchCondition([_c.Id])]);
        _unreadable = Filter("Later", [new IdentityMatchCondition([_b.Id])]);
        RunControl($"UPDATE filters SET conditions = replace(conditions, '\"version\":1', '\"version\":99') WHERE id = '{_unreadable}';");

        // Another module's rows on B's named track, and a case clip over it.
        var enrichments = new EnrichmentStore(_logs.Database, _logs.Time);
        Assert.True(enrichments.Add(new Enrichment(enrichments.NewId(), "namedB", "plates", "plate", "recorded", "lpr", "1", "{}", 0.9, "QX7KZ93", null,
            LogsHarness.Start, LogsHarness.Start)));
        Assert.True(enrichments.Add(new Enrichment(enrichments.NewId(), "namedB", "other", "face", "recorded", "x", "1", "{}", 0.5, _b.Id, null,
            LogsHarness.Start, LogsHarness.Start)));
        var vectors = new EmbeddingStore(_logs.Database, _logs.Time);
        Assert.True(vectors.Add(new Embedding(vectors.NewId(), "object", "namedB", "appearance", "body", "clip", "1", Vector(31), LogsHarness.Start)));
        RunControl("""
            INSERT INTO cases (id, title, owner_name, created_ms, updated_ms) VALUES ('case1', 'Gate', 'admin', 1, 1);
            INSERT INTO case_clips (id, case_id, camera_id, stream, start_ms, end_ms, added_by, added_ms) VALUES ('clip1', 'case1', 'door', 'main', 0, 999999999999999, 'admin', 1);
            """);
        RunLogs($"INSERT INTO audit (at_ms, actor_kind, actor_name, action, outcome, target, description) VALUES (1, 'user', 'admin', 'identity_changed', 'done', 'identity:{_b.Id}', 'admin enrolled {{target}}.');");
    }

    public void Dispose()
    {
        _control.Dispose();
        _logs.Dispose();
    }

    private IdentityMerge NewMerge(IdentityDeletion? deletion = null) => new(Module, "Face recognition", (Source, Kind), _control, _identities, _samples,
        _sightings, _logs.Events, _logs.Bus, _audit, _logs.Time, _gate, deletion);

    private IdentityDeletion NewDeletion() => new(Module, "Face recognition", (Source, Kind), _control, _identities, _samples, _sightings, _logs.Events,
        _logs.Bus, _audit, _logs.Time, _gate);

    private static AuditEntry ByAdmin(string action, string description) => new(action, "done", "user", "u-admin", "admin", null, null, description, null);

    private void Merge() => Assert.Equal(IdentityMergeOutcome.Merged, NewMerge().Merge(_a.Id, _b.Id, ByAdmin));

    private enum Claim
    {
        Named,
        Suggested,
        Unknown,
    }

    private static float[] Vector(int seed) => [.. Enumerable.Range(0, 8).Select(n => (float)Math.Sin(seed + (n * 0.7)))];

    /// <summary>A person track with its detection event, one face (row, vector, crop file) and its face event, naming or suggesting the person.</summary>
    private void Track(string objectId, string camera, Identity? person, Claim claim)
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
            claim == Claim.Named ? person!.Id : null, crop, LogsHarness.Start, LogsHarness.Start)));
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
        if (claim == Claim.Named)
        {
            data[FaceIngest.IdentityData] = person!.Id;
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

        if (claim == Claim.Suggested)
        {
            data[FaceIngest.SuggestionData] = $$"""{"identityId":"{{person!.Id}}","name":"{{person.Name}}","confidence":0.47,"method":"face crops + body"}""";
        }

        _logs.Events.Insert(new Bullseye.Control.Domain.Events.BoxEvent(EnrichmentIngest.EventIdOf(Module, objectId), Source, Kind, camera,
            Bullseye.Control.Domain.Events.EventSeverity.Info, LogsHarness.Start, LogsHarness.Start.AddSeconds(5), "Face recognition: face", data));
    }

    private FaceSample Sample(Identity person, string source, string? fromObject, string? camera, int seed, double quality)
    {
        string crop = _crops.Write(Module + FaceCropStore.GallerySuffix, person.Id, LogsHarness.Start, "s" + seed.ToString(CultureInfo.InvariantCulture),
            [0xFF, 0xD8, (byte)seed, 0xFF, 0xD9]);
        FaceSample sample = _samples.Add(person.Id, crop, source, fromObject, quality, "face_embed", "v1", Vector(seed), "admin")!;
        if (camera is not null)
        {
            RunControl($"UPDATE faces_samples SET camera_id = '{camera}' WHERE id = '{sample.Id}';");
        }

        return sample;
    }

    private void Cooldown(IdentityList list, Identity person, string camera, long at) => RunControl($"""
        INSERT INTO list_cooldowns (list_id, identity_id, camera_id, module, last_push_ms) VALUES ('{list.Id}', '{person.Id}', '{camera}', 'faces', {at});
        """);

    private string Filter(string name, IReadOnlyList<FilterCondition> conditions) =>
        _filters.AddPublic("admin", name, new FilterConditions(conditions)).Filter!.Id;

    private Dictionary<string, string> EventData(string objectId) => _logs.Events.Find(EnrichmentIngest.EventIdOf(Module, objectId))!.Data
        .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

    private string Gallery(string identityId) => Path.Combine(_crops.Folder, Module + FaceCropStore.GallerySuffix, identityId);

    /// <summary>What a whole merge leaves, the same however many runs it took.</summary>
    private void AssertMerged()
    {
        Assert.Null(_identities.Get(_b.Id));
        Identity a = _identities.Get(_a.Id)!;
        Assert.Equal((NameA, _a.Created), (a.Name, a.Created));

        // The gallery: A's two and B's two, every crop in A's own folder and on disk; B's folder is gone.
        IReadOnlyList<FaceSample> gallery = _samples.Samples(_a.Id);
        Assert.Equal(4, gallery.Count);
        Assert.Equal([0.9, 0.8, 0.7, 0.6], gallery.Select(sample => sample.Quality));
        Assert.All(gallery, sample =>
        {
            Assert.StartsWith($"{Module}{FaceCropStore.GallerySuffix}/{_a.Id}/", sample.CropRef, StringComparison.Ordinal);
            Assert.NotNull(_crops.PathOf(sample.CropRef));
        });
        Assert.Empty(_samples.Samples(_b.Id));
        Assert.False(Directory.Exists(Gallery(_b.Id)));

        // Lists: the union, one row each.
        Assert.Equal(new[] { _a.Id, _c.Id }.Order(StringComparer.Ordinal), _lists.Members(_staff.Id).Select(member => member.IdentityId).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { _a.Id, _decoy.Id }.Order(StringComparer.Ordinal), _lists.Members(_visitors.Id).Select(member => member.IdentityId).Order(StringComparer.Ordinal));
        Assert.Equal([_a.Id], _lists.Members(_gateList.Id).Select(member => member.IdentityId));
        Assert.Equal(1, Control($"SELECT count(*) FROM list_members WHERE list_id = '{_staff.Id}' AND identity_id = '{_a.Id}';"));

        // Cooldowns: the later push kept, so A is not pushed again too soon.
        Assert.Equal(5, Control($"SELECT last_push_ms FROM list_cooldowns WHERE list_id = '{_staff.Id}' AND identity_id = '{_a.Id}' AND camera_id = 'door';"));
        Assert.Equal(3, Control($"SELECT last_push_ms FROM list_cooldowns WHERE list_id = '{_visitors.Id}' AND identity_id = '{_a.Id}' AND camera_id = 'yard';"));

        // Reviews: B's become A's; where A had its own on the same sighting, A's stays.
        Assert.Equal(3, Control($"SELECT count(*) FROM faces_verdicts WHERE identity_id = '{_a.Id}';"));
        Assert.Equal(1, Control($"SELECT count(*) FROM faces_verdicts WHERE identity_id = '{_a.Id}' AND sighting_id = 'namedB' AND verdict = 'wrong';"));

        // Faces and events: B's named face names A; the events name and suggest A, with A's name, and keep their lists.
        Assert.Equal(_a.Id, ScalarLogs("SELECT search_key FROM enrichments WHERE object_id = 'namedB' AND module = 'faces';"));
        Dictionary<string, string> named = EventData("namedB");
        Assert.Equal((_a.Id, NameA), (named[FaceIngest.IdentityData], named[FaceIngest.NameData]));
        Assert.Equal(JsonSerializer.Serialize(new[] { _staff.Id }), named[EnrichmentIngest.ListsData]);
        Assert.Equal(_a.Id, JsonSerializer.Deserialize<Dictionary<string, string>>(named[EnrichmentIngest.ListIdentitiesData])![_staff.Id]);
        Assert.Equal(("likely", "0.820"), (named[FaceIngest.WordData], named[EnrichmentIngest.ConfidenceData]));
        JsonNode suggestion = JsonNode.Parse(EventData("suggestB")[FaceIngest.SuggestionData])!;
        Assert.Equal((_a.Id, NameA), ((string)suggestion["identityId"]!, (string)suggestion["name"]!));

        // Saved filters: B is A now, once; C's and the unreadable one are as they were.
        Assert.Equal([_a.Id], IdentityMatchCondition.Named(_filters.Find(_onlyB)!.Conditions!.All));
        Assert.Equal(new[] { _a.Id, _decoy.Id }, IdentityMatchCondition.Named(_filters.Find(_bothAB)!.Conditions!.All));
        Assert.Equal([_c.Id], IdentityMatchCondition.Named(_filters.Find(_onlyC)!.Conditions!.All));
        Assert.Null(_filters.Find(_unreadable)!.Conditions);

        // B's id is left in no row, but in the old audit row and the filter this release cannot read; never by a pattern (the decoy).
        Assert.Equal(["filters.conditions"], Naming(ControlConnect, _b.Id));
        Assert.Equal(["audit.target", "enrichments.search_key"], Naming(_logs.Database.Connect, _b.Id));
        Assert.Equal(_b.Id, ScalarLogs("SELECT search_key FROM enrichments WHERE object_id = 'namedB' AND module = 'other';"));
        Assert.Equal(1, Control($"SELECT count(*) FROM filters WHERE id = '{_unreadable}' AND instr(conditions, '{_b.Id}\"') > 0;"));

        // One audit row, about A, with B as a merged person.
        AuditEntry merged = Assert.Single(_audit.Entries);
        Assert.Equal(("identity_merged", AuditTargets.Identity(_a.Id)), (merged.Action, merged.Target));
        Assert.Contains("a merged person", merged.Description, StringComparison.Ordinal);
        Assert.Contains(AuditTargets.Placeholder, merged.Description, StringComparison.Ordinal);
        Assert.DoesNotContain(NameB, merged.Description, StringComparison.Ordinal);
        Assert.DoesNotContain(_b.Id, merged.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void A_merge_moves_everything_of_B_to_A_and_removes_B()
    {
        Merge();

        AssertMerged();
    }

    [Fact]
    public void Over_the_gallery_limit_the_best_samples_are_kept_and_the_dropped_crops_go()
    {
        Identity p = _identities.Create(Module, "person", "Person Xp", "admin");
        Identity q = _identities.Create(Module, "person", "Person Xq", "admin");
        List<FaceSample> ps = [.. Enumerable.Range(0, 15).Select(n => Sample(p, "upload", null, null, seed: 100 + n, quality: 0.50 + (n * 0.01)))];
        List<FaceSample> qs = [.. Enumerable.Range(0, 10).Select(n => Sample(q, "upload", null, null, seed: 150 + n, quality: 0.90 + (n * 0.005)))];

        Assert.Equal(IdentityMergeOutcome.Merged, NewMerge().Merge(p.Id, q.Id, ByAdmin));

        IReadOnlyList<FaceSample> kept = _samples.Samples(p.Id);
        Assert.Equal(FaceSampleStore.MostPerIdentity, kept.Count);
        Assert.Equal(qs.Select(sample => sample.Id).Concat(ps.Skip(5).Select(sample => sample.Id)).Order(StringComparer.Ordinal),
            kept.Select(sample => sample.Id).Order(StringComparer.Ordinal));
        Assert.All(ps.Take(5), dropped => Assert.Null(_crops.PathOf(dropped.CropRef)));
        Assert.All(kept, sample => Assert.NotNull(_crops.PathOf(sample.CropRef)));
        Assert.False(Directory.Exists(Gallery(q.Id)));
        Assert.Equal(FaceSampleStore.MostPerIdentity, Directory.EnumerateFiles(Gallery(p.Id), "*.jpg", SearchOption.AllDirectories).Count());
    }

    [Fact]
    public void Another_persons_rows_footage_events_case_clips_other_modules_and_the_audit_log_never_change()
    {
        string[] others = [_c.Id, _decoy.Id, _plates.Id];
        string ids = string.Join(", ", others.Select(id => $"'{id}'"));
        string[] control =
        [
            $"SELECT * FROM identities WHERE id IN ({ids}) ORDER BY id",
            $"SELECT * FROM identity_members WHERE identity_id IN ({ids}) ORDER BY id",
            $"SELECT * FROM faces_samples WHERE identity_id IN ({ids}) ORDER BY id",
            $"SELECT * FROM list_members WHERE identity_id IN ({ids}) ORDER BY list_id, identity_id",
            $"SELECT * FROM list_cooldowns WHERE identity_id IN ({ids}) ORDER BY list_id, identity_id, camera_id",
            $"SELECT * FROM faces_verdicts WHERE identity_id IN ({ids}) ORDER BY sighting_id, identity_id",
            $"SELECT * FROM filters WHERE id IN ('{_onlyC}', '{_unreadable}') ORDER BY id",
            "SELECT * FROM cases ORDER BY id",
            "SELECT * FROM case_clips ORDER BY id",
        ];
        string[] logs =
        [
            "SELECT * FROM objects ORDER BY id",
            "SELECT count(*) FROM events",
            $"SELECT * FROM events WHERE id NOT IN ('{EnrichmentIngest.EventIdOf(Module, "namedB")}', '{EnrichmentIngest.EventIdOf(Module, "suggestB")}') ORDER BY id",
            "SELECT * FROM enrichments WHERE NOT (module = 'faces' AND object_id = 'namedB') ORDER BY id",
            "SELECT * FROM embeddings ORDER BY id",
            "SELECT * FROM audit ORDER BY id",
        ];
        List<string> controlBefore = Dump(ControlConnect, control), logsBefore = Dump(_logs.Database.Connect, logs);
        string[] files = [.. Directory.EnumerateFiles(_crops.Folder, "*", SearchOption.AllDirectories).Where(file => !file.Contains(_a.Id, StringComparison.Ordinal)
            && !file.Contains(Path.DirectorySeparatorChar + _b.Id + Path.DirectorySeparatorChar, StringComparison.Ordinal)).Order(StringComparer.Ordinal)];

        Merge();

        Assert.Equal(controlBefore, Dump(ControlConnect, control));
        Assert.Equal(logsBefore, Dump(_logs.Database.Connect, logs));
        Assert.All(files, file => Assert.True(File.Exists(file), file));
        Assert.Equal("1", Dump(_logs.Database.Connect, ["SELECT count(*) FROM audit"])[0]);
    }

    [Fact]
    public void Merging_again_touches_nothing()
    {
        Merge();
        string[] all = ["identities", "faces_samples", "list_members", "list_cooldowns", "faces_verdicts", "filters", "identity_members"];
        List<string> control = Dump(ControlConnect, [.. all.Select(table => $"SELECT * FROM {table} ORDER BY 1, 2")]);
        List<string> logs = Dump(_logs.Database.Connect, ["SELECT * FROM events ORDER BY id", "SELECT * FROM enrichments ORDER BY id"]);
        int told = _audit.Entries.Count;

        Assert.Equal(IdentityMergeOutcome.NotFound, NewMerge().Merge(_a.Id, _b.Id, ByAdmin));

        Assert.Equal(control, Dump(ControlConnect, [.. all.Select(table => $"SELECT * FROM {table} ORDER BY 1, 2")]));
        Assert.Equal(logs, Dump(_logs.Database.Connect, ["SELECT * FROM events ORDER BY id", "SELECT * FROM enrichments ORDER BY id"]));
        Assert.Equal(told, _audit.Entries.Count);
    }

    [Fact]
    public void A_person_is_never_merged_into_themselves_nor_with_another_modules_identity_or_a_made_up_id()
    {
        List<string> before = Dump(ControlConnect, ["SELECT * FROM identities ORDER BY id", "SELECT * FROM faces_samples ORDER BY id"]);

        Assert.Equal(IdentityMergeOutcome.Same, NewMerge().Merge(_b.Id, _b.Id, ByAdmin));
        Assert.Equal(IdentityMergeOutcome.NotFound, NewMerge().Merge(_a.Id, _plates.Id, ByAdmin));
        Assert.Equal(IdentityMergeOutcome.NotFound, NewMerge().Merge(_plates.Id, _b.Id, ByAdmin));
        Assert.Equal(IdentityMergeOutcome.NotFound, NewMerge().Merge(_a.Id, "nobody", ByAdmin));

        Assert.Equal(before, Dump(ControlConnect, ["SELECT * FROM identities ORDER BY id", "SELECT * FROM faces_samples ORDER BY id"]));
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public void A_person_whose_delete_is_pending_is_not_merged()
    {
        RunControl($"INSERT INTO faces_identity_deletions (identity_id, started_ms, step) VALUES ('{_a.Id}', 1, 'sightings');");
        IdentityDeletion deletion = NewDeletion();

        Assert.Equal(IdentityMergeOutcome.Pending, NewMerge(deletion).Merge(_a.Id, _b.Id, ByAdmin));
        Assert.Equal(IdentityMergeOutcome.Pending, NewMerge(deletion).Merge(_c.Id, _a.Id, ByAdmin));

        Assert.NotNull(_identities.Get(_b.Id));
        Assert.Equal(2, _samples.Samples(_b.Id).Count);
        Assert.Empty(_audit.Entries);
    }

    /// <summary>Each step of the merge, made to fail by a trigger on its first write: so each run stops after the steps before it.</summary>
    public static TheoryData<string, string, string> Steps => new()
    {
        { "lists", "control", "BEFORE UPDATE ON list_members" },
        { "filters", "control", "BEFORE UPDATE ON filters" },
        { "events", "logs", "BEFORE UPDATE ON events" },
        { "faces", "logs", "BEFORE UPDATE ON enrichments" },
        { "samples", "control", "BEFORE UPDATE ON faces_samples" },
        { "person", "control", "BEFORE DELETE ON identities" },
    };

    [Theory]
    [MemberData(nameof(Steps))]
    public void A_merge_interrupted_at_any_step_is_finished_by_running_it_again(string step, string database, string when)
    {
        string trigger = $"CREATE TRIGGER injected {when} BEGIN SELECT RAISE(ABORT, 'injected'); END;";
        if (database == "control")
        {
            RunControl(trigger);
        }
        else
        {
            RunLogs(trigger);
        }

        Assert.ThrowsAny<SqliteException>(() => NewMerge().Merge(_a.Id, _b.Id, ByAdmin));
        Assert.True(_identities.Get(_b.Id) is not null, step);

        // B keeps their pictures until the last write, so whoever was shown B through them can run the merge again.
        Assert.Equal(2, _samples.Samples(_b.Id).Count);
        Assert.Empty(_audit.Entries);
        if (database == "control")
        {
            RunControl("DROP TRIGGER injected;");
        }
        else
        {
            RunLogs("DROP TRIGGER injected;");
        }

        Merge();

        AssertMerged();
    }

    [Fact]
    public void The_events_it_rewrites_are_corrections_of_the_past_in_the_journal()
    {
        long before = _logs.Events.Changes().Last;

        Merge();

        Assert.Empty(_logs.Events.ChangedAfter(before, 100, live: true).Items);
        string[] faces = [EnrichmentIngest.EventIdOf(Module, "namedB"), EnrichmentIngest.EventIdOf(Module, "suggestB")];
        Assert.Equal(faces.Order(StringComparer.Ordinal), _logs.Events.ChangedAfter(before, 100, live: false).Items.Select(item => item.Event.Id).Order(StringComparer.Ordinal));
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

        Merge();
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

        string[] faces = [EnrichmentIngest.EventIdOf(Module, "namedB"), EnrichmentIngest.EventIdOf(Module, "suggestB")];
        Bullseye.Control.Domain.Events.EventChange[] rewritten = [.. told.Where(change => change.Event.Id != "marker")];
        Assert.Equal(faces.Order(StringComparer.Ordinal), rewritten.Select(change => change.Event.Id).Distinct().Order(StringComparer.Ordinal));
        Assert.All(rewritten, change =>
        {
            Assert.True(change.Quiet);
            Assert.Equal(Bullseye.Control.Domain.Events.EventPhase.Updated, change.Phase);
        });
    }

    [Fact]
    public void The_name_cache_forgets_both_people()
    {
        Assert.NotNull(_identities.Cached([_a.Id, _b.Id])[_b.Id]);
        RunControl($"UPDATE identities SET name = 'Person Xa2' WHERE id = '{_a.Id}';");

        Merge();

        IReadOnlyDictionary<string, Identity?> read = _identities.Cached([_a.Id, _b.Id]);
        Assert.Null(read[_b.Id]);
        Assert.Equal("Person Xa2", read[_a.Id]!.Name);
    }

    [Fact]
    public async Task A_face_decision_waits_for_the_merge_and_then_finds_B_gone()
    {
        // FaceIngest decides under the gate the merge holds: a decision that starts while the merge runs (here, as its first crop is
        // copied) waits for its end, so it never names B after B's faces were moved; it finds B no person, as after a delete.
        Task<bool>? decision = null;
        var hooked = new HookedCrops(_crops, () => decision ??= Task.Run(() =>
        {
            lock (_gate.Lock)
            {
                return _identities.Get(_b.Id) is null;
            }
        }));
        var samples = new FaceSampleStore(_control, Module, _logs.Time, hooked, _logs.Database, _identities);
        var merge = new IdentityMerge(Module, "Face recognition", (Source, Kind), _control, _identities, samples, _sightings, _logs.Events, _logs.Bus,
            _audit, _logs.Time, _gate);

        Assert.Equal(IdentityMergeOutcome.Merged, merge.Merge(_a.Id, _b.Id, ByAdmin));

        Assert.NotNull(decision);
        bool gone = await decision!.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(gone, "A decision ran while B was still there.");
    }

    [Fact]
    public void The_audit_row_is_written_before_the_files_go_and_a_run_after_B_went_sweeps_Bs_folder()
    {
        // PR 511 review: the write that removed B is audited at once; a stop in the file clean-up after it loses no row. Run again, the
        // merge finds B gone and still takes what is left in B's id folder (the link-safe walk), as a person's delete does.
        var failing = new HookedCrops(_crops, () => { }, () => throw new IOException("injected"));
        var samples = new FaceSampleStore(_control, Module, _logs.Time, failing, _logs.Database, _identities);
        var merge = new IdentityMerge(Module, "Face recognition", (Source, Kind), _control, _identities, samples, _sightings, _logs.Events, _logs.Bus,
            _audit, _logs.Time, _gate);

        Assert.ThrowsAny<IOException>(() => merge.Merge(_a.Id, _b.Id, ByAdmin));

        Assert.Null(_identities.Get(_b.Id));
        AuditEntry merged = Assert.Single(_audit.Entries);
        Assert.Equal("identity_merged", merged.Action);
        Assert.True(Directory.Exists(Gallery(_b.Id)));

        Assert.Equal(IdentityMergeOutcome.NotFound, NewMerge().Merge(_a.Id, _b.Id, ByAdmin));

        Assert.False(Directory.Exists(Gallery(_b.Id)));
        Assert.Single(_audit.Entries);
        Assert.All(_samples.Samples(_a.Id), sample => Assert.NotNull(_crops.PathOf(sample.CropRef)));
    }

    [Fact]
    public void A_sweep_of_a_case_variant_of_Bs_id_leaves_Bs_files()
    {
        // PR 511 re-review: on a disk that ignores case (Windows, macOS) "ABC…" opens B's real folder; a sweep by such an id finds no row
        // naming the files it would build refs for, so it must not reach the folder at all.
        string upper = _b.Id.ToUpperInvariant();
        string[] files = [.. _samples.Samples(_b.Id).Select(sample => _crops.PathOf(sample.CropRef)!)];
        Assert.Equal(2, files.Length);

        Assert.Empty(_crops.CropsOf(Module + FaceCropStore.GallerySuffix, upper));
        _samples.FinishMerge(upper, []);
        Assert.False(_samples.DeleteIdentity(upper));
        Assert.Equal(IdentityMergeOutcome.NotFound, NewMerge().Merge(_a.Id, upper, ByAdmin));

        Assert.All(files, file => Assert.True(File.Exists(file), file));
        Assert.True(Directory.Exists(Gallery(_b.Id)));
        Assert.Equal(2, _samples.Samples(_b.Id).Count);
    }

    /// <summary>The crop store, telling when a crop is copied, and failing its deletes when asked.</summary>
    private sealed class HookedCrops(EnrichmentCropStore inner, Action copied, Action? deleting = null) : IEnrichmentCrops
    {
        public void Delete(IReadOnlyList<string> cropRefs)
        {
            deleting?.Invoke();
            inner.Delete(cropRefs);
        }

        public void DeleteEmptyFolders(string folder, string owner) => inner.DeleteEmptyFolders(folder, owner);

        public IReadOnlyList<string> CropsOf(string folder, string owner) => inner.CropsOf(folder, owner);

        public string? CopyTo(string reference, string owner)
        {
            copied();
            return inner.CopyTo(reference, owner);
        }
    }

    [Fact]
    public void A_link_inside_Bs_gallery_folder_is_never_followed()
    {
        string outside = Path.Combine(_logs.Directory.Path, "outside");
        Directory.CreateDirectory(Path.Combine(outside, "empty"));
        File.WriteAllBytes(Path.Combine(outside, "keep.jpg"), [1]);
        IdentityDeletionTests.Link(Path.Combine(Gallery(_b.Id), "2026-11-30"), outside);

        Merge();

        Assert.True(Directory.Exists(Path.Combine(outside, "empty")));
        Assert.True(File.Exists(Path.Combine(outside, "keep.jpg")));
    }

    private SqliteConnection ControlConnect() => _control.Connect();

    /// <summary>Every <c>table.column</c> holding <paramref name="id"/> as a whole id (not inside a longer one, such as the decoy's).</summary>
    private static List<string> Naming(Func<SqliteConnection> connect, string id)
    {
        var whole = new Regex($"(?<![A-Za-z0-9_-]){Regex.Escape(id)}(?![A-Za-z0-9_-])", RegexOptions.CultureInvariant);
        using SqliteConnection connection = connect();
        var found = new List<string>();
        using SqliteCommand tables = connection.CreateCommand();
        tables.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name;";
        var names = new List<string>();
        using (SqliteDataReader reader = tables.ExecuteReader())
        {
            while (reader.Read())
            {
                names.Add(reader.GetString(0));
            }
        }

        foreach (string table in names)
        {
            using SqliteCommand select = connection.CreateCommand();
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
                    if (text is not null && whole.IsMatch(text))
                    {
                        found.Add($"{table}.{reader.GetName(column)}");
                    }
                }
            }
        }

        return [.. found.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The rows of each query as text, for comparing before and after.</summary>
    private static List<string> Dump(Func<SqliteConnection> connect, IReadOnlyList<string> queries)
    {
        using SqliteConnection connection = connect();
        var rows = new List<string>();
        foreach (string query in queries)
        {
            using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // The test's own queries.
            command.CommandText = query;
#pragma warning restore CA2100
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(column => reader.IsDBNull(column) ? "null" : reader.GetValue(column) switch
                {
                    byte[] blob => Convert.ToHexString(blob),
                    object value => Convert.ToString(value, CultureInfo.InvariantCulture),
                })));
            }
        }

        return rows;
    }

    private long Control(string sql) => _control.Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    });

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
}
