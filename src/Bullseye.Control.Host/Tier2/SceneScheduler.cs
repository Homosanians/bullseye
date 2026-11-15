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
/// <item>an interval tick whose picture (the AI host's small grey copy of the camera's last frame) differs from the last scene's by more
/// than the module's <c>change</c> setting (<see cref="SceneChange"/>, light taken out); 0 turns these off.</item>
/// </list>
/// The interval tick comes the module's <c>interval</c> setting after the camera's last scene, whatever made it, so the timer is only the
/// floor for hours when nothing else made a scene: an unchanged picture (or a changed one inside the event gap) makes an
/// <c>interval</c> scene, which the ingest may extend. An interval of 0 makes no ticks, so neither interval nor change scenes.
/// </para>
/// <para>
/// Off costs nothing: a camera with the module off, or a module without its models, is never asked for a picture and gets no job.
/// Track and item changes are only taken under the ingest's lock (<see cref="Stored"/>, <see cref="ItemStarted"/>: a channel write);
/// the work is done by <see cref="PassAsync"/>, once a second.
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

    /// <summary>Whether a module is on for a camera, by camera and module id. Without it, the module's switch alone.</summary>
    public Func<string, string, bool>? ModuleOn { get; init; }

    /// <summary>Whether the model library has every model a module names. Without it, always.</summary>
    public Func<ModuleManifest, bool>? ModelsPresent { get; init; }

    /// <summary>The cameras the interval ticks run for, by id. Without it, none: only the events make scenes.</summary>
    public Func<IReadOnlyList<string>>? Cameras { get; init; }

    /// <summary>The camera's picture now, small and grey (the AI host's copy of its last frame); null when there is none.</summary>
    public Func<string, CancellationToken, Task<PictureSample?>>? Picture { get; init; }

    /// <summary>
    /// How often the cameras' ticks are looked at (a read of the cameras and of each one's settings): the least interval is a minute, so
    /// a tick a few seconds late costs nothing, and a box with the module off reads its cameras only this often. Triggers are taken each pass.
    /// </summary>
    public TimeSpan TicksEvery { get; init; } = TimeSpan.FromSeconds(10);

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

    /// <summary>Queues the scenes of every trigger taken so far, in order, then of every camera's tick that is due.</summary>
    public async Task PassAsync(CancellationToken cancellation)
    {
        while (_triggers.Reader.TryRead(out Trigger? trigger))
        {
            foreach (ModuleManifest module in _modules)
            {
                await ConsiderAsync(trigger, module, cancellation).ConfigureAwait(false);
            }
        }

        DateTimeOffset now = _time.GetUtcNow();
        if (Cameras is null || now < _nextTicks)
        {
            return;
        }

        _nextTicks = now + TicksEvery;
        foreach (string camera in Cameras())
        {
            foreach (ModuleManifest module in _modules)
            {
                await TickAsync(camera, module, cancellation).ConfigureAwait(false);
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
                catch (Exception error) when (error is SqliteException or IOException)
                {
                    ControlLog.Tier2PassFailed(_logger, error.GetType().Name);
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
            // The motion episode made a scene already (a track's, an item's, a tick's).
            return;
        }

        if (state.Last is { } last && (trigger.At - last).Duration() < settings.Gap)
        {
            return;
        }

        PictureSample? picture = await PictureAsync(trigger.Camera, cancellation).ConfigureAwait(false);
        Queue(trigger.Camera, module, settings, state, trigger.Kind, trigger.At, trigger.EventId, picture);
    }

    private async Task TickAsync(string camera, ModuleManifest module, CancellationToken cancellation)
    {
        if (Settings(camera, module) is not { } settings || settings.Interval <= TimeSpan.Zero)
        {
            return;
        }

        DateTimeOffset now = _time.GetUtcNow();
        CameraScenes state = State(camera, module);
        state.NextTick ??= now + settings.Interval;
        if (now < state.NextTick)
        {
            return;
        }

        PictureSample? picture = await PictureAsync(camera, cancellation).ConfigureAwait(false);
        string trigger = SceneTriggers.Interval;
        if (settings.Change > 0 && state.Picture is { } before && picture is not null
            && SceneChange.Difference(before, picture) is { } difference && difference > settings.Change
            && (state.Last is not { } last || now - last >= settings.Gap))
        {
            trigger = SceneTriggers.Change;
        }

        Queue(camera, module, settings, state, trigger, now, null, picture);
    }

    private void Queue(string camera, ModuleManifest module, Resolved settings, CameraScenes state, string trigger, DateTimeOffset at, string? eventId, PictureSample? picture)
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
        }

        state.NextTick = settings.Interval > TimeSpan.Zero ? state.Last + settings.Interval : null;
        if (picture is not null)
        {
            state.Picture = picture;
        }
    }

    /// <summary>The camera's scene settings for the module, read through its manifest; null when the module is off there or lacks its models.</summary>
    private Resolved? Settings(string camera, ModuleManifest module)
    {
        EffectiveSettings settings = _settings.Resolve(camera).Settings;
        bool on = ModuleOn is { } moduleOn ? moduleOn(camera, module.Id) : ModuleState.IsOnIn(module, settings);
        if (!on || !(ModelsPresent?.Invoke(module) ?? true))
        {
            return null;
        }

        ModuleScenes scenes = module.Scenes!;
        return new Resolved(Seconds(settings, scenes.Interval), Seconds(settings, scenes.EventGap), scenes.Change is { } change ? Number(settings, change) : 0);
    }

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

    /// <summary>One camera's scenes of one module: the last one's moment and picture, and when its next tick is due.</summary>
    private sealed class CameraScenes
    {
        public DateTimeOffset? Last { get; set; }

        public DateTimeOffset? NextTick { get; set; }

        public PictureSample? Picture { get; set; }
    }
}
