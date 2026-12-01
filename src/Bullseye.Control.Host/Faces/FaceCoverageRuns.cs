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
/// <item>The analysis (<see cref="FaceCoverage"/>) reads the window's person tracks and their face rows, and writes nothing.</item>
/// <item>The dense re-read, when asked for, queues <see cref="Tier2Classes.Measure"/> jobs of the faces module for a sample of the window's
/// newest tracks spread over the cameras (<see cref="FaceReread"/>): background work under the analysis budget, after every class but the
/// second look, so it never holds live work up. Their answers come here, never to the faces ingest (<see cref="Tier2Dispatcher.Measures"/>),
/// and are only counted in memory: no row, crop, vector or event is written, and nothing is deleted.</item>
/// </list>
/// Only the latest measurement is kept, in memory: a restart forgets it, and its measure jobs left in the queue are settled with nothing kept.
/// </summary>
public sealed class FaceCoverageRuns : ITier2Results
{
    /// <summary>The window and sample an admin gets unless they say otherwise, and the most they may ask for.</summary>
    public const int DefaultDays = 7, MostDays = 30, DefaultSample = 50, MostSample = 200;

    /// <summary>The most tracks of a window the analysis reads (newest first): a week of a busy site's people.</summary>
    public const int MostTracks = 20_000;

    /// <summary>The kind of a measured frame's answer (the AI host's <c>FaceMeasure.Kind</c>).</summary>
    public const string MeasuredKind = "face_measure";

    private readonly ModuleManifest _module;
    private readonly ModuleTier2 _tier2;
    private readonly ObjectStore _objects;
    private readonly EnrichmentStore _enrichments;
    private readonly SettingsStore _settings;
    private readonly Tier2JobStore _jobs;
    private readonly TimeProvider _time;
    private readonly Func<string, (int Width, int Height)?> _mainSize;
    private readonly Lock _gate = new();
    private Run? _run;

    /// <param name="module">The faces module: its manifest declares tier-2 work on person tracks.</param>
    /// <param name="mainSize">A camera's main stream size by id, null when unknown: the head is estimated in its pixels.</param>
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
    }

    public string ModuleId => _module.Id;

    /// <summary>Whether a dense re-read is still going: a new measurement waits for it.</summary>
    private bool Going
    {
        get
        {
            lock (_gate)
            {
                return _run is { } run && Pending(run) > 0;
            }
        }
    }

    /// <summary>
    /// Measures the last <paramref name="days"/>: the analysis now, and a dense re-read of up to <paramref name="sample"/> tracks queued
    /// (none for 0). Replaces the latest measurement.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The days or the sample are out of bounds.</exception>
    /// <exception cref="InvalidOperationException">A dense re-read is still going.</exception>
    public FaceCoverageReport Start(int days, int sample)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(days, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(days, MostDays);
        ArgumentOutOfRangeException.ThrowIfNegative(sample);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sample, MostSample);
        if (Going)
        {
            throw new InvalidOperationException("A dense re-read is still going.");
        }

        DateTimeOffset now = _time.GetUtcNow();
        DateTimeOffset from = now - TimeSpan.FromDays(days);
        IReadOnlyList<ObjectRow> found = _objects.DetectorBetween(from, now, MostTracks);
        ObjectRow[] people = [.. found.Where(row => row.End is not null && Tier2Tracks.Wanted(_tier2, row.Label, row.Weak))];
        var least = new Dictionary<string, double>(StringComparer.Ordinal);
        var reads = people.ToDictionary(row => row.Id, row => Reads(row, least), StringComparer.Ordinal);
        IReadOnlyList<CoverageCamera> cameras = FaceCoverage.Of(people.Select(row => new CoverageTrack(row.CameraId, row.BoxPath, reads[row.Id])),
            camera => _mainSize(camera) is { Height: > 0 } size ? size.Height : null);

        // The re-read's sample: tracks with a box path to aim the head crop at, newest first, each camera in turn.
        IReadOnlyList<ObjectRow> sampled = FaceReread.Spread([.. people.Where(row => Tier2Moments.Boxes(row.BoxPath).Count > 0)], row => row.CameraId, sample);
        var tracks = new Dictionary<string, Sampled>(StringComparer.Ordinal);
        var jobs = new Dictionary<string, string>(StringComparer.Ordinal);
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

        foreach ((Tier2QueuedJob job, string objectId) in _jobs.EnqueueAll([.. wanted.Select(each => each.Job)]).Zip(wanted.Select(each => each.ObjectId)))
        {
            jobs[job.Id] = objectId;
            tracks[objectId].Jobs.Add(job.Id);
        }

        var run = new Run(now, from, found.Count == MostTracks, cameras, tracks, jobs);
        lock (_gate)
        {
            _run = run;
            return Report(run);
        }
    }

    /// <summary>The latest measurement, its re-read counted so far; null before the first.</summary>
    public FaceCoverageReport? Latest()
    {
        lock (_gate)
        {
            return _run is { } run ? Report(run) : null;
        }
    }

    /// <summary>A measure job's answer: each measured frame is counted on its track. Anything else, or a job of no current run, is let go.</summary>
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

    /// <summary>Under the gate: the report of a run, its pending jobs asked of the queue.</summary>
    private FaceCoverageReport Report(Run run)
    {
        IReadOnlyList<RereadCamera> reread = FaceReread.Of(run.Tracks.Values.Select(track =>
            (track.Track, track.Frames, track.Jobs.All(id => run.Answered.Contains(id) || !_jobs.Exists(id)))));
        return new FaceCoverageReport(string.Empty, string.Empty, run.Made, run.From, run.Made, FaceCoverage.HeadRatio, FaceEnrolment.LeastSizePx, run.Capped, run.Cameras,
            run.Tracks.Count, run.Jobs.Count, Pending(run), reread);
    }

    private int Pending(Run run) => run.Jobs.Keys.Count(id => !run.Answered.Contains(id) && _jobs.Exists(id));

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

    /// <summary>A measurement: its analysis, its sample and which of its jobs have answered.</summary>
    private sealed class Run(DateTimeOffset made, DateTimeOffset from, bool capped, IReadOnlyList<CoverageCamera> cameras,
        Dictionary<string, Sampled> tracks, Dictionary<string, string> jobs)
    {
        public DateTimeOffset Made { get; } = made;

        public DateTimeOffset From { get; } = from;

        public bool Capped { get; } = capped;

        public IReadOnlyList<CoverageCamera> Cameras { get; } = cameras;

        public Dictionary<string, Sampled> Tracks { get; } = tracks;

        public Dictionary<string, string> Jobs { get; } = jobs;

        public HashSet<string> Answered { get; } = new(StringComparer.Ordinal);
    }
}
