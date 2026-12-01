using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Grpc.Core;
using MediaWire = Bullseye.Contracts.Media;
using Wire = Bullseye.Contracts.Ai;

namespace Bullseye.Control.Host.Tier2;

/// <summary>
/// Hands the queue's jobs to the AI host (1f D5, D6, D6b, D7, D18, Q3). As soon as a job ends, and at least every <see cref="PassInterval"/>,
/// it asks the scheduler for the next jobs: for each module as many as the worker last said it would take (one until it says more; never two
/// of one camera at once, and with several the last place is kept for live work), spaced out while the detector is busy
/// (<see cref="LiveSpacing"/>, <see cref="BackgroundSpacing"/>), within the budget: alert work always,
/// other classes while the rolling hour has room for the box and the camera, else in the night window within the night's budget; the
/// classes the box's budget holds are marked held for the backlog. A job's footage that is already gone is dropped and counted. Each job
/// goes with a <c>job</c> read grant over exactly what it reads. The answer settles the job: done, dropped and counted, or retried (a
/// failure counts an attempt, a refusal worth asking again does not). The AI host is wanted while the queue holds work and for
/// <see cref="WantedAfter"/> after the last (D18).
/// </summary>
public sealed class Tier2Dispatcher : BackgroundService
{
    /// <summary>How often the scheduler is asked.</summary>
    public static readonly TimeSpan PassInterval = TimeSpan.FromSeconds(1);

    /// <summary>How long the AI host stays wanted after the queue empties (D18).</summary>
    public static readonly TimeSpan WantedAfter = TimeSpan.FromMinutes(5);

    /// <summary>How long a job waits after a refusal worth asking again, or a link that was down.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(5);

    /// <summary>How long a job whose footage was not written yet waits before its next attempt.</summary>
    public static readonly TimeSpan NotWrittenAfter = TimeSpan.FromSeconds(30);

    private readonly Tier2JobStore _queue;
    private readonly ITier2Runner _runner;
    private readonly ReadGrants _grants;
    private readonly SettingsStore _settings;
    private readonly IMediaCore? _media;
    private readonly StreamOffsetRecorder? _offsets;
    private readonly AnalysisSupervisorMarker? _marker;
    private readonly TimeProvider _time;

    /// <summary>The clock the passes are paced by: the wall clock, so a test that counts the injected clock's timers is not thrown by the loop; a test of the loop sets its own.</summary>
    public TimeProvider Pace { get; init; } = TimeProvider.System;

    /// <summary>
    /// The control host's own word on whether a module is on for a camera (its switch, and not failed). A <c>module_off</c> answer drops
    /// the job only when this agrees; without it, or when it says on, the job waits <see cref="ModuleOffAfter"/> and is asked again.
    /// </summary>
    public Func<string, string, bool>? ModuleOn { get; init; }

    /// <summary>Whether a camera is still in the camera store. None: every camera is.</summary>
    public Func<string, bool>? CameraKnown { get; init; }

    /// <summary>
    /// A module's own settings resolved for a camera (camera, module), by path in invariant text: sent with each of its jobs, for its
    /// family on the AI host (1f Task 11: the plates' least height). None: the jobs carry none.
    /// </summary>
    public Func<string, string, IReadOnlyDictionary<string, string>>? ModuleSettings { get; init; }

    /// <summary>
    /// A camera's privacy masks and their revision (1g D17), sent with every module's job (the plates' too) so the AI host blacks them
    /// out before any model runs. None: jobs go without masks, as from a control host before 1g. Never on the core's offset job.
    /// </summary>
    public Func<string, Stills.PrivacyMaskSet>? Masks { get; init; }

    /// <summary>
    /// The stored object of a job, by id: its whole box path and its start go with the job, so the AI host looks for the module's
    /// detail (a plate) around the track's own box at each moment. None, or an object gone: the job goes without a path and the AI
    /// host searches the whole frame.
    /// </summary>
    public Func<string, ObjectRow?>? Objects { get; init; }

    /// <summary>
    /// The sub stream's picture size of a camera as the media core last reported it (width, height), for the AI host's mapping of the
    /// sub-stream box onto the main picture when the two aspects differ. None, or not known: zero, which the AI host reads as the
    /// same aspect.
    /// </summary>
    public Func<string, (int Width, int Height)?>? SubSize { get; init; }

    /// <summary>
    /// A module's learned static places on a camera (camera, module), in fractions of the main picture (plates precision, stage 1): sent
    /// with each of its jobs read from the main stream as ignored regions, which its family drops findings on. Never on the core's offset or
    /// recheck jobs, nor on a job read from the sub stream, whose picture may have another aspect. None: jobs carry no places.
    /// </summary>
    public Func<string, string, IReadOnlyList<StaticPlace>>? StaticPlaces { get; init; }

    /// <summary>
    /// The places of a job's ignored regions that dropped a finding (camera, module, ids; <c>Tier2Reply.ignored_hits</c>), from every
    /// answer that names some, done or not and whether or not it read anything: those places are still in use. None: hits are let go.
    /// </summary>
    public Action<string, string, IReadOnlyList<string>>? IgnoredHits { get; init; }

    /// <summary>While the detector is busy, a live job of a module waits this many times the last job's length after it.</summary>
    public const double LiveSpacing = 1;

    /// <summary>While the detector is busy, the module's background work waits this many times the last job's length: a quarter of the time at most.</summary>
    public const double BackgroundSpacing = 3;

    /// <summary>How long a job the AI host called off waits while the control host still has its module on.</summary>
    public static readonly TimeSpan ModuleOffAfter = TimeSpan.FromSeconds(60);

    /// <summary>Where each module's answers go when a job is done (1f Task 12: the plate reads); a module with none is only settled.</summary>
    public IReadOnlyList<ITier2Results> Results { get; init; } = [];

    /// <summary>
    /// Where the answers of a module's <see cref="Tier2Classes.Measure"/> jobs go, never to <see cref="Results"/>: a measurement only counts
    /// what could be read and stores nothing. A module with none here (its run gone with a restart) has its measure jobs settled with nothing kept.
    /// </summary>
    public IReadOnlyList<ITier2Results> Measures { get; init; } = [];

    /// <summary>
    /// The re-index runs (Task 15): a <c>reindex</c> job goes with its run's audited <c>range</c> or <c>all</c> grant instead of a job
    /// grant, and every job of a run that leaves the queue is counted on its run. None: re-index jobs go with job grants and are not counted.
    /// </summary>
    public ReindexJobs? Reindex { get; init; }

    /// <summary>The catch-up: hears how each of its jobs ended, so what cannot be done is marked and not queued again. None: not told.</summary>
    public CatchUpSweep? CatchUp { get; init; }

    /// <summary>The second look at skipped frames: takes what each of its jobs found and hears how it ended. None: its jobs are dropped as they end.</summary>
    public RecheckResults? Recheck { get; init; }

    /// <summary>A camera's analysis as a second look runs it: what the control host would configure now. Without it, the AI host refuses the job.</summary>
    public Func<string, Wire.CameraAnalysis?>? RecheckCamera { get; init; }

    /// <summary>Whether a second look's span was skipped while its PTZ camera was away (by the job's id): the AI host then runs it with the zones paused.</summary>
    public Func<string, bool>? RecheckAway { get; init; }

    /// <summary>
    /// Whether a camera asks for second looks now: the option and its detector on. While it does not, its jobs are not sent and what they found is not kept; they
    /// wait for <see cref="RecheckSweep"/> to remove them, so turning it straight back on loses nothing. Without it, every camera asks.
    /// </summary>
    public Func<string, bool>? RecheckOn { get; init; }

    /// <summary>How long a second look waits after it gave way (to a module's job, an analysis replay, or a pace that stayed paused).</summary>
    public static readonly TimeSpan RecheckBackOff = TimeSpan.FromMinutes(1);

    /// <summary>
    /// How many give-ways in a row a second look may answer having run out its time under its pace with nothing done before one counts an attempt
    /// (2026-11-29). One or two are a burst of live load; three, each 90 s plus the back-off, are minutes in which the pace never let it get anywhere.
    /// With <see cref="Tier2JobStore.MaxAttempts"/> it is given up, and its span parked as failed, after nine such runs. Kept in memory: a restart
    /// starts the count again.
    /// </summary>
    public const int RanOutInARow = 3;

    /// <summary>How often it says why the second look waits while none runs.</summary>
    public static readonly TimeSpan RecheckWaitSaidEvery = TimeSpan.FromMinutes(1);

    private long _recheckDetectorMicros;

    /// <summary>
    /// The detector's seconds on the second look's jobs since the control host started, as the AI host measured them around the detector
    /// (<c>Tier2Reply.accelerator_seconds</c>): what the System page shows a minute of.
    /// </summary>
    public double RecheckDetectorSeconds => Interlocked.Read(ref _recheckDetectorMicros) / 1_000_000.0;

    /// <summary>
    /// Whether a module can work from the sub stream where the main stream is gone (its manifest's <c>tier2.subFallback</c>), by module id.
    /// Without it, none can: every job reads the main stream.
    /// </summary>
    public Func<string, bool>? SubFallback { get; init; }

    /// <summary>How old a live job's footage must be before a missing main stream means it is gone, rather than not written yet.</summary>
    public static readonly TimeSpan NotLiveAfter = TimeSpan.FromMinutes(2);

    /// <summary>AI load: hears each answered job's module and its own figures, for the core to check and keep.</summary>
    public Action<string, IReadOnlyList<Wire.ModuleFigure>>? Figures { get; init; }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> _droppedByModule = new(StringComparer.Ordinal);

    /// <summary>AI load: the jobs dropped for a module since the start (footage gone, attempts used up, the module off).</summary>
    public long DroppedOf(string module) => _droppedByModule.TryGetValue(module, out long count) ? count : 0;
    private readonly ILogger _logger;
    private long _withoutPath;
    private readonly Tier2Budget _budget = new();
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (string Module, string Camera, string Klass, Task Run)> _inFlight = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _parallel = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (DateTimeOffset Live, DateTimeOffset Background)> _spacing = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _ended = new(0, 1);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _waitingForGrant = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _subAsked = new(StringComparer.Ordinal);
    private DateTimeOffset _lastWork = DateTimeOffset.MinValue;
    private DateTimeOffset _recheckAfter = DateTimeOffset.MinValue;
    private string _recheckGaveWay = string.Empty;
    private DateTimeOffset _recheckWaitSaid = DateTimeOffset.MinValue;
    private bool _aiHostAway;
    private readonly Dictionary<string, int> _ranOut = new(StringComparer.Ordinal);
    private bool _seeded;

    public Tier2Dispatcher(
        Tier2JobStore queue,
        ITier2Runner runner,
        ReadGrants grants,
        SettingsStore settings,
        TimeProvider time,
        ILogger<Tier2Dispatcher> logger,
        IMediaCore? media = null,
        StreamOffsetRecorder? offsets = null,
        AnalysisSupervisorMarker? marker = null)
    {
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _grants = grants ?? throw new ArgumentNullException(nameof(grants));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _media = media;
        _offsets = offsets;
        _marker = marker;
    }

    /// <summary>The budget's accounts: for the backlog answer and for tests.</summary>
    public Tier2Budget Budget => _budget;

    /// <summary>The budget's settings as they are now.</summary>
    public Tier2BudgetSettings BudgetSettings()
    {
        EffectiveSettings global = _settings.ResolveGlobal().Settings;
        return new Tier2BudgetSettings(
            TimeSpan.FromSeconds(global.Tier2HourlySeconds),
            camera => TimeSpan.FromSeconds(_settings.Resolve(camera).Settings.Tier2HourlySeconds),
            Tier2BudgetSettings.TimeOfDay(global.OvernightFrom),
            Tier2BudgetSettings.TimeOfDay(global.OvernightTo),
            TimeSpan.FromSeconds(global.OvernightSeconds),
            global.TimeZone);
    }

    /// <summary>
    /// One pass: starts the jobs the scheduler picks, as many per module as the worker takes, and returns once they are started.
    /// <see cref="IdleAsync"/> waits for them.
    /// </summary>
    public Task PassAsync(CancellationToken cancellation) => PassAsync(markHeld: true, cancellation);

    /// <param name="markHeld">Whether to write what the budget holds, for the backlog: each interval, not at every job's end.</param>
    /// <param name="cancellation">Ends the pass and the jobs it starts.</param>
    private async Task PassAsync(bool markHeld, CancellationToken cancellation)
    {
        DateTimeOffset now = _time.GetUtcNow();
        Tier2BudgetSettings settings = BudgetSettings();
        lock (_gate)
        {
            if (!_seeded)
            {
                Seed(now, settings);
                _seeded = true;
            }

            _budget.Prune(now, settings);
        }

        bool any = _queue.Any();
        if (any)
        {
            _lastWork = now;
        }

        _marker?.UpdateTier2(any || now - _lastWork < WantedAfter);
        if (!any)
        {
            return;
        }

        var cameraCaps = new Dictionary<string, TimeSpan>(StringComparer.Ordinal);
        Tier2BudgetSettings cached = settings with
        {
            CameraHourly = camera => cameraCaps.TryGetValue(camera, out TimeSpan cap) ? cap : cameraCaps[camera] = settings.CameraHourly(camera),
        };

        // What the backlog shows as held, once per interval however often jobs end: a class the box's cap holds everywhere, then a class a
        // camera's own cap holds on that camera.
        IReadOnlyList<Tier2Candidate> ready;
        if (markHeld)
        {
            var boxHeld = new HashSet<string>(StringComparer.Ordinal);
            foreach (string klass in Tier2Classes.InOrder.Where(Tier2Classes.IsHeldByCap))
            {
                bool held = _budget.Allow(klass, null, now, settings) == Tier2Allowance.Held;
                if (held)
                {
                    boxHeld.Add(klass);
                }

                _queue.SetHeld(klass, null, held);
            }

            ready = _queue.Ready();
            foreach ((string camera, string klass) in ready.Select(job => (job.CameraId, job.Klass)).Distinct())
            {
                if (Tier2Classes.IsHeldByCap(klass) && !boxHeld.Contains(klass) && _budget.Allow(klass, camera, now, cached) == Tier2Allowance.Held)
                {
                    _queue.SetHeld(klass, camera, true);
                }
            }
        }
        else
        {
            ready = _queue.Ready();
        }

        var running = new Dictionary<string, int>(StringComparer.Ordinal);
        var background = new Dictionary<string, int>(StringComparer.Ordinal);
        var cameras = new HashSet<(string Module, string Camera)>();
        var liveCameras = new HashSet<(string Module, string Camera)>();
        var runningClasses = new SortedSet<string>(StringComparer.Ordinal);
        lock (_gate)
        {
            foreach ((string id, (string module, string camera, string klass, Task run)) in _inFlight.ToArray())
            {
                if (run.IsCompleted)
                {
                    _inFlight.Remove(id);
                    continue;
                }

                running[module] = running.GetValueOrDefault(module) + 1;
                background[module] = background.GetValueOrDefault(module) + (IsLive(klass) ? 0 : 1);
                runningClasses.Add(klass);
                cameras.Add((module, camera));
                if (IsLive(klass))
                {
                    liveCameras.Add((module, camera));
                }
            }
        }

        // Background work on a camera never keeps a live job of that camera waiting.
        var left = ready.Where(job => !(IsLive(job.Klass) ? liveCameras : cameras).Contains((job.Module, job.CameraId))).ToList();

        // The second look comes after everything: only with nothing else waiting or out, and not right after it gave way; one at a time. A job the hourly
        // cap holds waits for the budget, not the compute, so it does not count (2026-11-29: a held catch-up backlog kept the second look, paid from its own
        // share, waiting for hours).
        lock (_gate)
        {
            if (running.Count > 0 || now < _recheckAfter
                || ready.Any(job => job.Klass != Tier2Classes.Recheck && _budget.Allow(job.Klass, job.CameraId, now, cached) != Tier2Allowance.Held))
            {
                left.RemoveAll(job => job.Klass == Tier2Classes.Recheck);
            }

            if (now - _recheckWaitSaid >= RecheckWaitSaidEvery && WhyRecheckWaits(now, ready, runningClasses, cached) is { } why)
            {
                _recheckWaitSaid = now;
                ControlLog.RecheckWaits(_logger, why.Waiting, why.Reason);
            }
        }

        while (true)
        {
            Tier2Pick? pick;
            lock (_gate)
            {
                // Live work first, whatever background work is out: the worker makes room for it. Then the rest.
                HashSet<string> fullForLive = [.. running.Where(each => !RoomForLive(each.Key, each.Value, background.GetValueOrDefault(each.Key))).Select(each => each.Key)];
                HashSet<string> full = [.. running.Where(each => each.Value >= ParallelOf(each.Key)).Select(each => each.Key)];
                pick = Tier2Scheduler.Next(
                    left.Where(job => IsLive(job.Klass) && MayStart(job, running.GetValueOrDefault(job.Module), now)),
                    fullForLive,
                    job => _budget.Allow(job.Klass, job.CameraId, now, cached),
                    module => _budget.ModuleUsedInHour(now, module))
                    ?? Tier2Scheduler.Next(
                        left.Where(job => !IsLive(job.Klass) && MayStart(job, running.GetValueOrDefault(job.Module), now)),
                        full,
                        job => _budget.Allow(job.Klass, job.CameraId, now, cached),
                        module => _budget.ModuleUsedInHour(now, module));
            }

            if (pick is not { } chosen)
            {
                return;
            }

            running[chosen.Job.Module] = running.GetValueOrDefault(chosen.Job.Module) + 1;
            background[chosen.Job.Module] = background.GetValueOrDefault(chosen.Job.Module) + (IsLive(chosen.Job.Klass) ? 0 : 1);
            left.RemoveAll(job => (job.Module == chosen.Job.Module && job.CameraId == chosen.Job.CameraId) || job.Klass == Tier2Classes.Recheck);
            if (_queue.Claim(chosen.Job.Id) is not { } job)
            {
                running[chosen.Job.Module]--;
                background[chosen.Job.Module] -= IsLive(chosen.Job.Klass) ? 0 : 1;
                continue;
            }

            Task run = RunAsync(job, chosen.PaidFrom, cancellation);
            lock (_gate)
            {
                _inFlight[job.Id] = (job.Module, job.CameraId, job.Klass, run);
            }

            await Task.Yield();
        }
    }

    private static bool IsLive(string klass) => klass is Tier2Classes.Alert or Tier2Classes.Detection;

    /// <summary>
    /// Under the gate: how many second looks wait and why none goes out now, or null while one runs, none waits, or one is about to go. Said once a minute
    /// (2026-11-29: it sat idle for 40 minutes and nothing said so).
    /// </summary>
    private (int Waiting, string Reason)? WhyRecheckWaits(DateTimeOffset now, IReadOnlyList<Tier2Candidate> ready, SortedSet<string> runningClasses, Tier2BudgetSettings settings)
    {
        int waiting = runningClasses.Contains(Tier2Classes.Recheck) ? 0 : _queue.CountOf(ModuleTableRules.Core, Tier2Classes.Recheck);
        return waiting > 0 && RecheckWaitReason(now, ready, runningClasses, settings) is { } reason ? (waiting, reason) : null;
    }

    private string? RecheckWaitReason(DateTimeOffset now, IReadOnlyList<Tier2Candidate> ready, SortedSet<string> runningClasses, Tier2BudgetSettings settings)
    {
        if (Volatile.Read(ref _aiHostAway))
        {
            return "no AI host answers";
        }

        if (runningClasses.Count > 0)
        {
            return $"waiting behind running {string.Join(", ", runningClasses)} work";
        }

        string[] before = [.. ready.Where(job => job.Klass != Tier2Classes.Recheck && _budget.Allow(job.Klass, job.CameraId, now, settings) != Tier2Allowance.Held)
            .Select(job => job.Klass).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        if (before.Length > 0)
        {
            return $"waiting behind {string.Join(", ", before)} work that may start";
        }

        if (now < _recheckAfter)
        {
            return $"backing off until {_recheckAfter:HH:mm:ss} UTC because {_recheckGaveWay}";
        }

        if (ready.FirstOrDefault(job => job.Klass == Tier2Classes.Recheck) is not { } next)
        {
            return "every waiting job waits out its time before a retry";
        }

        return _budget.Allow(Tier2Classes.Recheck, next.CameraId, now, settings) == Tier2Allowance.Held ? "its share of the hourly cap is spent" : null;
    }

    /// <summary>Under the gate: whether a live job of the module may go out: background work does not count, as it gives way on the worker.</summary>
    private bool RoomForLive(string module, int running, int background) => running - background < ParallelOf(module);

    /// <summary>Under the gate: how many jobs of the module may be out at once, as the worker last said; one until it has.</summary>
    private int ParallelOf(string module) => Math.Max(1, _parallel.GetValueOrDefault(module, 1));

    /// <summary>
    /// Under the gate: whether the job may start now. An alert always may. Other work waits out the spacing while the detector is busy, and work
    /// on old footage leaves the module's last place to live work.
    /// </summary>
    private bool MayStart(Tier2Candidate job, int running, DateTimeOffset now)
    {
        if (job.Klass == Tier2Classes.Alert)
        {
            return true;
        }

        (DateTimeOffset live, DateTimeOffset background) = _spacing.GetValueOrDefault(job.Module);
        if (job.Klass == Tier2Classes.Detection)
        {
            return now >= live;
        }

        int parallel = ParallelOf(job.Module);
        return now >= background && (parallel == 1 || running < parallel - 1);
    }

    /// <summary>What the worker said with its answer: how much it takes now, and whether the detector needs the room.</summary>
    private void Heard(Tier2QueuedJob job, Wire.Tier2Reply reply)
    {
        DateTimeOffset now = _time.GetUtcNow();
        TimeSpan wall = TimeSpan.FromSeconds(Math.Max(0, reply.WallSeconds));
        lock (_gate)
        {
            if (reply.ParallelJobs > 0)
            {
                _parallel[job.Module] = reply.ParallelJobs;
            }

            // The second look is not held back here, nor does its answer space anything out: the AI host paces it beside the live frames, so a busy
            // detector is its usual answer, and its time is mostly that pace.
            if (job.Klass != Tier2Classes.Recheck)
            {
                _spacing[job.Module] = reply.DetectorBusy ? (now + (wall * LiveSpacing), now + (wall * BackgroundSpacing)) : default;
            }
        }
    }

    /// <summary>Waits for the jobs in flight.</summary>
    public Task IdleAsync()
    {
        lock (_gate)
        {
            return Task.WhenAll(_inFlight.Values.Select(each => each.Run).ToArray());
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        int requeued = _queue.RequeueRunning();
        if (requeued > 0)
        {
            ControlLog.Tier2Requeued(_logger, requeued);
        }

        DateTimeOffset nextSweep = DateTimeOffset.MinValue;
        DateTimeOffset nextHeld = DateTimeOffset.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (_time.GetUtcNow() >= nextSweep)
                {
                    _queue.SweepUsage();
                    Reindex?.Sweep(TimeSpan.FromDays(_settings.ResolveGlobal().Settings.LogsEventDays));
                    nextSweep = _time.GetUtcNow() + TimeSpan.FromHours(1);
                }

                bool markHeld = _time.GetUtcNow() >= nextHeld;
                if (markHeld)
                {
                    nextHeld = _time.GetUtcNow() + PassInterval;
                }

                await PassAsync(markHeld, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error) when (error is Microsoft.Data.Sqlite.SqliteException or IOException)
            {
                ControlLog.Tier2PassFailed(_logger, error.GetType().Name);
            }

            // The next pass comes when a job ends, or after the interval at the latest.
            using var interval = new CancellationTokenSource(PassInterval, Pace);
            using var either = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, interval.Token);
            try
            {
                await _ended.WaitAsync(either.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            {
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        await IdleAsync().ConfigureAwait(false);
    }

    public override void Dispose()
    {
        _ended.Dispose();
        base.Dispose();
    }

    /// <summary>A job ended: the loop looks for the next at once.</summary>
    private void WakeLoop()
    {
        try
        {
            _ended.Release();
        }
        catch (SemaphoreFullException)
        {
            // A pass is already due.
        }
        catch (ObjectDisposedException)
        {
            // Stopped.
        }
    }

    /// <summary>
    /// The job as the AI host is sent it: its window moved and widened by the camera's offset (Task 8) and its read grant. Sent to the sub
    /// stream (<paramref name="stream"/>), its moments stay as they are: they are on that stream's timeline.
    /// </summary>
    public Wire.Tier2Job ToWire(Tier2QueuedJob job, string stream = Tier2ReadWindows.Main)
    {
        ArgumentNullException.ThrowIfNull(job);
        var wire = new Wire.Tier2Job
        {
            JobId = job.Id,
            Module = job.Module,
            CameraId = job.CameraId,
            ObjectId = job.ObjectId ?? string.Empty,
            Klass = job.Klass,
            FromUnixMs = job.From.ToUnixTimeMilliseconds(),
            ToUnixMs = job.To.ToUnixTimeMilliseconds(),
            PathStartUnixMs = job.From.ToUnixTimeMilliseconds(),
            ReadStream = stream == Tier2ReadWindows.Sub ? Tier2ReadWindows.Sub : string.Empty,
        };
        wire.MomentsUnixMs.AddRange(job.Moments.Select(moment => moment.ToUnixTimeMilliseconds()));

        if (job.Klass == Tier2Classes.Recheck)
        {
            // The core's own: it brings the camera's analysis, so the AI host needs none applied. The window is on the sub stream's timeline; the main stream, read
            // when the sub stream is gone, shows each moment the camera's offset later, and while that is unmeasured the window is widened instead.
            wire.RecheckCamera = RecheckCamera?.Invoke(job.CameraId);
            wire.RecheckAway = RecheckAway?.Invoke(job.Id) == true;
            if (_offsets is not null && stream != Tier2ReadWindows.Sub)
            {
                Tier2Window window = _offsets.Window(job.CameraId, job.From, job.To);
                wire.FromUnixMs = window.From.ToUnixTimeMilliseconds();
                wire.ToUnixMs = window.To.ToUnixTimeMilliseconds();
                wire.SubToMainOffsetMs = (int)window.Offset.TotalMilliseconds;
            }

            wire.ReadGrant = _grants.ForJob(wire);
            return wire;
        }

        if (job.ObjectId is { Length: > 0 } objectId && job.Klass != Tier2Classes.Offset && Objects is not null)
        {
            Track(wire, objectId);
        }

        if (ModuleSettings is { } settings && job.Klass != Tier2Classes.Offset)
        {
            foreach ((string path, string value) in settings(job.CameraId, job.Module))
            {
                wire.Settings[path] = value;
            }
        }

        if (Masks is { } masks && job.Klass != Tier2Classes.Offset)
        {
            Stills.PrivacyMaskSet set = masks(job.CameraId);
            foreach (IReadOnlyList<Bullseye.Control.Domain.Analysis.ZonePoint> mask in set.Masks)
            {
                var polygon = new Wire.MaskPolygon();
                foreach (Bullseye.Control.Domain.Analysis.ZonePoint point in mask)
                {
                    polygon.Xy.Add((float)point.X);
                    polygon.Xy.Add((float)point.Y);
                }

                wire.PrivacyMasks.Add(polygon);
            }

            wire.MaskRevision = set.Revision;
        }

        if (StaticPlaces is { } places && job.Klass is not (Tier2Classes.Offset or Tier2Classes.Recheck) && stream != Tier2ReadWindows.Sub)
        {
            foreach (StaticPlace place in places(job.CameraId, job.Module))
            {
                wire.IgnoredRegions.Add(new Wire.IgnoredRegion
                {
                    Id = place.Id,
                    Box = new Wire.FrameBox { X1 = (float)place.X, Y1 = (float)place.Y, X2 = (float)(place.X + place.Width), Y2 = (float)(place.Y + place.Height) },
                });
            }
        }

        if (_offsets is not null && job.Klass != Tier2Classes.Offset && stream != Tier2ReadWindows.Sub)
        {
            Tier2Window window = _offsets.Window(job.CameraId, job.From, job.To);
            wire.FromUnixMs = window.From.ToUnixTimeMilliseconds();
            wire.ToUnixMs = window.To.ToUnixTimeMilliseconds();
            wire.SubToMainOffsetMs = (int)window.Offset.TotalMilliseconds;
            wire.WidenMs = (int)window.Widen.TotalMilliseconds;
        }

        // A re-index job reads within its run's wide grant (spec "Recorded reads by the AI host": range or all, audited when issued);
        // one whose run is gone (cancelled meanwhile) gets the narrowest, a job grant.
        wire.ReadGrant = (job.ReindexId is not null ? Reindex?.GrantFor(job) : null) ?? _grants.ForJob(wire);
        return wire;
    }

    /// <summary>Jobs of a track sent without its path (the object gone, its path empty, or the lookup failed), since the dispatcher was made.</summary>
    public long WithoutPath => Interlocked.Read(ref _withoutPath);

    /// <summary>
    /// The track's box path, counted from the track's start (never from the job's window: a second-pass job's window starts at its
    /// moment), and the sub stream's size. A lookup that throws sends the job without them rather than leaving it running.
    /// </summary>
    private void Track(Wire.Tier2Job wire, string objectId)
    {
        string? missing;
        try
        {
            if (Objects!(objectId) is not { } stored)
            {
                missing = "object gone";
            }
            else if (stored.BoxPath is not { Length: > 1 } boxPath)
            {
                // 1g Task 4: the label goes even without a path, so a family knows the job is a track's and not a scene's.
                wire.Label = stored.Label;
                missing = "empty path";
            }
            else
            {
                wire.Label = stored.Label;
                (int Width, int Height)? size = SubSize?.Invoke(wire.CameraId);
                wire.BoxPath = Google.Protobuf.ByteString.CopyFrom(boxPath);
                wire.PathStartUnixMs = stored.Start.ToUnixTimeMilliseconds();
                if (size is { Width: > 0, Height: > 0 } sub)
                {
                    wire.SubWidth = sub.Width;
                    wire.SubHeight = sub.Height;
                }

                return;
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            wire.BoxPath = Google.Protobuf.ByteString.Empty;
            wire.PathStartUnixMs = wire.FromUnixMs;
            missing = "lookup failed: " + error.GetType().Name;
        }

        Interlocked.Increment(ref _withoutPath);
        ControlLog.Tier2JobWithoutPath(_logger, wire.JobId, wire.Module, wire.CameraId, missing);
    }

    private async Task RunAsync(Tier2QueuedJob job, Tier2Allowance paidFrom, CancellationToken cancellation)
    {
        try
        {
            await RunJobAsync(job, paidFrom, cancellation).ConfigureAwait(false);
        }
        finally
        {
            WakeLoop();
        }
    }

    private async Task RunJobAsync(Tier2QueuedJob job, Tier2Allowance paidFrom, CancellationToken cancellation)
    {
        await Task.Yield();
        try
        {
            if (job.Klass == Tier2Classes.Recheck && RecheckOn?.Invoke(job.CameraId) == false)
            {
                _queue.Retry(job, countAttempt: false, _time.GetUtcNow() + RecheckBackOff);
                return;
            }

            string? stream = job.Klass == Tier2Classes.Recheck
                ? await RecheckStreamAsync(job, cancellation).ConfigureAwait(false)
                : await StreamOfAsync(job, cancellation).ConfigureAwait(false);
            if (stream is null || (stream == Tier2ReadWindows.Main && await FootageGoneAsync(job, cancellation).ConfigureAwait(false)))
            {
                Drop(job, Tier2JobStore.FootageGone);
                return;
            }

            Wire.Tier2Reply reply;
            try
            {
                reply = await _runner.RunTier2Async(ToWire(job, stream), cancellation).ConfigureAwait(false);
            }
            catch (Tier2MayHaveRunException error)
            {
                // It went out and no answer came: it may have run, so its time is charged and the attempt counts; a job that hangs
                // every time is dropped after its retries, never looped on.
                Charge(job, paidFrom, 0, error.Waited.TotalSeconds);
                Retry(job, countAttempt: true, _time.GetUtcNow() + RetryAfter);
                return;
            }
            catch (Exception error) when (error is AiHostUnavailableException or RpcException)
            {
                // Refused before it started (not dialled, unavailable at connect): free.
                Volatile.Write(ref _aiHostAway, true);
                _queue.Retry(job, countAttempt: false, _time.GetUtcNow() + RetryAfter);
                return;
            }

            Volatile.Write(ref _aiHostAway, false);
            Heard(job, reply);
            if (reply.IgnoredHits.Count > 0 && job.Klass is not (Tier2Classes.Offset or Tier2Classes.Recheck))
            {
                try
                {
                    IgnoredHits?.Invoke(job.CameraId, job.Module, [.. reply.IgnoredHits]);
                }
                catch (Microsoft.Data.Sqlite.SqliteException error)
                {
                    // A place not refreshed now is refreshed by the next hit; the job is settled as ever.
                    ControlLog.StaticPlacesNotRefreshed(_logger, error.GetType().Name);
                }
            }

            // A second look's wait for its pace is no cost: only the rest of its time counts against the hour.
            Charge(job, paidFrom, reply.AcceleratorSeconds, Math.Max(0, reply.WallSeconds - reply.PacedSeconds));
            if (reply.Figures.Count > 0)
            {
                Figures?.Invoke(job.Module, reply.Figures);
            }

            if (job.Klass == Tier2Classes.Offset)
            {
                _offsets?.Record(job.CameraId, reply);
            }

            Settle(job, reply);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Stopping: the job stays running in the table and is queued again at the next start, its attempt not counted.
        }
        catch (Exception error) when (error is Microsoft.Data.Sqlite.SqliteException or IOException)
        {
            ControlLog.Tier2PassFailed(_logger, error.GetType().Name);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // Anything else (a bug): the job is queued again without counting, never left running, and the loop goes on.
            ControlLog.Tier2PassFailed(_logger, error.GetType().Name);
            try
            {
                _queue.Retry(job, countAttempt: false, _time.GetUtcNow() + RetryAfter);
            }
            catch (Exception again) when (again is Microsoft.Data.Sqlite.SqliteException or IOException)
            {
                ControlLog.Tier2PassFailed(_logger, again.GetType().Name);
            }
        }
    }

    private void Charge(Tier2QueuedJob job, Tier2Allowance paidFrom, double acceleratorSeconds, double wallSeconds)
    {
        if (wallSeconds <= 0 && acceleratorSeconds <= 0)
        {
            return;
        }

        bool recheck = job.Klass == Tier2Classes.Recheck;
        if (recheck && acceleratorSeconds > 0)
        {
            Interlocked.Add(ref _recheckDetectorMicros, (long)Math.Round(acceleratorSeconds * 1_000_000));
        }

        _budget.Record(new Tier2Spend(_time.GetUtcNow(), job.CameraId, job.Module, TimeSpan.FromSeconds(wallSeconds), paidFrom, recheck));
        _queue.RecordUsage(job.CameraId, recheck ? Tier2Classes.RecheckUsage : job.Module, acceleratorSeconds, wallSeconds);
    }

    /// <summary>What the answer does to the job (the reasons of <c>Tier2Reply.reason</c>).</summary>
    private void Settle(Tier2QueuedJob job, Wire.Tier2Reply reply)
    {
        DateTimeOffset now = _time.GetUtcNow();
        if (reply.State != "refused")
        {
            // It was read: the camera's grant is there, so a later refusal is logged again.
            _waitingForGrant.TryRemove(job.CameraId, out _);
        }

        if (job.Klass == Tier2Classes.Recheck)
        {
            SettleRecheck(job, reply, now);
            return;
        }

        if (reply.State == "no_footage" && reply.Reason is "empty" or "gone" or "start_gone" && reply.StreamRead != Tier2ReadWindows.Sub
            && Tier2Classes.IsBackfill(job.Klass) && SubFallback?.Invoke(job.Module) == true && CatchUp?.MainOnly(job.ObjectId) != true && _subAsked.TryAdd(job.Id, 0))
        {
            // The main stream had nothing where the index said it would: the sub stream is asked before the job is given up.
            _queue.Retry(job, countAttempt: false, now);
            return;
        }

        _subAsked.TryRemove(job.Id, out _);
        switch (reply.State, reply.Reason)
        {
            case ("done", _):
                if (job.ReindexId is not null && !_queue.Exists(job.Id))
                {
                    // Its run was cancelled while it ran: what it read is let go, so the object keeps its rows.
                    break;
                }

                if (!Store(job, reply))
                {
                    Retry(job, countAttempt: true, now + RetryAfter);
                    break;
                }

                _queue.Complete(job.Id);
                // Read again or unchanged by the module's word: an empty answer still clears an object of a module that replaces on one,
                // and a scene moment whose answer wrote nothing keeps what it had.
                bool unchanged = !(ResultsOf(job)?.ReadAgain(job, reply) ?? reply.Enrichments.Count > 0);
                Reindex?.Settled(job, unchanged ? ReindexJobs.Unchanged : ReindexJobs.Done,
                    reply.Enrichments.Select(read => read.ModelVersion).FirstOrDefault(version => version.Length > 0));
                CatchUp?.Answered(job, reply, unchanged);
                break;
            case ("no_footage", "empty"):
                // Nothing was recorded over the window: for a re-index, the object's footage is not there.
                _queue.Complete(job.Id);
                Reindex?.Settled(job, Tier2JobStore.FootageGone, null);
                CatchUp?.Settled(job, CatchUpStore.NoFootage);
                break;
            case ("no_footage", "gone" or "start_gone"):
                Drop(job, Tier2JobStore.FootageGone);
                break;
            case ("no_footage", _):
                Retry(job, countAttempt: true, now + NotWrittenAfter);
                break;
            case ("refused", "module_off" or "unknown_module"):
                // The AI host's view lags (it restarted, its configuration is not pushed yet): dropped only when ours agrees.
                if (ModuleOn is { } on && !on(job.CameraId, job.Module))
                {
                    Drop(job, Tier2JobStore.ModuleOff);
                }
                else
                {
                    Retry(job, countAttempt: false, now + ModuleOffAfter);
                }

                break;
            case ("refused", "invalid"):
                Drop(job, Tier2JobStore.Invalid);
                break;
            case ("refused", "read_not_allowed"):
                WaitForGrant(job, now);
                break;
            case ("refused", _):
                // busy, read_busy, module_failed (its breaker is open), unavailable: worth asking again, and not the job's fault.
                Retry(job, countAttempt: false, now + RetryAfter);
                break;
            default:
                Retry(job, countAttempt: true, now + RetryAfter);
                break;
        }
    }

    /// <summary>What the answer does to a second look. What it found is kept once and the job goes; footage gone is dropped and counted; a refusal only waits.</summary>
    private void SettleRecheck(Tier2QueuedJob job, Wire.Tier2Reply reply, DateTimeOffset now)
    {
        SettleRecheckJob(job, reply, now);
        ForgetRanOutIfGone(job);
    }

    /// <summary>A second look that left the queue, however it ended, leaves no no-progress count behind.</summary>
    private void ForgetRanOutIfGone(Tier2QueuedJob job)
    {
        if (job.Klass == Tier2Classes.Recheck && !_queue.Exists(job.Id))
        {
            lock (_gate)
            {
                _ranOut.Remove(job.Id);
            }
        }
    }

    private void SettleRecheckJob(Tier2QueuedJob job, Wire.Tier2Reply reply, DateTimeOffset now)
    {
        if (RecheckOn?.Invoke(job.CameraId) == false)
        {
            _queue.Retry(job, countAttempt: false, now + RecheckBackOff);
            return;
        }

        if (PartOnAnotherModel(job, reply))
        {
            // It gave way part done on one detector model and went on on another: its answer would mix the two. What the done part stored goes, and
            // the whole window runs again on this model, at once and with no attempt counted.
            if (!DiscardRecheck(job))
            {
                // Its part stays until it can go: the job waits, and is found on another model again next time.
                _queue.Retry(job, countAttempt: false, now + RetryAfter);
                return;
            }

            _queue.Restart(job.Id);
            _queue.Retry(job, countAttempt: false, now);
            return;
        }

        switch (reply.State, reply.Reason)
        {
            case ("done", _):
                if (!AcceptRecheck(job, reply))
                {
                    Retry(job, countAttempt: true, now + RetryAfter);
                    break;
                }

                _queue.Complete(job.Id);
                Recheck?.Settled(job, RecheckStore.Looked);
                break;
            case ("no_footage", "gone" or "start_gone" or "empty"):
                Drop(job, Tier2JobStore.FootageGone);
                break;
            case ("no_footage", _):
                Retry(job, countAttempt: true, now + NotWrittenAfter);
                break;
            case ("refused", "yielded"):
                // What it saw is kept and the next run goes on from where it got to, so giving way never costs the work done. A job that got
                // somewhere goes on at once (its time ran out at its pace, or its answer was full): the AI host's pace already keeps it off the live
                // frames. Only one that got nowhere, or whose pace stayed paused, waits.
                // Its model is kept before its part is: a job stopped between the two goes on knowing what its part ran on.
                bool partDone = reply.ResumeFromUnixMs > job.From.ToUnixTimeMilliseconds();
                if (partDone)
                {
                    _queue.NotePartModel(job.Id, reply.Model, reply.ModelVersion);
                }

                bool movedOn = partDone && AcceptRecheck(job, reply);
                if (movedOn)
                {
                    _queue.MoveStart(job.Id, DateTimeOffset.FromUnixTimeMilliseconds(reply.ResumeFromUnixMs), reply.Model, reply.ModelVersion);
                }

                // A give-way counts no attempt, but one that ran out its time under the pace with nothing done, again and again, would be asked for ever:
                // every RanOutInARow of them count one. Only progress starts the count again; a give-way with nothing done for another reason (a paused
                // pace, module work) neither counts nor clears it.
                bool ranOut = reply.RanOut && !partDone;
                bool countAttempt = false;
                lock (_gate)
                {
                    if (ranOut)
                    {
                        int inARow = _ranOut.GetValueOrDefault(job.Id) + 1;
                        countAttempt = inARow >= RanOutInARow;
                        _ranOut[job.Id] = countAttempt ? 0 : inARow;
                    }
                    else if (partDone)
                    {
                        _ranOut.Remove(job.Id);
                    }
                }

                if (movedOn && !reply.PacePaused)
                {
                    _queue.Retry(job, countAttempt: false, now);
                    break;
                }

                if (countAttempt)
                {
                    Retry(job, countAttempt: true, now + RecheckBackOff);
                }
                else
                {
                    _queue.Retry(job, countAttempt: false, now + RecheckBackOff);
                }

                lock (_gate)
                {
                    _recheckAfter = now + RecheckBackOff;
                    _recheckGaveWay = reply.PacePaused ? "its pace stayed paused: the live cameras left no room"
                        : ranOut ? "it ran out its time under its pace before it got anywhere"
                        : partDone ? "it gave way part done" : "the AI host had it give way before it got anywhere (module work or an analysis replay)";
                }

                break;
            case ("refused", "module_off" or "unknown_module"):
                // As for any job: the AI host's view lags, so its word alone never loses the span.
                if (ModuleOn is { } on && !on(job.CameraId, job.Module))
                {
                    Drop(job, Tier2JobStore.ModuleOff);
                }
                else
                {
                    _queue.Retry(job, countAttempt: false, now + ModuleOffAfter);
                }

                break;
            case ("refused", "invalid"):
                Drop(job, Tier2JobStore.Invalid);
                break;
            case ("refused", "unavailable"):
                Retry(job, countAttempt: true, now + RecheckBackOff);
                break;
            case ("refused", "read_not_allowed"):
                WaitForGrant(job, now);
                break;
            case ("refused", _):
                _queue.Retry(job, countAttempt: false, now + RetryAfter);
                break;
            default:
                Retry(job, countAttempt: true, now + RetryAfter);
                break;
        }
    }

    /// <summary>
    /// The media core refused the job's read (<c>read_not_allowed</c>): a refusal of the configuration, not a failure of the job, so it never counts
    /// an attempt. The camera's recordings open when a configuration push brings the grant (<see cref="RecordedReadScope"/>), or the media core reads a
    /// key rotated a moment ago; until then the job waits <see cref="ModuleOffAfter"/> each time, logged once per camera. A job that can never run is
    /// cancelled under its own reason instead: its camera deleted, or its module off for the camera (the second look's option off waits for its sweep).
    /// </summary>
    private void WaitForGrant(Tier2QueuedJob job, DateTimeOffset now)
    {
        if (CameraKnown?.Invoke(job.CameraId) == false)
        {
            Drop(job, Tier2JobStore.CameraGone);
            return;
        }

        if (job.Klass != Tier2Classes.Recheck && ModuleOn is { } on && !on(job.CameraId, job.Module))
        {
            Drop(job, Tier2JobStore.ModuleOff);
            return;
        }

        if (_waitingForGrant.TryAdd(job.CameraId, 0))
        {
            ControlLog.Tier2WaitsForReadGrant(_logger, job.CameraId, job.Module, job.Klass);
        }

        _queue.Retry(job, countAttempt: false, now + ModuleOffAfter);
    }

    /// <summary>
    /// The job has a done part from one detector model and this run went on another. A row from before the model was kept (none named), or an answer that
    /// names none, goes on as it did.
    /// </summary>
    private static bool PartOnAnotherModel(Tier2QueuedJob job, Wire.Tier2Reply reply) =>
        job.PartModel is { Length: > 0 } part && reply.Model.Length > 0
        && (part != reply.Model || (job.PartModelVersion ?? string.Empty) != reply.ModelVersion);

    /// <summary>Lets go of what a second look's done part stored; false when the log could not do it.</summary>
    private bool DiscardRecheck(Tier2QueuedJob job)
    {
        try
        {
            Recheck?.Discard(job);
            return true;
        }
        catch (Exception error) when (error is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
        {
            ControlLog.Tier2PassFailed(_logger, error.GetType().Name);
            return false;
        }
    }

    /// <summary>Stores what a second look found; false when the log could not take it.</summary>
    private bool AcceptRecheck(Tier2QueuedJob job, Wire.Tier2Reply reply)
    {
        try
        {
            Recheck?.Accept(job, reply);
            return true;
        }
        catch (Exception error) when (error is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
        {
            ControlLog.Tier2PassFailed(_logger, error.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// The stream a second look reads: the sub stream, the one the detector saw, while it holds any of the window; else the main stream, scaled down on the AI
    /// host. Null when neither does: the footage is gone. Not knowing is the sub stream, and the read says.
    /// </summary>
    private async Task<string?> RecheckStreamAsync(Tier2QueuedJob job, CancellationToken cancellation)
    {
        if (_media is null)
        {
            return Tier2ReadWindows.Sub;
        }

        MediaWire.CoverageReply coverage;
        try
        {
            coverage = await _media.GetCoverageAsync(
                new MediaWire.CoverageRequest { CameraId = job.CameraId, FromUnixMs = job.From.ToUnixTimeMilliseconds(), ToUnixMs = job.To.ToUnixTimeMilliseconds() },
                cancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (error is MediaUnavailableException or MediaRefusedException)
        {
            return Tier2ReadWindows.Sub;
        }

        if (coverage.Streams.Count == 0)
        {
            return Tier2ReadWindows.Sub;
        }

        bool Holds(MediaWire.StreamRole role) => coverage.Streams.Where(stream => stream.Role == role).SelectMany(stream => stream.Ranges)
            .Any(range => range.StartUnixMs < job.To.ToUnixTimeMilliseconds() && range.EndUnixMs > job.From.ToUnixTimeMilliseconds());
        return Holds(MediaWire.StreamRole.Sub) ? Tier2ReadWindows.Sub : Holds(MediaWire.StreamRole.Main) ? Tier2ReadWindows.Main : null;
    }

    /// <summary>Drops and counts a job, and counts it on its re-index run.</summary>
    private void Drop(Tier2QueuedJob job, string reason)
    {
        _queue.Drop(job, reason);
        ForgetRanOutIfGone(job);
        _droppedByModule.AddOrUpdate(job.Module, 1, (_, count) => count + 1);
        Reindex?.Settled(job, reason, null);
        if (reason == Tier2JobStore.CameraGone)
        {
            // Cancelled, not failed: the second look's sweep forgets a deleted camera's spans, and the catch-up has nothing to mark.
            return;
        }

        Recheck?.Settled(job, reason == Tier2JobStore.FootageGone ? RecheckStore.FootageGone : RecheckStore.Failed);
        if (reason != Tier2JobStore.ModuleOff)
        {
            CatchUp?.Settled(job, reason == Tier2JobStore.FootageGone ? CatchUpStore.NoFootage : CatchUpStore.Failed);
        }
    }

    /// <summary>Puts a job back; one dropped after its last attempt is counted on its re-index run.</summary>
    private void Retry(Tier2QueuedJob job, bool countAttempt, DateTimeOffset notBefore)
    {
        if (!_queue.Retry(job, countAttempt, notBefore))
        {
            ForgetRanOutIfGone(job);
            Reindex?.Settled(job, Tier2JobStore.Failed, null);
            CatchUp?.Settled(job, CatchUpStore.Failed);
            Recheck?.Settled(job, RecheckStore.Failed);
        }
    }

    /// <summary>The results of the job's module, its measurement's for a measure job (never its module's); null for a module with none.</summary>
    private ITier2Results? ResultsOf(Tier2QueuedJob job) =>
        (job.Klass == Tier2Classes.Measure ? Measures : Results).FirstOrDefault(each => string.Equals(each.ModuleId, job.Module, StringComparison.Ordinal));

    /// <summary>Hands a done job's answer to its module's results; false when they could not be stored, so the job is tried again.</summary>
    private bool Store(Tier2QueuedJob job, Wire.Tier2Reply reply)
    {
        ITier2Results? results = ResultsOf(job);
        // A re-index's answer is handed over even when empty: a re-index replaces, so what the old model said goes (1g Task 6).
        if (results is null || (reply.Enrichments.Count == 0 && job.Klass != Tier2Classes.Reindex))
        {
            return true;
        }

        try
        {
            results.Accept(job, reply);
            return true;
        }
        catch (Exception error) when (error is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
        {
            ControlLog.Tier2PassFailed(_logger, error.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// The stream a job reads. The main stream whenever it holds any of the job's moments; the sub stream only when the module can work from it,
    /// the job is not live, and the main holds none of them (gone by age or by a hole) while the sub does. Null for work on old footage
    /// neither stream holds: nothing to read. Not knowing is the main stream, as ever.
    /// </summary>
    private async Task<string?> StreamOfAsync(Tier2QueuedJob job, CancellationToken cancellation)
    {
        if (_subAsked.ContainsKey(job.Id))
        {
            return Tier2ReadWindows.Sub;
        }

        bool backfill = Tier2Classes.IsBackfill(job.Klass);
        if (_media is null || job.Klass == Tier2Classes.Offset || SubFallback?.Invoke(job.Module) != true || CatchUp?.MainOnly(job.ObjectId) == true
            || (!backfill && _time.GetUtcNow() - job.To < NotLiveAfter))
        {
            return Tier2ReadWindows.Main;
        }

        IReadOnlyList<DateTimeOffset> moments = job.Moments.Count > 0 ? job.Moments : [job.From];
        TimeSpan offset = _offsets?.Window(job.CameraId, job.From, job.To).Offset ?? TimeSpan.Zero;
        MediaWire.CoverageReply coverage;
        try
        {
            coverage = await _media.GetCoverageAsync(
                new MediaWire.CoverageRequest
                {
                    CameraId = job.CameraId,
                    FromUnixMs = Math.Max(0, moments.Min().ToUnixTimeMilliseconds() - (long)StreamOffsets.GrantPadding.TotalMilliseconds),
                    ToUnixMs = moments.Max().ToUnixTimeMilliseconds() + (long)StreamOffsets.GrantPadding.TotalMilliseconds,
                },
                cancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (error is MediaUnavailableException or MediaRefusedException)
        {
            return Tier2ReadWindows.Main;
        }

        if (coverage.Streams.Count == 0)
        {
            return Tier2ReadWindows.Main;
        }

        int Held(MediaWire.StreamRole role, TimeSpan shift) => coverage.Streams.Where(stream => stream.Role == role).SelectMany(stream => stream.Ranges) is var ranges
            ? moments.Count(moment => ranges.Any(range => (moment + shift).ToUnixTimeMilliseconds() >= range.StartUnixMs && (moment + shift).ToUnixTimeMilliseconds() < range.EndUnixMs))
            : 0;
        int main = Held(MediaWire.StreamRole.Main, offset), sub = Held(MediaWire.StreamRole.Sub, TimeSpan.Zero);
        return main > 0 ? Tier2ReadWindows.Main
            : sub > 0 ? Tier2ReadWindows.Sub
            : backfill ? null
            : Tier2ReadWindows.Main;
    }

    /// <summary>True when the start of the job's window is older than the camera's oldest footage kept (D7); unknown is not gone.</summary>
    private async Task<bool> FootageGoneAsync(Tier2QueuedJob job, CancellationToken cancellation)
    {
        if (_media is null)
        {
            return false;
        }

        MediaWire.ExtentReply extent;
        try
        {
            extent = await _media.GetExtentAsync(new MediaWire.ExtentRequest { CameraId = job.CameraId }, cancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (error is MediaUnavailableException or MediaRefusedException)
        {
            return false;
        }

        MediaWire.StreamRole role = job.Klass == Tier2Classes.Offset ? MediaWire.StreamRole.Sub : MediaWire.StreamRole.Main;
        MediaWire.StreamExtent? stream = extent.Streams.FirstOrDefault(each => each.Role == role && each.Range is not null);
        return stream is not null && job.From < DateTimeOffset.FromUnixTimeMilliseconds(stream.Range.StartUnixMs);
    }

    /// <summary>After a restart: the hours stored count again, conservatively, as spent at their end (and in tonight's budget when in the night).</summary>
    private void Seed(DateTimeOffset now, Tier2BudgetSettings settings)
    {
        DateTimeOffset? nightStart = Tier2Budget.Night(now, settings)?.Start;
        DateTimeOffset since = nightStart is { } start && start < now - Tier2Budget.Hour ? start : now - Tier2Budget.Hour;
        foreach (Tier2UsageRow row in _queue.Usage(since))
        {
            DateTimeOffset end = row.Hour + Tier2Budget.Hour;
            DateTimeOffset at = end < now ? end : now;
            Tier2Allowance paid = nightStart is { } night && at >= night ? Tier2Allowance.Night : Tier2Allowance.Hourly;
            _budget.Record(new Tier2Spend(at, row.CameraId, row.Module, TimeSpan.FromSeconds(row.WallSeconds), paid, row.Module == Tier2Classes.RecheckUsage));
        }
    }
}
