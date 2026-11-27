using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// 1h Task 7: the two deletes the people API makes, a person's sample and a whole person (since Task 16 through <see cref="IdentityDeletion"/>).
/// Each is scoped by ids from the stores, never by a path, and is idempotent. What must never go: another person's samples (even one
/// cut from a sighting that also named the deleted person), and the events of the sightings. Vectors are synthetic; crops are
/// placeholder bytes.
/// </summary>
public sealed class FacePeopleDeletionTests : IDisposable
{
    private readonly LogsHarness _logs = new();
    private readonly TempDirectory _directory = new();
    private readonly ControlDatabase _control;
    private readonly CropFiles _crops;
    private readonly IdentityStore _identities;
    private readonly FaceSampleStore _samples;
    private readonly FaceSightingStore _sightings;
    private readonly FacePeople _people;
    private readonly IdentityDeletion _deletion;

    public FacePeopleDeletionTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _crops = new CropFiles(Path.Combine(_directory.Path, "crops"));
        _identities = new IdentityStore(_control, _logs.Time);
        _samples = new FaceSampleStore(_control, "faces", _logs.Time, _crops, _logs.Database);
        _sightings = new FaceSightingStore(_logs.Database, _crops, "s");
        _people = new FacePeople("faces", _identities, _samples);
        _deletion = new IdentityDeletion("faces", "Face recognition", ("server_analytics", "face"), _control, _identities, _samples, _sightings, _logs.Events,
            null, new NoAudit(), _logs.Time);
    }

    public void Dispose()
    {
        _control.Dispose();
        _directory.Dispose();
        _logs.Dispose();
    }

    private sealed class NoAudit : Bullseye.Control.Host.Audit.IAuditLog
    {
        public void Write(Bullseye.Control.Host.Audit.AuditEntry entry)
        {
        }
    }

    private static Bullseye.Control.Host.Audit.AuditEntry ByAdmin(string action, string description) =>
        new(action, "done", "user", "u-admin", "admin", null, null, description, null);

    private sealed class CropFiles(string root) : IEnrichmentCrops
    {
        public string Write(string name)
        {
            string path = Path.Combine(root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, [0xFF, 0xD8, 0xFF, 0xD9]);
            return name;
        }

        public bool Exists(string name) => File.Exists(Path.Combine(root, name));

        public void Delete(IReadOnlyList<string> cropRefs)
        {
            foreach (string name in cropRefs)
            {
                File.Delete(Path.Combine(root, name));
            }
        }
    }

    private static float[] Vector(int seed) => [.. Enumerable.Range(0, 8).Select(n => (float)Math.Sin(seed + (n * 0.7)))];

    private Identity Person(string name) => _identities.Create("faces", "person", name, "admin");

    private FaceSample Sample(Identity person, string crop, string? fromObject = null, int seed = 7) =>
        _samples.Add(person.Id, _crops.Write(crop), fromObject is null ? "upload" : "sighting", fromObject, 0.8, "face_embed", "v1", Vector(seed), "admin")!;

    /// <summary>A track with its face event, and one face of it naming <paramref name="identity"/> (or nobody) with its vector.</summary>
    private void Sighting(string objectId, string eventId, string crop, string? identity)
    {
        Run(_logs.Database, $"""
            INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, updated_ms)
            VALUES ('{eventId}', 'server_analytics', 'face', 'door', 'info', 1, 2, 'Face recognition: face', 2);
            INSERT INTO objects (id, camera_id, source, label, start_ms, event_id, updated_ms) VALUES ('{objectId}', 'door', 'server_analytics', 'person', 1, '{eventId}', 1);
            """);
        var enrichments = new EnrichmentStore(_logs.Database, _logs.Time);
        Assert.True(enrichments.Add(new Enrichment(enrichments.NewId(), objectId, "faces", "face", "recorded", "face_embed", "v1",
            """{"quality":0.8,"size_px":120}""", 0.8, identity, _crops.Write(crop), LogsHarness.Start, LogsHarness.Start)));
        var vectors = new EmbeddingStore(_logs.Database, _logs.Time);
        Assert.True(vectors.Add(new Embedding(vectors.NewId(), "object", objectId, "faces", "face", "face_embed", "v1", Vector(3), LogsHarness.Start)));
    }

    private string Count(string sql) => Scalar(_logs.Database, sql)!;

    [Fact]
    public void A_sample_is_removed_only_through_its_own_person()
    {
        Identity a = Person("Person A");
        Identity b = Person("Person B");
        FaceSample theirs = Sample(b, "g/b.jpg");

        Assert.False(_people.RemoveSample(a.Id, theirs.Id));

        Assert.Single(_samples.Samples(b.Id));
        Assert.True(_crops.Exists("g/b.jpg"));
    }

    [Fact]
    public void Removing_a_sample_twice_changes_nothing_more()
    {
        Identity a = Person("Person A");
        FaceSample one = Sample(a, "g/a1.jpg");
        Sample(a, "g/a2.jpg", seed: 9);

        Assert.True(_people.RemoveSample(a.Id, one.Id));
        Assert.False(_people.RemoveSample(a.Id, one.Id));

        Assert.False(_crops.Exists("g/a1.jpg"));
        Assert.True(_crops.Exists("g/a2.jpg"));
        Assert.Single(_samples.Samples(a.Id));
    }

    [Fact]
    public void Deleting_a_person_keeps_everyone_elses_samples_even_one_from_a_shared_sighting()
    {
        Identity a = Person("Person A");
        Identity b = Person("Person B");
        Sighting("seen", "000000000001aaaa", "s/seen.jpg", identity: a.Id);
        Sample(a, "g/a.jpg", fromObject: "seen");
        // B was enrolled from the same track: B's sample is its own copy and stays.
        FaceSample bs = Sample(b, "g/b.jpg", fromObject: "seen", seed: 11);

        Assert.True(_deletion.Delete(a.Id, ByAdmin));

        Assert.Null(_identities.Get(a.Id));
        Assert.False(_crops.Exists("g/a.jpg"));
        Assert.Equal("0", Count("SELECT count(*) FROM enrichments WHERE object_id = 'seen' AND kind = 'face';"));
        Assert.Equal("0", Count("SELECT count(*) FROM embeddings WHERE owner_id = 'seen';"));
        FaceSample kept = Assert.Single(_samples.Samples(b.Id));
        Assert.Equal(bs.Id, kept.Id);
        Assert.True(_crops.Exists("g/b.jpg"));
    }

    [Fact]
    public void Deleting_a_person_keeps_the_events_and_objects_of_their_sightings()
    {
        Identity a = Person("Person A");
        Sighting("seen", "000000000001aaaa", "s/seen.jpg", identity: a.Id);
        Sighting("other", "000000000002bbbb", "s/other.jpg", identity: null);

        Assert.True(_deletion.Delete(a.Id, ByAdmin));

        Assert.Equal("2", Count("SELECT count(*) FROM events;"));
        Assert.Equal("2", Count("SELECT count(*) FROM objects;"));
        Assert.True(_crops.Exists("s/other.jpg"));
        Assert.Equal("1", Count("SELECT count(*) FROM embeddings WHERE owner_id = 'other';"));
    }

    [Fact]
    public void A_plates_identity_is_never_deleted_by_the_faces_delete()
    {
        Identity car = _identities.Create("plates", "plate", "Grey van", "admin");
        _identities.AddMember("plates", car.Id, "plate", "QX7KZ93", "QX7KZ93");

        Assert.False(_deletion.Delete(car.Id, ByAdmin));

        Assert.NotNull(_identities.Get(car.Id));
        Assert.Single(_identities.Members(car.Id));
    }

    [Fact]
    public void Deleting_a_person_twice_changes_nothing_more()
    {
        Identity a = Person("Person A");
        Identity b = Person("Person B");
        Sample(a, "g/a.jpg");
        Sample(b, "g/b.jpg");
        Sighting("other", "000000000002bbbb", "s/other.jpg", identity: b.Id);

        Assert.True(_deletion.Delete(a.Id, ByAdmin));
        Assert.False(_deletion.Delete(a.Id, ByAdmin));

        Assert.Single(_samples.Samples(b.Id));
        Assert.True(_crops.Exists("g/b.jpg"));
        Assert.Equal("1", Count("SELECT count(*) FROM enrichments WHERE object_id = 'other';"));
    }

    [Fact]
    public void A_delete_stopped_after_the_sightings_finishes_when_tried_again()
    {
        Identity a = Person("Person A");
        Sample(a, "g/a.jpg");
        Sighting("seen", "000000000001aaaa", "s/seen.jpg", identity: a.Id);
        // The first try took the sightings (logs.sqlite) and stopped before the person (control.sqlite).
        _sightings.DeleteObjects(_sightings.NamingObjects(a.Id));

        Assert.True(_deletion.Delete(a.Id, ByAdmin));

        Assert.Null(_identities.Get(a.Id));
        Assert.Empty(_samples.Samples(a.Id));
        Assert.False(_crops.Exists("g/a.jpg"));
    }

    [Fact]
    public void A_delete_stopped_after_the_person_finishes_when_tried_again()
    {
        Identity a = Person("Person A");
        Sample(a, "g/a.jpg");
        Sighting("seen", "000000000001aaaa", "s/seen.jpg", identity: a.Id);
        // A crash left the person gone and the sightings still naming them.
        Assert.True(_samples.DeleteIdentity(a.Id));

        Assert.True(_deletion.Delete(a.Id, ByAdmin));

        Assert.Equal("0", Count($"SELECT count(*) FROM enrichments WHERE search_key = '{a.Id}';"));
        Assert.Equal("0", Count("SELECT count(*) FROM embeddings WHERE owner_id = 'seen';"));
        Assert.False(_crops.Exists("s/seen.jpg"));
        Assert.False(_deletion.Delete(a.Id, ByAdmin));
    }

    [Fact]
    public void A_delete_that_fails_at_the_sightings_keeps_the_person_and_finishes_when_tried_again()
    {
        Identity a = Person("Person A");
        Sample(a, "g/a.jpg");
        Sighting("seen", "000000000001aaaa", "s/seen.jpg", identity: a.Id);
        Run(_logs.Database, "CREATE TRIGGER injected BEFORE DELETE ON enrichments BEGIN SELECT RAISE(ABORT, 'injected'); END;");

        Assert.ThrowsAny<SqliteException>(() => _deletion.Delete(a.Id, ByAdmin));
        // The person is still there to be found by the retry.
        Assert.NotNull(_identities.Get(a.Id));
        Run(_logs.Database, "DROP TRIGGER injected;");

        Assert.True(_deletion.Delete(a.Id, ByAdmin));
        Assert.Null(_identities.Get(a.Id));
        Assert.Equal("0", Count($"SELECT count(*) FROM enrichments WHERE search_key = '{a.Id}';"));
    }

    [Fact]
    public void A_delete_that_fails_at_the_person_finishes_when_tried_again()
    {
        Identity a = Person("Person A");
        Sample(a, "g/a.jpg");
        Sighting("seen", "000000000001aaaa", "s/seen.jpg", identity: a.Id);
        RunControl("CREATE TRIGGER injected BEFORE DELETE ON identities BEGIN SELECT RAISE(ABORT, 'injected'); END;");

        Assert.ThrowsAny<SqliteException>(() => _deletion.Delete(a.Id, ByAdmin));
        RunControl("DROP TRIGGER injected;");

        Assert.True(_deletion.Delete(a.Id, ByAdmin));
        Assert.Null(_identities.Get(a.Id));
        Assert.Empty(_samples.Samples(a.Id));
        Assert.False(_crops.Exists("g/a.jpg"));
        Assert.Equal("0", Count($"SELECT count(*) FROM enrichments WHERE search_key = '{a.Id}';"));
    }

    [Fact]
    public void A_sample_crop_a_sighting_still_names_is_kept_when_the_sample_goes()
    {
        Identity a = Person("Person A");
        Sighting("seen", "000000000001aaaa", "s/shared.jpg", identity: null);
        // A sample that names the sighting's own file (made before samples were copies): its file is the sighting's too.
        FaceSample sample = _samples.Add(a.Id, "s/shared.jpg", "sighting", "seen", 0.8, "face_embed", "v1", Vector(5), "admin")!;

        Assert.True(_people.RemoveSample(a.Id, sample.Id));

        Assert.True(_crops.Exists("s/shared.jpg"));
    }

    private void RunControl(string sql) => _control.Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    });

    private static void Run(LogDatabase database, string sql)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static string? Scalar(LogDatabase database, string sql)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }
}
