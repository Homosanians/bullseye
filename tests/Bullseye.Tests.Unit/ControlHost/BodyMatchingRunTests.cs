using System.Text.Json;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Paths;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Faces;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Security;
using StoredEnrichment = Bullseye.Control.Host.Store.Enrichment;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The body matching measurement on real databases: the truth is the person tracks a face named, reviews and Not &lt;name&gt; marks
/// taking tracks out; the stored image vectors are scored pair by pair; hops count a person's walks between cameras. It plans only:
/// no job is queued, nothing is written and nothing is deleted. Synthetic tracks, faces and vectors only.
/// </summary>
public sealed class BodyMatchingRunTests : IDisposable
{
    private const string Gate = "gate", Door = "door";
    private static readonly DateTimeOffset Now = LogsHarness.Start;
    private static readonly DateTimeOffset B = Now.AddMinutes(-30);

    private static readonly string[] Kept = ["objects", "enrichments", "embeddings", "events", "faces_not_person", "tier2_jobs"];

    private readonly LogsHarness _harness = new();
    private readonly ControlDatabase _control;
    private readonly ObjectStore _objects;
    private readonly EnrichmentStore _enrichments;
    private readonly EmbeddingStore _embeddings;
    private readonly IdentityStore _identities;
    private readonly FaceCalibrationStore _calibration;
    private readonly FaceSightingStore _sightings;
    private readonly Tier2JobStore _jobs;
    private readonly List<string> _ids = [];

    public BodyMatchingRunTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_harness.Directory.Path, ControlDatabase.FileName));
        _objects = new ObjectStore(_harness.Database, _harness.Time);
        _enrichments = new EnrichmentStore(_harness.Database, _harness.Time);
        _embeddings = new EmbeddingStore(_harness.Database, _harness.Time);
        _identities = new IdentityStore(_control, _harness.Time);
        _calibration = new FaceCalibrationStore(_control, _harness.Time);
        _sightings = new FaceSightingStore(_harness.Database);
        _jobs = new Tier2JobStore(_harness.Database, _harness.Time);
    }

    public void Dispose()
    {
        _control.Dispose();
        _harness.Dispose();
    }

    /// <summary>Plans a run at once, on the caller's thread.</summary>
    private static Task Inline(Action plan)
    {
        plan();
        return Task.CompletedTask;
    }

    private BodyMatchingRuns Runs(Func<Action, Task>? background = null, Func<string, (int Height, double? Fps)?>? main = null) =>
        new(ModuleRegistry.Builtin().Find("faces")!, _objects, _enrichments, _identities, _calibration, _sightings, _embeddings, _harness.Time,
            main ?? (_ => (1080, 25.0)), background ?? Inline);

    private BodyMatchingRuns Limited(int named = BodyMatchingRuns.MostNamedRows, int pairs = BodyMatching.MostFalsePairs) =>
        new(ModuleRegistry.Builtin().Find("faces")!, _objects, _enrichments, _identities, _calibration, _sightings, _embeddings, _harness.Time,
            _ => (1080, 25.0), Inline)
        {
            MostNamedReads = named,
            MostOnePicturePairs = pairs,
        };

    private BodyMatchingReport Measure(int days = BodyMatchingRuns.DefaultDays) => Measure(Runs(), days);

    private static BodyMatchingReport Measure(BodyMatchingRuns runs, int days = BodyMatchingRuns.DefaultDays)
    {
        runs.Start(days);
        return runs.Latest()!;
    }

    private Identity Person(string name) => _identities.Create("faces", "person", name, "admin");

    /// <summary>
    /// A person track of <paramref name="seconds"/> on <paramref name="camera"/>, its event, a clear face naming <paramref name="person"/>
    /// (none when null) and its stored image vectors.
    /// </summary>
    private string Track(int n, string camera, DateTimeOffset start, Identity? person, params float[][] vectors) =>
        Track(n, camera, start, 3, new Box(0.3f, 0.2f, 0.5f, 0.8f), person, vectors);

    private string Track(int n, string camera, DateTimeOffset start, int seconds, Box box, Identity? person, params float[][] vectors)
    {
        string eventId = EventIds.Prefix(start) + $"{n:x20}";
        string id = GlobalIds.Prefix(start) + $"{n:x20}";
        DateTimeOffset end = start.AddSeconds(seconds);
        _harness.Events.Insert(new BoxEvent(eventId, AnalysisSources.ServerAnalytics, "person", camera, EventSeverity.Info, start, end, "Detector: person", new Dictionary<string, string>()));
        byte[] path = PathCodec.WriteBoxes([.. Enumerable.Range(0, (seconds * 5) + 1).Select(i => (i * 200, box))]);
        Assert.NotNull(_objects.UpsertDetector(new ObjectRow(id, camera, AnalysisSources.ServerAnalytics, "person", null, start, end, "event", 0.8, $"site:s:{n}", eventId, null, end,
            BoxPath: path, Stream: "sub", Model: "m", ModelVersion: "1")));
        if (person is not null)
        {
            Name(id, start, person, 0);
        }

        int v = 0;
        foreach (float[] vector in vectors)
        {
            string vectorId = id + $"v{v++}";
            Assert.True(_embeddings.Add(new Embedding(vectorId, "object", id, "smart_search", "image", "clip", "1", vector, start)));
            _ids.Add(vectorId);
        }

        _ids.AddRange([id, eventId]);
        return id;
    }

    /// <summary>A clear face of the track naming <paramref name="person"/>.</summary>
    private void Name(string objectId, DateTimeOffset at, Identity person, int i, string? value = null)
    {
        value ??= JsonSerializer.Serialize(new Dictionary<string, object> { ["size_px"] = 90, ["quality"] = 0.6 });
        string rowId = objectId + $"f{i}";
        Assert.True(_enrichments.Add(new StoredEnrichment(rowId, objectId, "faces", FaceSightingStore.Kind, Tier2Tracks.Source, "m", "1", value, 0.9, person.Id, null, at, at)));
        _ids.Add(rowId);
    }

    private static BucketResult Bucket(BodyMatchingReport report, MatchBucket bucket) =>
        Assert.Single(Assert.Single(report.Arms).Buckets, each => each.Bucket == bucket.ToString());

    private string Snapshot() =>
        string.Join("\n", Kept.Select(table => table + ":" + string.Join(";", _harness.Rows(table).OrderBy(row => row.Key, StringComparer.Ordinal).Select(row => row.Key + "=" + row.Value))))
        + "\nverdicts:" + string.Join(";", _calibration.Verdicts().OrderBy(each => each.Key.ObjectId, StringComparer.Ordinal).Select(each => $"{each.Key}={each.Value}"));

    [Fact]
    public void TwoNamedTracksOnTwoCamerasMakeOneTruePairInTheirBucket()
    {
        Identity ann = Person("Ann");
        Track(1, Gate, B, ann, [1f, 0f]);
        Track(2, Door, B.AddMinutes(5), ann, [0.8f, 0.6f]);

        BodyMatchingReport report = Measure();

        Assert.Equal(BodyMatchingRuns.Done, report.State);
        Assert.Equal(BodyMatchingRuns.StoredArm, Assert.Single(report.Arms).Arm);
        BucketResult within = Bucket(report, MatchBucket.OtherCameraWithinHour);
        Assert.Equal(1, within.Best.Pairs);
        Assert.Equal(1, within.Best.Scored);
        Assert.Equal(0.8, within.Best.P50!.Value, 2);
        Assert.All(report.Arms[0].Buckets.Where(each => each != within), each => Assert.Equal(0, each.Best.Pairs));
        Assert.Equal(new TruthCounts(2, 0, 2, 0, 1, 0, false), report.Truth);
    }

    [Fact]
    public void AWrongReviewTakesTheTrackOutOfTheTruth()
    {
        Identity ann = Person("Ann");
        Track(1, Gate, B, ann, [1f, 0f]);
        string wrong = Track(2, Door, B.AddMinutes(5), ann, [0.8f, 0.6f]);
        _calibration.SetVerdict(wrong, ann.Id, "admin", FaceCalibrationStore.Wrong, 0.5);

        BodyMatchingReport report = Measure();

        Assert.Equal(0, Bucket(report, MatchBucket.OtherCameraWithinHour).Best.Pairs);
        Assert.Equal(new TruthCounts(1, 0, 1, 1, 1, 0, false), report.Truth);
    }

    [Fact]
    public void ANotPersonMarkTakesTheTrackOutOfTheTruth()
    {
        Identity ann = Person("Ann");
        Track(1, Gate, B, ann, [1f, 0f]);
        string not = Track(2, Door, B.AddMinutes(5), ann, [0.8f, 0.6f]);
        Assert.True(_sightings.AddNotPerson(not, ann.Id, B));

        BodyMatchingReport report = Measure();

        Assert.Equal(0, Bucket(report, MatchBucket.OtherCameraWithinHour).Best.Pairs);
        Assert.Equal(new TruthCounts(1, 0, 1, 1, 1, 0, false), report.Truth);
    }

    [Fact]
    public void TrackNamingTwoPeopleIsNotTruth()
    {
        Identity ann = Person("Ann");
        Identity bob = Person("Bob");
        string both = Track(1, Gate, B, ann, [1f, 0f]);
        Name(both, B.AddSeconds(1), bob, 1);
        Track(2, Door, B.AddMinutes(5), ann, [0.8f, 0.6f]);

        BodyMatchingReport report = Measure();

        Assert.Equal(0, Bucket(report, MatchBucket.OtherCameraWithinHour).Best.Pairs);
        Assert.Equal(new TruthCounts(1, 0, 1, 1, 1, 0, false), report.Truth);
    }

    [Fact]
    public void RightAndUnreviewedAreCounted()
    {
        Identity ann = Person("Ann");
        Identity bob = Person("Bob");
        string right = Track(1, Gate, B, ann, [1f, 0f]);
        Track(2, Door, B.AddMinutes(5), ann, [0.8f, 0.6f]);
        Track(3, Door, B.AddMinutes(10), bob);
        _calibration.SetVerdict(right, ann.Id, "admin", FaceCalibrationStore.Right, 0.9);

        BodyMatchingReport report = Measure();

        Assert.Equal(new TruthCounts(3, 1, 2, 0, 2, 1, false), report.Truth);
    }

    [Fact]
    public void HopsCountNamedWalksBetweenCamerasWithinTenMinutes()
    {
        Identity ann = Person("Ann");
        Track(1, Gate, B.AddHours(-2), ann, [1f, 0f]);
        Track(2, Door, B.AddHours(-2).AddSeconds(123), ann, [1f, 0f]);   // 120 s after the gate's end: a hop
        Track(3, Gate, B.AddHours(-1), ann, [1f, 0f]);                   // long after: no hop back
        Track(4, Door, B.AddHours(-1).AddMinutes(11), ann, [1f, 0f]);    // 11 minutes after: no hop

        BodyMatchingReport report = Measure();

        Assert.Equal(new CameraHop(Gate, Door, 1, 120), Assert.Single(report.Hops));
    }

    [Fact]
    public void RunWithNoNamedTracksIsDone()
    {
        Track(1, Gate, B, null, [1f, 0f]);

        BodyMatchingReport report = Measure();

        Assert.Equal(BodyMatchingRuns.Done, report.State);
        Assert.Equal(new TruthCounts(0, 0, 0, 0, 0, 0, false), report.Truth);
        Assert.Equal(BodyMatchingRuns.StoredArm, Assert.Single(report.Arms).Arm);
        Assert.Empty(report.Hops);
        Assert.Equal(1, Assert.Single(report.Readiness).Tracks);
        Assert.False(report.ReadinessCapped);
    }

    [Fact]
    public void WritesAndDeletesNothing()
    {
        Identity ann = Person("Ann");
        Identity bob = Person("Bob");
        string right = Track(1, Gate, B, ann, [1f, 0f]);
        string wrong = Track(2, Door, B.AddMinutes(5), ann, [0.8f, 0.6f]);
        string not = Track(3, Door, B.AddMinutes(8), bob, [0.6f, 0.8f]);
        Track(4, Gate, B, 3, new Box(0.6f, 0.2f, 0.8f, 0.8f), null, [0f, 1f]);   // in one picture with the first
        _calibration.SetVerdict(right, ann.Id, "admin", FaceCalibrationStore.Right, 0.9);
        _calibration.SetVerdict(wrong, ann.Id, "admin", FaceCalibrationStore.Wrong, 0.4);
        Assert.True(_sightings.AddNotPerson(not, bob.Id, B));
        string before = Snapshot();

        BodyMatchingReport report = Measure();

        Assert.Equal(BodyMatchingRuns.Done, report.State);
        Assert.Equal(1, Assert.Single(report.Arms).OnePicture.Pairs);
        Assert.Equal(before, Snapshot());
        Assert.False(_jobs.Any());
    }

    [Fact]
    public void OneRunAtATime()
    {
        Track(1, Gate, B, Person("Ann"), [1f, 0f]);
        var held = new List<Action>();
        BodyMatchingRuns runs = Runs(plan =>
        {
            held.Add(plan);
            return Task.CompletedTask;
        });

        BodyMatchingReport started = runs.Start(BodyMatchingRuns.DefaultDays);

        Assert.Equal(BodyMatchingRuns.Planning, started.State);
        Assert.Equal(BodyMatchingRuns.Planning, runs.Latest()!.State);
        Assert.Throws<InvalidOperationException>(() => runs.Start(BodyMatchingRuns.DefaultDays));
        Assert.Throws<ArgumentOutOfRangeException>(() => runs.Start(BodyMatchingRuns.MostDays + 1));

        Assert.Single(held)();
        BodyMatchingReport planned = runs.Latest()!;
        Assert.Equal(started.Id, planned.Id);
        Assert.Equal(BodyMatchingRuns.Done, planned.State);
        Assert.Equal(1, planned.Truth.Tracks);
        Assert.NotEqual(started.Id, runs.Start(BodyMatchingRuns.DefaultDays).Id);
        Assert.False(_jobs.Any());
    }

    [Fact]
    public void NamedTracksOlderThanTheNewestTwentyThousandStillCount()
    {
        Identity ann = Person("Ann");
        Track(1, Gate, Now.AddDays(-20), ann, [1f, 0f]);
        Track(2, Door, Now.AddDays(-10), ann, [0.8f, 0.6f]);
        _harness.Database.Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO objects (id, camera_id, source, label, start_ms, end_ms, end_reason, updated_ms)
                VALUES ($id, 'gate', $source, 'person', $start, $start + 3000, 'event', $start + 3000);
                """;
            Microsoft.Data.Sqlite.SqliteParameter id = command.Parameters.Add("$id", Microsoft.Data.Sqlite.SqliteType.Text);
            Microsoft.Data.Sqlite.SqliteParameter start = command.Parameters.Add("$start", Microsoft.Data.Sqlite.SqliteType.Integer);
            command.Parameters.AddWithValue("$source", AnalysisSources.ServerAnalytics);
            for (int n = 0; n <= FaceCoverageRuns.MostTracks; n++)
            {
                DateTimeOffset at = B.AddSeconds(-n);
                id.Value = GlobalIds.Prefix(at) + $"{1_000_000 + n:x20}";
                start.Value = at.ToUnixTimeMilliseconds();
                command.ExecuteNonQuery();
            }

            return 0;
        });

        BodyMatchingReport report = Measure();

        Assert.True(report.ReadinessCapped);
        Assert.Equal(2, report.Truth.Tracks);
        Assert.Equal(1, Bucket(report, MatchBucket.Days8To30).Best.Pairs);
    }

    [Fact]
    public void HopsAreCountedBeforeTheCap()
    {
        Identity ann = Person("Ann");
        DateTimeOffset day = new(Now.UtcDateTime.Date.AddHours(1), TimeSpan.Zero);
        for (int walk = 0; walk < 5; walk++)
        {
            DateTimeOffset at = day.AddMinutes(30 * walk);
            Track((walk * 2) + 1, Gate, at, ann, [1f, 0f]);
            Track((walk * 2) + 2, Door, at.AddMinutes(2), ann, [1f, 0f]);   // back at the gate 28 minutes later: no hop back
        }

        BodyMatchingReport report = Measure();

        CameraHop hop = Assert.Single(report.Hops);
        Assert.Equal((Gate, Door, 5), (hop.From, hop.To, hop.Seen));
        Assert.Equal(117, hop.MedianSeconds);
        Assert.Equal(10, report.Truth.Tracks);
    }

    [Fact]
    public void ReportHoldsOnlyNumbersAndCameraIds()
    {
        Identity ann = Person("Zelda Quixote");
        Identity bob = Person("Yorick Wexley");
        string first = Track(1, Gate, B, ann, [1f, 0f]);
        Track(2, Door, B.AddMinutes(5), ann, [0.8f, 0.6f]);
        Track(3, Door, B.AddMinutes(9), bob, [0.6f, 0.8f]);
        Track(4, Gate, B, 3, new Box(0.6f, 0.2f, 0.8f, 0.8f), null, [0f, 1f]);
        _calibration.SetVerdict(first, ann.Id, "admin", FaceCalibrationStore.Right, 0.9);

        string json = JsonSerializer.Serialize(Measure());

        string[] secrets = [.. _ids, ann.Id, bob.Id, ann.Name!, bob.Name!, "admin"];
        Assert.Contains(Gate, json, StringComparison.Ordinal);
        Assert.All(secrets, secret => Assert.DoesNotContain(secret, json, StringComparison.Ordinal));
    }

    [Fact]
    public void ANamedReadThatReachesItsLimitIsCapped()
    {
        Identity ann = Person("Ann");
        Track(1, Gate, B, ann, [1f, 0f]);
        Track(2, Door, B.AddMinutes(5), ann, [1f, 0f]);
        Track(3, Gate, B.AddMinutes(10), ann, [1f, 0f]);

        BodyMatchingReport capped = Measure(Limited(named: 2));
        BodyMatchingReport whole = Measure(Limited(named: 4));

        Assert.True(capped.Truth.Capped);
        Assert.Equal(2, capped.Truth.Tracks);
        Assert.False(whole.Truth.Capped);
        Assert.Equal(3, whole.Truth.Tracks);
    }

    [Fact]
    public void TheNamedReadTakesTheWindowBySeenThenMadeTime()
    {
        Identity ann = Person("Ann");
        string inside = Track(1, Gate, Now.AddDays(-5), null);
        string seenInside = Track(2, Gate, Now.AddDays(-6), null);
        string before = Track(3, Gate, Now.AddDays(-40), null);
        string after = Track(4, Gate, Now.AddDays(-7), null);
        string value = JsonSerializer.Serialize(new { quality = 0.6 });
        void Face(string objectId, DateTimeOffset? at, DateTimeOffset created) =>
            Assert.True(_enrichments.Add(new StoredEnrichment(objectId + "f0", objectId, "faces", FaceSightingStore.Kind, Tier2Tracks.Source, "m", "1", value, 0.9, ann.Id, null, at, created)));
        Face(inside, null, Now.AddDays(-5));
        Face(seenInside, Now.AddDays(-6), Now.AddDays(-50));
        Face(before, Now.AddDays(-40), Now.AddDays(-5));
        Face(after, Now.AddDays(1), Now.AddDays(-7));

        IReadOnlyList<StoredEnrichment> read = _enrichments.ByKeyBetween(FaceSightingStore.Kind, ann.Id, Now.AddDays(-30), Now, 10);

        Assert.Equal([inside, seenInside], read.Select(row => row.ObjectId).Order(StringComparer.Ordinal).Reverse());
    }

    [Fact]
    public void PlanningThatThrowsIsFailedAndANewRunMayStart()
    {
        Track(1, Gate, B, Person("Ann"), [1f, 0f]);
        BodyMatchingRuns runs = Runs(main: _ => throw new NotSupportedException("a bug"));

        Assert.Equal(BodyMatchingRuns.Failed, Measure(runs).State);
        Assert.Equal(BodyMatchingRuns.Failed, Measure(runs).State);
    }

    [Fact]
    public void AFaceWithNoQualityStillNamesItsTrack()
    {
        Identity ann = Person("Ann");
        string track = Track(1, Gate, B, null, [1f, 0f]);
        Name(track, B, ann, 0, JsonSerializer.Serialize(new { size_px = 90 }));
        string unclear = Track(2, Door, B.AddMinutes(5), null, [1f, 0f]);
        Name(unclear, B.AddMinutes(5), ann, 0, JsonSerializer.Serialize(new { size_px = 90, quality = 0.01 }));

        BodyMatchingReport report = Measure();

        Assert.Equal(new TruthCounts(1, 0, 1, 0, 1, 0, false), report.Truth);
    }

    [Fact]
    public void AReviewOrMarkForAnotherPersonKeepsTheTrack()
    {
        Identity ann = Person("Ann");
        Identity bob = Person("Bob");
        string track = Track(1, Gate, B, ann, [1f, 0f]);
        _calibration.SetVerdict(track, bob.Id, "admin", FaceCalibrationStore.Wrong, 0.4);
        Assert.True(_sightings.AddNotPerson(track, bob.Id, B));

        BodyMatchingReport report = Measure();

        Assert.Equal(new TruthCounts(1, 0, 1, 0, 1, 0, false), report.Truth);
    }

    [Fact]
    public void OpenAndDeletedTracksAreSkippedNotExcluded()
    {
        Identity ann = Person("Ann");
        string open = GlobalIds.Prefix(B) + $"{1:x20}";
        Assert.NotNull(_objects.UpsertDetector(new ObjectRow(open, Gate, AnalysisSources.ServerAnalytics, "person", null, B, null, null, 0.8, "site:s:1", null, null, B,
            Stream: "sub", Model: "m", ModelVersion: "1")));
        Name(open, B, ann, 0);
        string gone = Track(2, Door, B.AddMinutes(5), ann, [1f, 0f]);
        _harness.Database.Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM objects WHERE id = $id;";
            command.Parameters.AddWithValue("$id", gone);
            return command.ExecuteNonQuery();
        });

        BodyMatchingReport report = Measure();

        Assert.Equal(BodyMatchingRuns.Done, report.State);
        Assert.Equal(new TruthCounts(0, 0, 0, 0, 0, 0, false), report.Truth);
    }

    [Fact]
    public void OnePicturePairsAreSampledToTheCap()
    {
        Track(1, Gate, B, 3, new Box(0.0f, 0.2f, 0.2f, 0.8f), null, [1f, 0f]);
        Track(2, Gate, B, 3, new Box(0.4f, 0.2f, 0.6f, 0.8f), null, [0f, 1f]);
        Track(3, Gate, B, 3, new Box(0.8f, 0.2f, 1.0f, 0.8f), null, [0.6f, 0.8f]);

        BodyMatchingReport whole = Measure();
        BodyMatchingReport sampled = Measure(Limited(pairs: 2));

        Assert.Equal(3, Assert.Single(whole.Arms).OnePicture.Pairs);
        Assert.Equal(2, Assert.Single(sampled.Arms).OnePicture.Pairs);
    }
}
