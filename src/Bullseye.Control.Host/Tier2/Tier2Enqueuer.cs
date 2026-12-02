using System.Threading.Channels;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Tier2;

/// <summary>
/// Puts the tier-2 jobs of our tracks in the queue (1f D8, Q3), for each module whose manifest declares tier-2 work
/// (<see cref="ModuleTier2"/>; licence plates in 1f), so the core names no module. A track gets a module's jobs when it is one of the
/// module's labels, not weak (<see cref="Tier2Tracks.Wanted"/>), on a camera where the module is on (<see cref="ModuleOn"/>):
/// <list type="bullet">
/// <item>At <c>confirmed</c>, once per track: a window of [start - 0.5 s, now + 1 s], so its read comes about one keyframe gap after the
/// frame (D8, Task 1: accepted) and an alert can come seconds late.</item>
/// <item>At <c>ended</c>, when none of the track's reads is at or above the module's confidence setting yet: up to its
/// <see cref="ModuleTier2.Moments"/> moments where the track's box was largest while wholly inside the picture (<see cref="Tier2Moments"/>:
/// the vehicle nearest, its plate most legible). Without such a box, the best-frame times the track held over its life (each one a new
/// peak of the best-frame score), newest first; its stored best frame when this process saw none. One job per moment, each reading only its own
/// moment, so a car parked for hours never asks for (nor is granted) its whole stay. A module that pools its frames
/// (<see cref="ModuleTier2.ConsensusKey"/>; plates since 2026-11-16) counts only its consensus reads against the setting, and gets one job
/// of the moments within <see cref="Tier2Tracks.PooledSpan"/> of the earliest, the moments farther off each a job of its own as before.
/// A read that fitted no format (its manifest's <see cref="ModuleTier2.UnfittedKey"/>) never skips the second pass.</item>
/// </list>
/// The ingest only hands the stored object over (<see cref="Stored"/>, under its lock); the queue is written here, off that lock, in the
/// order the changes came (<see cref="ProcessPending"/>, run by the service loop).
/// The class is <c>alert</c> when the track is already an alert, or an active rule could fire on its read (<see cref="RulesOn"/>, Task
/// 14's list matches; for faces, 1h D2, a face rule once 1h Task 11 contributes its condition); else <c>detection</c>. This is the one place
/// a job's priority class is chosen: the analysis budget's redesign changes it here. A queue that cannot be written is logged; the track's next pass asks again.
/// </summary>
public sealed class Tier2Enqueuer : BackgroundService, ITrackListener
{
    /// <summary>How long a track's moments are held in memory without a change: a track whose end this process never sees is let go.</summary>
    public static readonly TimeSpan Forget = TimeSpan.FromHours(1);

    private readonly IReadOnlyList<ModuleManifest> _modules;
    private readonly Tier2JobStore _queue;
    private readonly EnrichmentStore _enrichments;
    private readonly ObjectStore _objects;
    private readonly SettingsStore _settings;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly HashSet<string> _withoutModels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Held> _held = new(StringComparer.Ordinal);
    private readonly Channel<(ObjectRow Row, string Phase)> _pending = Channel.CreateUnbounded<(ObjectRow, string)>(new UnboundedChannelOptions { SingleReader = true });

    /// <param name="modules">The modules to queue for: those of them that declare tier-2 work are used.</param>
    public Tier2Enqueuer(IEnumerable<ModuleManifest> modules, Tier2JobStore queue, EnrichmentStore enrichments, ObjectStore objects, SettingsStore settings,
        TimeProvider time, ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(modules);
        _modules = [.. modules.Where(module => module.Tier2 is not null)];
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _enrichments = enrichments ?? throw new ArgumentNullException(nameof(enrichments));
        _objects = objects ?? throw new ArgumentNullException(nameof(objects));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = (loggers ?? throw new ArgumentNullException(nameof(loggers))).CreateLogger(ControlLog.AiCategory);
    }

    /// <summary>
    /// Whether a module is on for a camera (its switch, and the module not failed), by camera and module id. Without it, the module's
    /// switch alone.
    /// </summary>
    public Func<string, string, bool>? ModuleOn { get; init; }

    /// <summary>
    /// Whether the model library has every model a module's manifest names (its <c>models</c> tasks) present, by manifest. A module without
    /// them queues nothing, said once in the log until they come, so its jobs do not fail on the AI host one by one. Without it, always.
    /// </summary>
    public Func<ModuleManifest, bool>? ModelsPresent { get; init; }

    /// <summary>Whether an active rule could fire on a module's read on a camera (Q3: a list match, Task 14), by camera and module id; none without it.</summary>
    public Func<string, string, bool>? RulesOn { get; init; }

    /// <summary>
    /// A module's own rule of whether a track is settled, by module id and object id (<see cref="ITier2Results.Settles"/>); null, or a null
    /// answer, for the confidence rule.
    /// </summary>
    public Func<string, string, bool?>? ModuleSettles { get; init; }

    /// <summary>Takes a stored object for the loop; never blocks and never throws, so the ingest's lock is held no longer for it.</summary>
    public void Stored(ObjectRow stored, string phase)
    {
        ArgumentNullException.ThrowIfNull(stored);
        if (phase is "confirmed" or "updated" or "ended" && _modules.Any(module => Tier2Tracks.Wanted(module.Tier2!, stored.Label, stored.Weak)))
        {
            _pending.Writer.TryWrite((stored, phase));
        }
    }

    /// <summary>Queues the jobs of every object handed over so far, in order; returns how many it looked at.</summary>
    public int ProcessPending()
    {
        int done = 0;
        while (_pending.Reader.TryRead(out (ObjectRow Row, string Phase) next))
        {
            Process(next.Row, next.Phase);
            done++;
        }

        return done;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (await _pending.Reader.WaitToReadAsync(stoppingToken).ConfigureAwait(false))
            {
                ProcessPending();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private void Process(ObjectRow stored, string phase)
    {
        ModuleManifest[] wanting = [.. _modules.Where(module => Tier2Tracks.Wanted(module.Tier2!, stored.Label, stored.Weak))];
        if (wanting.Length == 0)
        {
            return;
        }

        DateTimeOffset now = _time.GetUtcNow();
        IReadOnlyList<DateTimeOffset> moments;
        (DateTimeOffset From, DateTimeOffset To) window = (stored.Start - Tier2Tracks.FirstPassBefore, (now > stored.Start ? now : stored.Start) + Tier2Tracks.FirstPassAfter);
        Dictionary<string, (DateTimeOffset From, DateTimeOffset To)> read;
        HashSet<string> firstFor = new(StringComparer.Ordinal);
        lock (_gate)
        {
            Prune(now);
            if (!_held.TryGetValue(stored.Id, out Held? held))
            {
                held = new Held();
                _held[stored.Id] = held;
            }

            held.Seen = now;
            if (stored.BestFrameAt is { } best && !held.Moments.Contains(best))
            {
                held.Moments.Add(best);
            }

            if (phase == "confirmed")
            {
                foreach (ModuleManifest module in wanting)
                {
                    if (held.FirstQueued.Add(module.Id))
                    {
                        firstFor.Add(module.Id);
                    }
                }
            }

            moments = [.. held.Moments.OrderDescending()];
            read = new Dictionary<string, (DateTimeOffset From, DateTimeOffset To)>(held.FirstWindows, StringComparer.Ordinal);
            if (phase == "ended")
            {
                _held.Remove(stored.Id);
            }
        }

        if (phase is not ("confirmed" or "ended"))
        {
            return;
        }

        try
        {
            EffectiveSettings? settings = null;
            foreach (ModuleManifest module in wanting)
            {
                settings ??= _settings.Resolve(stored.CameraId).Settings;
                if (!On(stored.CameraId, module, settings) || !HasModels(module))
                {
                    continue;
                }

                if (phase == "ended")
                {
                    SecondPass(stored, module, settings, moments, read.TryGetValue(module.Id, out var first) ? first : null);
                }
                else if (firstFor.Contains(module.Id))
                {
                    _queue.Enqueue(stored.Id, stored.CameraId, module.Id, Klass(stored, module), window.From, window.To);

                    // Only a first pass really queued keeps the second pass's moments clear of its window.
                    lock (_gate)
                    {
                        if (_held.TryGetValue(stored.Id, out Held? queued))
                        {
                            queued.FirstWindows[module.Id] = window;
                        }
                    }
                }
            }
        }
        catch (Exception error) when (error is SqliteException or IOException)
        {
            ControlLog.Tier2JobNotQueued(_logger, stored.CameraId, error.GetType().Name);
        }
    }

    /// <summary>The module's least confidence for a read to count, from its own setting; 0 when the setting is not a number.</summary>
    public static double LeastConfidence(ModuleTier2 tier2, EffectiveSettings settings)
    {
        ArgumentNullException.ThrowIfNull(tier2);
        ArgumentNullException.ThrowIfNull(settings);
        return SettingsCodec.IsSetting(tier2.MinConfidence) && SettingsCodec.ValueOf(settings, tier2.MinConfidence) is double least ? least : 0;
    }

    /// <summary>Whether the module's models are present; the first miss of a run of misses is logged, and a return clears it.</summary>
    private bool HasModels(ModuleManifest module)
    {
        bool present = ModelsPresent?.Invoke(module) ?? true;
        bool first = false;
        lock (_gate)
        {
            if (present)
            {
                _withoutModels.Remove(module.Id);
            }
            else
            {
                first = _withoutModels.Add(module.Id);
            }
        }

        if (first)
        {
            ControlLog.Tier2ModelsMissing(_logger, module.Id, string.Join(", ", module.Models));
        }

        return present;
    }

    /// <summary>The ended pass: the best moments outside the first pass's window, unless a read of the track is good enough already.</summary>
    private void SecondPass(ObjectRow stored, ModuleManifest module, EffectiveSettings settings, IReadOnlyList<DateTimeOffset> moments,
        (DateTimeOffset From, DateTimeOffset To)? firstWindow)
    {
        ModuleTier2 tier2 = module.Tier2!;
        double least = LeastConfidence(tier2, settings);
        // Any of the module's rows a job made from the footage, whatever kind its ingest stores them as (a plate; smart search's
        // attributes); a value made from the track itself (its direction) is no job's answer. A module that pools its frames counts its
        // consensus reads only: its voted read can be sure and wrong, which is what the pooled one is for.
        // A module with a rule of its own (faces: a far match never stops the near read unless the name is sure) answers instead.
        bool settled = ModuleSettles?.Invoke(module.Id, stored.Id)
            ?? _enrichments.ForObject(stored.Id, module.Id).Any(read => Tier2Tracks.Settles(tier2, least, read.Source, read.Confidence, read.Value));
        if (settled)
        {
            return;
        }

        IReadOnlyList<DateTimeOffset> best = Tier2Moments.Largest(stored.BoxPath, stored.Start, tier2.Moments, firstWindow, tier2.BottomCutMoments);
        if (best.Count == 0)
        {
            // No box of the path is wholly inside the picture outside the first pass's window (or no path): the best frames instead.
            best = [.. moments.Take(tier2.Moments)];
        }

        if (best.Count == 0)
        {
            // Nothing to aim at: no path and no best frame.
            return;
        }

        string klass = Klass(stored, module);
        List<DateTimeOffset> alone = [.. best];
        if (tier2.Pooled)
        {
            // One job pools the moments within PooledSpan of the earliest, so its consensus (or the faces' body check) is made of all of them; a moment farther off (a
            // long stay) stays a job of its own. The first window is not read again: the job holds at most the module's moments, as many
            // frames as the one-moment jobs it replaces, so it stays as far under the AI host's job bound as they did.
            DateTimeOffset earliest = best.Min();
            DateTimeOffset[] together = [.. best.Where(moment => moment - earliest <= Tier2Tracks.PooledSpan).Distinct().Order()];
            alone = [.. best.Where(moment => !together.Contains(moment))];
            _queue.Enqueue(stored.Id, stored.CameraId, module.Id, klass, together[0], together[^1] + TimeSpan.FromMilliseconds(1), together);
        }

        foreach (DateTimeOffset moment in alone)
        {
            _queue.Enqueue(stored.Id, stored.CameraId, module.Id, klass, moment, moment + TimeSpan.FromMilliseconds(1), [moment]);
        }
    }

    private bool On(string camera, ModuleManifest module, EffectiveSettings settings) =>
        ModuleOn is { } on ? on(camera, module.Id) : ModuleState.IsOnIn(module, settings);

    private string Klass(ObjectRow stored, ModuleManifest module) =>
        (stored.ReviewItemId is { } item && _objects.IsAlert(item)) || RulesOn?.Invoke(stored.CameraId, module.Id) == true
            ? Tier2Classes.Alert
            : Tier2Classes.Detection;

    private void Prune(DateTimeOffset now)
    {
        if (_held.Count < 64)
        {
            return;
        }

        foreach (string id in _held.Where(each => now - each.Value.Seen > Forget).Select(each => each.Key).ToList())
        {
            _held.Remove(id);
        }
    }

    private sealed class Held
    {
        public List<DateTimeOffset> Moments { get; } = [];

        public HashSet<string> FirstQueued { get; } = new(StringComparer.Ordinal);

        public DateTimeOffset Seen { get; set; }

        /// <summary>Each module's first-pass window, once that job is queued: the second pass's moments keep clear of it.</summary>
        public Dictionary<string, (DateTimeOffset From, DateTimeOffset To)> FirstWindows { get; } = new(StringComparer.Ordinal);
    }
}
