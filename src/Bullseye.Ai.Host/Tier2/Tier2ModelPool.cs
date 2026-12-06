using System.Runtime.InteropServices;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Contracts.Ai;
using Microsoft.Extensions.Logging;

namespace Bullseye.Ai.Host.Tier2;

/// <summary>The executor's bounds. Constants until they are measured on a server.</summary>
public sealed record Tier2Limits
{
    /// <summary>A module's models unload after this long without a job.</summary>
    public TimeSpan IdleUnload { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>
    /// The longest one job may take: the read's wait (at most 10 s) and the measured 0.85-1.8 s job with ample room. Past it the job
    /// fails "timeout"; the module's slot stays taken until the work really ends.
    /// </summary>
    public TimeSpan JobBound { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The longest a job below the detector may take while it keeps getting on: on a busy box it waits its turn for the CPU, which is no
    /// fault of its module. A job that made no progress over a whole <see cref="JobBound"/> still fails "timeout".
    /// </summary>
    public TimeSpan SlowJobBound { get; init; } = TimeSpan.FromSeconds(90);

    /// <summary>
    /// How long a job waits for its module's models to load, which no job limit counts: a load below the detector is slow, not stuck. Past it the
    /// job is answered "unavailable", well inside the control host's call, asked again, and the load goes on.
    /// </summary>
    public TimeSpan LoadWait { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How long after that a load still not back counts as stuck.</summary>
    public TimeSpan LoadStuckAfter { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>How long a live job waits for background work on its module to give way, about one step of it.</summary>
    public TimeSpan YieldWait { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>This many failures of a module in a row cut it off (its circuit breaker opens).</summary>
    public int BreakerFailures { get; init; } = 3;

    /// <summary>How long a cut-off module refuses jobs before one is let through to try it again.</summary>
    public TimeSpan BreakerOpenFor { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>A window without moments is run on frames this far apart (decoding still takes every frame).</summary>
    public TimeSpan ScanStep { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// The least time slack of a frame's reach (<see cref="Tier2Frame.Reach"/>), when the job is not widened by more: about a frame at
    /// 12.5 fps plus the measured offset's resolution. The reach also takes the path's records bracketing the slack, so a frame between
    /// two records, which lie 200 ms or more apart, spans both whatever this is.
    /// </summary>
    public TimeSpan ReachSlack { get; init; } = TimeSpan.FromMilliseconds(150);
}

/// <summary>
/// The tier-2 modules' models: each module's load on its first job and unload after <see cref="Tier2Limits.IdleUnload"/> without
/// one, its one-job-at-a-time slot, and its circuit breaker. A failing module is cut off alone: the others keep their slots and models.
/// After an unload the C heap is trimmed, or about half the memory saving is lost; <c>MALLOC_ARENA_MAX</c> belongs to the image.
/// </summary>
public sealed class Tier2ModelPool : IDisposable
{
    private readonly Dictionary<string, Slot> _slots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TextSlot> _texts = new(StringComparer.Ordinal);
    private readonly Tier2Limits _limits;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Tier2Metrics? _metrics;
    private readonly Func<long> _residentBytes;

    /// <param name="residentBytes">The process's memory now, read around a load; the working set by default.</param>
    /// <param name="textFamilies">The modules' text models, by model name; none by default.</param>
    public Tier2ModelPool(IEnumerable<ITier2Family> families, Tier2Limits limits, TimeProvider time, ILogger logger, Tier2Metrics? metrics = null, Func<long>? residentBytes = null,
        IEnumerable<ITextEmbedFamily>? textFamilies = null)
    {
        ArgumentNullException.ThrowIfNull(families);
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _metrics = metrics;
        _residentBytes = residentBytes ?? (() => Environment.WorkingSet);
        foreach (ITier2Family family in families)
        {
            if (!_slots.TryAdd(family.ModuleId, new Slot(family, time)))
            {
                throw new ArgumentException($"Two tier-2 families serve the module '{family.ModuleId}'.", nameof(families));
            }
        }

        foreach (ITextEmbedFamily family in textFamilies ?? [])
        {
            if (!_texts.TryAdd(family.Model, new TextSlot(family)))
            {
                throw new ArgumentException($"Two text families are the model '{family.Model}'.", nameof(textFamilies));
            }
        }
    }

    /// <summary>The modules this worker runs, in name order.</summary>
    public IReadOnlyList<string> Modules => [.. _slots.Keys.Order(StringComparer.Ordinal)];

    public ITier2Family? Family(string module) => _slots.TryGetValue(module, out Slot? slot) ? slot.Family : null;

    /// <summary>The text model of that name this worker runs, or null.</summary>
    public ITextEmbedFamily? TextFamily(string model) => _texts.TryGetValue(model, out TextSlot? slot) ? slot.Family : null;

    /// <summary>
    /// One sentence through its text model: loaded now if it is not, one sentence at a time (the next waits its turn), and
    /// unloaded after <see cref="Tier2Limits.IdleUnload"/> without one. Its time goes to its module's CPU or accelerator total (the AI
    /// load), never to the module's jobs. Null with the reason when there is no vector: <c>no_model</c> (no such model here, or it is
    /// not installed) or <c>unavailable</c> (it would not load, or it failed; a failed model is loaded afresh next time).
    /// </summary>
    public async Task<(TextVector? Vector, string Reason)> EmbedTextAsync(string model, string text, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!_texts.TryGetValue(model, out TextSlot? slot))
        {
            return (null, Tier2Reasons.NoModel);
        }

        await slot.Gate.WaitAsync(cancellation).ConfigureAwait(false);
        ITextEmbedModel? failed = null;
        ITextEmbedModel? stale = null;
        try
        {
            // The sent models changed since this model loaded: it goes, and the cache's own loads below.
            UnloadText(slot, TakeStale(slot), "models_changed");
            slot.IdleTimer?.Dispose();
            slot.IdleTimer = null;
            if (slot.Models is null)
            {
                try
                {
                    slot.Models = slot.Family.Load(cancellation);
                }
                catch (DetectorLoadException refused)
                {
                    AiLog.Tier2ModelsNotLoaded(_logger, "text", slot.Family.ModuleId, refused.Message);
                    return (null, Tier2Reasons.NoModel);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    AiLog.Tier2JobFailed(_logger, "text", slot.Family.ModuleId, Tier2Reasons.Model, error.GetType().Name);
                    return (null, Tier2Reasons.Unavailable);
                }

                _metrics?.Loaded(slot.Family.ModuleId);
                AiLog.Tier2Loaded(_logger, slot.Family.ModuleId, slot.Models.Model, slot.Models.Device);
            }

            ITextEmbedModel models = slot.Models;
            long started = _time.GetTimestamp();
            float[] vector;
            try
            {
                vector = models.Embed(text, cancellation);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // The words never go to the log: a sentence is named by its length.
                AiLog.Tier2JobFailed(_logger, "text:" + text.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), slot.Family.ModuleId, Tier2Reasons.Model, error.GetType().Name);
                failed = models;
                slot.Models = null;
                return (null, Tier2Reasons.Unavailable);
            }
            finally
            {
                TextSpent(slot.Family.ModuleId, models.Device, _time.GetElapsedTime(started));
            }

            return (new TextVector(vector, models.Model, models.ModelVersion), string.Empty);
        }
        finally
        {
            slot.LastUsedAt = _time.GetUtcNow();
            stale = TakeStale(slot);
            slot.IdleTimer = slot.Models is null ? null : _time.CreateTimer(_ => TextIdleCheck(slot), null, _limits.IdleUnload, Timeout.InfiniteTimeSpan);
            slot.Gate.Release();
            UnloadText(slot, stale, "models_changed");
            if (failed is not null)
            {
                failed.Dispose();
                TrimHeap();
                _metrics?.Unloaded(slot.Family.ModuleId);
                AiLog.Tier2Unloaded(_logger, slot.Family.ModuleId, "failed");
            }
        }
    }

    /// <summary>A sentence's time, on its module's figures when this worker runs the module's jobs too.</summary>
    private void TextSpent(string module, string device, TimeSpan spent)
    {
        if (!_slots.TryGetValue(module, out Slot? slot))
        {
            return;
        }

        lock (slot)
        {
            slot.ModelMsTotal += (long)spent.TotalMilliseconds;
            if (OnAccelerator(device))
            {
                slot.AcceleratorSeconds += spent.TotalSeconds;
            }
            else
            {
                slot.CpuSeconds += spent.TotalSeconds;
            }
        }
    }

    /// <summary>Under the slot's gate: takes its model off when the sent models changed since it loaded. Null when it is current.</summary>
    private static ITextEmbedModel? TakeStale(TextSlot slot)
    {
        if (!slot.Stale)
        {
            return null;
        }

        slot.Stale = false;
        ITextEmbedModel? models = slot.Models;
        slot.Models = null;
        slot.IdleTimer?.Dispose();
        slot.IdleTimer = null;
        return models;
    }

    private void UnloadText(TextSlot slot, ITextEmbedModel? models, string why)
    {
        if (models is null)
        {
            return;
        }

        models.Dispose();
        TrimHeap();
        _metrics?.Unloaded(slot.Family.ModuleId);
        AiLog.Tier2Unloaded(_logger, slot.Family.ModuleId, why);
    }

    private void TextIdleCheck(TextSlot slot)
    {
        // A sentence in progress arms the timer again when it ends.
        if (!slot.Gate.Wait(0))
        {
            return;
        }

        ITextEmbedModel? models;
        try
        {
            if (slot.Models is null || _time.GetUtcNow() - slot.LastUsedAt < _limits.IdleUnload)
            {
                return;
            }

            models = slot.Models;
            slot.Models = null;
            slot.IdleTimer?.Dispose();
            slot.IdleTimer = null;
        }
        finally
        {
            slot.Gate.Release();
        }

        models.Dispose();
        TrimHeap();
        _metrics?.Unloaded(slot.Family.ModuleId);
        AiLog.Tier2Unloaded(_logger, slot.Family.ModuleId, "idle");
    }

    /// <summary>
    /// Counts a job answered <c>skipped_masked</c>: done, with no time and no models. A name this worker does not run is not counted.
    /// </summary>
    public void SkippedMasked(string module)
    {
        if (!_slots.TryGetValue(module, out Slot? slot))
        {
            return;
        }

        lock (slot)
        {
            slot.JobsDone++;
            slot.SkippedMasked++;
        }
    }

    /// <summary>The module's jobs skipped as under the privacy masks since the start.</summary>
    public long SkippedMaskedOf(string module)
    {
        if (!_slots.TryGetValue(module, out Slot? slot))
        {
            return 0;
        }

        lock (slot)
        {
            return slot.SkippedMasked;
        }
    }

    /// <summary>How many jobs of any module run now.</summary>
    public int RunningAll => _slots.Keys.Sum(RunningOf);

    /// <summary>How many jobs of the module run now.</summary>
    public int RunningOf(string module)
    {
        if (!_slots.TryGetValue(module, out Slot? slot))
        {
            return 0;
        }

        lock (slot)
        {
            return slot.Running;
        }
    }

    /// <summary>
    /// The most jobs of the module that may run at once: its family's <see cref="ITier2Family.ConcurrentJobs"/> once its models are known to
    /// run on the CPU runtime, where concurrent runs were measured; one before that and on any other device.
    /// </summary>
    public int LimitOf(string module)
    {
        if (!_slots.TryGetValue(module, out Slot? slot))
        {
            return 1;
        }

        lock (slot)
        {
            return Limit(slot);
        }
    }

    private static int Limit(Slot slot) => slot.Device is "cpu" or "fake" ? Math.Max(1, slot.Family.ConcurrentJobs) : 1;

    /// <summary>
    /// Takes one of the module's slots for one job: up to <paramref name="allowed"/> run at once, never more than <see cref="LimitOf"/>, all
    /// on one copy of its models. Null with the reason when it cannot run one now: <c>busy</c> (they are taken, or its models are to be
    /// dropped and the jobs on them must end first) or <c>module_failed</c> (cut off). Past the breaker's time one job is let through to try it again.
    /// </summary>
    /// <param name="module">The module.</param>
    /// <param name="allowed">How many of its jobs may run at once now.</param>
    /// <param name="background">Work that gives way to live jobs (<see cref="Lease.ShouldYield"/>); none is let in while one waits for it.</param>
    public (Lease? Lease, string Reason) TryTake(string module, int allowed = 1, bool background = false)
    {
        if (!_slots.TryGetValue(module, out Slot? slot))
        {
            return (null, Tier2Reasons.UnknownModule);
        }

        lock (slot)
        {
            // A job that outlived its limit and has not returned holds the module's models in a native call: nothing else runs on them.
            if (slot.StuckSince is not null || (slot.OpenUntil is { } until && _time.GetUtcNow() < until))
            {
                return (null, Tier2Reasons.ModuleFailed);
            }

            if (slot.Stale || (background && slot.YieldAsked) || slot.Running >= Math.Clamp(allowed, 1, Limit(slot)))
            {
                return (null, Tier2Reasons.Busy);
            }

            slot.Running++;
            slot.Background += background ? 1 : 0;
            slot.IdleTimer?.Dispose();
            slot.IdleTimer = null;
            return (new Lease(this, slot, background), string.Empty);
        }
    }

    /// <summary>
    /// For a live job that found the module's places taken: asks the background work on them to stop at its next step, and takes a place when one
    /// is free. Null when only live work holds them, or none came free in <paramref name="wait"/>.
    /// </summary>
    public async Task<Lease?> TakeFromBackgroundAsync(string module, int allowed, TimeSpan wait, CancellationToken cancellation)
    {
        if (!_slots.TryGetValue(module, out Slot? slot))
        {
            return null;
        }

        long started = _time.GetTimestamp();
        while (true)
        {
            Task freed;
            lock (slot)
            {
                if (slot.Background == 0)
                {
                    return null;
                }

                slot.YieldAsked = true;
                slot.BackgroundLeft ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                freed = slot.BackgroundLeft.Task;
            }

            TimeSpan left = wait - _time.GetElapsedTime(started);
            if (left <= TimeSpan.Zero)
            {
                return null;
            }

            try
            {
                await freed.WaitAsync(left, _time, cancellation).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return null;
            }

            if (TryTake(module, allowed).Lease is { } lease)
            {
                return lease;
            }
        }
    }

    /// <summary>
    /// The cache of sent models changed (a model sent or taken out; the admin chose another in the library, 2026-11-16): each module's
    /// loaded models are dropped, at once when idle and when its job ends when one runs, so its next job loads what the cache holds now.
    /// A job still loading its models is marked too: what it loads may be from before the change. The text models go the same way.
    /// Every slot is dropped, not only those of the task that changed: the pool does not know a family's tasks, and a send is rare.
    /// </summary>
    public void ModelsChanged()
    {
        foreach (TextSlot text in _texts.Values)
        {
            // Marked first: a sentence holding the gate drops its model when it ends, and the next one checks the mark too.
            text.Stale = true;
            if (text.Gate.Wait(0))
            {
                ITextEmbedModel? dropped;
                try
                {
                    dropped = TakeStale(text);
                }
                finally
                {
                    text.Gate.Release();
                }

                UnloadText(text, dropped, "models_changed");
            }
        }

        foreach (Slot slot in _slots.Values)
        {
            ITier2Models? models = null;
            lock (slot)
            {
                if (slot.Running > 0)
                {
                    // Always, even while its models are still loading: Models is null then, but the load may read the old cache.
                    slot.Stale = true;
                }
                else
                {
                    models = Detach(slot);
                    slot.IdleTimer?.Dispose();
                    slot.IdleTimer = null;
                }
            }

            Unload(slot, models, "models_changed");
        }
    }

    /// <summary>Each module's state for <see cref="AiStatusReply.Modules"/>.</summary>
    public IReadOnlyList<ModuleStatus> Status()
    {
        var list = new List<ModuleStatus>(_slots.Count);
        foreach (string module in Modules)
        {
            Slot slot = _slots[module];
            lock (slot)
            {
                string state = slot.StuckSince is not null || (slot.OpenUntil is { } until && _time.GetUtcNow() < until) ? "failed"
                    : slot.Running > 0 ? "running"
                    : slot.Models is not null ? "loaded"
                    : "idle";
                list.Add(new ModuleStatus
                {
                    Module = module,
                    State = state,
                    ResidentBytes = slot.Models is null ? 0 : slot.ResidentBytes,
                    CpuSecondsHour = slot.OtherMs.Over(slot.OtherMsTotal) / 1000.0,
                    AcceleratorSecondsHour = slot.ModelMs.Over(slot.ModelMsTotal) / 1000.0,
                    Restarts = slot.Restarts,
                    StuckSinceUnixMs = slot.StuckSince?.ToUnixTimeMilliseconds() ?? 0,
                    JobsDoneTotal = slot.JobsDone,
                    JobsFailedTotal = slot.JobsFailed,
                    JobsRefusedTotal = slot.JobsRefused,
                    CpuSecondsTotal = slot.CpuSeconds,
                    AcceleratorSecondsTotal = slot.AcceleratorSeconds,
                    BackgroundSecondsTotal = slot.BackgroundSeconds,
                    JobMsP50 = slot.JobTimes.Percentile(0.5),
                    // A 95th percentile of fewer than 5 jobs is only their slowest: not said until there are 5.
                    JobMsP95 = slot.JobTimes.Count >= 5 ? slot.JobTimes.Percentile(0.95) : 0,
                    ModelRun = DetectorFrameStats.ToWire(slot.ModelRuns),
                });
            }
        }

        return list;
    }

    /// <summary>
    /// Counts a job refused for a module this worker runs (AI load). A name it does not run is not counted, so a garbage name never
    /// makes a figure.
    /// </summary>
    public void Refused(string module)
    {
        if (!_slots.TryGetValue(module, out Slot? slot))
        {
            return;
        }

        lock (slot)
        {
            slot.JobsRefused++;
        }
    }

    public void Dispose()
    {
        foreach (Slot slot in _slots.Values)
        {
            lock (slot)
            {
                slot.IdleTimer?.Dispose();
                slot.Models?.Dispose();
                slot.Models = null;
            }
        }

        foreach (TextSlot slot in _texts.Values)
        {
            slot.Gate.Wait();
            try
            {
                slot.IdleTimer?.Dispose();
                slot.Models?.Dispose();
                slot.Models = null;
            }
            finally
            {
                slot.Gate.Release();
            }
        }
    }

    /// <summary>
    /// Takes the models off the slot. Call it under the slot's lock, and only while no lease other than the caller's runs on them:
    /// a lease that starts after it loads its own.
    /// </summary>
    private static ITier2Models? Detach(Slot slot)
    {
        ITier2Models? models = slot.Models;
        slot.Models = null;
        return models;
    }

    /// <summary>Disposes models already detached from their slot, outside its lock.</summary>
    private void Unload(Slot slot, ITier2Models? models, string why)
    {
        if (models is null)
        {
            return;
        }

        models.Dispose();
        TrimHeap();
        _metrics?.Unloaded(slot.Family.ModuleId);
        AiLog.Tier2Unloaded(_logger, slot.Family.ModuleId, why);
    }

    /// <summary>Called between an idle unload's detach and its dispose: the tests' seam for a job that starts in between.</summary>
    internal Action<string>? OnIdleUnloading { get; set; }

    private void IdleCheck(Slot slot)
    {
        ITier2Models? models;

        // The check and the detach are one step under the slot's lock, the lock TryTake takes: a job that starts after it finds no
        // models and loads its own, so the ones disposed below are never the ones a job runs on.
        lock (slot)
        {
            if (slot.Running > 0 || slot.Models is null || _time.GetUtcNow() - slot.LastJobAt < _limits.IdleUnload)
            {
                return;
            }

            models = Detach(slot);
        }

        OnIdleUnloading?.Invoke(slot.Family.ModuleId);
        Unload(slot, models, "idle");
    }

    /// <summary>Whether models on <paramref name="device"/> run on an accelerator: anything but the CPU runtimes and the fake.</summary>
    internal static bool OnAccelerator(string device) =>
        device.Length > 0 && device is not ("cpu" or "openvino-cpu" or "fake");

    /// <summary>Gives the C heap's free pages back to the system after an unload (glibc only; elsewhere nothing).</summary>
    private static void TrimHeap()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        try
        {
            _ = MallocTrim(0);
        }
        catch (Exception error) when (error is EntryPointNotFoundException or DllNotFoundException)
        {
            // musl and other C libraries have no malloc_trim; their memory goes back as they choose.
        }
    }

    [DllImport("libc", EntryPoint = "malloc_trim")]
    private static extern int MallocTrim(nuint pad);

    /// <summary>One module's slot, held for one job. Dispose it when the job's work has really ended.</summary>
    public sealed class Lease : IDisposable
    {
        private readonly Tier2ModelPool _pool;
        private readonly Slot _slot;
        private readonly bool _background;
        private int _disposed;
        private bool _stuck;

        internal Lease(Tier2ModelPool pool, Slot slot, bool background)
        {
            _pool = pool;
            _slot = slot;
            _background = background;
        }

        /// <summary>Whether this background job should stop at its next step, a live job waiting for its place.</summary>
        public bool ShouldYield
        {
            get
            {
                lock (_slot)
                {
                    return _background && _slot.YieldAsked;
                }
            }
        }

        public ITier2Family Family => _slot.Family;

        /// <summary>The module's models, loaded now if they are not. Throws as the family's load does.</summary>
        public ITier2Models Models(CancellationToken cancellation)
        {
            lock (_slot)
            {
                if (_slot.Models is { } loaded)
                {
                    return loaded;
                }
            }

            // One load at a time: a job that comes while another loads gets that copy, never a second one.
            lock (_slot.LoadGate)
            {
                lock (_slot)
                {
                    if (_slot.Models is { } loaded)
                    {
                        return loaded;
                    }
                }

                long before = _pool._residentBytes();
                ITier2Models models = _slot.Family.Load(cancellation);
                long grew = Math.Max(0, _pool._residentBytes() - before);
                lock (_slot)
                {
                    _slot.Models = models;
                    _slot.ResidentBytes = grew;
                    _slot.Device = models.Device;
                }

                _pool._metrics?.Loaded(_slot.Family.ModuleId);
                AiLog.Tier2Loaded(_pool._logger, _slot.Family.ModuleId, models.Model, models.Device);
                return models;
            }
        }

        /// <summary>One finished run of the module's models on a frame. From any job's thread.</summary>
        public void ModelRan(TimeSpan took) => _slot.ModelRuns.Record(took);

        /// <summary>Adds a job's time: inside the models, and the rest (reading, decoding, cutting out).</summary>
        public void Spent(TimeSpan inModels, TimeSpan other)
        {
            lock (_slot)
            {
                _slot.ModelMsTotal += (long)inModels.TotalMilliseconds;
                _slot.OtherMsTotal += (long)Math.Max(0, other.TotalMilliseconds);
            }
        }

        /// <summary>
        /// Accounts one answered job for the AI load (2026-11-15): its state, and its time. The wait for footage is nobody's work; the
        /// rest outside the models is CPU; the time inside them is the accelerator's when the models run on one, else CPU too. A background
        /// job's time is counted apart as well, so the control host can tell work on old footage from live load.
        /// </summary>
        public void Finished(string state, TimeSpan wall, TimeSpan inModels, TimeSpan waited)
        {
            double outside = Math.Max(0, (wall - inModels - waited).TotalSeconds);
            double models = Math.Max(0, inModels.TotalSeconds);
            lock (_slot)
            {
                switch (state)
                {
                    case Tier2States.Done or Tier2States.NoFootage:
                        _slot.JobsDone++;
                        break;
                    case Tier2States.Failed:
                        _slot.JobsFailed++;
                        break;
                    default:
                        _slot.JobsRefused++;
                        break;
                }

                if (OnAccelerator(_slot.Device))
                {
                    _slot.CpuSeconds += outside;
                    _slot.AcceleratorSeconds += models;
                }
                else
                {
                    _slot.CpuSeconds += outside + models;
                }

                if (_background)
                {
                    _slot.BackgroundSeconds += outside + models;
                }

                if (state != Tier2States.Refused)
                {
                    _slot.JobTimes.Add(wall.TotalMilliseconds);
                }
            }
        }

        /// <summary>The job went through: the breaker closes.</summary>
        public void Succeeded()
        {
            lock (_slot)
            {
                _slot.Failures = 0;
                _slot.OpenUntil = null;
            }
        }

        /// <summary>
        /// The module failed the job (its models threw, would not load, or the job ran out of time). Its models are dropped and loaded
        /// afresh next time (<paramref name="restart"/>), and enough failures in a row cut it off.
        /// </summary>
        public void Failed(bool restart)
        {
            bool cutOff;
            lock (_slot)
            {
                _slot.Failures++;
                if (restart)
                {
                    _slot.Restarts++;
                }

                cutOff = _slot.Failures >= _pool._limits.BreakerFailures;
                if (cutOff)
                {
                    _slot.OpenUntil = _pool._time.GetUtcNow() + _pool._limits.BreakerOpenFor;
                }
            }

            if (restart)
            {
                ITier2Models? models = null;
                lock (_slot)
                {
                    // Another job may be inside these models: they go when the last of them ends.
                    if (_slot.Running > 1)
                    {
                        _slot.Stale = true;
                    }
                    else
                    {
                        models = Detach(_slot);
                    }
                }

                _pool.Unload(_slot, models, "failed");
            }

            if (cutOff)
            {
                AiLog.Tier2CutOff(_pool._logger, _slot.Family.ModuleId, _slot.Failures);
            }
        }

        /// <summary>
        /// The job outlived its time limit and its work has not returned (a native call that does not come back). The module is cut off
        /// at once and refuses every job while the work is out, and its status carries since when (a health alarm for the control host).
        /// The slot frees when the work returns; a call that never does keeps the module off until the process restarts.
        /// </summary>
        public void Stuck()
        {
            int failures;
            lock (_slot)
            {
                _stuck = true;
                _slot.StuckSince = _pool._time.GetUtcNow();
                _slot.Failures = Math.Max(_slot.Failures + 1, _pool._limits.BreakerFailures);
                _slot.OpenUntil = _pool._time.GetUtcNow() + _pool._limits.BreakerOpenFor;
                failures = _slot.Failures;
            }

            AiLog.Tier2Stuck(_pool._logger, _slot.Family.ModuleId, _pool._limits.JobBound.TotalSeconds);
            AiLog.Tier2CutOff(_pool._logger, _slot.Family.ModuleId, failures);
        }

        /// <summary>Gives the slot back, and arms the idle unload.</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            ITier2Models? stale = null;
            TaskCompletionSource? left = null;
            lock (_slot)
            {
                _slot.Running--;
                if (_background)
                {
                    _slot.Background--;
                    _slot.YieldAsked = _slot.YieldAsked && _slot.Background > 0;
                    left = _slot.BackgroundLeft;
                    _slot.BackgroundLeft = null;
                }

                if (_stuck)
                {
                    _slot.StuckSince = null;
                }

                _slot.LastJobAt = _pool._time.GetUtcNow();
                if (_slot.Stale && _slot.Running == 0)
                {
                    // The cache changed while the jobs ran, or one of them failed in the models: they go now, and the next job loads afresh.
                    _slot.Stale = false;
                    stale = Detach(_slot);
                }

                _slot.IdleTimer?.Dispose();
                _slot.IdleTimer = _slot.Models is null || _slot.Running > 0 ? null : _pool._time.CreateTimer(_ => _pool.IdleCheck(_slot), null, _pool._limits.IdleUnload, Timeout.InfiniteTimeSpan);
            }

            left?.TrySetResult();
            _pool.Unload(_slot, stale, "models_changed");
        }
    }

    internal sealed class Slot(ITier2Family family, TimeProvider time)
    {
        public ITier2Family Family { get; } = family;

        public ITier2Models? Models { get; set; }

        /// <summary>The sent models changed while a job ran on these: they are dropped when it ends.</summary>
        public bool Stale { get; set; }

        public long ResidentBytes { get; set; }

        /// <summary>The jobs running on the module's models now.</summary>
        public int Running { get; set; }

        /// <summary>How many of the running jobs are background work, which gives way to live jobs.</summary>
        public int Background { get; set; }

        /// <summary>A live job waits for a place: background work stops at its next step, and none starts.</summary>
        public bool YieldAsked { get; set; }

        /// <summary>Done when a background job has left; made by whoever waits for that.</summary>
        public TaskCompletionSource? BackgroundLeft { get; set; }

        /// <summary>Held while its models load, so jobs that start together load one copy.</summary>
        public Lock LoadGate { get; } = new();

        public int Failures { get; set; }

        public int Restarts { get; set; }

        public DateTimeOffset? OpenUntil { get; set; }

        public DateTimeOffset? StuckSince { get; set; }

        public DateTimeOffset LastJobAt { get; set; }

        public ITimer? IdleTimer { get; set; }

        public long ModelMsTotal { get; set; }

        public long OtherMsTotal { get; set; }

        /// <summary>The device the models last loaded on: "openvino-gpu", "cpu", ...; empty before the first load.</summary>
        public string Device { get; set; } = string.Empty;

        public long JobsDone { get; set; }

        public long JobsFailed { get; set; }

        public long JobsRefused { get; set; }

        public long SkippedMasked { get; set; }

        public double CpuSeconds { get; set; }

        public double AcceleratorSeconds { get; set; }

        /// <summary>Of <see cref="CpuSeconds"/> and <see cref="AcceleratorSeconds"/>, the background jobs' time: work asked for on old footage, never live.</summary>
        public double BackgroundSeconds { get; set; }

        public RecentTimes JobTimes { get; } = new(128);

        /// <summary>Each run of the models on a frame, as running totals.</summary>
        public Bullseye.Diagnostics.TimeHistogram ModelRuns { get; } = new();

        public HourlyCount ModelMs { get; } = new(time);

        public HourlyCount OtherMs { get; } = new(time);
    }
}

/// <summary>A text model's slot: its gate lets one sentence through at a time and guards the rest.</summary>
internal sealed class TextSlot(ITextEmbedFamily family)
{
    public ITextEmbedFamily Family { get; } = family;

    /// <summary>The sent models changed since its model loaded: it is dropped under the gate, by whoever holds it next.</summary>
    public bool Stale
    {
        get => Volatile.Read(ref _stale);
        set => Volatile.Write(ref _stale, value);
    }

    private bool _stale;

    public SemaphoreSlim Gate { get; } = new(1, 1);

    public ITextEmbedModel? Models { get; set; }

    public DateTimeOffset LastUsedAt { get; set; }

    public ITimer? IdleTimer { get; set; }
}

/// <summary>A sentence's vector as its model gave it, with the model and version that made it.</summary>
public sealed record TextVector(float[] Vector, string Model, string ModelVersion);

/// <summary>The last <c>capacity</c> job times, for their percentiles. Not thread-safe: the slot's lock guards it.</summary>
internal sealed class RecentTimes(int capacity)
{
    private readonly double[] _ring = new double[capacity];
    private int _count;
    private int _next;

    /// <summary>How many times are kept.</summary>
    public int Count => _count;

    public void Add(double ms)
    {
        _ring[_next] = ms;
        _next = (_next + 1) % _ring.Length;
        _count = Math.Min(_count + 1, _ring.Length);
    }

    /// <summary>The nearest-rank percentile of the kept times (0 &lt; <paramref name="share"/> &lt;= 1); 0 when none is kept.</summary>
    public double Percentile(double share)
    {
        if (_count == 0)
        {
            return 0;
        }

        double[] sorted = _ring[.._count];
        Array.Sort(sorted);
        int rank = (int)Math.Ceiling(share * _count);
        return sorted[Math.Clamp(rank, 1, _count) - 1];
    }
}

/// <summary>The reasons a <see cref="Tier2Reply"/> gives (see <c>ai_host.proto</c>).</summary>
public static class Tier2Reasons
{
    public const string Busy = "busy";

    /// <summary>Background work that stopped between two steps to give its place to a live job.</summary>
    public const string Yielded = "yielded";
    public const string ReadBusy = "read_busy";
    public const string ModuleOff = "module_off";
    public const string ModuleFailed = "module_failed";
    public const string UnknownModule = "unknown_module";
    public const string Invalid = "invalid";
    public const string ReadNotAllowed = "read_not_allowed";
    public const string Unavailable = "unavailable";
    public const string Empty = "empty";
    public const string Timeout = "timeout";
    public const string Model = "model";
    public const string Decoder = "decoder";
    public const string Read = "read";

    /// <summary>Done with nothing read, the track half or more under the privacy masks at every moment.</summary>
    public const string SkippedMasked = "skipped_masked";

    /// <summary>No text model of the asked name here, or it is not installed.</summary>
    public const string NoModel = "no_model";
}

/// <summary>The states a <see cref="Tier2Reply"/> gives.</summary>
public static class Tier2States
{
    public const string Done = "done";
    public const string NoFootage = "no_footage";
    public const string Failed = "failed";
    public const string Refused = "refused";
}
