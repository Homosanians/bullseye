using System.Text.Json;
using Bullseye.Control.Domain.Faces;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.SmartSearch;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Control.Host.Faces;

/// <summary>
/// The truth a body matching run scored: the person tracks of the window a clear face named, each once.
/// </summary>
/// <param name="Tracks">The tracks kept as truth, before <see cref="BodyMatching.Capped"/>.</param>
/// <param name="Reviewed">Of them, those an admin reviewed as right for their person.</param>
/// <param name="Unreviewed">Of them, those with no review for their person.</param>
/// <param name="Excluded">The named tracks left out: reviewed wrong, marked Not &lt;name&gt;, or named as two people.</param>
/// <param name="People">The persons the truth holds.</param>
/// <param name="WithoutVector">The tracks scored for (the truth after <see cref="BodyMatching.Capped"/>, and the one-picture pairs'
/// tracks) with no stored image vector of the arm's model and version, so none of their pairs is scored.</param>
/// <param name="Capped">A person's named faces in the window reached <see cref="BodyMatchingRuns.MostNamedRows"/>: only their newest were read.</param>
public sealed record TruthCounts(int Tracks, int Reviewed, int Unreviewed, int Excluded, int People, int WithoutVector, bool Capped);

/// <summary>A person's walks from one camera to another: how many, and the median gap from leaving one to appearing on the other.</summary>
public sealed record CameraHop(string From, string To, int Seen, double? MedianSeconds);

/// <summary>
/// The latest body matching measurement over [<paramref name="From"/>, <paramref name="To"/>]. Numbers and camera ids only: no track,
/// person, name or event.
/// </summary>
/// <param name="State"><c>planning</c> while it reads (nothing else is filled yet), <c>done</c>, or <c>failed</c> when its reading failed.</param>
/// <param name="Hops">The hop rows of at least <see cref="BodyMatchingRuns.LeastHopsSeen"/> walks from at least
/// <see cref="BodyMatchingRuns.LeastHopPeople"/> people.</param>
/// <param name="HiddenHops">The walks of the hop rows under that floor, not shown one by one.</param>
/// <param name="ReadinessCapped">The readiness read hit <see cref="FaceCoverageRuns.MostTracks"/> and holds the newest tracks only.</param>
/// <param name="TooFewPeople">The truth holds fewer than <see cref="BodyMatchingRuns.LeastPeople"/> people: the arms and hops are
/// empty, since they would be one person's figures.</param>
public sealed record BodyMatchingReport(
    string Id,
    string State,
    DateTimeOffset Made,
    DateTimeOffset From,
    DateTimeOffset To,
    TruthCounts Truth,
    IReadOnlyList<ArmResult> Arms,
    IReadOnlyList<CameraHop> Hops,
    int HiddenHops,
    IReadOnlyList<ReadinessCamera> Readiness,
    bool ReadinessCapped,
    bool TooFewPeople);

/// <summary>
/// Measures how well the image vectors stored for person tracks tell one person from another across cameras and days, for an admin
/// to decide on cross-camera matching before any is built:
/// <list type="bullet">
/// <item>The truth is the window's person tracks a clear face named (<see cref="FaceSightingStore"/>'s search key), each once, whatever
/// their age within the window: a track reviewed wrong for its person, marked Not &lt;name&gt;, or whose faces name two people is left out.</item>
/// <item>The stored arm (<see cref="StoredArm"/>) scores the image vectors already stored for those tracks (<see cref="BodyMatching"/>),
/// with the pairs of one picture (<see cref="GaitReadiness.OnePicture"/>) as more pairs surely of two persons.</item>
/// <item>Hops count each person's walks between two cameras; readiness counts the tracks a gait model could read.</item>
/// <item>No figure is one person's: under <see cref="LeastPeople"/> people the arms and hops are empty, a hop row needs
/// <see cref="LeastHopsSeen"/> walks by <see cref="LeastHopPeople"/> people, and a spread's percentiles
/// <see cref="BodyMatching.LeastScoredForSpread"/> scored pairs.</item>
/// </list>
/// It reads only: no job is queued, nothing is written and nothing is deleted. It runs in the background (<see cref="Start"/> answers at
/// once), one run at a time; only the latest is kept, in memory, so a restart forgets it.
/// </summary>
public sealed class BodyMatchingRuns
{
    /// <summary>The window an admin gets unless they say otherwise, and the most they may ask for.</summary>
    public const int DefaultDays = 30, MostDays = 30;

    /// <summary>A run's states (<see cref="BodyMatchingReport.State"/>).</summary>
    public const string Planning = "planning", Done = "done", Failed = "failed";

    /// <summary>
    /// The arm that scores the image vectors stored for the tracks, of one model and version: the newest among the capped truth's.
    /// </summary>
    public const string StoredArm = "smart_search_image";

    /// <summary>The most named face rows read per person, newest first: years of a household's sightings.</summary>
    public const int MostNamedRows = 50_000;

    /// <summary>The longest gap from leaving one camera to appearing on another that counts as a hop.</summary>
    public static readonly TimeSpan MostHopGap = TimeSpan.FromMinutes(10);

    /// <summary>The fewest people in the truth the arms and hops are reported for: with fewer, they are one or two people's figures.</summary>
    public const int LeastPeople = 3;

    /// <summary>The fewest walks, and the fewest people walking them, a hop row is shown for; the rest are counted together.</summary>
    public const int LeastHopsSeen = 5, LeastHopPeople = 2;

    private readonly ModuleManifest _module;
    private readonly ModuleTier2 _tier2;
    private readonly ObjectStore _objects;
    private readonly EnrichmentStore _enrichments;
    private readonly IdentityStore _identities;
    private readonly FaceCalibrationStore _calibration;
    private readonly FaceSightingStore _sightings;
    private readonly EmbeddingStore _embeddings;
    private readonly TimeProvider _time;
    private readonly Func<string, (int Height, double? Fps)?> _main;
    private readonly Func<Action, Task> _background;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private Run? _run;

    /// <summary>The most named face rows read per person (<see cref="MostNamedRows"/>); smaller in tests.</summary>
    internal int MostNamedReads { get; init; } = MostNamedRows;

    /// <summary>The most one-picture pairs scored (<see cref="BodyMatching.MostFalsePairs"/>); smaller in tests.</summary>
    internal int MostOnePicturePairs { get; init; } = BodyMatching.MostFalsePairs;

    /// <param name="module">The faces module: its manifest declares tier-2 work on person tracks.</param>
    /// <param name="main">A camera's main stream height and frame rate by id, null when unknown: readiness is counted in them.</param>
    /// <param name="background">Runs a run's planning off the caller's thread; a long-running task of its own unless said.</param>
    /// <param name="loggers">Where a failed run says why; nowhere unless said.</param>
    public BodyMatchingRuns(ModuleManifest module, ObjectStore objects, EnrichmentStore enrichments, IdentityStore identities, FaceCalibrationStore calibration,
        FaceSightingStore sightings, EmbeddingStore embeddings, TimeProvider time, Func<string, (int Height, double? Fps)?>? main = null,
        Func<Action, Task>? background = null, ILoggerFactory? loggers = null)
    {
        _module = module ?? throw new ArgumentNullException(nameof(module));
        _tier2 = module.Tier2 ?? throw new ArgumentException("The module declares no tier-2 work.", nameof(module));
        _objects = objects ?? throw new ArgumentNullException(nameof(objects));
        _enrichments = enrichments ?? throw new ArgumentNullException(nameof(enrichments));
        _identities = identities ?? throw new ArgumentNullException(nameof(identities));
        _calibration = calibration ?? throw new ArgumentNullException(nameof(calibration));
        _sightings = sightings ?? throw new ArgumentNullException(nameof(sightings));
        _embeddings = embeddings ?? throw new ArgumentNullException(nameof(embeddings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _main = main ?? (_ => null);
        _background = background ?? (plan => Task.Factory.StartNew(plan, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default));
        _logger = (loggers ?? NullLoggerFactory.Instance).CreateLogger(ControlLog.AiCategory);
    }

    public string ModuleId => _module.Id;

    /// <summary>
    /// Starts measuring the last <paramref name="days"/> and answers at once with the run, <c>planning</c>: the reading runs in the
    /// background. Replaces the latest measurement.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The days are out of bounds.</exception>
    /// <exception cref="InvalidOperationException">A run is planning.</exception>
    public BodyMatchingReport Start(int days)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(days, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(days, MostDays);
        Run run;
        lock (_gate)
        {
            if (_run is { State: Planning })
            {
                throw new InvalidOperationException("A body matching run is still going.");
            }

            DateTimeOffset now = _time.GetUtcNow();
            run = new Run(Guid.NewGuid().ToString("N"), now, now - TimeSpan.FromDays(days));
            _run = run;
        }

        BodyMatchingReport started = run.Report();
        try
        {
            _ = _background(() => Plan(run));
        }
#pragma warning disable CA1031 // Any failure to start it: the run must never stay planning, refusing every later one.
        catch (Exception error)
#pragma warning restore CA1031
        {
            Fail(run, error);
            lock (_gate)
            {
                return run.Report();
            }
        }

        return started;
    }

    /// <summary>The latest measurement; null before the first.</summary>
    public BodyMatchingReport? Latest()
    {
        lock (_gate)
        {
            return _run?.Report();
        }
    }

    /// <summary>A run's reading, in the background, without the gate; its result taken on under it.</summary>
    private void Plan(Run run)
    {
        try
        {
            (IReadOnlyList<MatchTrack> named, TruthCounts counts) = Truth(run.From, run.Made);
            var stored = new StoredVectors(_embeddings);
            IReadOnlyList<MatchTrack> truth = stored.Truth(BodyMatching.Capped(named));
            IReadOnlyList<ObjectRow> found = _objects.DetectorBetween(run.From, run.Made, FaceCoverageRuns.MostTracks);
            ObjectRow[] people = [.. found.Where(row => row.End is not null && Tier2Tracks.Wanted(_tier2, row.Label, row.Weak))];
            PathTrack[] paths = [.. people.Select(row => new PathTrack(row.Id, row.CameraId, row.Start, row.BoxPath))];
            IReadOnlyList<ReadinessCamera> readiness = GaitReadiness.Of(paths, _main);
            bool tooFew = counts.People < LeastPeople;
            ArmResult[] arms = [];
            if (!tooFew)
            {
                (List<MatchPair> sample, int onePictureFound) = OnePicture(paths, people, named, truth, stored);
                arms = [BodyMatching.Of(StoredArm, truth, sample, onePictureFound)];
            }

            (IReadOnlyList<CameraHop> hops, int hidden) = tooFew ? ([], 0) : Hops(named);
            counts = counts with { WithoutVector = stored.Without };
            lock (_gate)
            {
                run.Planned(counts, arms, hops, hidden, readiness, found.Count == FaceCoverageRuns.MostTracks, tooFew);
            }
        }
#pragma warning disable CA1031 // Any failure, a bug's included: the run runs unobserved, and must never stay planning, refusing every later one.
        catch (Exception error)
#pragma warning restore CA1031
        {
            Fail(run, error);
        }
    }

    /// <summary>Marks the run failed and says why: the error's type and message only.</summary>
    private void Fail(Run run, Exception error)
    {
        lock (_gate)
        {
            run.State = Failed;
        }

        ControlLog.BodyMatchingFailed(_logger, error.GetType().Name, error.Message);
    }

    /// <summary>
    /// The window's named tracks, uncapped, each once with its one person (no vectors yet), and their counts. A track counts when a clear
    /// face of it in the window names someone; it is left out when its clear faces name two people, it was reviewed wrong for its person,
    /// or marked Not &lt;name&gt; for them. A track gone or still open is not counted at all.
    /// </summary>
    private (IReadOnlyList<MatchTrack> Truth, TruthCounts Counts) Truth(DateTimeOffset from, DateTimeOffset to)
    {
        var named = new SortedSet<string>(StringComparer.Ordinal);
        bool capped = false;
        foreach (Identity identity in _identities.List(_module.Id))
        {
            IReadOnlyList<Store.Enrichment> rows = _enrichments.ByKeyBetween(FaceSightingStore.Kind, identity.Id, from, to, MostNamedReads);
            capped |= rows.Count == MostNamedReads;
            named.UnionWith(rows.Where(row => row.Module == _module.Id && Clear(row)).Select(row => row.ObjectId));
        }

        IReadOnlyDictionary<(string ObjectId, string IdentityId), bool> verdicts = _calibration.Verdicts();
        IReadOnlySet<(string ObjectId, string IdentityId)> marks = _sightings.NotPerson(named);
        var truth = new List<MatchTrack>();
        int reviewed = 0, excluded = 0;
        foreach (string objectId in named)
        {
            if (_objects.Find(objectId) is not { End: { } end } track)
            {
                continue;
            }

            string[] persons = [.. _enrichments.ForObject(objectId, _module.Id)
                .Where(row => row.Kind == FaceSightingStore.Kind && row.SearchKey is not null && Clear(row))
                .Select(row => row.SearchKey!)
                .Distinct(StringComparer.Ordinal)];
            if (persons is not [{ } person]
                || (verdicts.TryGetValue((objectId, person), out bool right) && !right)
                || marks.Contains((objectId, person)))
            {
                excluded++;
                continue;
            }

            reviewed += verdicts.ContainsKey((objectId, person)) ? 1 : 0;
            truth.Add(new MatchTrack(objectId, track.CameraId, track.Start, end, person, []));
        }

        return (truth, new TruthCounts(truth.Count, reviewed, truth.Count - reviewed, excluded,
            truth.Select(track => track.Person).Distinct(StringComparer.Ordinal).Count(), 0, capped));
    }

    /// <summary>
    /// The pairs of tracks seen in one picture, surely two persons, but for those of two capped truth tracks (already a pair of named
    /// apart): at most <see cref="MostOnePicturePairs"/>, a fixed sample (seed 0) of more, and how many there were. A named track keeps
    /// its person; any other has none. Vectors are read for the sampled tracks only.
    /// </summary>
    /// <param name="named">The truth before the cap: a track the cap left out still has its person.</param>
    /// <param name="truth">The capped truth, its vectors read.</param>
    private (List<MatchPair> Sample, int Found) OnePicture(IReadOnlyList<PathTrack> paths, IReadOnlyList<ObjectRow> people,
        IReadOnlyList<MatchTrack> named, IReadOnlyList<MatchTrack> truth, StoredVectors stored)
    {
        var tracks = truth.ToDictionary(track => track.Key, StringComparer.Ordinal);
        (string A, string B)[] all = [.. GaitReadiness.OnePicture(paths).Where(pair => !(tracks.ContainsKey(pair.A) && tracks.ContainsKey(pair.B)))];
        int most = MostOnePicturePairs;
        var sample = new List<(string A, string B)>(Math.Min(all.Length, most));
        var random = new Random(0);
        for (int seen = 0; seen < all.Length; seen++)
        {
            if (sample.Count < most)
            {
                sample.Add(all[seen]);
            }
            else if (random.Next(seen + 1) is var slot && slot < most)
            {
                sample[slot] = all[seen];
            }
        }

        var rows = people.ToDictionary(row => row.Id, StringComparer.Ordinal);
        var persons = named.ToDictionary(track => track.Key, track => track.Person, StringComparer.Ordinal);
        MatchTrack Of(string key)
        {
            if (!tracks.TryGetValue(key, out MatchTrack? track))
            {
                ObjectRow row = rows[key];
                tracks[key] = track = new MatchTrack(key, row.CameraId, row.Start, row.End!.Value, persons.GetValueOrDefault(key), stored.Of(key));
            }

            return track;
        }

        return ([.. sample.Select(pair => new MatchPair(Of(pair.A), Of(pair.B), Same: false))], all.Length);
    }

    /// <summary>
    /// For each person, their truth tracks in start order, uncapped: each two in a row on two cameras, the second starting 0 to
    /// <see cref="MostHopGap"/> after the first ended, is a hop (two that overlap are none). Counted by the two cameras, in their order;
    /// a row of fewer than <see cref="LeastHopsSeen"/> walks or <see cref="LeastHopPeople"/> people is not shown, its walks counted in
    /// the hidden ones.
    /// </summary>
    private static (IReadOnlyList<CameraHop> Hops, int Hidden) Hops(IReadOnlyList<MatchTrack> truth)
    {
        var rows = truth
            .GroupBy(track => track.Person, StringComparer.Ordinal)
            .SelectMany(person =>
            {
                MatchTrack[] walk = [.. person.OrderBy(track => track.Start).ThenBy(track => track.Key, StringComparer.Ordinal)];
                return walk.Zip(walk.Skip(1))
                    .Where(step => !string.Equals(step.First.CameraId, step.Second.CameraId, StringComparison.Ordinal))
                    .Select(step => (Person: person.Key, step.First.CameraId, To: step.Second.CameraId, Gap: step.Second.Start - step.First.End))
                    .Where(step => step.Gap >= TimeSpan.Zero && step.Gap <= MostHopGap);
            })
            .GroupBy(step => (From: step.CameraId, step.To))
            .OrderBy(hop => hop.Key.From, StringComparer.Ordinal)
            .ThenBy(hop => hop.Key.To, StringComparer.Ordinal)
            .Select(hop => (Row: new CameraHop(hop.Key.From, hop.Key.To, hop.Count(), Median([.. hop.Select(step => step.Gap.TotalSeconds)])),
                People: hop.Select(step => step.Person).Distinct(StringComparer.Ordinal).Count()))
            .ToArray();
        bool Shown((CameraHop Row, int People) hop) => hop.Row.Seen >= LeastHopsSeen && hop.People >= LeastHopPeople;
        return ([.. rows.Where(Shown).Select(hop => hop.Row)], rows.Where(hop => !Shown(hop)).Sum(hop => hop.Row.Seen));
    }

    /// <summary>
    /// Whether a face row may name (<see cref="FaceClarity"/>): a name on a face whose stored quality is under the floor is no name. A row
    /// with no quality is taken as it is: its absence says nothing of the face.
    /// </summary>
    private static bool Clear(Store.Enrichment row)
    {
        try
        {
            using JsonDocument value = JsonDocument.Parse(row.Value);
            return value.RootElement.ValueKind != JsonValueKind.Object
                || !value.RootElement.TryGetProperty("quality", out JsonElement quality)
                || !quality.TryGetDouble(out double q)
                || FaceClarity.IsClear(q);
        }
        catch (JsonException)
        {
            return true;
        }
    }

    private static double? Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0)
        {
            return null;
        }

        double[] sorted = [.. values.Order()];
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    /// <summary>
    /// One run's stored image vectors, each track's read once and made unit length again (they are stored as half floats). The arm's
    /// model and version are those of the newest vector (by its made time) of the capped truth; a track keeps only vectors of them, so
    /// two models are never scored against each other. A track left with none is counted (<see cref="Without"/>).
    /// </summary>
    private sealed class StoredVectors(EmbeddingStore embeddings)
    {
        private readonly Dictionary<string, IReadOnlyList<float[]>> _read = new(StringComparer.Ordinal);
        private readonly HashSet<string> _without = new(StringComparer.Ordinal);
        private (string Model, string Version)? _model;

        /// <summary>The tracks read with no vector of the arm's model and version.</summary>
        public int Without => _without.Count;

        /// <summary>The capped truth with its vectors; it sets the arm's model and version. Called once, first.</summary>
        public IReadOnlyList<MatchTrack> Truth(IReadOnlyList<MatchTrack> capped)
        {
            IReadOnlyList<Embedding>[] stored = [.. capped.Select(track => Stored(track.Key))];
            Embedding? newest = stored.SelectMany(vectors => vectors)
                .OrderByDescending(vector => vector.Created)
                .ThenByDescending(vector => vector.Id, StringComparer.Ordinal)
                .FirstOrDefault();
            _model = newest is null ? null : (newest.Model, newest.ModelVersion);
            return [.. capped.Select((track, i) => track with { Vectors = Keep(track.Key, stored[i]) })];
        }

        /// <summary>A track's vectors of the arm's model and version, read once.</summary>
        public IReadOnlyList<float[]> Of(string key) => _read.TryGetValue(key, out IReadOnlyList<float[]>? vectors) ? vectors : Keep(key, Stored(key));

        private IReadOnlyList<Embedding> Stored(string key) => embeddings.ForOwner("object", key, SceneStore.VectorKind);

        private IReadOnlyList<float[]> Keep(string key, IReadOnlyList<Embedding> stored)
        {
            IReadOnlyList<float[]> vectors = _model is ({ } model, { } version)
                ? [.. stored.Where(vector => vector.Model == model && vector.ModelVersion == version).Select(vector => Unit(vector.Vector)).OfType<float[]>()]
                : [];
            _read[key] = vectors;
            if (vectors.Count == 0)
            {
                _without.Add(key);
            }

            return vectors;
        }

        private static float[]? Unit(IReadOnlyList<float> vector)
        {
            double length = Math.Sqrt(vector.Sum(value => (double)value * value));
            return length > 0 && double.IsFinite(length) ? [.. vector.Select(value => (float)(value / length))] : null;
        }
    }

    /// <summary>A measurement: its window, then its result once read.</summary>
    private sealed class Run(string id, DateTimeOffset made, DateTimeOffset from)
    {
        public string Id { get; } = id;

        public DateTimeOffset Made { get; } = made;

        public DateTimeOffset From { get; } = from;

        public string State { get; set; } = Planning;

        private TruthCounts _truth = new(0, 0, 0, 0, 0, 0, false);
        private IReadOnlyList<ArmResult> _arms = [];
        private IReadOnlyList<CameraHop> _hops = [];
        private int _hiddenHops;
        private IReadOnlyList<ReadinessCamera> _readiness = [];
        private bool _capped, _tooFew;

        public void Planned(TruthCounts truth, IReadOnlyList<ArmResult> arms, IReadOnlyList<CameraHop> hops, int hiddenHops,
            IReadOnlyList<ReadinessCamera> readiness, bool capped, bool tooFew)
        {
            (_truth, _arms, _hops, _hiddenHops, _readiness, _capped, _tooFew) = (truth, arms, hops, hiddenHops, readiness, capped, tooFew);
            State = Done;
        }

        public BodyMatchingReport Report() => new(Id, State, Made, From, Made, _truth, _arms, _hops, _hiddenHops, _readiness, _capped, _tooFew);
    }
}
