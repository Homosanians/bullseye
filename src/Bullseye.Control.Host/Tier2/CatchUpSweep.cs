using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Microsoft.Data.Sqlite;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Tier2;

/// <summary>
/// One module the catch-up works for (its manifest's <c>tier2.catchUp</c>), with what only the module's side knows, so the core names none.
/// </summary>
/// <param name="VectorKind">The embedding kind of its vectors.</param>
/// <param name="ModelInUse">The model and version its search reads with now; null while there is none.</param>
/// <param name="SceneInterval">How far apart a camera's scenes are read; zero for no scenes on it.</param>
/// <param name="KeptFor">How long a camera's vectors are kept; zero for as long as what they describe.</param>
/// <param name="SceneHours">The hours (their starts, in ms) of a camera holding a scene of the model and version, in the range.</param>
public sealed record CatchUpSource(
    ModuleManifest Module,
    string VectorKind,
    Func<(string Model, string Version)?> ModelInUse,
    Func<string, TimeSpan> SceneInterval,
    Func<string, TimeSpan> KeptFor,
    Func<string, string, string, DateTimeOffset, DateTimeOffset, IReadOnlySet<long>> SceneHours);

/// <summary>One module's catch-up as the Intelligence page shows it.</summary>
public sealed record CatchUpStatus(string Module, int Objects, int Hours, int NoFootage, int Failed);

/// <summary>
/// The automatic catch-up (only the detector is real time, and nothing is silently left undone). For every module that
/// declares it, finds the confirmed tracks and the hours of footage with no vector of the model the module's search reads with, and queues
/// them as <see cref="Tier2Classes.Catchup"/>, the last class, newest hour first.
/// <list type="bullet">
/// <item>It trickles: at most <see cref="QueueTarget"/> jobs of a module wait, topped up when half are gone, so live work and a re-index
/// are never behind a wall of them and the queue stays small.</item>
/// <item>It keeps no position. Each pass reads what is missing from the stored rows, so it goes on where it was after a restart.</item>
/// <item>It stops by itself: nothing for a camera with the module off, a track or hour neither stream has footage for is marked and counted
/// (<see cref="CatchUpStore.NoFootage"/>), and one that failed or gave nothing waits or is left, so nothing is tried for ever.</item>
/// <item>Its jobs are read as a re-index reads (<see cref="Tier2Classes.IsBackfill"/>): they replace the old model's rows and tell no one.</item>
/// </list>
/// </summary>
public sealed class CatchUpSweep : BackgroundService
{
    /// <summary>How often a pass looks at what waits.</summary>
    public static readonly TimeSpan PassEvery = TimeSpan.FromSeconds(30);

    /// <summary>How often a camera's footage is compared with its scenes.</summary>
    public static readonly TimeSpan ScanEvery = TimeSpan.FromMinutes(10);

    /// <summary>How long after its end a track is left to the live jobs: the second pass may still be on its way.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromMinutes(10);

    /// <summary>How long a failed track or hour waits before it is tried again.</summary>
    public static readonly TimeSpan RetryFailed = TimeSpan.FromHours(24);

    /// <summary>How long an hour whose moments were queued may wait for them before it counts as due again.</summary>
    public static readonly TimeSpan RetryQueued = TimeSpan.FromHours(6);

    /// <summary>How far back the sweep looks when the module keeps its vectors for as long as what they describe.</summary>
    public static readonly TimeSpan MaxReach = TimeSpan.FromDays(90);

    /// <summary>The most jobs of one module waiting at once.</summary>
    public const int QueueTarget = 64;

    /// <summary>What a job that left the queue came to (<see cref="Settled"/>).</summary>
    public const string Described = "described";

    private static readonly TimeSpan HourSpan = TimeSpan.FromHours(1);

    private readonly IReadOnlyList<CatchUpSource> _sources;
    private readonly CatchUpStore _store;
    private readonly Tier2JobStore _queue;
    private readonly IMediaCore _media;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<(string Module, string Camera), DateTimeOffset> _scanned = [];
    private readonly Dictionary<(string Module, string Camera), IReadOnlyList<(long From, long To)>> _footage = [];
    private readonly Dictionary<string, (DateTimeOffset At, CatchUpStatus Status)> _status = new(StringComparer.Ordinal);

    public CatchUpSweep(IReadOnlyList<CatchUpSource> sources, CatchUpStore store, Tier2JobStore queue, IMediaCore media, TimeProvider time, ILoggerFactory loggers)
    {
        _sources = sources ?? throw new ArgumentNullException(nameof(sources));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _media = media ?? throw new ArgumentNullException(nameof(media));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = (loggers ?? throw new ArgumentNullException(nameof(loggers))).CreateLogger(ControlLog.AiCategory);
    }

    /// <summary>The cameras to look at, by id. Without it, none.</summary>
    public Func<IReadOnlyList<string>>? Cameras { get; init; }

    /// <summary>Whether a module is on for a camera, by camera and module id. Without it, on everywhere.</summary>
    public Func<string, string, bool>? ModuleOn { get; init; }

    /// <summary>Whether a module's models are all here. Without it, always.</summary>
    public Func<ModuleManifest, bool>? ModelsPresent { get; init; }

    /// <summary>The camera's live scene moment for the module: a walk stays before it. Without it, none.</summary>
    public Func<string, string, DateTimeOffset?>? LiveMoment { get; init; }

    /// <summary>The clock the passes are paced by.</summary>
    public TimeProvider Pace { get; init; } = TimeProvider.System;

    /// <summary>One look at every module: its gaps found, and its queue topped up.</summary>
    public async Task PassAsync(CancellationToken cancellation)
    {
        foreach (CatchUpSource source in _sources)
        {
            if (Active(source) is not { } active)
            {
                continue;
            }

            _store.ForgetOtherModels(source.Module.Id, active.Model, active.Version);
            foreach (string camera in active.Cameras)
            {
                await ScanAsync(source, camera, active.Model, active.Version, cancellation).ConfigureAwait(false);
            }

            Fill(source, active.Cameras, active.Model, active.Version);
        }
    }

    /// <summary>What is left of each module's catch-up, counted at most every <see cref="PassEvery"/>; a module with nothing left or known is not named.</summary>
    public IReadOnlyList<CatchUpStatus> Status()
    {
        DateTimeOffset now = _time.GetUtcNow();
        var all = new List<CatchUpStatus>();
        foreach (CatchUpSource source in _sources)
        {
            CatchUpStatus? status;
            lock (_gate)
            {
                status = _status.TryGetValue(source.Module.Id, out var held) && now - held.At < PassEvery ? held.Status : null;
            }

            if (status is null)
            {
                status = Count(source, now);
                lock (_gate)
                {
                    _status[source.Module.Id] = (now, status);
                }
            }

            if (status.Objects + status.Hours + status.NoFootage + status.Failed > 0)
            {
                all.Add(status);
            }
        }

        return all;
    }

    /// <summary>
    /// A catch-up job left the queue: <see cref="Described"/>, or <see cref="CatchUpStore.NoFootage"/>, <see cref="CatchUpStore.Failed"/>
    /// or <see cref="CatchUpStore.Nothing"/>. A track is marked at once; an hour when the last of its moments has come back.
    /// </summary>
    public void Settled(Tier2QueuedJob job, string outcome)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(outcome);
        if (job.Klass != Tier2Classes.Catchup || _sources.FirstOrDefault(each => each.Module.Id == job.Module)?.ModelInUse() is not { } inUse)
        {
            return;
        }

        DateTimeOffset? retry = outcome == CatchUpStore.Failed ? _time.GetUtcNow() + RetryFailed : null;
        if (job.ObjectId is { } objectId)
        {
            if (outcome != Described)
            {
                _store.MarkObject(job.Module, job.CameraId, objectId, job.From, inUse.Model, inUse.Version, outcome, retry);
            }

            return;
        }

        DateTimeOffset hour = DateTimeOffset.FromUnixTimeMilliseconds(CatchUpStore.HourOf(job.From));
        if (outcome != Described && _queue.ScenesLeft(job.Module, Tier2Classes.Catchup, job.CameraId, hour, hour + HourSpan) == 0)
        {
            _store.MarkHour(job.Module, job.CameraId, hour, inUse.Model, inUse.Version, outcome, retry);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_sources.Count == 0)
        {
            return;
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await PassAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception error) when (error is SqliteException or IOException)
                {
                    ControlLog.Tier2PassFailed(_logger, error.GetType().Name);
                }

                await Task.Delay(PassEvery, Pace, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private (string Model, string Version, IReadOnlyList<string> Cameras)? Active(CatchUpSource source)
    {
        if (!(ModelsPresent?.Invoke(source.Module) ?? true) || source.ModelInUse() is not { } inUse)
        {
            return null;
        }

        string[] cameras = [.. (Cameras?.Invoke() ?? []).Where(camera => ModuleOn?.Invoke(camera, source.Module.Id) ?? true)];
        return cameras.Length == 0 ? null : (inUse.Model, inUse.Version, cameras);
    }

    private static DateTimeOffset FloorOf(CatchUpSource source, string camera, DateTimeOffset now)
    {
        TimeSpan kept = source.KeptFor(camera);
        return now - (kept > TimeSpan.Zero && kept < MaxReach ? kept : MaxReach);
    }

    /// <summary>
    /// A camera's footage over its reach, kept for the jobs' moments, and its hours with footage and no scene of the model remembered. The media
    /// core not answering, or not knowing the camera's streams, leaves everything as it was.
    /// </summary>
    private async Task ScanAsync(CatchUpSource source, string camera, string model, string version, CancellationToken cancellation)
    {
        DateTimeOffset now = _time.GetUtcNow();
        lock (_gate)
        {
            if (_scanned.TryGetValue((source.Module.Id, camera), out DateTimeOffset last) && now - last < ScanEvery)
            {
                return;
            }
        }

        DateTimeOffset floor = FloorOf(source, camera, now);
        Wire.CoverageReply coverage;
        try
        {
            coverage = await _media.GetCoverageAsync(
                new Wire.CoverageRequest { CameraId = camera, FromUnixMs = floor.ToUnixTimeMilliseconds(), ToUnixMs = now.ToUnixTimeMilliseconds() },
                cancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (error is MediaUnavailableException or MediaRefusedException)
        {
            return;
        }

        if (coverage.Streams.Count == 0)
        {
            return;
        }

        List<(long From, long To)> ranges = [.. coverage.Streams.SelectMany(stream => stream.Ranges).Select(range => (range.StartUnixMs, range.EndUnixMs)).OrderBy(range => range.StartUnixMs)];
        lock (_gate)
        {
            _scanned[(source.Module.Id, camera)] = now;
            _footage[(source.Module.Id, camera)] = ranges;
        }

        var wanted = new HashSet<long>();
        if (source.SceneInterval(camera) > TimeSpan.Zero)
        {
            // Whole hours that ended a while ago: the live scenes are still filling the ones after.
            long last = CatchUpStore.HourOf(now - Settle) - 3_600_000;
            long first = CatchUpStore.HourOf(floor) + 3_600_000;
            IReadOnlySet<long> described = source.SceneHours(camera, model, version, floor, now);
            foreach ((long from, long to) in ranges)
            {
                for (long hour = Math.Max(first, CatchUpStore.HourOf(DateTimeOffset.FromUnixTimeMilliseconds(from))); hour <= last && hour < to; hour += 3_600_000)
                {
                    if (!described.Contains(hour))
                    {
                        wanted.Add(hour);
                    }
                }
            }
        }

        _store.SetHours(source.Module.Id, camera, model, version, wanted);
    }

    /// <summary>
    /// Tops the module's queue up, once half of it has gone: the newest hours first, each hour's tracks then its scene moments. A track none of
    /// whose moments has footage on either stream is marked here and costs no job.
    /// </summary>
    private void Fill(CatchUpSource source, IReadOnlyList<string> cameras, string model, string version)
    {
        string module = source.Module.Id;
        int waiting = _queue.CountOf(module, Tier2Classes.Catchup);
        if (waiting > QueueTarget / 2)
        {
            return;
        }

        int room = QueueTarget - waiting;
        DateTimeOffset now = _time.GetUtcNow();
        ModuleTier2 tier2 = source.Module.Tier2!;
        var objects = new List<CatchUpObject>();
        foreach (string camera in cameras)
        {
            objects.AddRange(_store.MissingObjects(module, tier2.Labels, source.VectorKind, model, version, camera, FloorOf(source, camera, now), now, now - Settle, room));
        }

        IReadOnlyList<CatchUpHour> hours = _store.DueHours(module, cameras, room);
        IEnumerable<(long Hour, string Camera)> keys = objects.Select(each => (CatchUpStore.HourOf(each.Start), each.CameraId))
            .Concat(hours.Select(each => (each.Hour.ToUnixTimeMilliseconds(), each.CameraId)))
            .Distinct().OrderByDescending(key => key.Item1).ThenBy(key => key.Item2, StringComparer.Ordinal);

        var jobs = new List<Tier2NewJob>();
        var queuedHours = new List<CatchUpHour>();
        int turn = 0;
        foreach ((long hourMs, string camera) in keys)
        {
            if (jobs.Count >= room)
            {
                break;
            }

            turn++;
            IReadOnlyList<(long From, long To)> footage = FootageOf(module, camera);
            foreach (CatchUpObject item in objects.Where(each => each.CameraId == camera && CatchUpStore.HourOf(each.Start) == hourMs).OrderByDescending(each => each.Start))
            {
                IReadOnlyList<DateTimeOffset> moments = Moments(item, tier2);
                if (footage.Count > 0 && !moments.Any(moment => Covered(footage, moment)))
                {
                    _store.MarkObject(module, camera, item.Id, item.Start, model, version, CatchUpStore.NoFootage, null);
                    continue;
                }

                jobs.Add(new Tier2NewJob(item.Id, camera, module, Tier2Classes.Catchup, moments[0], moments[^1].AddMilliseconds(1), moments) { Turn = turn });
            }

            DateTimeOffset hour = DateTimeOffset.FromUnixTimeMilliseconds(hourMs);

            // Not walked while the camera's footage is not known (no answer since the start), or while moments of the hour still wait.
            if (hours.Contains(new CatchUpHour(camera, hour)) && footage.Count > 0)
            {
                if (_queue.ScenesLeft(module, Tier2Classes.Catchup, camera, hour, hour + HourSpan) > 0)
                {
                    queuedHours.Add(new CatchUpHour(camera, hour));
                    continue;
                }

                List<DateTimeOffset> scenes = SceneMoments(source, camera, hour, footage);
                if (scenes.Count == 0)
                {
                    _store.MarkHour(module, camera, hour, model, version, CatchUpStore.NoFootage, null);
                    continue;
                }

                jobs.AddRange(scenes.Select(at => new Tier2NewJob(null, camera, module, Tier2Classes.Catchup, at, at.AddMilliseconds(1), [at]) { Turn = turn }));
                queuedHours.Add(new CatchUpHour(camera, hour));
            }
        }

        _queue.EnqueueAll(jobs);
        foreach (CatchUpHour hour in queuedHours)
        {
            _store.MarkHour(module, hour.CameraId, hour.Hour, model, version, CatchUpStore.Queued, now + RetryQueued);
        }
    }

    private IReadOnlyList<(long From, long To)> FootageOf(string module, string camera)
    {
        lock (_gate)
        {
            return _footage.TryGetValue((module, camera), out IReadOnlyList<(long From, long To)>? ranges) ? ranges : [];
        }
    }

    private static bool Covered(IReadOnlyList<(long From, long To)> ranges, DateTimeOffset at)
    {
        long ms = at.ToUnixTimeMilliseconds();
        return ranges.Any(range => ms >= range.From && ms < range.To);
    }

    /// <summary>The track's moments in time order: where its box was largest, its best frame without one, its start without either; within one short read.</summary>
    private static IReadOnlyList<DateTimeOffset> Moments(CatchUpObject item, ModuleTier2 tier2)
    {
        IReadOnlyList<DateTimeOffset> best = Tier2Moments.Largest(item.BoxPath, item.Start, tier2.Moments);
        DateTimeOffset[] ordered = best.Count > 0 ? [.. best.Order()] : [item.BestFrame ?? item.Start];
        return [.. ordered.Where(moment => moment - ordered[0] <= Tier2Tracks.PooledSpan)];
    }

    /// <summary>The hour's interval moments with footage, before the camera's live moment; the first footage of the hour when none falls on one.</summary>
    private List<DateTimeOffset> SceneMoments(CatchUpSource source, string camera, DateTimeOffset hour, IReadOnlyList<(long From, long To)> footage)
    {
        TimeSpan interval = source.SceneInterval(camera);
        var moments = new List<DateTimeOffset>();
        if (interval <= TimeSpan.Zero)
        {
            return moments;
        }

        DateTimeOffset end = hour + HourSpan;
        if (LiveMoment?.Invoke(camera, source.Module.Id) is { } live && live < end)
        {
            end = live;
        }

        for (DateTimeOffset at = hour; at < end; at += interval)
        {
            if (Covered(footage, at))
            {
                moments.Add(at);
            }
        }

        if (moments.Count == 0)
        {
            long from = hour.ToUnixTimeMilliseconds(), to = end.ToUnixTimeMilliseconds();
            foreach ((long start, long stop) in footage)
            {
                if (stop > from && start < to)
                {
                    moments.Add(DateTimeOffset.FromUnixTimeMilliseconds(Math.Max(start, from)));
                    break;
                }
            }
        }

        return moments;
    }

    private CatchUpStatus Count(CatchUpSource source, DateTimeOffset now)
    {
        string module = source.Module.Id;
        if (Active(source) is not { } active)
        {
            return new CatchUpStatus(module, 0, 0, 0, 0);
        }

        int objects = active.Cameras.Sum(camera => _store.CountMissingObjects(
            module, source.Module.Tier2!.Labels, source.VectorKind, active.Model, active.Version, camera, FloorOf(source, camera, now), now, now - Settle));
        CatchUpCounts counts = _store.Count(module, active.Model, active.Version, active.Cameras, objects);
        return new CatchUpStatus(module, counts.Objects, counts.Hours, counts.NoFootage, counts.Failed);
    }
}
