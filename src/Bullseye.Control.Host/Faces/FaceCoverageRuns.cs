using System.Text.Json;
using Bullseye.Control.Domain.Faces;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Wire = Bullseye.Contracts.Ai;

namespace Bullseye.Control.Host.Faces;

/// <summary>
/// The latest face coverage measurement: the analysis of the normal passes over [<paramref name="From"/>, <paramref name="To"/>) and,
/// when a sample was asked for, the dense re-read so far. Numbers and camera ids only.
/// </summary>
/// <param name="Id">The run's id.</param>
/// <param name="State">
/// <c>planning</c> while the analysis reads the tracks (nothing else is filled yet), <c>reading</c> while the dense re-read's jobs wait or
/// run, <c>done</c>, or <c>failed</c> when the tracks could not be read.
/// </param>
/// <param name="HeadRatio">The share of a person's box height taken as their head (<see cref="FaceCoverage.HeadRatio"/>).</param>
/// <param name="FloorPx">The least face height of a sample (<see cref="FaceEnrolment.LeastSizePx"/>), the line every "80" count uses.</param>
/// <param name="Capped">Whether the window held more person tracks than are read (<see cref="FaceCoverageRuns.MostTracks"/>): the newest were.</param>
/// <param name="Sampled">How many tracks the dense re-read took; 0 when none was asked for.</param>
/// <param name="Jobs">How many measure jobs it queued.</param>
/// <param name="Pending">How many of them still wait or run.</param>
public sealed record FaceCoverageReport(
    string Id,
    string State,
    DateTimeOffset Made,
    DateTimeOffset From,
    DateTimeOffset To,
    double HeadRatio,
    int FloorPx,
    bool Capped,
    IReadOnlyList<CoverageCamera> Cameras,
    int Sampled,
    int Jobs,
    int Pending,
    IReadOnlyList<RereadCamera> Reread);

/// <summary>
/// Measures where good faces are lost, for an admin to run before and after a change to the face pipeline:
/// <list type="bullet">
/// <item>The analysis (<see cref="FaceCoverage"/>) reads the window's person tracks and their face rows, and writes nothing. It runs in
/// the background (<see cref="Start"/> answers at once with the run), so no request waits on thousands of reads.</item>
/// <item>The dense re-read, when asked for, queues <see cref="Tier2Classes.Measure"/> jobs of the faces module for a sample of the window's
/// newest tracks spread over the cameras (<see cref="FaceReread"/>): the lowest-priority background work, through the same start gate as the
/// rest. Their answers come here, never to the faces ingest (<see cref="Tier2Dispatcher.Measures"/>), and are only counted in memory: no row,
/// crop, vector or event is written, and nothing is deleted.</item>
/// </list>
/// One run at a time: a new one is refused while one plans, or while any measure job of the module is still queued, a run's from before a
/// restart included (its answers are settled with nothing kept). Only the latest measurement is kept, in memory: a restart forgets it.
/// </summary>
public sealed class FaceCoverageRuns : ITier2Results
{
    /// <summary>The window and sample an admin gets unless they say otherwise, and the most they may ask for.</summary>
    public const int DefaultDays = 7, MostDays = 30, DefaultSample = 50, MostSample = 200;

    /// <summary>The most tracks of a window the analysis reads (newest first): a week of a busy site's people.</summary>
    public const int MostTracks = 20_000;

    /// <summary>The kind of a measured frame's answer (the AI host's <c>FaceMeasure.Kind</c>).</summary>
    public const string MeasuredKind = "face_measure";

    /// <summary>A run's states (<see cref="FaceCoverageReport.State"/>).</summary>
    public const string Planning = "planning", Reading = "reading", Done = "done", Failed = "failed";

    private readonly ModuleManifest _module;
    private readonly ModuleTier2 _tier2;
    private readonly ObjectStore _objects;
    private readonly EnrichmentStore _enrichments;
    private readonly SettingsStore _settings;
    private readonly Tier2JobStore _jobs;
    private readonly TimeProvider _time;
    private readonly Func<string, (int Width, int Height)?> _mainSize;
    private readonly Func<Action, Task> _background;
    private readonly Lock _gate = new();
    private Run? _run;

    /// <param name="module">The faces module: its manifest declares tier-2 work on person tracks.</param>
    /// <param name="mainSize">A camera's main stream size by id, null when unknown: the head is estimated in its pixels.</param>
    /// <param name="background">Runs a run's planning off the caller's thread; the thread pool unless said.</param>
    public FaceCoverageRuns(ModuleManifest module, ObjectStore objects, EnrichmentStore enrichments, SettingsStore settings, Tier2JobStore jobs,
        TimeProvider time, Func<string, (int Width, int Height)?>? mainSize = null, Func<Action, Task>? background = null)
    {
        _module = module ?? throw new ArgumentNullException(nameof(module));
        _tier2 = module.Tier2 ?? throw new ArgumentException("The module declares no tier-2 work.", nameof(module));
        _objects = objects ?? throw new ArgumentNullException(nameof(objects));
        _enrichments = enrichments ?? throw new ArgumentNullException(nameof(enrichments));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _mainSize = mainSize ?? (_ => null);
        _background = background ?? (plan => Task.Run(plan));
    }

    public string ModuleId => _module.Id;

    /// <summary>
    /// Starts measuring the last <paramref name="days"/>, with a dense re-read of up to <paramref name="sample"/> tracks (none for 0), and
    /// answers at once with the run, <c>planning</c>: the analysis and the queueing run in the background. Replaces the latest measurement.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The days or the sample are out of bounds.</exception>
    /// <exception cref="InvalidOperationException">A run is planning, or measure jobs of the module are still queued.</exception>
    public FaceCoverageReport Start(int days, int sample)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(days, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(days, MostDays);
        ArgumentOutOfRangeException.ThrowIfNegative(sample);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sample, MostSample);
        Run run;
        FaceCoverageReport started;
        lock (_gate)
        {
            // Checked and taken under one gate, and the queue asked too: a second start, or a run from before a restart, is refused.
            if (_run is { State: Planning } || _jobs.CountOf(_module.Id, Tier2Classes.Measure) > 0)
            {
                throw new InvalidOperationException("A face coverage run is still going.");
            }

            DateTimeOffset now = _time.GetUtcNow();
            run = new Run(Guid.NewGuid().ToString("N"), now, now - TimeSpan.FromDays(days), sample);
            _run = run;
            started = Report(run);
        }

        _ = _background(() => Plan(run));
        return started;
    }

    /// <summary>The latest measurement, its re-read counted so far; null before the first.</summary>
    public FaceCoverageReport? Latest()
    {
        lock (_gate)
        {
            return _run is { } run ? Report(run) : null;
        }
    }

    /// <summary>A measure job's answer, empty or not: each measured frame is counted on its track. A job of no current run is let go.</summary>
    public void Accept(Tier2QueuedJob job, Wire.Tier2Reply reply)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(reply);
        lock (_gate)
        {
            if (_run is not { } run || !run.Jobs.TryGetValue(job.Id, out string? objectId))
            {
                return;
            }

            Sampled track = run.Tracks[objectId];
            foreach (Wire.Enrichment read in reply.Enrichments.Where(read => read.Kind == MeasuredKind))
            {
                if (Frame(read) is { } frame)
                {
                    track.Keep(frame);
                }
            }

            run.Answered.Add(job.Id);
        }
    }

    /// <summary>
    /// A run's planning, in the background: the analysis read without the gate, then its jobs queued and taken on under it, so no answer
    /// comes before the run knows its job.
    /// </summary>
    private void Plan(Run run)
    {
        try
        {
            DateTimeOffset now = run.Made;
            IReadOnlyList<ObjectRow> found = _objects.DetectorBetween(run.From, now, MostTracks);
            ObjectRow[] people = [.. found.Where(row => row.End is not null && Tier2Tracks.Wanted(_tier2, row.Label, row.Weak))];
            var least = new Dictionary<string, double>(StringComparer.Ordinal);
            var reads = people.ToDictionary(row => row.Id, row => Reads(row, least), StringComparer.Ordinal);
            IReadOnlyList<CoverageCamera> cameras = FaceCoverage.Of(people.Select(row => new CoverageTrack(row.CameraId, row.BoxPath, reads[row.Id])),
                camera => _mainSize(camera) is { Height: > 0 } size ? size.Height : null);

            // The re-read's sample: tracks with a box path to aim the head crop at, newest first, each camera in turn.
            IReadOnlyList<ObjectRow> sampled = FaceReread.Spread([.. people.Where(row => Tier2Moments.Boxes(row.BoxPath).Count > 0)], row => row.CameraId, run.Sample);
            var tracks = new Dictionary<string, Sampled>(StringComparer.Ordinal);
            var wanted = new List<(string ObjectId, Tier2NewJob Job)>();
            foreach (ObjectRow row in sampled)
            {
                IReadOnlyList<CoverageRead> normal = reads[row.Id];
                tracks[row.Id] = new Sampled(new RereadTrack(row.Id, row.CameraId, row.Start, row.End!.Value,
                    normal.Count == 0 ? 0 : normal.Max(read => read.SizePx), normal.Count == 0 ? 0 : normal.Max(read => read.Quality)));
                foreach (IReadOnlyList<DateTimeOffset> moments in FaceReread.Jobs(FaceReread.Moments(row.Start, row.End!.Value)))
                {
                    wanted.Add((row.Id, new Tier2NewJob(row.Id, row.CameraId, _module.Id, Tier2Classes.Measure, moments[0], moments[^1].AddMilliseconds(1), moments)));
                }
            }

            lock (_gate)
            {
                foreach ((Tier2QueuedJob job, string objectId) in _jobs.EnqueueAll([.. wanted.Select(each => each.Job)]).Zip(wanted.Select(each => each.ObjectId)))
                {
                    run.Jobs[job.Id] = objectId;
                    tracks[objectId].Jobs.Add(job.Id);
                }

                run.Planned(found.Count == MostTracks, cameras, tracks);
            }
        }
        catch (Exception error) when (error is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException)
        {
            lock (_gate)
            {
                run.State = Failed;
            }
        }
    }

    /// <summary>
    /// Under the gate: the report of a run. Its answers are counted as they come; the queue is asked once, and only while some job has not
    /// answered (a job dropped or given up never does), and a run with none left is done.
    /// </summary>
    private FaceCoverageReport Report(Run run)
    {
        int pending = 0;
        if (run.State == Reading)
        {
            int unanswered = run.Jobs.Count - run.Answered.Count;
            pending = unanswered <= 0 ? 0 : Math.Min(unanswered, _jobs.CountOf(_module.Id, Tier2Classes.Measure));
            if (pending == 0)
            {
                run.State = Done;
            }
        }

        IReadOnlyList<RereadCamera> reread = FaceReread.Of(run.Tracks.Values.Select(track =>
            (track.Track, track.Frames, pending == 0 || track.Jobs.All(run.Answered.Contains))));
        return new FaceCoverageReport(run.Id, run.State, run.Made, run.From, run.Made, FaceCoverage.HeadRatio, FaceEnrolment.LeastSizePx, run.Capped,
            run.Cameras, run.Tracks.Count, run.Jobs.Count, pending, reread);
    }

    /// <summary>The track's face rows from the footage, in time order, each with whether it settles the track at its camera's threshold.</summary>
    private IReadOnlyList<CoverageRead> Reads(ObjectRow row, Dictionary<string, double> least)
    {
        if (!least.TryGetValue(row.CameraId, out double threshold))
        {
            threshold = least[row.CameraId] = Tier2Enqueuer.LeastConfidence(_tier2, _settings.Resolve(row.CameraId).Settings);
        }

        return [.. _enrichments.ForObject(row.Id, _module.Id)
            .Where(read => read.Kind == _tier2.Kind && read.Source == Tier2Tracks.Source)
            .OrderBy(read => read.At ?? read.Created).ThenBy(read => read.Id, StringComparer.Ordinal)
            .Select(read => Read(read, threshold))
            .OfType<CoverageRead>()];
    }

    private CoverageRead? Read(Store.Enrichment read, double threshold)
    {
        try
        {
            using JsonDocument value = JsonDocument.Parse(read.Value);
            JsonElement root = value.RootElement;
            return new CoverageRead(
                root.TryGetProperty(FaceIngest.JobKey, out JsonElement job) && job.ValueKind == JsonValueKind.String ? job.GetString()! : string.Empty,
                root.TryGetProperty("size_px", out JsonElement size) && size.TryGetInt32(out int px) ? px : 0,
                root.TryGetProperty("quality", out JsonElement quality) && quality.TryGetDouble(out double q) ? q : 0,
                Tier2Tracks.Settles(_tier2, threshold, read.Source, read.Confidence, read.Value));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static RereadFrame? Frame(Wire.Enrichment read)
    {
        try
        {
            using JsonDocument value = JsonDocument.Parse(read.ValueJson);
            JsonElement root = value.RootElement;
            return root.TryGetProperty("size_px", out JsonElement size) && size.TryGetInt32(out int px)
                ? new RereadFrame(
                    DateTimeOffset.FromUnixTimeMilliseconds(read.AtUnixMs),
                    px,
                    root.TryGetProperty("quality", out JsonElement quality) && quality.TryGetDouble(out double q) ? q : 0,
                    root.TryGetProperty("cut", out JsonElement cut) && cut.ValueKind == JsonValueKind.True,
                    root.TryGetProperty("native", out JsonElement native) && native.ValueKind == JsonValueKind.True)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// A sampled track, its jobs, and of the frames measured so far only what the counts need: the frame of its largest face (the best
    /// quality among equals) and the frame of its best quality.
    /// </summary>
    private sealed class Sampled(RereadTrack track)
    {
        private RereadFrame? _largest;
        private RereadFrame? _sharpest;

        public RereadTrack Track { get; } = track;

        public List<string> Jobs { get; } = [];

        public IReadOnlyList<RereadFrame> Frames => [.. new[] { _largest, _sharpest }.OfType<RereadFrame>().Distinct()];

        public void Keep(RereadFrame frame)
        {
            if (_largest is null || frame.SizePx > _largest.SizePx || (frame.SizePx == _largest.SizePx && frame.Quality > _largest.Quality))
            {
                _largest = frame;
            }

            if (_sharpest is null || frame.Quality > _sharpest.Quality)
            {
                _sharpest = frame;
            }
        }
    }


    /// <summary>A measurement: its window and sample, then its analysis, its sampled tracks and which of its jobs have answered.</summary>
    private sealed class Run(string id, DateTimeOffset made, DateTimeOffset from, int sample)
    {
        public string Id { get; } = id;

        public DateTimeOffset Made { get; } = made;

        public DateTimeOffset From { get; } = from;

        public int Sample { get; } = sample;

        public string State { get; set; } = Planning;

        public bool Capped { get; private set; }

        public IReadOnlyList<CoverageCamera> Cameras { get; private set; } = [];

        public IReadOnlyDictionary<string, Sampled> Tracks { get; private set; } = new Dictionary<string, Sampled>(StringComparer.Ordinal);

        public Dictionary<string, string> Jobs { get; } = new(StringComparer.Ordinal);

        public HashSet<string> Answered { get; } = new(StringComparer.Ordinal);

        /// <summary>The planning's result: reading while it queued jobs, else done.</summary>
        public void Planned(bool capped, IReadOnlyList<CoverageCamera> cameras, IReadOnlyDictionary<string, Sampled> tracks)
        {
            Capped = capped;
            Cameras = cameras;
            Tracks = tracks;
            State = Jobs.Count > 0 ? Reading : Done;
        }
    }
}
