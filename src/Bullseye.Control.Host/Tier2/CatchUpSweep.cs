using System.Collections.Concurrent;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Microsoft.Data.Sqlite;
using Wire = Bullseye.Contracts.Media;
using WireAi = Bullseye.Contracts.Ai;

namespace Bullseye.Control.Host.Tier2;

/// <summary>
/// One module the catch-up works for (its manifest's <c>tier2.catchUp</c>), with what only the module's side knows, so the core names none.
/// </summary>
/// <param name="VectorKind">The embedding kind of its vectors.</param>
/// <param name="ModelInUse">The model and version its search reads with now; null while there is none.</param>
/// <param name="SceneInterval">How far apart a camera's scenes are read; zero for no scenes on it.</param>
/// <param name="KeptFor">How long a camera's vectors are kept; zero for as long as what they describe.</param>
/// <param name="SceneSpans">The spans (start and end, in ms) of a camera's scenes of the model and version in the range, by start.</param>
public sealed record CatchUpSource(
    ModuleManifest Module,
    string VectorKind,
    Func<(string Model, string Version)?> ModelInUse,
    Func<string, TimeSpan> SceneInterval,
    Func<string, TimeSpan> KeptFor,
    Func<string, string, string, DateTimeOffset, DateTimeOffset, IReadOnlyList<(long From, long To)>> SceneSpans);

/// <summary>One module's catch-up as the Intelligence page shows it.</summary>
public sealed record CatchUpStatus(string Module, int Objects, int Hours, int NoFootage, int Failed);

/// <summary>
/// The automatic catch-up (only the detector is real time, and nothing is silently left undone). For every module that
/// declares it, keeps a per-camera summary of the hours whose tracks or scene slots have no vector of the model the module's search reads
/// with, and queues them as <see cref="Tier2Classes.Catchup"/>, the last class, newest hour first.
/// <list type="bullet">
/// <item>It trickles: at most <see cref="QueueTarget"/> jobs of a module wait, topped up when half are gone.</item>
/// <item>It is near free once caught up: a camera is looked at every <see cref="ScanEvery"/>, and with nothing left only over the hours since its
/// last look; the whole reach again every <see cref="FullEvery"/>. A pass with nothing due is one indexed read.</item>
/// <item>It stops by itself: nothing for a camera with the module off; what neither stream has is marked and counted, what failed or
/// gave nothing waits, and nothing is tried for ever.</item>
/// <item>Its jobs are read as a re-index reads (<see cref="Tier2Classes.IsBackfill"/>) and tell no one. A track read from the sub stream is
/// read again from the main stream if that turns out to hold it.</item>
/// </list>
/// </summary>
public sealed class CatchUpSweep : BackgroundService
{
    /// <summary>How often a pass looks at what waits.</summary>
    public static readonly TimeSpan PassEvery = TimeSpan.FromSeconds(30);

    /// <summary>How often a camera is looked at.</summary>
    public static readonly TimeSpan ScanEvery = TimeSpan.FromMinutes(10);

    /// <summary>How often a caught-up camera's whole reach is looked at again.</summary>
    public static readonly TimeSpan FullEvery = TimeSpan.FromHours(24);

    /// <summary>How long after its end a track is left to the live jobs: the second pass may still be on its way.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromMinutes(10);

    /// <summary>How long a failed track or hour waits before it is tried again.</summary>
    public static readonly TimeSpan RetryFailed = TimeSpan.FromHours(24);

    /// <summary>How long one that was read with nothing to say waits.</summary>
    public static readonly TimeSpan RetryNothing = TimeSpan.FromDays(7);

    /// <summary>How long an hour whose moments were queued may wait for them before it counts as due again.</summary>
    public static readonly TimeSpan RetryQueued = TimeSpan.FromHours(6);

    /// <summary>How far back the sweep looks when the module keeps its vectors for as long as what they describe.</summary>
    public static readonly TimeSpan MaxReach = TimeSpan.FromDays(90);

    /// <summary>The most jobs of one module waiting at once.</summary>
    public const int QueueTarget = 64;

    /// <summary>The most sub-stream tracks of a camera looked at for a main-stream read per look.</summary>
    private const int UpgradesPerScan = 16;

    /// <summary>What a job that left the queue came to (<see cref="Settled"/>).</summary>
    public const string Described = "described";

    private const string Again = "again";

    private static readonly TimeSpan HourSpan = TimeSpan.FromHours(1);

    private readonly IReadOnlyList<CatchUpSource> _sources;
    private readonly CatchUpStore _store;
    private readonly Tier2JobStore _queue;
    private readonly IMediaCore _media;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private readonly Dictionary<(string Module, string Camera), CameraLook> _looks = [];
    private readonly Dictionary<string, (string Model, string Version)> _models = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (DateTimeOffset At, CatchUpStatus Status)> _status = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _mainOnly = new(StringComparer.Ordinal);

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

    /// <summary>Whether a module's models are all here, without which nothing is queued. Without it, always.</summary>
    public Func<ModuleManifest, bool>? ModelsPresent { get; init; }

    /// <summary>The camera's live scene moment for the module: a walk stays before it. Without it, none.</summary>
    public Func<string, string, DateTimeOffset?>? LiveMoment { get; init; }

    /// <summary>The clock the passes are paced by.</summary>
    public TimeProvider Pace { get; init; } = TimeProvider.System;

    /// <summary>One look at every module: the cameras due looked at, and its queue topped up.</summary>
    public Task PassAsync(CancellationToken cancellation) => RunAsync(force: false, cancellation);

    /// <summary>A pass that looks at every camera's whole reach now, whenever it was last looked at.</summary>
    public Task ScanNowAsync(CancellationToken cancellation) => RunAsync(force: true, cancellation);

    /// <summary>Whether the track's job is a read from the main stream of what the sub stream gave: it never falls back to the sub stream.</summary>
    public bool MainOnly(string? objectId) => objectId is not null && _mainOnly.ContainsKey(objectId);

    /// <summary>
    /// Tracks were added to a camera's past (found by a second look at skipped frames): its next look covers its whole reach, so they are described with the
    /// rest of what is missing and not a day later.
    /// </summary>
    public void TracksAdded(string camera)
    {
        lock (_gate)
        {
            foreach ((string Module, string Camera) key in _looks.Keys.Where(key => key.Camera == camera).ToArray())
            {
                _looks.Remove(key);
            }
        }
    }

    /// <summary>What is left of each module's catch-up, from the summary, at most once per <see cref="PassEvery"/>; a module with nothing to say is not named.</summary>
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
                status = Count(source);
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
    /// A catch-up job's answer was taken. Described only when it holds a vector of the model in use that was kept. One let go because the masks
    /// changed under it is looked for again; a vector of another model (the worker still had the old one) fails and waits; none at all waits long.
    /// </summary>
    public void Answered(Tier2QueuedJob job, WireAi.Tier2Reply reply, bool letGo)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(reply);
        if (job.Klass != Tier2Classes.Catchup || InUse(job.Module) is not { } inUse)
        {
            return;
        }

        WireAi.Enrichment? read = reply.Enrichments.FirstOrDefault(each => each.Vector.Count > 0);
        Settled(job, read is null ? CatchUpStore.Nothing
            : read.VectorModel != inUse.Model || read.VectorModelVersion != inUse.Version ? CatchUpStore.Failed
            : letGo ? Again
            : Described);
    }

    /// <summary>
    /// A catch-up job left the queue: <see cref="Described"/>, or <see cref="CatchUpStore.NoFootage"/>, <see cref="CatchUpStore.Failed"/> or
    /// <see cref="CatchUpStore.Nothing"/>. A track is marked at once; an hour when the last of its moments has come back.
    /// </summary>
    public void Settled(Tier2QueuedJob job, string outcome)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(outcome);
        if (job.Klass != Tier2Classes.Catchup || InUse(job.Module) is not { } inUse)
        {
            return;
        }

        DateTimeOffset now = _time.GetUtcNow();
        DateTimeOffset? retry = outcome == CatchUpStore.Failed ? now + RetryFailed : outcome == CatchUpStore.Nothing ? now + RetryNothing : null;
        if (job.ObjectId is { } objectId)
        {
            _mainOnly.TryRemove(objectId, out _);
            if (outcome is not (Described or Again))
            {
                _store.MarkObject(job.Module, job.CameraId, objectId, job.From, inUse.Model, inUse.Version, outcome, retry);
            }

            return;
        }

        DateTimeOffset hour = DateTimeOffset.FromUnixTimeMilliseconds(CatchUpStore.HourOf(job.From));
        if (outcome is not (Described or Again) && _queue.ScenesLeft(job.Module, Tier2Classes.Catchup, job.CameraId, hour, hour + HourSpan) == 0)
        {
            _store.MarkHour(job.Module, job.CameraId, hour, outcome, retry);
        }
    }

    public override void Dispose()
    {
        _oneAtATime.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_sources.Count == 0)
        {
            return;
        }

        bool first = true;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    // The first look after a start covers every camera's whole reach: the summary may be from before it.
                    await (first ? ScanNowAsync(stoppingToken) : PassAsync(stoppingToken)).ConfigureAwait(false);
                    first = false;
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

    /// <summary>Whether any of the joined, ordered ranges meets [from, to).</summary>
    private static bool Touches(List<(long From, long To)> ranges, long from, long to)
    {
        int low = 0, high = ranges.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (ranges[middle].From < to)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low > 0 && ranges[low - 1].To > from;
    }

    private static DateTimeOffset FloorOf(CatchUpSource source, string camera, DateTimeOffset now)
    {
        TimeSpan kept = source.KeptFor(camera);
        return now - (kept > TimeSpan.Zero && kept < MaxReach ? kept : MaxReach);
    }

    /// <summary>The track's moments in time order: where its box was largest, its best frame without one, its start without either; within one short read.</summary>
    private static List<DateTimeOffset> Moments(CatchUpObject item, ModuleTier2 tier2)
    {
        IReadOnlyList<DateTimeOffset> best = Tier2Moments.Largest(item.BoxPath, item.Start, tier2.Moments, bottomCut: tier2.BottomCutMoments);
        DateTimeOffset[] ordered = best.Count > 0 ? [.. best.Order()] : [item.BestFrame ?? item.Start];
        return [.. ordered.Where(moment => moment - ordered[0] <= Tier2Tracks.PooledSpan)];
    }

    /// <summary>The start of each interval slot of the hour with footage and no scene of the model near it: half an interval either way, as scenes drift.</summary>
    private static (int Slots, List<DateTimeOffset> Left) SceneSlots(long hour, TimeSpan interval, List<(long From, long To)> footage, List<(long From, long To)> scenes)
    {
        var left = new List<DateTimeOffset>();
        int slots = 0;
        long step = (long)interval.TotalMilliseconds, reach = step / 2;
        for (long at = hour; at < hour + 3_600_000; at += step)
        {
            long end = Math.Min(at + step, hour + 3_600_000);
            if (!Touches(footage, at, end))
            {
                continue;
            }

            slots++;
            if (!Touches(scenes, at - reach, end + reach))
            {
                long first = footage.Where(range => range.To > at && range.From < end).Select(range => Math.Max(range.From, at)).Min();
                left.Add(DateTimeOffset.FromUnixTimeMilliseconds(first));
            }
        }

        return (slots, left);
    }

    /// <summary>The ranges joined where they meet, in order.</summary>
    private static List<(long From, long To)> Ordered(IEnumerable<(long From, long To)> ranges)
    {
        var joined = new List<(long From, long To)>();
        foreach ((long from, long to) in ranges.OrderBy(range => range.From))
        {
            if (joined.Count > 0 && from <= joined[^1].To)
            {
                joined[^1] = (joined[^1].From, Math.Max(joined[^1].To, to));
            }
            else
            {
                joined.Add((from, to));
            }
        }

        return joined;
    }

    private async Task RunAsync(bool force, CancellationToken cancellation)
    {
        await _oneAtATime.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            foreach (CatchUpSource source in _sources)
            {
                if (source.ModelInUse() is not { } inUse)
                {
                    continue;
                }

                string[] cameras = [.. (Cameras?.Invoke() ?? []).Where(camera => ModuleOn?.Invoke(camera, source.Module.Id) ?? true)];
                if (cameras.Length == 0)
                {
                    continue;
                }

                NewModel(source.Module.Id, inUse);
                foreach (string camera in cameras)
                {
                    await ScanAsync(source, camera, inUse.Model, inUse.Version, force, cancellation).ConfigureAwait(false);
                }

                if (ModelsPresent?.Invoke(source.Module) ?? true)
                {
                    Fill(source, cameras, inUse.Model, inUse.Version);
                }
            }
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    private (string Model, string Version)? InUse(string module) => _sources.FirstOrDefault(each => each.Module.Id == module)?.ModelInUse();

    private void NewModel(string module, (string Model, string Version) inUse)
    {
        bool changed;
        lock (_gate)
        {
            changed = _models.TryGetValue(module, out var held) && held != inUse;
            _models[module] = inUse;
            if (changed)
            {
                foreach ((string Module, string Camera) key in _looks.Keys.Where(key => key.Module == module).ToArray())
                {
                    _looks.Remove(key);
                }
            }
        }

        _store.ForgetOtherModels(module, inUse.Model, inUse.Version);
    }

    /// <summary>
    /// A look at a camera, if one is due: the whole reach while it has anything left, on the first look and every <see cref="FullEvery"/>; else
    /// only the hours since its last. The media core not answering leaves what is known of its scenes and footage as it was.
    /// </summary>
    private async Task ScanAsync(CatchUpSource source, string camera, string model, string version, bool force, CancellationToken cancellation)
    {
        string module = source.Module.Id;
        DateTimeOffset now = _time.GetUtcNow();
        CameraLook? last;
        lock (_gate)
        {
            _looks.TryGetValue((module, camera), out last);
        }

        if (!force && last is not null && now - last.At < ScanEvery)
        {
            return;
        }

        DateTimeOffset floor = FloorOf(source, camera, now);
        bool full = force || last is null || now - last.FullAt >= FullEvery || _store.HasHours(module, camera);
        DateTimeOffset from = full ? floor : Later(floor, last!.At - TimeSpan.FromHours(2));
        Wire.CoverageReply? coverage = null;
        try
        {
            coverage = await _media.GetCoverageAsync(
                new Wire.CoverageRequest { CameraId = camera, FromUnixMs = from.ToUnixTimeMilliseconds(), ToUnixMs = now.ToUnixTimeMilliseconds() },
                cancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (error is MediaUnavailableException or MediaRefusedException)
        {
            ControlLog.Tier2PassFailed(_logger, error.GetType().Name);
        }

        bool known = coverage is { Streams.Count: > 0 };
        List<(long From, long To)> footage = known ? Ordered(coverage!.Streams.SelectMany(stream => stream.Ranges).Select(range => (range.StartUnixMs, range.EndUnixMs))) : [];
        List<(long From, long To)> main = known
            ? Ordered(coverage!.Streams.Where(stream => stream.Role == Wire.StreamRole.Main).SelectMany(stream => stream.Ranges).Select(range => (range.StartUnixMs, range.EndUnixMs)))
            : [];

        ModuleTier2 tier2 = source.Module.Tier2!;
        var facts = new Dictionary<long, CatchUpHourFacts>();
        foreach ((long hour, (int tracks, int left)) in _store.TrackHours(module, tier2.Labels, source.VectorKind, model, version, camera, from, now, now - Settle))
        {
            facts[hour] = new CatchUpHourFacts(tracks, left, 0, 0);
        }

        TimeSpan interval = source.SceneInterval(camera);
        if (known && interval > TimeSpan.Zero)
        {
            // Whole hours that ended a while ago: the live scenes are still filling the ones after.
            long lastHour = CatchUpStore.HourOf(now - Settle) - 3_600_000;
            List<(long From, long To)> scenes = Ordered(source.SceneSpans(camera, model, version, from - HourSpan, now));
            foreach ((long start, long end) in footage)
            {
                for (long hour = Math.Max(CatchUpStore.HourOf(from) + 3_600_000, CatchUpStore.HourOf(DateTimeOffset.FromUnixTimeMilliseconds(start))); hour <= lastHour && hour < end; hour += 3_600_000)
                {
                    (int slots, List<DateTimeOffset> left) = SceneSlots(hour, interval, footage, scenes);
                    CatchUpHourFacts held = facts.GetValueOrDefault(hour);
                    facts[hour] = held with { Slots = slots, SlotsLeft = left.Count };
                }
            }
        }

        _store.SaveHours(module, camera, model, version, floor, from, facts, known);
        IReadOnlyList<CatchUpObject> upgrades = known
            ? [.. _store.SubReadObjects(module, source.VectorKind, model, version, camera, UpgradesPerScan).Where(item => Moments(item, tier2).Any(moment => Touches(main, moment.ToUnixTimeMilliseconds(), moment.ToUnixTimeMilliseconds() + 1)))]
            : [];
        lock (_gate)
        {
            _looks[(module, camera)] = new CameraLook(now, full ? now : last!.FullAt, known ? footage : last?.Footage ?? [], known, upgrades);
        }
    }

    private static DateTimeOffset Later(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    /// <summary>
    /// Tops the module's queue up, once half of it has gone: the newest hours first, each hour's tracks then its scene moments, then tracks to
    /// read again from the main stream. Whether a track still has footage is settled when its job comes up, on what the media core says then.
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
        var jobs = new List<Tier2NewJob>();
        var walked = new List<CatchUpHour>();
        int turn = 0;
        foreach (CatchUpHour due in _store.DueHours(module, cameras, room))
        {
            if (jobs.Count >= room)
            {
                break;
            }

            turn++;
            if (due.TracksLeft > 0)
            {
                IReadOnlyList<CatchUpObject> tracks = _store.MissingObjects(
                    module, tier2.Labels, source.VectorKind, model, version, due.CameraId, due.Hour, due.Hour + HourSpan, now - Settle, room - jobs.Count);
                if (tracks.Count == 0)
                {
                    _store.TracksQueued(module, due.CameraId, due.Hour);
                }

                foreach (CatchUpObject item in tracks)
                {
                    jobs.Add(JobOf(item, tier2, module, turn));
                }
            }

            if (due.ScenesDue && Look(module, due.CameraId) is { FootageKnown: true } look)
            {
                if (_queue.ScenesLeft(module, Tier2Classes.Catchup, due.CameraId, due.Hour, due.Hour + HourSpan) > 0)
                {
                    walked.Add(due);
                    continue;
                }

                List<DateTimeOffset> moments = SceneMoments(source, due, model, version, look);
                jobs.AddRange(moments.Select(at => new Tier2NewJob(null, due.CameraId, module, Tier2Classes.Catchup, at, at.AddMilliseconds(1), [at]) { Turn = turn }));
                if (moments.Count > 0)
                {
                    walked.Add(due);
                }
            }
        }

        foreach (string camera in cameras)
        {
            foreach (CatchUpObject item in Look(module, camera)?.Upgrades ?? [])
            {
                if (jobs.Count < room && _mainOnly.TryAdd(item.Id, 0))
                {
                    jobs.Add(JobOf(item, tier2, module, ++turn));
                }
            }
        }

        _queue.EnqueueAll(jobs);
        foreach (CatchUpHour hour in walked)
        {
            _store.MarkHour(module, hour.CameraId, hour.Hour, CatchUpStore.Queued, now + RetryQueued);
        }
    }

    private static Tier2NewJob JobOf(CatchUpObject item, ModuleTier2 tier2, string module, int turn)
    {
        List<DateTimeOffset> moments = Moments(item, tier2);
        return new Tier2NewJob(item.Id, item.CameraId, module, Tier2Classes.Catchup, moments[0], moments[^1].AddMilliseconds(1), moments) { Turn = turn };
    }

    private CameraLook? Look(string module, string camera)
    {
        lock (_gate)
        {
            return _looks.GetValueOrDefault((module, camera));
        }
    }

    /// <summary>The hour's slots still without a scene, as moments, before the camera's live moment.</summary>
    private List<DateTimeOffset> SceneMoments(CatchUpSource source, CatchUpHour due, string model, string version, CameraLook look)
    {
        TimeSpan interval = source.SceneInterval(due.CameraId);
        if (interval <= TimeSpan.Zero)
        {
            return [];
        }

        List<(long From, long To)> scenes = Ordered(source.SceneSpans(due.CameraId, model, version, due.Hour - HourSpan, due.Hour + (2 * HourSpan)));
        (_, List<DateTimeOffset> left) = SceneSlots(due.Hour.ToUnixTimeMilliseconds(), interval, look.Footage, scenes);
        DateTimeOffset? live = LiveMoment?.Invoke(due.CameraId, source.Module.Id);
        return [.. left.Where(moment => live is not { } end || moment < end)];
    }

    private CatchUpStatus Count(CatchUpSource source)
    {
        string module = source.Module.Id;
        string[] cameras = [.. (Cameras?.Invoke() ?? []).Where(camera => ModuleOn?.Invoke(camera, module) ?? true)];
        if (cameras.Length == 0 || source.ModelInUse() is not { } inUse)
        {
            return new CatchUpStatus(module, 0, 0, 0, 0);
        }

        CatchUpCounts counts = _store.Count(module, inUse.Model, inUse.Version, cameras);
        return new CatchUpStatus(module, counts.Objects, counts.Hours, counts.NoFootage, counts.Failed);
    }

    /// <summary>What the last look at a camera found; <paramref name="Footage"/> counts only while <paramref name="FootageKnown"/>.</summary>
    private sealed record CameraLook(DateTimeOffset At, DateTimeOffset FullAt, List<(long From, long To)> Footage, bool FootageKnown, IReadOnlyList<CatchUpObject> Upgrades);
}
