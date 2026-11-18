using System.Collections.Concurrent;
using System.Threading.Channels;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Tier2;

/// <summary>A scene moment a re-index reads again: the camera and the moment (1g D18).</summary>
public sealed record SceneMoment(string Camera, DateTimeOffset At);

/// <summary>
/// Queues the scene jobs (1g D7) of every module whose manifest declares <c>scenes</c>, on every camera where that module is on and its
/// models are present, so the core names no module. A scene job is a tier-2 job with no object, class <c>detection</c>, one moment and
/// no box path: the whole frame. Its module's ingest makes the scene row from the answer (and extends the camera's last scene when the
/// picture is still, D8); what made the job is held in <see cref="SceneJobOrigins"/>, never in the queue.
/// <para>
/// <b>Triggers</b>, each at most one per the module's <c>eventGap</c> setting since the camera's last scene:
/// <list type="bullet">
/// <item>the start of each review item on the camera (<see cref="ItemStarted"/>: ours or the camera's own objects), at its start;</item>
/// <item>each newly confirmed track (<see cref="Stored"/>, phase <c>confirmed</c>, not weak), when it is confirmed;</item>
/// <item>the end of a server-motion episode (<c>server_motion.motion</c> ended, from the event bus) that made no scene, at its end;</item>
/// <item>a picture change: every <see cref="TicksEvery"/> the camera's picture (the AI host's small grey copy of its last frame) is
/// compared with its last scene's, and a difference above the module's <c>change</c> setting (<see cref="SceneChange"/>, light taken
/// out) makes a <c>change</c> scene, so a short moment no detector named does not fall between two timer ticks; 0 turns these off.</item>
/// </list>
/// The timer is only the floor: an <c>interval</c> scene comes the module's <c>interval</c> setting after the camera's last scene,
/// whatever made it, and the ingest may extend it. An interval of 0 turns only the floor off.
/// </para>
/// <para>
/// Off costs nothing: while the module is on for no camera (or cannot run, or lacks its models) no camera and no settings are read, no
/// picture is asked for and no job is queued; a camera with it off is read once a look and asked for nothing. Track and item changes are
/// only taken under the ingest's lock (<see cref="Stored"/>, <see cref="ItemStarted"/>: a channel write); the work is done by
/// <see cref="PassAsync"/>, once a second.
/// </para>
/// </summary>
public sealed class SceneScheduler : BackgroundService, ITrackListener
{
    /// <summary>How often the scheduler looks at its triggers and ticks.</summary>
    public static readonly TimeSpan PassEvery = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan Instant = TimeSpan.FromMilliseconds(1);

    private readonly IReadOnlyList<ModuleManifest> _modules;
    private readonly Tier2JobStore _queue;
    private readonly SettingsStore _settings;
    private readonly SceneJobOrigins _origins;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Dictionary<(string Camera, string Module), CameraScenes> _state = [];
    private readonly Channel<Trigger> _triggers = Channel.CreateUnbounded<Trigger>(new UnboundedChannelOptions { SingleReader = true });
    private IDisposable? _subscription;
    private DateTimeOffset _nextTicks = DateTimeOffset.MinValue;
    private readonly Dictionary<string, (long Generation, bool On)> _onSomewhere = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string Camera, string Module), DateTimeOffset> _lastQueued = new();

    /// <param name="modules">The modules to schedule for: those of them that declare scenes are used.</param>
    public SceneScheduler(IEnumerable<ModuleManifest> modules, Tier2JobStore queue, SettingsStore settings, SceneJobOrigins origins, TimeProvider time, ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(modules);
        _modules = [.. modules.Where(module => module.Scenes is not null)];
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _origins = origins ?? throw new ArgumentNullException(nameof(origins));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = (loggers ?? throw new ArgumentNullException(nameof(loggers))).CreateLogger(ControlLog.AiCategory);
    }

    /// <summary>
    /// Whether a module can run at all on this box (not failed, its models catalogued), by manifest; its switch is read from each camera's
    /// settings here. Without it, always.
    /// </summary>
    public Func<ModuleManifest, bool>? ModuleAvailable { get; init; }

    /// <summary>Whether the model library has every model a module names. Without it, always.</summary>
    public Func<ModuleManifest, bool>? ModelsPresent { get; init; }

    /// <summary>The cameras the interval ticks run for, by id. Without it, none: only the events make scenes.</summary>
    public Func<IReadOnlyList<string>>? Cameras { get; init; }

    /// <summary>
    /// Whether a camera's stream is arriving now, by id. A timer's or a picture change's scene is read from what is being recorded this moment,
    /// so a camera with no live stream has none to read: no job is queued, and the floor comes due at once when it is back. Without it, always.
    /// </summary>
    public Func<string, bool>? CameraLive { get; init; }

    /// <summary>The camera's picture now, small and grey (the AI host's copy of its last frame); null when there is none.</summary>
    public Func<string, CancellationToken, Task<PictureSample?>>? Picture { get; init; }

    /// <summary>
    /// How often each camera where the module is on is looked at: its picture against its last scene's (a change), and its interval
    /// floor. A box where the module is on for no camera reads no camera and no settings. Triggers are taken each pass.
    /// </summary>
    public TimeSpan TicksEvery { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>A camera's effective settings. Without it, the settings store's.</summary>
    public Func<string, EffectiveSettings>? SettingsOf { get; init; }

    /// <summary>
    /// The start of the camera's newest scene of a module, by module id and camera; null when it has none (the module's scene store).
    /// Without it, only the queue and this process are asked for the live moment.
    /// </summary>
    public Func<string, string, DateTimeOffset?>? NewestScene { get; init; }

    /// <summary>Where the motion episodes' ends are heard. Without it, none.</summary>
    public IEventBus? Bus { get; init; }

    /// <summary>Takes a stored track; a newly confirmed one is a trigger. Never blocks and never throws (called under the ingest's lock).</summary>
    public void Stored(ObjectRow stored, string phase)
    {
        ArgumentNullException.ThrowIfNull(stored);
        if (phase == "confirmed" && !stored.Weak && _modules.Count > 0)
        {
            _triggers.Writer.TryWrite(new Trigger(stored.CameraId, SceneTriggers.Event, _time.GetUtcNow(), stored.EventId, null));
        }
    }

    /// <summary>Takes a review item just made: its start is a trigger. Never blocks and never throws (called by the object store).</summary>
    public void ItemStarted(ReviewItemRow item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_modules.Count > 0)
        {
            _triggers.Writer.TryWrite(new Trigger(item.CameraId, SceneTriggers.Event, item.Start, null, null));
        }
    }

    /// <summary>Takes an event change: a server-motion episode that ended is a trigger.</summary>
    public void Changed(EventChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        BoxEvent e = change.Event;
        if (change.Phase == EventPhase.Ended && e.Source == AnalysisSources.ServerMotion && e.Kind == CameraEventKinds.Motion
            && e.CameraId is { } camera && _modules.Count > 0)
        {
            _triggers.Writer.TryWrite(new Trigger(camera, SceneTriggers.Motion, e.EndUtc ?? _time.GetUtcNow(), e.Id, e.StartUtc));
        }
    }

    /// <summary>
    /// The interval moments a re-index walks again (1g D18): for the module, on <paramref name="cameraId"/> (every camera of
    /// <see cref="Cameras"/> when null) where its switch is on, one moment every interval setting from <paramref name="from"/> while
    /// before <paramref name="to"/>, not after now and before the camera's live moment (<see cref="LiveMoment"/>), so a walked moment
    /// and a live one never overlap, after a restart too; none on a camera whose interval is 0. Queues nothing and keeps nothing: the
    /// caller queues them. May be called from any thread.
    /// <para>
    /// Known and accepted: a walked moment that is retried (refused, failed) is answered after the moments behind it. It then extends
    /// only the scene of the moment before it, and the moment after it never extends across it, so no scene spans a moment not yet read;
    /// but the slot's scenes stay split where the retry came.
    /// </para>
    /// </summary>
    public IReadOnlyList<SceneMoment> Walk(string module, string? cameraId, DateTimeOffset from, DateTimeOffset to)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (_modules.FirstOrDefault(each => string.Equals(each.Id, module, StringComparison.Ordinal)) is not { } manifest)
        {
            return [];
        }

        DateTimeOffset now = _time.GetUtcNow();
        var moments = new List<SceneMoment>();
        foreach (string camera in cameraId is not null ? [cameraId] : Cameras?.Invoke() ?? [])
        {
            if (Settings(camera, manifest) is not { Interval: var interval } || interval <= TimeSpan.Zero)
            {
                continue;
            }

            DateTimeOffset end = now < to ? now.AddTicks(1) : to;
            if (LiveMoment(camera, module) is { } live && live < end)
            {
                end = live;
            }

            for (DateTimeOffset at = from; at < end; at += interval)
            {
                moments.Add(new SceneMoment(camera, at));
            }
        }

        return moments;
    }

    /// <summary>
    /// The camera's live moment for the module, from what outlasts a restart as well as what this process queued: the latest of the last
    /// scene this scheduler queued, the latest live scene job still in the queue, and the start of the camera's newest scene
    /// (<see cref="NewestScene"/>; a walk always stays before it, so it is the live path's). Null when there is none.
    /// </summary>
    public DateTimeOffset? LiveMoment(string cameraId, string module)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(module);
        DateTimeOffset?[] known =
        [
            _lastQueued.TryGetValue((cameraId, module), out DateTimeOffset queued) ? queued : null,
            _queue.LatestLiveScene(cameraId, module),
            NewestScene?.Invoke(module, cameraId),
        ];
        return known.Max();
    }

    /// <summary>Queues the scenes of every trigger taken so far, in order, then of every camera's tick that is due.</summary>
    public async Task PassAsync(CancellationToken cancellation)
    {
        ModuleManifest[] running = [.. _modules.Where(Runs)];
        while (_triggers.Reader.TryRead(out Trigger? trigger))
        {
            foreach (ModuleManifest module in running)
            {
                await ConsiderAsync(trigger, module, cancellation).ConfigureAwait(false);
            }
        }

        DateTimeOffset now = _time.GetUtcNow();
        if (running.Length == 0 || Cameras is null || now < _nextTicks)
        {
            return;
        }

        _nextTicks = now + TicksEvery;
        foreach (string camera in Cameras())
        {
            foreach (ModuleManifest module in running)
            {
                await SweepAsync(camera, module, cancellation).ConfigureAwait(false);
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_modules.Count == 0)
        {
            return;
        }

        _subscription = Bus?.Subscribe("scene-scheduler", (change, _) =>
        {
            Changed(change);
            return ValueTask.CompletedTask;
        });
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await PassAsync(stoppingToken).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // One failed pass must not stop the scenes for good: the next pass tries again.
                catch (Exception error) when (error is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    ControlLog.ScenePassFailed(_logger, error.GetType().Name);
                }

                await Task.Delay(PassEvery, _time, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public override void Dispose()
    {
        _subscription?.Dispose();
        base.Dispose();
    }

    private async Task ConsiderAsync(Trigger trigger, ModuleManifest module, CancellationToken cancellation)
    {
        if (Settings(trigger.Camera, module) is not { } settings)
        {
            return;
        }

        CameraScenes state = State(trigger.Camera, module);
        if (trigger.EpisodeStart is { } episode && state.Last is { } made && made >= episode)
        {
            // The motion episode made a scene already (a track's, an item's, a change's, the floor's).
            return;
        }

        if (state.Last is { } last && (trigger.At - last).Duration() < settings.Gap)
        {
            return;
        }

        PictureSample? picture = await PictureAsync(trigger.Camera, cancellation).ConfigureAwait(false);
        Queue(trigger.Camera, module, state, trigger.Kind, trigger.At, trigger.EventId, picture);
    }

    /// <summary>
    /// One look at a camera: a picture that differs from its last scene's by more than the change setting, outside the gap, makes a
    /// change scene (compared with the last scene's, never the last look's, so a slow drift adds up); else the interval floor, due an
    /// interval after the last scene (or after the camera was first looked at), makes an interval scene. The settings are read as they
    /// are now, so a shorter interval takes effect at once. Nothing to compare and no floor due: no picture is asked for.
    /// </summary>
    private async Task SweepAsync(string camera, ModuleManifest module, CancellationToken cancellation)
    {
        if (Settings(camera, module) is not { } settings)
        {
            return;
        }

        if (CameraLive?.Invoke(camera) == false)
        {
            return;
        }

        DateTimeOffset now = _time.GetUtcNow();
        CameraScenes state = State(camera, module);
        state.FirstSeen ??= now;
        bool floorDue = settings.Interval > TimeSpan.Zero && now >= (state.Last ?? state.FirstSeen.Value) + settings.Interval;
        bool looksForChange = settings.Change > 0 && state.Picture is not null && (state.Last is not { } last || now - last >= settings.Gap);
        if (!floorDue && !looksForChange)
        {
            return;
        }

        PictureSample? picture = await PictureAsync(camera, cancellation).ConfigureAwait(false);
        if (looksForChange && picture is not null && SceneChange.Difference(state.Picture!, picture) is { } difference && difference > settings.Change)
        {
            Queue(camera, module, state, SceneTriggers.Change, now, null, picture);
        }
        else if (floorDue)
        {
            Queue(camera, module, state, SceneTriggers.Interval, now, null, picture);
        }
    }

    private void Queue(string camera, ModuleManifest module, CameraScenes state, string trigger, DateTimeOffset at, string? eventId, PictureSample? picture)
    {
        try
        {
            Tier2QueuedJob job = _queue.Enqueue(null, camera, module.Id, Tier2Classes.Detection, at, at + Instant, [at]);
            _origins.Remember(job.Id, new SceneOrigin(trigger, eventId));
        }
        catch (Exception error) when (error is SqliteException or IOException)
        {
            ControlLog.Tier2JobNotQueued(_logger, camera, error.GetType().Name);
            return;
        }

        if (state.Last is not { } last || at > last)
        {
            state.Last = at;
            _lastQueued[(camera, module.Id)] = at;
        }

        if (picture is not null)
        {
            state.Picture = picture;
        }
    }

    /// <summary>
    /// Whether the module may make scenes anywhere now: it can run on this box, its models are present, and its switch is on for some
    /// camera (the global layer, or a camera's own). The switch is read from the stored layers once per change of the settings.
    /// </summary>
    private bool Runs(ModuleManifest module)
    {
        if (!(ModuleAvailable?.Invoke(module) ?? true) || !(ModelsPresent?.Invoke(module) ?? true))
        {
            return false;
        }

        long generation = _settings.Generation;
        if (_onSomewhere.TryGetValue(module.Id, out (long Generation, bool On) held) && held.Generation == generation)
        {
            return held.On;
        }

        StoredSettings stored = _settings.Snapshot();
        bool on = ModuleState.IsOnIn(module, stored.ResolveGlobal().Settings)
            || stored.Cameras.Keys.Any(camera => ModuleState.IsOnIn(module, stored.Resolve(camera).Settings));
        _onSomewhere[module.Id] = (generation, on);
        return on;
    }

    /// <summary>The camera's scene settings for the module, read once through its manifest; null when its switch is off there.</summary>
    private Resolved? Settings(string camera, ModuleManifest module)
    {
        EffectiveSettings settings = SettingsOf?.Invoke(camera) ?? _settings.Resolve(camera).Settings;
        if (!ModuleState.IsOnIn(module, settings))
        {
            return null;
        }

        ModuleScenes scenes = module.Scenes!;
        return new Resolved(Seconds(settings, scenes.Interval), Seconds(settings, scenes.EventGap), scenes.Change is { } change ? Number(settings, change) : 0);
    }

    /// <summary>The module's scene interval in a camera's settings, through its manifest; zero for none.</summary>
    public static TimeSpan IntervalOf(ModuleScenes scenes, EffectiveSettings settings)
    {
        ArgumentNullException.ThrowIfNull(scenes);
        ArgumentNullException.ThrowIfNull(settings);
        return Seconds(settings, scenes.Interval);
    }

    /// <summary>
    /// How long before a new scene's moment the scene it extends may have ended (D8, 1g Task 12): one interval and one event gap, the
    /// module's settings (the floor's tick and the keyframe a moment is read at come a little after the interval). A scene that ended
    /// longer ago is never extended, so a still picture never spans a gap that was not read.
    /// </summary>
    public static TimeSpan ExtendReachOf(ModuleScenes scenes, EffectiveSettings settings) =>
        IntervalOf(scenes, settings) + Seconds(settings ?? throw new ArgumentNullException(nameof(settings)), scenes.EventGap);

    /// <summary>A setting of seconds, as the codec shows it (a number); zero when it is not one.</summary>
    private static TimeSpan Seconds(EffectiveSettings settings, string path) =>
        Number(settings, path) is var seconds && seconds > 0 ? TimeSpan.FromSeconds(seconds) : TimeSpan.Zero;

    /// <summary>A setting's number as the codec shows it; 0 when the path is no setting or its value is no number.</summary>
    private static double Number(EffectiveSettings settings, string path) =>
        SettingsCodec.IsSetting(path) ? SettingsCodec.ValueOf(settings, path) switch
        {
            int value => value,
            long value => value,
            double value when double.IsFinite(value) => value,
            TimeSpan value => value.TotalSeconds,
            _ => 0,
        } : 0;

    private async Task<PictureSample?> PictureAsync(string camera, CancellationToken cancellation)
    {
        if (Picture is null)
        {
            return null;
        }

        try
        {
            return await Picture(camera, cancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // No picture is no change verdict: the scene is still queued.
            ControlLog.Tier2PassFailed(_logger, error.GetType().Name);
            return null;
        }
    }

    private CameraScenes State(string camera, ModuleManifest module)
    {
        if (!_state.TryGetValue((camera, module.Id), out CameraScenes? state))
        {
            state = new CameraScenes();
            _state[(camera, module.Id)] = state;
        }

        return state;
    }

    private sealed record Trigger(string Camera, string Kind, DateTimeOffset At, string? EventId, DateTimeOffset? EpisodeStart);

    private sealed record Resolved(TimeSpan Interval, TimeSpan Gap, double Change);

    /// <summary>One camera's scenes of one module: the last one's moment and picture, and when it was first looked at.</summary>
    private sealed class CameraScenes
    {
        public DateTimeOffset? Last { get; set; }

        /// <summary>When the camera was first looked at: the floor's start before it has a scene.</summary>
        public DateTimeOffset? FirstSeen { get; set; }

        public PictureSample? Picture { get; set; }
    }
}
